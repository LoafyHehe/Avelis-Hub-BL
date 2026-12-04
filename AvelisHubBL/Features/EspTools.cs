using System;
using AvelisHubBL.Core;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Features;

// Avelis Hub BL · Visuals ESP — full v2 rewrite.
//
// Design notes (researched, see RESEARCH notes delivered alongside):
//  * Per-frame work is transform/scale writes only (no GC, no mesh rebuilds).
//    Every string, color, material and size write is change-gated or quantized.
//  * TEXT FIX (v2.1): all labels now use the engine's built-in dynamic font
//    (LegacyRuntime.ttf / Arial.ttf) and its shared atlas material. The first
//    v2 build replaced the font material with a Sprites/Default material —
//    no font atlas, hence unreadable glyphs, and a font-less TextMesh is the
//    prime suspect for the hard native crash on Quest. Glass pills render at
//    queue 2999 so they always sit behind the 3000 font atlas.
//  * HUD subsystems (stats, alerts, waypoints, world tags) are fault-isolated:
//    each disables itself after 3 faults instead of throwing through the
//    render loop. World scans slowed to 2.5s/3.5s — FindObjectsOfType walks
//    all of IL2CPP memory and is very heavy on Android.
//  * Scene scans (NPCs / guns) are throttled AND staggered, and their IL2CPP
//    types are resolved once and cached — FindObjectsOfType is far too heavy
//    to run at the old 0.45s/0.6s cadence with per-scan Il2CppType.From().
//  * Chams: "Universal Render Pipeline/Unlit" exposes no _ZTest property, so
//    SetInt("_ZTest", 8) was a silent no-op — that is why chams never showed
//    through walls. We now probe candidates for a real _ZTest property
//    (Hidden/Internal-Colored has one) and fall back to a visible-only mode
//    with a clear log line instead of failing silently.
internal sealed class EspTools(HubSettings settings, PlayerTools player, FusionTools fusion, MelonLogger.Instance log) : IDisposable
{
    private const int MaxSlots = 24;
    private const int MaxWaypoints = 8;
    private const int MaxWorldTags = 16;
    private const int BoneSegments = 16;
    private const float SlowRefreshInterval = .25f;
    // FindObjectsOfType on Android/IL2CPP walks every object in memory; with
    // players mass-spawning cars and guns (see Latest.log), 1.1s/1.6s cadence
    // was still heavy. 2.5s/3.5s keeps tags fresh enough at a fraction of the
    // cost and removes the sustained native pressure that precedes the hard
    // crash observed at 21:18.
    private const float NpcScanInterval = 2.5f;
    private const float WeaponScanInterval = 3.5f;
    private const float StatsRefreshInterval = .25f;

    private enum ChamMode { None, ThroughWall, VisibleOnly }

    private sealed class WaypointSlot
    {
        internal GameObject Root = null!;
        internal Transform Tr = null!;
        internal MeshRenderer Beam = null!;
        internal MeshRenderer Marker = null!;
        internal TextMesh Label = null!;
        internal string LastText = "";
        internal bool LastIsSelf;
        internal int LastLabelSize = int.MinValue;
    }

    private static readonly (int A, int B, int FallbackA)[] BoneConnections =
    {
        (4, 3, -1),  // Head -> Neck
        (3, 2, 4),   // Neck -> Chest (fallback Head -> Chest)
        (2, 1, -1),  // Chest -> Spine
        (1, 0, -1),  // Spine -> Hips
        (2, 5, -1),  // Chest -> LeftUpperArm
        (5, 6, -1),  // LeftUpperArm -> LeftLowerArm
        (6, 7, -1),  // LeftLowerArm -> LeftHand
        (2, 8, -1),  // Chest -> RightUpperArm
        (8, 9, -1),  // RightUpperArm -> RightLowerArm
        (9, 10, -1), // RightLowerArm -> RightHand
        (0, 11, -1), // Hips -> LeftUpperLeg
        (11, 12, -1),// LeftUpperLeg -> LeftLowerLeg
        (12, 13, -1),// LeftLowerLeg -> LeftFoot
        (0, 14, -1), // Hips -> RightUpperLeg
        (14, 15, -1),// RightUpperLeg -> RightLowerLeg
        (15, 16, -1),// RightLowerLeg -> RightFoot
    };

    private sealed class ChamBackup(Component avatar, Material[] original)
    {
        internal Component Avatar { get; } = avatar;
        internal Material[] Original { get; } = original;
    }

    private sealed class EspSlot
    {
        internal GameObject Root = null!;
        internal Transform Tr = null!;
        internal GameObject SkeletonRoot = null!;
        internal Transform SkeletonTr = null!;
        internal readonly MeshRenderer[] BoneLines = new MeshRenderer[BoneSegments];
        internal MeshRenderer Fill = null!;
        internal readonly MeshRenderer[] ShadowLines = new MeshRenderer[8];
        internal readonly MeshRenderer[] AccentLines = new MeshRenderer[8];
        internal MeshRenderer HpBg = null!;
        internal MeshRenderer HpFill = null!;
        // Modern card stack (photons-style pills + script-style text):
        //   name  -> glass pill with accent text, above the box
        //   tool  -> glass pill with amber text, below the box
        //   dist  -> bare "[123m]" muted text under the tool pill
        //   dot   -> thin accent ring around the head bone
        internal MeshRenderer NamePill = null!;
        internal TextMesh NameText = null!;
        internal MeshRenderer ToolPill = null!;
        internal TextMesh ToolText = null!;
        internal TextMesh DistText = null!;
        internal MeshRenderer HeadDot = null!;
        internal LineRenderer? Tracer;

        // Change-gating caches: text/size/material writes only fire when these drift.
        internal int LastSmallId = -1;
        internal string LastName = "";
        internal bool LastIsHost;
        internal string LastTool = "";
        internal int LastMeters = -1;
        internal int LastHpBucket = -1;
        internal int LastNameSize = int.MinValue;
        internal int LastToolSize = int.MinValue;
        internal int LastDistSize = int.MinValue;
        internal int LastTracerWidth = int.MinValue;
        internal int LastPillW, LastPillH;
        internal int LastToolPillW, LastToolPillH;
        internal Material? LastHpMat;
    }

    private sealed class WorldTagSlot
    {
        internal GameObject Root = null!;
        internal MeshRenderer Pill = null!;
        internal TextMesh Label = null!;
        internal Component? Source;
        internal string LastName = "";
        internal int LastMeters = -1;
        internal int LastSize = int.MinValue;
        internal int LastPillW, LastPillH;
    }

    // Palette from the reference material: photons.solutions design tokens
    // (red #f24a3e, green #4fbf73, amber #e6ad4f, text #f5f4f2/#bdbab5, glass
    // surfaces #0b0b0a) plus the Roblox ESP script's conventions (white corner
    // brackets, amber tool line, grey "[123m]" distance, head dot, fade).
    private static readonly Color[] ThemeColors =
    {
        new(.949f, .290f, .243f, .96f), // Crimson  #f24a3e
        new(.310f, .749f, .451f, .96f), // Emerald  #4fbf73
        new(.902f, .678f, .310f, .96f), // Amber    #e6ad4f
        new(.471f, .784f, .933f, .96f), // Azure    #78c8ee
        new(.843f, .651f, 1.00f, .96f), // Violet   #d7a6ff
    };

    private static readonly Color HostGold = new(.910f, .769f, .486f, .98f);   // #e8c47c
    private static readonly Color TextWhite = new(.961f, .957f, .949f, 1f);   // #f5f4f2
    private static readonly Color TextMuted = new(.741f, .729f, .710f, .96f); // #bdbab5
    private static readonly Color ToolAmber = new(1.00f, .784f, .353f, .96f); // script tool line (255,200,90)

    private readonly List<FusionTools.EspPlayerSnapshot> snapshots = new(MaxSlots);
    private readonly List<Object> assets = new();
    private readonly Dictionary<int, (Component Avatar, Renderer[] Renderers)> trackedAvatars = new();
    private readonly Dictionary<Renderer, ChamBackup> chamBackups = new();
    private readonly List<Renderer> staleRenderers = new();
    private readonly List<int> activeIds = new(MaxSlots);
    private readonly EspSlot[] slots = new EspSlot[MaxSlots];

    private GameObject? poolRoot;
    private Mesh? unitQuad, unitRing;
    private Shader? quadShader;
    private Font? espFont;
    private Material? fontMat;
    private Material? fillMat, shadowMat, accentMat, hostAccentMat, pillGlassMat, hpBgMat, hpGreenMat, hpYellowMat, hpRedMat;
    private Material? chamPlayerMat, chamHostMat;
    private ChamMode chamMode = ChamMode.None;
    private bool built, initFailed, anyVisible, chamsApplied, chamsDisabled, loggedFirstActive;
    private float nextSlowRefresh, smoothedFps = 90f, nextStatsUpdate;
    private int appliedTheme = -1;
    private GameObject? statsRoot;
    private MeshRenderer? statsGlow, statsPanel;
    private TextMesh? statsText;
    private MeshRenderer? statsTextMr;
    private readonly MeshRenderer[] statsBorders = new MeshRenderer[4];
    private Material? statsGlowMat, statsGlassMat, statsBorderMat;
    private bool statsInitFailed;
    private string lastAlertText = "";

    private GameObject? alertRoot;
    private MeshRenderer? alertGlow, alertPanel;
    private TextMesh? alertText;
    private MeshRenderer? alertTextMr;
    private readonly MeshRenderer[] alertBorders = new MeshRenderer[4];
    private Material? alertGlowMat, alertGlassMat, alertBorderMat;
    private bool alertInitFailed;

    private readonly List<FusionDefense.SharedWaypoint> waypointBuffer = new(MaxWaypoints);
    private readonly WaypointSlot[] waypointSlots = new WaypointSlot[MaxWaypoints];
    private GameObject? waypointRoot;
    private Material? wpRemoteMat, wpSelfMat;
    private bool waypointsBuilt, waypointsInitFailed, anyWaypointsVisible;

    private readonly List<WorldTagSlot> npcSlots = new(MaxWorldTags);
    private readonly List<WorldTagSlot> weaponSlots = new(MaxWorldTags);
    private float nextNpcScan, nextWeaponScan;
    private readonly List<(Component Npc, string Name)> activeNpcs = new(MaxWorldTags);
    private readonly List<(Component Gun, string Name)> activeWeapons = new(MaxWorldTags);
    private GameObject? worldTagsRoot;

    // Resolved once, never per scan: Il2CppType.From / FindObjectsOfType are
    // reflection-heavy and were a major source of the old hitching.
    private System.Type? puppetType, gunType;
    private Il2CppSystem.Type? puppetNativeType, gunNativeType;
    private bool scanTypesResolved;

    internal void Update(bool allowed)
    {
        var head = player.Head;
        if (GameApi.Alive(head))
        {
            // Each HUD subsystem is isolated: a native/managed failure in one
            // (corrupted TextMesh, dead player reference) must not kill the
            // others. Faults are counted and a subsystem disables itself after
            // too many instead of throwing through Update() every frame — a
            // repeatedly throwing update loop mid-render is a plausible path
            // to the hard native crash seen in Latest.log.
            //
            // Perf: the old code built six closures and two delegate method-
            // groups here EVERY frame (7+ heap objects per frame => steady GC
            // pressure on Android's Boehm GC). This enum-dispatch version is
            // allocation-free.
            SafeHud(HudId.Stats, head!, allowed);
            SafeHud(HudId.Alerts, head!, allowed);
            SafeHud(HudId.Waypoints, head!, allowed);
            if (settings.EspNpcs.On) SafeHud(HudId.NpcTags, head!, allowed);
            else HideWorldTags(npcSlots);
            if (settings.EspWeapons.On) SafeHud(HudId.WeaponTags, head!, allowed);
            else HideWorldTags(weaponSlots);
        }
        else
        {
            if (alertRoot != null && alertRoot.activeSelf) alertRoot.SetActive(false);
            if (anyWaypointsVisible) HideWaypoints();
            HideWorldTags(npcSlots);
            HideWorldTags(weaponSlots);
        }

        if (!allowed || !settings.EspEnabled.On || !fusion.IsNetworked())
        {
            if (anyVisible) HideAllSlots();
            if (chamsApplied) RestoreAllChams();
            return;
        }

        if (!GameApi.Alive(head))
        {
            if (anyVisible) HideAllSlots();
            return;
        }

        if (!built)
        {
            if (initFailed) return;
            BuildPool();
            if (!built) return;
        }

        try
        {
            var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
            if (themeIdx != appliedTheme)
            {
                appliedTheme = themeIdx;
                ApplyThemeColors(ThemeColors[themeIdx]);
            }

            var now = Time.unscaledTime;
            var doSlow = now >= nextSlowRefresh;
            if (doSlow)
                nextSlowRefresh = now + SlowRefreshInterval;

            // Perf: FillEspSnapshots used to run EVERY frame, walking the
            // whole Fusion player list through reflection delegates. The
            // per-slot loop below already re-validates each cached snapshot
            // (Alive + range) every frame, so the player list itself only
            // needs refreshing on the slow cadence (0.25s) — same freshness,
            // fraction of the interop calls.
            if (doSlow)
                fusion.FillEspSnapshots(snapshots, doSlow);

            if (settings.EspChams.On && !chamsDisabled)
            {
                if (doSlow) SyncChams();
            }
            else if (chamsApplied)
            {
                RestoreAllChams();
            }

            var showBoxes = settings.EspBoxes.On;
            var cornersOnly = settings.EspCornerBoxes.On;
            var showSkeleton = settings.EspSkeleton.On;
            var showNames = settings.EspNames.On;
            var showHealth = settings.EspHealth.On;
            var showToolsDist = settings.EspToolsDistance.On;
            var maxRange = settings.EspRange.Value;
            var maxRangeSq = maxRange * maxRange;
            var camPos = head!.position;

            var used = 0;
            for (var i = 0; i < snapshots.Count && used < MaxSlots; i++)
            {
                var snap = snapshots[i];
                if (!GameApi.Alive(snap.Head)) continue;

                var delta = snap.Head!.position - camPos;
                var distSq = delta.sqrMagnitude;
                if (!float.IsFinite(distSq) || distSq > maxRangeSq || distSq < .25f) continue;

                var dist = MathF.Sqrt(distSq);
                UpdateSlot(slots[used++], snap, camPos, dist, showBoxes, cornersOnly, showSkeleton, showNames, showHealth, showToolsDist, themeIdx);
            }

            for (var i = used; i < MaxSlots; i++)
            {
                var slot = slots[i];
                if (slot.Root.activeSelf)
                    slot.Root.SetActive(false);
                if (slot.SkeletonRoot.activeSelf)
                    slot.SkeletonRoot.SetActive(false);
                if (slot.HeadDot.gameObject.activeSelf)
                    slot.HeadDot.gameObject.SetActive(false);
            }
            anyVisible = used > 0;

            if (!loggedFirstActive && used > 0)
            {
                loggedFirstActive = true;
                log.Msg($"Avelis ESP: active frame rendered ({used} player(s), chams={chamsApplied}, chamMode={chamMode}).");
            }
        }
        catch (Exception ex)
        {
            log.Warning("Avelis ESP update paused after error: " + ex.GetBaseException().Message);
            HideAllSlots();
            RestoreAllChams();
            settings.EspEnabled.Value = 0f;
        }
    }

    // Per-subsystem fault budget: three strikes and the subsystem turns itself
    // off for the session (logged once) instead of re-throwing through the
    // render loop every frame. Keyed by int (enum) — no string hashing and,
    // combined with the switch dispatch below, zero allocations per frame.
    private readonly Dictionary<int, int> hudFaults = new();

    private enum HudId { Stats, Alerts, Waypoints, NpcTags, WeaponTags }

    private void SafeHud(HudId id, Transform head, bool allowed)
    {
        var key = (int)id;
        if (hudFaults.TryGetValue(key, out var strikes) && strikes >= 3) return;
        try
        {
            switch (id)
            {
                case HudId.Stats:
                    UpdateStatsOverlay(head);
                    return;
                case HudId.Alerts:
                    UpdateAlertBanner(head);
                    return;
                case HudId.Waypoints:
                    UpdateWaypointBeacons(allowed, head);
                    return;
                case HudId.NpcTags:
                    UpdateWorldTags(npcSlots, activeNpcs, head.position, isNpc: true,
                        heightOffset: 1.35f, color: new Color(1f, .541f, .502f, .95f),
                        sizeMin: .014f, sizeMax: .040f, sizeK: .0025f);
                    return;
                case HudId.WeaponTags:
                    UpdateWorldTags(weaponSlots, activeWeapons, head.position, isNpc: false,
                        heightOffset: .22f, color: new Color(.612f, .765f, 1f, .92f),
                        sizeMin: .012f, sizeMax: .036f, sizeK: .0022f);
                    return;
            }
        }
        catch (Exception ex)
        {
            var count = strikes + 1;
            hudFaults[key] = count;
            if (count >= 3)
                log.Warning($"Avelis ESP: '{id}' disabled after 3 faults (last: {ex.GetBaseException().Message}).");
        }
    }

    private void UpdateSlot(
        EspSlot slot,
        FusionTools.EspPlayerSnapshot snap,
        Vector3 camPos,
        float dist,
        bool showBoxes,
        bool cornersOnly,
        bool showSkeleton,
        bool showNames,
        bool showHealth,
        bool showToolsDist,
        int themeIdx)
    {
        if (!slot.Root.activeSelf)
            slot.Root.SetActive(true);

        var boxH = Mathf.Clamp(snap.AvatarHeight * 1.14f, .55f, 4.4f);
        var boxW = boxH * .54f;
        var center = snap.Head!.position - Vector3.up * (boxH * .38f);
        if (!float.IsFinite(center.x) || !float.IsFinite(center.y) || !float.IsFinite(center.z))
            return;

        var toSlot = center - camPos;
        toSlot.y = 0f;
        var rot = toSlot.sqrMagnitude > .001f ? Quaternion.LookRotation(toSlot.normalized, Vector3.up) : Quaternion.identity;
        slot.Tr.SetPositionAndRotation(center, rot);

        UpdateTracer(slot, camPos, center, dist, snap.IsHost, themeIdx);

        var stroke = Mathf.Clamp(dist * .0024f, .006f, .044f);
        var outlinePad = stroke * .9f;
        var halfW = boxW * .5f;
        var halfH = boxH * .5f;

        if (slot.Fill.gameObject.activeSelf != showBoxes)
            slot.Fill.gameObject.SetActive(showBoxes);
        if (showBoxes)
        {
            slot.Fill.transform.localScale = new Vector3(boxW, boxH, 1f);
            var edgeMat = snap.IsHost ? hostAccentMat! : accentMat!;
            if (cornersOnly)
            {
                var cLenW = boxW * .26f;
                var cLenH = boxH * .22f;
                SetLine(slot, 0, -halfW + cLenW * .5f, halfH, cLenW, stroke, outlinePad, edgeMat);
                SetLine(slot, 1, -halfW, halfH - cLenH * .5f, stroke, cLenH, outlinePad, edgeMat);
                SetLine(slot, 2, halfW - cLenW * .5f, halfH, cLenW, stroke, outlinePad, edgeMat);
                SetLine(slot, 3, halfW, halfH - cLenH * .5f, stroke, cLenH, outlinePad, edgeMat);
                SetLine(slot, 4, -halfW + cLenW * .5f, -halfH, cLenW, stroke, outlinePad, edgeMat);
                SetLine(slot, 5, -halfW, -halfH + cLenH * .5f, stroke, cLenH, outlinePad, edgeMat);
                SetLine(slot, 6, halfW - cLenW * .5f, -halfH, cLenW, stroke, outlinePad, edgeMat);
                SetLine(slot, 7, halfW, -halfH + cLenH * .5f, stroke, cLenH, outlinePad, edgeMat);
            }
            else
            {
                SetLine(slot, 0, 0f, halfH, boxW + stroke, stroke, outlinePad, edgeMat);
                SetLine(slot, 1, 0f, -halfH, boxW + stroke, stroke, outlinePad, edgeMat);
                SetLine(slot, 2, -halfW, 0f, stroke, boxH + stroke, outlinePad, edgeMat);
                SetLine(slot, 3, halfW, 0f, stroke, boxH + stroke, outlinePad, edgeMat);
                for (var j = 4; j < 8; j++) HideLine(slot, j);
            }
        }
        else
        {
            for (var j = 0; j < 8; j++) HideLine(slot, j);
        }

        if (slot.HpBg.gameObject.activeSelf != showHealth) slot.HpBg.gameObject.SetActive(showHealth);
        if (slot.HpFill.gameObject.activeSelf != showHealth) slot.HpFill.gameObject.SetActive(showHealth);
        if (showHealth)
        {
            var barW = Mathf.Clamp(dist * .0034f, .009f, .062f);
            var barX = -halfW - barW * 1.9f - stroke;
            var ratio = snap.MaxHealth > .01f ? Mathf.Clamp01(snap.Health / snap.MaxHealth) : 1f;

            slot.HpBg.transform.localPosition = new Vector3(barX, 0f, .002f);
            slot.HpBg.transform.localScale = new Vector3(barW + outlinePad * 1.4f, boxH + outlinePad * 1.4f, 1f);

            var fillH = Mathf.Max(.01f, boxH * ratio);
            slot.HpFill.transform.localPosition = new Vector3(barX, -halfH + fillH * .5f, -.001f);
            slot.HpFill.transform.localScale = new Vector3(barW, fillH, 1f);

            // Quantize to 40 buckets: colour swaps happen on real changes only,
            // never because of float jitter in the health sync.
            var bucket = Mathf.Clamp((int)(ratio * 40f), 0, 40);
            if (bucket != slot.LastHpBucket || slot.LastSmallId != snap.SmallId)
            {
                slot.LastHpBucket = bucket;
                var hpMat = ratio > .60f ? hpGreenMat! : (ratio > .25f ? hpYellowMat! : hpRedMat!);
                if (slot.LastHpMat != hpMat)
                {
                    slot.LastHpMat = hpMat;
                    slot.HpFill.sharedMaterial = hpMat;
                }
            }
        }

        // Readable floor raised: at the old .0065 floor a label at 3-5 m was
        // only a few pixels tall on a Quest panel — the "can't read it" report
        // even when the font works. .011 keeps near labels comfortably legible.
        var charSize = Mathf.Clamp(dist * .0031f, .011f, .072f);
        var textPad = Mathf.Clamp(dist * .014f, .04f, .35f);

        // ---- Name: glass pill + accent text (photons badge style) ----
        if (slot.NamePill.gameObject.activeSelf != showNames) slot.NamePill.gameObject.SetActive(showNames);
        if (slot.NameText.gameObject.activeSelf != showNames) slot.NameText.gameObject.SetActive(showNames);
        if (showNames)
        {
            var pillH = charSize * 2.1f;
            var pillY = halfH + textPad + pillH * .5f;
            slot.NameText.transform.localPosition = new Vector3(0f, pillY, -.004f);
            var snapSize = Mathf.RoundToInt(charSize * 1000f);
            if (snapSize != slot.LastNameSize)
            {
                slot.LastNameSize = snapSize;
                slot.NameText.characterSize = snapSize * .001f;
            }
            var safeName = snap.Name ?? "";
            if (slot.LastSmallId != snap.SmallId || slot.LastName != safeName || slot.LastIsHost != snap.IsHost)
            {
                slot.LastName = safeName;
                slot.LastIsHost = snap.IsHost;
                slot.NameText.text = snap.IsHost ? $"[HOST] {safeName}" : safeName;
                slot.NameText.color = snap.IsHost ? HostGold : TextWhite;
            }
            // Pill hugs the text: width tracks name length, change-gated.
            var nameLen = safeName.Length + (snap.IsHost ? 7 : 0);
            var pillW = Mathf.Clamp(charSize * (0.62f * nameLen + 1.6f), charSize * 3f, charSize * 24f);
            var pw = Mathf.RoundToInt(pillW * 500f);
            var ph = Mathf.RoundToInt(pillH * 500f);
            if (pw != slot.LastPillW || ph != slot.LastPillH)
            {
                slot.LastPillW = pw;
                slot.LastPillH = ph;
                slot.NamePill.transform.localPosition = new Vector3(0f, pillY, .002f);
                slot.NamePill.transform.localScale = new Vector3(pw * .002f, ph * .002f, 1f);
            }
        }

        // ---- Tool + distance: stacked below the box (script layout) ----
        var showTool = showToolsDist && !string.IsNullOrEmpty(snap.HeldTool);
        if (slot.ToolPill.gameObject.activeSelf != showTool) slot.ToolPill.gameObject.SetActive(showTool);
        if (slot.ToolText.gameObject.activeSelf != showTool) slot.ToolText.gameObject.SetActive(showTool);
        if (showTool)
        {
            var toolPillH = charSize * 1.75f;
            var toolPillY = -halfH - textPad - toolPillH * .5f;
            slot.ToolText.transform.localPosition = new Vector3(0f, toolPillY, -.004f);
            var toolSize = Mathf.RoundToInt(charSize * 840f);
            if (toolSize != slot.LastToolSize)
            {
                slot.LastToolSize = toolSize;
                slot.ToolText.characterSize = toolSize * .001f;
            }
            var tool = snap.HeldTool ?? "";
            if (slot.LastSmallId != snap.SmallId || slot.LastTool != tool)
            {
                slot.LastTool = tool;
                slot.ToolText.text = tool;
                slot.ToolText.color = ToolAmber;
            }
            var toolW = Mathf.Clamp(charSize * (0.58f * tool.Length + 1.4f), charSize * 2.5f, charSize * 20f);
            var tw = Mathf.RoundToInt(toolW * 500f);
            var th = Mathf.RoundToInt(toolPillH * 500f);
            if (tw != slot.LastToolPillW || th != slot.LastToolPillH)
            {
                slot.LastToolPillW = tw;
                slot.LastToolPillH = th;
                slot.ToolPill.transform.localPosition = new Vector3(0f, toolPillY, .002f);
                slot.ToolPill.transform.localScale = new Vector3(tw * .002f, th * .002f, 1f);
            }
        }

        if (slot.DistText.gameObject.activeSelf != showToolsDist)
            slot.DistText.gameObject.SetActive(showToolsDist);
        if (showToolsDist)
        {
            var distY = -halfH - textPad - (showTool ? charSize * 3.0f : charSize * .9f);
            slot.DistText.transform.localPosition = new Vector3(0f, distY, -.004f);
            var distSize = Mathf.RoundToInt(charSize * 800f);
            if (distSize != slot.LastDistSize)
            {
                slot.LastDistSize = distSize;
                slot.DistText.characterSize = distSize * .001f;
            }
            var meters = Mathf.RoundToInt(dist);
            if (slot.LastSmallId != snap.SmallId || slot.LastMeters != meters)
            {
                slot.LastMeters = meters;
                // "[123m]" muted grey — the script's distance convention.
                slot.DistText.text = $"[{meters}m]";
                slot.DistText.color = TextMuted;
            }
        }

        // ---- Head dot: thin accent ring on the head bone (script's _HeadDotOn) ----
        if (slot.HeadDot.gameObject.activeSelf != showSkeleton)
            slot.HeadDot.gameObject.SetActive(showSkeleton);
        if (showSkeleton)
        {
            var headBone = snap.Bones != null && snap.Bones.Length > 4 ? snap.Bones[4] : null;
            if (GameApi.Alive(headBone))
            {
                var dotR = Mathf.Clamp(dist * .0048f, .010f, .09f);
                slot.HeadDot.transform.SetPositionAndRotation(headBone!.position, rot);
                slot.HeadDot.transform.localScale = new Vector3(dotR, dotR, 1f);
            }
            else if (slot.HeadDot.gameObject.activeSelf)
                slot.HeadDot.gameObject.SetActive(false);
        }

        UpdateSkeleton(slot, snap, camPos, dist, showSkeleton);

        slot.LastSmallId = snap.SmallId;
    }

    private void UpdateTracer(EspSlot slot, Vector3 camPos, Vector3 center, float dist, bool isHost, int themeIdx)
    {
        if (!settings.EspTracers.On)
        {
            if (slot.Tracer != null && slot.Tracer.enabled)
                slot.Tracer.enabled = false;
            return;
        }

        if (slot.Tracer == null)
        {
            var tracerGo = new GameObject("TracerLine");
            tracerGo.transform.SetParent(slot.Root.transform, false);
            slot.Tracer = tracerGo.AddComponent<LineRenderer>();
            slot.Tracer.sharedMaterial = accentMat;
            slot.Tracer.useWorldSpace = true;
            slot.Tracer.positionCount = 2;
        }
        slot.Tracer.enabled = true;

        // Width quantized to 0.5mm steps: SetWidth no longer runs every frame.
        var w = Mathf.Clamp(dist * .0007f, .002f, .010f);
        var qw = Mathf.RoundToInt(w * 2000f);
        if (qw != slot.LastTracerWidth)
        {
            slot.LastTracerWidth = qw;
            slot.Tracer.startWidth = qw * .0005f;
            slot.Tracer.endWidth = qw * .00025f;
            var col = isHost ? HostGold : ThemeColors[themeIdx];
            slot.Tracer.startColor = new Color(col.r, col.g, col.b, .75f);
            slot.Tracer.endColor = new Color(col.r, col.g, col.b, .15f);
        }
        slot.Tracer.SetPosition(0, camPos - Vector3.up * .12f);
        slot.Tracer.SetPosition(1, center);
    }

    private void UpdateSkeleton(EspSlot slot, FusionTools.EspPlayerSnapshot snap, Vector3 camPos, float dist, bool showSkeleton)
    {
        if (!showSkeleton)
        {
            if (slot.SkeletonRoot.activeSelf) slot.SkeletonRoot.SetActive(false);
            return;
        }
        if (!slot.SkeletonRoot.activeSelf) slot.SkeletonRoot.SetActive(true);

        var skelMat = snap.IsHost ? hostAccentMat! : accentMat!;
        var width = Mathf.Clamp(dist * .0022f, .005f, .034f);
        var bones = snap.Bones;

        for (var i = 0; i < BoneSegments; i++)
        {
            var seg = slot.BoneLines[i];
            var (idxA, idxB, fallbackA) = BoneConnections[i];
            var tA = bones[idxA];
            if (!GameApi.Alive(tA) && fallbackA >= 0) tA = bones[fallbackA];
            var tB = bones[idxB];

            if (!GameApi.Alive(tA) || !GameApi.Alive(tB))
            {
                if (seg.gameObject.activeSelf) seg.gameObject.SetActive(false);
                continue;
            }

            var pA = tA!.position;
            var pB = tB!.position;
            var delta = pB - pA;
            var sqrLen = delta.sqrMagnitude;
            if (!float.IsFinite(sqrLen) || sqrLen < 0.0001f || sqrLen > 16f)
            {
                if (seg.gameObject.activeSelf) seg.gameObject.SetActive(false);
                continue;
            }

            var len = MathF.Sqrt(sqrLen);
            var up = delta / len;
            var mid = (pA + pB) * .5f;
            var toCam = camPos - mid;
            var right = Vector3.Cross(up, toCam);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.Cross(up, Vector3.right);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.forward;
            var forward = Vector3.Cross(right.normalized, up);

            if (!seg.gameObject.activeSelf) seg.gameObject.SetActive(true);
            if (seg.sharedMaterial != skelMat) seg.sharedMaterial = skelMat;
            seg.transform.SetPositionAndRotation(mid, Quaternion.LookRotation(forward, up));
            seg.transform.localScale = new Vector3(width, len, 1f);
        }
    }

    private static void SetLine(EspSlot slot, int index, float x, float y, float w, float h, float pad, Material mat)
    {
        var acc = slot.AccentLines[index];
        var shd = slot.ShadowLines[index];
        if (!acc.gameObject.activeSelf) acc.gameObject.SetActive(true);
        if (!shd.gameObject.activeSelf) shd.gameObject.SetActive(true);
        if (acc.sharedMaterial != mat) acc.sharedMaterial = mat;
        acc.transform.localPosition = new Vector3(x, y, -.001f);
        acc.transform.localScale = new Vector3(w, h, 1f);
        shd.transform.localPosition = new Vector3(x, y, .001f);
        shd.transform.localScale = new Vector3(w + pad, h + pad, 1f);
    }

    private static void HideLine(EspSlot slot, int index)
    {
        if (slot.AccentLines[index].gameObject.activeSelf) slot.AccentLines[index].gameObject.SetActive(false);
        if (slot.ShadowLines[index].gameObject.activeSelf) slot.ShadowLines[index].gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------
    // Chams
    // ------------------------------------------------------------------
    // Why the old chams "didn't work": the material was built from
    // "Universal Render Pipeline/Unlit", which has NO _ZTest/_ZWrite
    // properties — Material.SetInt on a missing property is silently
    // ignored, so the avatar rendered normally (occluded by walls).
    // Fix: probe several shader candidates and only accept one whose
    // material actually reports HasProperty("_ZTest"). Bonelab ships a
    // custom URP (StressLevelZero/Custom-URP), but "Hidden/Internal-Colored"
    // is an engine built-in that keeps a real _ZTest and renders fine on
    // quest builds; it is the standard chams shader in Unity cheats.
    private void BuildChamMaterials()
    {
        chamMode = ChamMode.None;
        chamPlayerMat = null;
        chamHostMat = null;

        Shader? Pick(params string[] names)
        {
            foreach (var n in names)
            {
                var s = FindShader(n);
                if (s == null) continue;
                var probe = new Material(s);
                var ok = probe.HasProperty("_ZTest");
                Object.Destroy(probe);
                if (ok)
                    return s;
            }
            return null;
        }

        var chamShader = Pick(
            "Hidden/Internal-Colored",
            "Sprites/Default",
            "Universal Render Pipeline/Unlit");

        if (chamShader == null)
        {
            // No through-wall capable shader: still offer visible-only chams
            // (flat recolour) instead of doing nothing silently.
            var fallback = FindShader("Universal Render Pipeline/Unlit") ?? quadShader;
            if (fallback == null)
            {
                log.Warning("Avelis ESP Chams: no usable shader found, chams disabled.");
                return;
            }
            chamPlayerMat = MakeMat(fallback, new Color(ThemeColors[0].r, ThemeColors[0].g, ThemeColors[0].b, 1f), 1998);
            chamHostMat = MakeMat(fallback, new Color(HostGold.r, HostGold.g, HostGold.b, 1f), 1998);
            chamMode = ChamMode.VisibleOnly;
            log.Warning("Avelis ESP Chams: no _ZTest-capable shader available; running in visible-only mode (no wall-penetration).");
            return;
        }

        // 55% fill alpha — same value as the reference script's _ChamsFillT.
        chamPlayerMat = MakeMat(chamShader, new Color(ThemeColors[0].r, ThemeColors[0].g, ThemeColors[0].b, .55f), 1987);
        chamHostMat = MakeMat(chamShader, new Color(HostGold.r, HostGold.g, HostGold.b, .55f), 1987);
        foreach (var m in new[] { chamPlayerMat, chamHostMat })
        {
            m.SetInt("_ZTest", 8);   // Always — pass the depth test even behind walls
            m.SetInt("_ZWrite", 0);  // don't pollute the depth buffer
            m.SetInt("_SrcBlend", 5); // SrcAlpha
            m.SetInt("_DstBlend", 10); // OneMinusSrcAlpha
            m.SetInt("_Cull", 0);    // Off — avatar interiors stay visible
            m.renderQueue = 3002;    // just above Transparent, below our own overlay quads
        }
        chamMode = ChamMode.ThroughWall;
        log.Msg($"Avelis ESP Chams: through-wall mode using '{chamShader.name}'.");
    }

    private void SyncChams()
    {
        if (chamPlayerMat == null || chamHostMat == null) return;

        try
        {
            activeIds.Clear();
            foreach (var snap in snapshots)
            {
                var avatar = snap.Avatar;
                if (!GameApi.Alive(avatar)) continue;

                var idKey = (int)snap.SmallId;
                activeIds.Add(idKey);
                if (!trackedAvatars.TryGetValue(idKey, out var entry) || !GameApi.Alive(entry.Avatar) || entry.Avatar != avatar)
                {
                    var skinned = avatar!.GetComponentsInChildren<SkinnedMeshRenderer>(false);
                    var statics = avatar.GetComponentsInChildren<MeshRenderer>(false);
                    var list = new List<Renderer>((skinned?.Count ?? 0) + (statics?.Count ?? 0));
                    if (skinned != null)
                        foreach (var r in skinned)
                            if (GameApi.Alive(r)) list.Add(r);
                    if (statics != null)
                        foreach (var r in statics)
                            if (GameApi.Alive(r)) list.Add(r);
                    entry = (avatar, list.ToArray());
                    trackedAvatars[idKey] = entry;
                }

                var targetMat = snap.IsHost ? chamHostMat : chamPlayerMat;
                foreach (var renderer in entry.Renderers)
                {
                    if (!GameApi.Alive(renderer) || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

                    var current = renderer.sharedMaterials;
                    if (current == null || current.Length == 0) continue;

                    var alreadyApplied = true;
                    for (var m = 0; m < current.Length; m++)
                    {
                        if (current[m] != targetMat) { alreadyApplied = false; break; }
                    }
                    if (alreadyApplied) continue;

                    if (!chamBackups.ContainsKey(renderer))
                    {
                        var backup = new Material[current.Length];
                        for (var m = 0; m < current.Length; m++)
                            backup[m] = current[m];
                        chamBackups[renderer] = new ChamBackup(avatar!, backup);
                    }

                    var swapped = new Il2CppReferenceArray<Material>(current.Length);
                    for (var m = 0; m < current.Length; m++)
                        swapped[m] = targetMat;
                    renderer.sharedMaterials = swapped;
                    chamsApplied = true;
                }
            }

            // Drop cached avatar entries for players that left the lobby or
            // respawned with a new rig, so the cache cannot grow unbounded.
            if (trackedAvatars.Count > activeIds.Count)
            {
                var keysToRemove = new List<int>(trackedAvatars.Count - activeIds.Count);
                foreach (var key in trackedAvatars.Keys)
                    if (!activeIds.Contains(key))
                        keysToRemove.Add(key);
                foreach (var key in keysToRemove)
                    trackedAvatars.Remove(key);
            }
        }
        catch (Exception ex)
        {
            chamsDisabled = true;
            log.Warning("Avelis ESP Chams disabled after error: " + ex.GetBaseException().Message);
            RestoreAllChams();
        }
    }

    internal void RestoreAllChams()
    {
        chamsApplied = false;
        staleRenderers.Clear();
        foreach (var pair in chamBackups)
        {
            var r = pair.Key;
            if (!GameApi.Alive(r))
            {
                staleRenderers.Add(r);
                continue;
            }
            try
            {
                var orig = pair.Value.Original;
                if (orig.Length == 0) continue;
                var arr = new Il2CppReferenceArray<Material>(orig.Length);
                for (var m = 0; m < orig.Length; m++)
                    arr[m] = orig[m];
                r.sharedMaterials = arr;
            }
            catch { }
        }
        chamBackups.Clear();
        trackedAvatars.Clear();
    }

    private void HideAllSlots()
    {
        anyVisible = false;
        for (var i = 0; i < MaxSlots; i++)
        {
            var slot = slots[i];
            if (slot == null) continue;
            if (slot.Root != null && slot.Root.activeSelf)
                slot.Root.SetActive(false);
            if (slot.SkeletonRoot != null && slot.SkeletonRoot.activeSelf)
                slot.SkeletonRoot.SetActive(false);
            if (slot.Tracer != null && slot.Tracer.enabled)
                slot.Tracer.enabled = false;
            // Head dot lives under poolRoot, not the slot root — hide it too.
            if (slot.HeadDot != null && slot.HeadDot.gameObject.activeSelf)
                slot.HeadDot.gameObject.SetActive(false);
        }
    }

    // ------------------------------------------------------------------
    // World tags (NPCs / weapons) — generic, throttled, staggered
    // ------------------------------------------------------------------

    private void UpdateWorldTags(
        List<WorldTagSlot> slotList,
        List<(Component Src, string Name)> active,
        Vector3 camPos,
        bool isNpc,
        float heightOffset,
        Color color,
        float sizeMin,
        float sizeMax,
        float sizeK)
    {
        var now = Time.unscaledTime;
        if (isNpc)
        {
            if (now >= nextNpcScan)
            {
                nextNpcScan = now + NpcScanInterval;
                ScanNpcs();
            }
        }
        else if (now >= nextWeaponScan)
        {
            nextWeaponScan = now + WeaponScanInterval;
            ScanWeapons();
        }

        var used = 0;
        var maxRange = settings.EspRange.Value;
        for (var i = 0; i < active.Count && used < MaxWorldTags; i++)
        {
            var (src, name) = active[i];
            if (!GameApi.Alive(src) || !src.gameObject.activeInHierarchy) continue;
            var pos = src.transform.position;
            var delta = pos - camPos;
            var distSq = delta.sqrMagnitude;
            if (distSq > maxRange * maxRange || distSq < .0225f) continue;
            var dist = MathF.Sqrt(distSq);

            var slot = GetOrCreateWorldTagSlot(slotList, used);
            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            slot.Source = src;

            var toSrc = pos - camPos;
            toSrc.y = 0f;
            var rot = toSrc.sqrMagnitude > .001f ? Quaternion.LookRotation(toSrc.normalized, Vector3.up) : Quaternion.identity;
            slot.Root.transform.SetPositionAndRotation(pos + Vector3.up * heightOffset, rot);

            var size = Mathf.Clamp(dist * sizeK, sizeMin, sizeMax);
            var snapSize = Mathf.RoundToInt(size * 1000f);
            if (snapSize != slot.LastSize)
            {
                slot.LastSize = snapSize;
                slot.Label.characterSize = snapSize * .001f;
            }

            var meters = Mathf.RoundToInt(dist);
            if (slot.LastName != name || slot.LastMeters != meters)
            {
                slot.LastName = name;
                slot.LastMeters = meters;
                slot.Label.text = $"{name} [{meters}m]";
                slot.Label.color = color;
            }

            // Glass pill behind the tag text, hugging its width (quantized).
            var pillW = Mathf.Clamp(size * (.55f * (name.Length + 6) + 1.2f), size * 3.5f, size * 26f);
            var pw = Mathf.RoundToInt(pillW * 500f);
            var ph = Mathf.RoundToInt(size * 2900f);
            if (pw != slot.LastPillW || ph != slot.LastPillH)
            {
                slot.LastPillW = pw;
                slot.LastPillH = ph;
                slot.Pill.transform.localScale = new Vector3(pw * .002f, ph * .002f, 1f);
            }
            used++;
        }
        for (var i = used; i < slotList.Count; i++)
            if (slotList[i].Root.activeSelf) slotList[i].Root.SetActive(false);
    }

    private WorldTagSlot GetOrCreateWorldTagSlot(List<WorldTagSlot> list, int index)
    {
        while (list.Count <= index)
        {
            if (worldTagsRoot == null)
            {
                worldTagsRoot = new GameObject("Avelis_WorldTagsRoot");
                Object.DontDestroyOnLoad(worldTagsRoot);
            }
            EnsureShaders();
            var root = new GameObject(list == npcSlots ? $"Avelis_NpcTag_{list.Count}" : $"Avelis_WpnTag_{list.Count}");
            root.transform.SetParent(worldTagsRoot.transform, false);
            root.SetActive(false);
            // Pill quad behind the label (photons badge look).
            var pillMat = pillGlassMat;
            if (pillMat == null && quadShader != null)
                pillMat = MakeMat(quadShader, new Color(.043f, .043f, .041f, .62f), 3001);
            MeshRenderer? pill = null;
            if (pillMat != null && unitQuad != null)
                pill = MakeQuad(root.transform, "Pill", pillMat, unitQuad, .002f);
            var textMesh = root.AddComponent<TextMesh>();
            textMesh.alignment = TextAlignment.Center;
            textMesh.anchor = TextAnchor.MiddleCenter;
            textMesh.fontSize = 24;
            var textMr = root.GetComponent<MeshRenderer>();
            if (textMr != null && espFont != null)
            {
                textMesh.font = espFont;
                if (fontMat != null) textMr.sharedMaterial = fontMat;
            }
            list.Add(new WorldTagSlot { Root = root, Pill = pill!, Label = textMesh });
        }
        return list[index];
    }

    private static void HideWorldTags(List<WorldTagSlot> list)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Root != null && list[i].Root.activeSelf) list[i].Root.SetActive(false);
    }

    private void ResolveScanTypes()
    {
        if (scanTypesResolved) return;
        scanTypesResolved = true;
        try
        {
            puppetType = GameApi.Marrow("PuppetMasta.PuppetMaster");
            if (puppetType != null) puppetNativeType = Il2CppInterop.Runtime.Il2CppType.From(puppetType);
            gunType = GameApi.Marrow("Gun");
            if (gunType != null) gunNativeType = Il2CppInterop.Runtime.Il2CppType.From(gunType);
        }
        catch (Exception ex)
        {
            log.Warning("Avelis ESP scan type resolve failed: " + ex.GetBaseException().Message);
        }
    }

    private void ScanNpcs()
    {
        activeNpcs.Clear();
        ResolveScanTypes();
        if (puppetNativeType == null) return;
        try
        {
            var found = Object.FindObjectsOfType(puppetNativeType);
            if (found == null) return;
            var count = 0;
            for (var i = 0; i < found.Length && count < MaxWorldTags; i++)
            {
                var comp = found[i].TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy || player.PartOfRig(comp.transform)) continue;
                activeNpcs.Add((comp, comp.gameObject.name.Replace("(Clone)", "").Trim()));
                count++;
            }
        }
        catch { }
    }

    private void ScanWeapons()
    {
        activeWeapons.Clear();
        ResolveScanTypes();
        if (gunNativeType == null) return;
        try
        {
            var found = Object.FindObjectsOfType(gunNativeType);
            if (found == null) return;
            var count = 0;
            var heldL = player.HeldLeft;
            var heldR = player.HeldRight;
            for (var i = 0; i < found.Length && count < MaxWorldTags; i++)
            {
                var comp = found[i].TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy) continue;
                if (comp.gameObject == heldL || comp.gameObject == heldR) continue;
                if (player.PartOfRig(comp.transform)) continue;
                activeWeapons.Add((comp, comp.gameObject.name.Replace("(Clone)", "").Trim()));
                count++;
            }
        }
        catch { }
    }

    internal void ChangeScene()
    {
        HideAllSlots();
        HideWaypoints();
        if (alertRoot != null && alertRoot.activeSelf) alertRoot.SetActive(false);
        lastAlertText = "";
        RestoreAllChams();
        snapshots.Clear();
        fusion.ClearEspCache();
        nextSlowRefresh = 0f;
        loggedFirstActive = false;
        // World tag caches reference scene objects; force a rescan next tick.
        nextNpcScan = 0f;
        nextWeaponScan = 0f;
        activeNpcs.Clear();
        activeWeapons.Clear();
        foreach (var s in npcSlots) s.Source = null;
        foreach (var s in weaponSlots) s.Source = null;
    }

    // ------------------------------------------------------------------
    // Waypoints
    // ------------------------------------------------------------------
    private void UpdateWaypointBeacons(bool allowed, Transform head)
    {
        var def = fusion.Defense;
        if (!allowed || !settings.ShowSquadWaypoints.On || !fusion.IsNetworked() || def == null)
        {
            if (anyWaypointsVisible) HideWaypoints();
            return;
        }

        def.CopyWaypoints(waypointBuffer);
        if (waypointBuffer.Count == 0)
        {
            if (anyWaypointsVisible) HideWaypoints();
            return;
        }

        if (!waypointsBuilt)
        {
            if (waypointsInitFailed) return;
            BuildWaypointPool();
            if (!waypointsBuilt) return;
        }

        var camPos = head.position;
        var count = Math.Min(waypointBuffer.Count, MaxWaypoints);
        for (var i = 0; i < count; i++)
        {
            var wp = waypointBuffer[i];
            var slot = waypointSlots[i];
            if (!slot.Root.activeSelf) slot.Root.SetActive(true);

            var pos = wp.Position;
            var toWp = pos - camPos;
            var horiz = toWp;
            horiz.y = 0f;
            var rot = horiz.sqrMagnitude > .001f ? Quaternion.LookRotation(horiz.normalized, Vector3.up) : Quaternion.identity;
            slot.Tr.SetPositionAndRotation(pos, rot);

            var dist = toWp.magnitude;
            var isSelf = wp.OwnerSmallId == 255;
            var mat = isSelf ? wpSelfMat! : wpRemoteMat!;
            if (slot.Beam.sharedMaterial != mat) slot.Beam.sharedMaterial = mat;
            if (slot.Marker.sharedMaterial != mat) slot.Marker.sharedMaterial = mat;

            slot.Beam.transform.localPosition = new Vector3(0f, 6.5f, 0f);
            slot.Beam.transform.localScale = new Vector3(Mathf.Clamp(dist * .0035f, .025f, .18f), 13f, 1f);

            var markerScale = Mathf.Clamp(dist * .016f, .16f, .75f);
            slot.Marker.transform.localPosition = new Vector3(0f, .22f, 0f);
            slot.Marker.transform.localScale = new Vector3(markerScale, markerScale, 1f);
            slot.Marker.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);

            var meters = Mathf.RoundToInt(dist);
            var text = $"[WP] {wp.OwnerName} · {wp.Label}\n{meters}m";
            if (!string.Equals(slot.LastText, text, StringComparison.Ordinal) || slot.LastIsSelf != isSelf)
            {
                slot.LastText = text;
                slot.LastIsSelf = isSelf;
                slot.Label.text = text;
                slot.Label.color = isSelf ? new Color(.310f, .749f, .451f, .98f) : new Color(.949f, .290f, .243f, .98f);
            }
            var labelSize = Mathf.RoundToInt(Mathf.Clamp(dist * .0025f, .007f, .068f) * 1000f);
            if (labelSize != slot.LastLabelSize)
            {
                slot.LastLabelSize = labelSize;
                slot.Label.characterSize = labelSize * .001f;
            }
            slot.Label.transform.localPosition = new Vector3(0f, Mathf.Clamp(dist * .04f, .85f, 2.8f), -.01f);
        }

        for (var i = count; i < MaxWaypoints; i++)
        {
            if (waypointSlots[i].Root.activeSelf)
                waypointSlots[i].Root.SetActive(false);
        }
        anyWaypointsVisible = true;
    }

    private void BuildWaypointPool()
    {
        try
        {
            if (!EnsureShaders())
            {
                waypointsInitFailed = true;
                log.Warning("Avelis waypoints: no compatible shader found.");
                return;
            }

            waypointRoot = new GameObject("Avelis_SquadWaypoints");
            Object.DontDestroyOnLoad(waypointRoot);
            assets.Add(waypointRoot);

            wpRemoteMat = MakeMat(quadShader!, new Color(.949f, .290f, .243f, .52f), 2980); // #f24a3e
            wpSelfMat = MakeMat(quadShader!, new Color(.310f, .749f, .451f, .52f), 2980);  // #4fbf73

            for (var i = 0; i < MaxWaypoints; i++)
            {
                var go = new GameObject($"Waypoint_{i}");
                go.transform.SetParent(waypointRoot.transform, false);
                go.SetActive(false);

                var slot = new WaypointSlot { Root = go, Tr = go.transform };
                slot.Beam = MakeQuad(slot.Tr, "Beam", wpRemoteMat!);
                slot.Marker = MakeQuad(slot.Tr, "Marker", wpRemoteMat!);
                slot.Label = MakeText(slot.Tr, "Label", TextAnchor.LowerCenter);
                slot.Label.fontSize = 36;
                waypointSlots[i] = slot;
            }
            waypointsBuilt = true;
        }
        catch (Exception ex)
        {
            waypointsInitFailed = true;
            log.Warning("Avelis squad waypoints init failed: " + ex.GetBaseException().Message);
        }
    }

    private void HideWaypoints()
    {
        anyWaypointsVisible = false;
        for (var i = 0; i < MaxWaypoints; i++)
        {
            if (waypointSlots[i]?.Root != null && waypointSlots[i].Root.activeSelf)
                waypointSlots[i].Root.SetActive(false);
        }
    }

    // ------------------------------------------------------------------
    // HUD cards (stats overlay + threat banner)
    // ------------------------------------------------------------------
    private void UpdateStatsOverlay(Transform head)
    {
        if (!settings.StatsOverlay.On)
        {
            if (statsRoot != null && statsRoot.activeSelf) statsRoot.SetActive(false);
            return;
        }

        var dt = Time.unscaledDeltaTime;
        if (dt > 0.0001f)
            smoothedFps = Mathf.Lerp(smoothedFps, 1f / dt, 0.05f);

        if (statsRoot == null || statsText == null)
        {
            if (statsInitFailed) return;
            BuildStatsOverlay();
            if (statsRoot == null || statsText == null) return;
        }

        if (!statsRoot.activeSelf) statsRoot.SetActive(true);

        if (Time.unscaledTime >= nextStatsUpdate)
        {
            nextStatsUpdate = Time.unscaledTime + StatsRefreshInterval;
            var ping = fusion.GetPing();
            var players = fusion.PlayerCount;
            var entities = fusion.TrackedNetworkSpawnCount;
            var pingStr = fusion.IsNetworked() ? $"{ping}ms" : "Solo";
            statsText!.text = $"{Mathf.RoundToInt(smoothedFps)} FPS · {pingStr} · {players}P · {entities}E";
            FitPanel(statsPanel, statsGlow, statsTextMr, statsBorders, .06f, .02f, .028f, .012f);
        }

        // Dead-center of the HUD, a touch below the aim point so the crosshair stays
        // readable. Anchored to the head every frame, the glass card can never drift
        // out of the central field of view and needs no head movement to read.
        var pos = head.position + head.forward * 1.0f - head.up * 0.14f;
        statsRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildStatsOverlay()
    {
        try
        {
            if (!EnsureShaders())
            {
                statsInitFailed = true;
                log.Warning("Avelis stats overlay: no compatible shader found.");
                return;
            }

            var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
            var accent = ThemeColors[themeIdx];

            // photons glass: warm-black surfaces, hairline accent border.
            statsGlowMat = MakeMat(quadShader!, new Color(.031f, .031f, .029f, .34f), 2988);
            statsGlassMat = MakeMat(quadShader!, new Color(.067f, .067f, .063f, .58f), 2990);
            statsBorderMat = MakeMat(quadShader!, new Color(accent.r, accent.g, accent.b, .42f), 2992);

            statsRoot = new GameObject("Avelis_StatsOverlay");
            Object.DontDestroyOnLoad(statsRoot);
            assets.Add(statsRoot);

            statsGlow = MakeQuad(statsRoot.transform, "Glow", statsGlowMat!, -.004f);
            statsPanel = MakeQuad(statsRoot.transform, "Glass", statsGlassMat!, -.002f);
            for (var i = 0; i < statsBorders.Length; i++)
                statsBorders[i] = MakeQuad(statsRoot.transform, $"Border{i}", statsBorderMat!, 0f);

            statsText = MakeText(statsRoot.transform, "Value", TextAnchor.MiddleCenter, .001f);
            statsText.fontSize = 34;
            statsText.characterSize = .0032f;
            statsText.color = new Color(.961f, .957f, .949f, .97f); // #f5f4f2
            statsTextMr = statsText.gameObject.GetComponent<MeshRenderer>();
        }
        catch (Exception ex)
        {
            statsInitFailed = true;
            log.Warning("Avelis stats overlay init failed: " + ex.GetBaseException().Message);
            statsRoot = null;
            statsText = null;
        }
    }

    private void UpdateAlertBanner(Transform head)
    {
        var text = settings.HudThreatAlerts.On && fusion.IsNetworked() ? fusion.Defense?.ActiveAlertText : null;
        if (string.IsNullOrEmpty(text))
        {
            if (alertRoot != null && alertRoot.activeSelf) alertRoot.SetActive(false);
            lastAlertText = "";
            return;
        }

        if (alertRoot == null || alertText == null)
        {
            if (alertInitFailed) return;
            BuildAlertBanner();
            if (alertRoot == null || alertText == null) return;
        }

        if (!alertRoot.activeSelf) alertRoot.SetActive(true);

        if (!string.Equals(text, lastAlertText, StringComparison.Ordinal))
        {
            lastAlertText = text!;
            alertText.text = text;
            FitPanel(alertPanel, alertGlow, alertTextMr, alertBorders, .14f, .032f, .034f, .018f);
        }

        var yDrop = settings.StatsOverlay.On ? 0.21f : 0.14f;
        var pos = head.position + head.forward * 1.0f - head.up * yDrop;
        alertRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildAlertBanner()
    {
        try
        {
            if (!EnsureShaders())
            {
                alertInitFailed = true;
                return;
            }

            // Threat banner keeps the red family from the site: #e5372c washes.
            alertGlowMat = MakeMat(quadShader!, new Color(.898f, .216f, .173f, .16f), 2993);   // #e5372c wash
            alertGlassMat = MakeMat(quadShader!, new Color(.067f, .027f, .024f, .78f), 2995);
            alertBorderMat = MakeMat(quadShader!, new Color(.949f, .290f, .243f, .88f), 2997); // #f24a3e

            alertRoot = new GameObject("Avelis_ThreatBanner");
            Object.DontDestroyOnLoad(alertRoot);
            assets.Add(alertRoot);

            alertGlow = MakeQuad(alertRoot.transform, "Glow", alertGlowMat!, -.004f);
            alertPanel = MakeQuad(alertRoot.transform, "Glass", alertGlassMat!, -.002f);
            for (var i = 0; i < alertBorders.Length; i++)
                alertBorders[i] = MakeQuad(alertRoot.transform, $"Border{i}", alertBorderMat!, 0f);

            alertText = MakeText(alertRoot.transform, "AlertText", TextAnchor.MiddleCenter, .001f);
            alertText.fontSize = 32;
            alertText.characterSize = .0027f;
            alertText.color = new Color(1.00f, .92f, .92f, .98f);
            alertTextMr = alertText.gameObject.GetComponent<MeshRenderer>();
        }
        catch (Exception ex)
        {
            alertInitFailed = true;
            log.Warning("Avelis alert banner init failed: " + ex.GetBaseException().Message);
            alertRoot = null;
            alertText = null;
        }
    }

    private static void FitPanel(
        MeshRenderer? panel,
        MeshRenderer? glow,
        MeshRenderer? textRenderer,
        MeshRenderer[] borders,
        float minW,
        float minH,
        float padW,
        float padH)
    {
        if (panel == null || glow == null || textRenderer == null) return;

        // Size the glass card from the generated TextMesh bounds (mesh-local == local
        // units because the card root has scale 1), with generous glass padding.
        var mesh = textRenderer.GetComponent<MeshFilter>()?.sharedMesh;
        var size = mesh != null ? mesh.bounds.size : new Vector3(.20f, .016f, 0f);
        var w = Mathf.Max(minW, size.x + padW);
        var h = Mathf.Max(minH, size.y + padH);

        panel.transform.localScale = new Vector3(w, h, 1f);
        glow.transform.localScale = new Vector3(w + .018f, h + .018f, 1f);

        var b = Mathf.Max(.0012f, h * .06f);
        borders[0].transform.localPosition = new Vector3(0f, h * .5f - b * .5f, 0f);
        borders[0].transform.localScale = new Vector3(w, b, 1f);
        borders[1].transform.localPosition = new Vector3(0f, -h * .5f + b * .5f, 0f);
        borders[1].transform.localScale = new Vector3(w, b, 1f);
        borders[2].transform.localPosition = new Vector3(-w * .5f + b * .5f, 0f, 0f);
        borders[2].transform.localScale = new Vector3(b, h, 1f);
        borders[3].transform.localPosition = new Vector3(w * .5f - b * .5f, 0f, 0f);
        borders[3].transform.localScale = new Vector3(b, h, 1f);
    }

    // ------------------------------------------------------------------
    // Asset build
    // ------------------------------------------------------------------
    // Resolves shared shaders once. Called by every builder because the HUD
    // cards, waypoints and world tags can build BEFORE the main ESP pool
    // (Update() runs them earlier), so none of them may assume quadShader.
    private bool EnsureShaders()
    {
        if (quadShader != null) return true;
        quadShader = FindShader("Sprites/Default")
            ?? FindShader("Universal Render Pipeline/Unlit")
            ?? FindShader("Unlit/Color");

        // Text must render with the built-in font's own atlas material. The
        // v2 rewrite built text materials from a quad shader instead — such a
        // material carries no font atlas, so every glyph drew as garbage (the
        // "unreadable text" bug), and font-less TextMeshes are the most
        // likely cause of the hard native crash on Quest (Latest.log ends
        // mid-session at 21:18 with no managed exception).
        if (espFont == null)
        {
            espFont = FindFont();
            if (espFont != null)
            {
                // One shared atlas material for every label; tm.color tints via
                // vertex colours, so sharing is safe and allocation-free.
                fontMat = espFont.material;
                if (fontMat != null) fontMat.renderQueue = 3000;
            }
            else
            {
                log.Warning("Avelis ESP: built-in font unavailable — text labels disabled (boxes/skeleton still work).");
            }
        }
        return quadShader != null;
    }

    private static Font? FindFont()
    {
        // Unity 2022+ keeps the legacy dynamic font at LegacyRuntime.ttf;
        // older builds ship Arial.ttf. Both are engine built-ins (nothing to
        // download) and both work on Android/Quest.
        Font? f = null;
        try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
        if (f == null) try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { }
        if (f == null) try { f = Font.CreateDynamicFontFromOSFont("Arial", 42); } catch { }
        return f;
    }

    private void BuildPool()
    {
        try
        {
            if (!EnsureShaders())
            {
                initFailed = true;
                log.Warning("Avelis ESP: no compatible unlit/sprite shader found.");
                return;
            }

            poolRoot = new GameObject("Avelis Hub BL · Visuals ESP");
            Object.DontDestroyOnLoad(poolRoot);

            unitQuad = CreateUnitQuad();
            unitRing = CreateUnitRing(48);

            // photons.solutions surfaces: #0b0b0a glass, hairline edges.
            // Pills sit at 2999, BELOW the font atlas material (3000), so the
            // glass never draws over the glyphs it backs.
            fillMat = MakeMat(quadShader, new Color(.043f, .043f, .039f, .14f), 3000);
            shadowMat = MakeMat(quadShader, new Color(.031f, .031f, .027f, .88f), 2998);
            accentMat = MakeMat(quadShader, ThemeColors[0], 3001);
            hostAccentMat = MakeMat(quadShader, HostGold, 3001);
            pillGlassMat = MakeMat(quadShader, new Color(.043f, .043f, .041f, .62f), 2999);
            hpBgMat = MakeMat(quadShader, new Color(.031f, .031f, .027f, .88f), 2998);
            hpGreenMat = MakeMat(quadShader, new Color(.310f, .749f, .451f, .96f), 3001); // #4fbf73
            hpYellowMat = MakeMat(quadShader, new Color(.902f, .678f, .310f, .96f), 3001); // #e6ad4f
            hpRedMat = MakeMat(quadShader, new Color(.949f, .290f, .243f, .96f), 3001);   // #f24a3e

            BuildChamMaterials();

            for (var i = 0; i < MaxSlots; i++)
                slots[i] = CreateSlot(i);

            appliedTheme = -1; // force ApplyThemeColors on first update
            built = true;
            log.Msg($"Avelis ESP: initialized {MaxSlots}-slot renderer (quad={quadShader.name}, font={(espFont != null ? "builtin" : "MISSING — labels off")}, chamMode={chamMode}).");
        }
        catch (Exception ex)
        {
            initFailed = true;
            log.Warning("Avelis ESP init failed: " + ex.GetBaseException().Message);
            built = false;
        }
    }

    private EspSlot CreateSlot(int idx)
    {
        var go = new GameObject($"EspSlot_{idx}");
        go.transform.SetParent(poolRoot!.transform, false);
        go.SetActive(false);

        var skelGo = new GameObject($"EspSkeleton_{idx}");
        skelGo.transform.SetParent(poolRoot.transform, false);
        skelGo.SetActive(false);

        var slot = new EspSlot
        {
            Root = go,
            Tr = go.transform,
            SkeletonRoot = skelGo,
            SkeletonTr = skelGo.transform
        };
        for (var j = 0; j < BoneSegments; j++)
            slot.BoneLines[j] = MakeQuad(slot.SkeletonTr, $"Bone_{j}", accentMat!);

        slot.Fill = MakeQuad(slot.Tr, "Fill", fillMat!);
        for (var j = 0; j < 8; j++)
        {
            slot.ShadowLines[j] = MakeQuad(slot.Tr, "Shadow", shadowMat!);
            slot.AccentLines[j] = MakeQuad(slot.Tr, "Edge", accentMat!);
        }
        slot.HpBg = MakeQuad(slot.Tr, "HpBg", hpBgMat!);
        slot.HpFill = MakeQuad(slot.Tr, "HpFill", hpGreenMat!);
        // Card stack: glass pills behind text, ring on the head bone.
        slot.NamePill = MakeQuad(slot.Tr, "NamePill", pillGlassMat!, .002f);
        slot.NameText = MakeText(slot.Tr, "Name", TextAnchor.MiddleCenter, -.004f);
        slot.ToolPill = MakeQuad(slot.Tr, "ToolPill", pillGlassMat!, .002f);
        slot.ToolText = MakeText(slot.Tr, "Tool", TextAnchor.MiddleCenter, -.004f);
        slot.DistText = MakeText(slot.Tr, "Dist", TextAnchor.UpperCenter, -.004f);
        slot.HeadDot = MakeQuad(poolRoot!.transform, "HeadDot", accentMat!, unitRing!, 0f);
        return slot;
    }

    private MeshRenderer MakeQuad(Transform parent, string name, Material mat, float z = 0f)
    {
        return MakeQuad(parent, name, mat, unitQuad!, z);
    }

    private MeshRenderer MakeQuad(Transform parent, string name, Material mat, Mesh mesh, float z = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, 0f, z);
        var mf = go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mf.sharedMesh = mesh;
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    private TextMesh MakeText(Transform parent, string name, TextAnchor anchor, float z = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, 0f, z);
        var tm = go.AddComponent<TextMesh>();
        tm.fontSize = 42;
        tm.characterSize = .02f;
        tm.anchor = anchor;
        tm.alignment = TextAlignment.Center;
        tm.richText = false;
        tm.color = Color.white;

        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            // Never replace this material with a quad-shader material: the
            // font atlas texture lives on the font's own material and without
            // it glyphs draw as garbage. tm.color handles per-label tinting.
            if (espFont != null)
            {
                tm.font = espFont;
                if (fontMat != null) mr.sharedMaterial = fontMat;
            }
        }
        return tm;
    }

    private void ApplyThemeColors(Color color)
    {
        SetMatColor(accentMat, color);
        SetMatColor(chamPlayerMat, new Color(color.r, color.g, color.b, 1f));
        SetMatColor(statsBorderMat, new Color(color.r, color.g, color.b, .42f));
        // Head dot rings share accentMat, so the theme flows through them too.
    }

    private Material MakeMat(Shader shader, Color color, int queue)
    {
        var mat = new Material(shader);
        assets.Add(mat);
        mat.renderQueue = queue;
        SetMatColor(mat, color);
        return mat;
    }

    private static void SetMatColor(Material? mat, Color color)
    {
        if (mat == null) return;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
    }

    private static Shader? FindShader(string name)
    {
        try
        {
            var shader = Shader.Find(name);
            return shader != null && shader.isSupported ? shader : null;
        }
        catch { return null; }
    }

    private Mesh CreateUnitQuad()
    {
        var mesh = new Mesh();
        assets.Add(mesh);
        mesh.vertices = new Il2CppStructArray<Vector3>(new Vector3[]
        {
            new(-.5f, -.5f, 0f), new(-.5f, .5f, 0f), new(.5f, .5f, 0f), new(.5f, -.5f, 0f)
        });
        mesh.uv = new Il2CppStructArray<Vector2>(new Vector2[]
        {
            new(0f, 0f), new(0f, 1f), new(1f, 1f), new(1f, 0f)
        });
        mesh.triangles = new Il2CppStructArray<int>(new[] { 0, 1, 2, 0, 2, 3 });
        mesh.RecalculateBounds();
        return mesh;
    }

    // Thin ring (annulus) for the head dot — inner/outer radius encoded in UV.x
    // so any stroke thickness renders with a single scaled quad.
    private Mesh CreateUnitRing(int segments)
    {
        var verts = new List<Vector3>(segments * 2);
        var uvs = new List<Vector2>(segments * 2);
        var tris = new List<int>(segments * 6);
        for (var i = 0; i <= segments; i++)
        {
            var a = i / (float)segments * Mathf.PI * 2f;
            var c = Mathf.Cos(a);
            var s = Mathf.Sin(a);
            verts.Add(new Vector3(c * .88f, s * .88f, 0f)); // inner edge
            verts.Add(new Vector3(c, s, 0f));               // outer edge
            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(1f, 0f));
            if (i < segments)
            {
                var b = i * 2;
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b + 1); tris.Add(b + 2); tris.Add(b + 3);
            }
        }
        var mesh = new Mesh();
        assets.Add(mesh);
        mesh.vertices = new Il2CppStructArray<Vector3>(verts.ToArray());
        mesh.uv = new Il2CppStructArray<Vector2>(uvs.ToArray());
        mesh.triangles = new Il2CppStructArray<int>(tris.ToArray());
        mesh.RecalculateBounds();
        return mesh;
    }

    public void Dispose()
    {
        RestoreAllChams();
        if (poolRoot != null)
        {
            poolRoot.SetActive(false);
            Object.Destroy(poolRoot);
            poolRoot = null;
        }
        foreach (var asset in assets)
            if (asset != null) Object.Destroy(asset);
        assets.Clear();
        snapshots.Clear();
        waypointBuffer.Clear();
        built = false;
        unitRing = null;
        pillGlassMat = null;
        waypointsBuilt = false;
        waypointsInitFailed = false;
        waypointRoot = null;
        statsRoot = null;
        statsGlow = null;
        statsPanel = null;
        statsText = null;
        statsTextMr = null;
        statsGlowMat = null;
        statsGlassMat = null;
        statsBorderMat = null;
        statsInitFailed = false;
        alertRoot = null;
        alertGlow = null;
        alertPanel = null;
        alertText = null;
        alertTextMr = null;
        alertGlowMat = null;
        alertGlassMat = null;
        alertBorderMat = null;
        alertInitFailed = false;
        lastAlertText = "";
        worldTagsRoot = null;
        npcSlots.Clear();
        weaponSlots.Clear();
        activeNpcs.Clear();
        activeWeapons.Clear();
        scanTypesResolved = false;
        puppetType = null;
        gunType = null;
        puppetNativeType = null;
        gunNativeType = null;
        appliedTheme = -1;
    }
}
