using AvelisHubBL.Core;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Features;

internal sealed class EspTools(HubSettings settings, PlayerTools player, FusionTools fusion, MelonLogger.Instance log) : IDisposable
{
    private const int MaxSlots = 24;
    private const int MaxWaypoints = 8;
    private const int BoneSegments = 16;
    private const float SlowRefreshInterval = .25f;

    private sealed class WaypointSlot
    {
        internal GameObject Root = null!;
        internal Transform Tr = null!;
        internal MeshRenderer Beam = null!;
        internal MeshRenderer Marker = null!;
        internal TextMesh Label = null!;
        internal string LastText = "";
        internal bool LastIsSelf;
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
        internal TextMesh NameText = null!;
        internal TextMesh InfoText = null!;
        internal MeshRenderer? NameRenderer;
        internal MeshRenderer? InfoRenderer;

        internal int LastSmallId = -1;
        internal string LastName = "";
        internal bool LastIsHost;
        internal string LastTool = "";
        internal int LastMeters = -1;
        internal float LastHp = -1f;
        internal int LastTheme = -1;
        internal LineRenderer? Tracer;
    }

    private sealed class WorldTagSlot
    {
        internal GameObject Root = null!;
        internal TextMesh Label = null!;
        internal MeshRenderer LabelRenderer = null!;
    }

    private static readonly Color[] ThemeColors =
    {
        new(.18f, .86f, 1.00f, .96f), // Cyan
        new(.24f, .54f, 1.00f, .96f), // Sapphire
        new(.98f, .24f, .32f, .96f), // Crimson
        new(.20f, .92f, .52f, .96f), // Emerald
        new(.98f, .76f, .20f, .96f), // Amber
    };

    private static readonly Color HostGold = new(1.00f, .80f, .22f, .98f);
    private static readonly Color SubInfoColor = new(.84f, .88f, .95f, .96f);

    private readonly List<FusionTools.EspPlayerSnapshot> snapshots = new(MaxSlots);
    private readonly List<Object> assets = new();
    private readonly Dictionary<int, (Component Avatar, Renderer[] Renderers)> trackedAvatars = new();
    private readonly Dictionary<Renderer, ChamBackup> chamBackups = new();
    private readonly List<Renderer> staleRenderers = new();
    private readonly EspSlot[] slots = new EspSlot[MaxSlots];
    private readonly Vector3?[] jointPositions = new Vector3?[17];

    private GameObject? poolRoot;
    private Mesh? unitQuad;
    private Material? fillMat, shadowMat, accentMat, hostAccentMat, hpBgMat, hpGreenMat, hpYellowMat, hpRedMat;
    private Material? chamPlayerMat, chamHostMat;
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

    private GameObject? alertRoot;
    private MeshRenderer? alertGlow, alertPanel;
    private TextMesh? alertText;
    private MeshRenderer? alertTextMr;
    private readonly MeshRenderer[] alertBorders = new MeshRenderer[4];
    private Material? alertGlowMat, alertGlassMat, alertBorderMat;
    private bool alertInitFailed;
    private string lastAlertText = "";

    private readonly List<FusionDefense.SharedWaypoint> waypointBuffer = new(MaxWaypoints);
    private readonly WaypointSlot[] waypointSlots = new WaypointSlot[MaxWaypoints];
    private GameObject? waypointRoot;
    private Mesh? waypointQuad;
    private Material? wpRemoteMat, wpSelfMat;
    private bool waypointsBuilt, waypointsInitFailed, anyWaypointsVisible;

    private readonly List<WorldTagSlot> npcSlots = new(16);
    private readonly List<WorldTagSlot> weaponSlots = new(16);
    private float nextNpcScan, nextWeaponScan;
    private readonly List<(Component Npc, string Name, Vector3 Pos)> activeNpcs = new(16);
    private readonly List<(Component Gun, string Name, Vector3 Pos)> activeWeapons = new(16);
    private GameObject? worldTagsRoot;

    internal void Update(bool allowed)
    {
        var head = player.Head;
        if (GameApi.Alive(head))
        {
            UpdateStatsOverlay(head!);
            UpdateAlertBanner(head!);
            UpdateWaypointBeacons(allowed, head!);
            if (settings.EspNpcs.On) UpdateNpcEsp(head!.position);
            else HideNpcSlots();
            if (settings.EspWeapons.On) UpdateWeaponEsp(head!.position);
            else HideWeaponSlots();
        }
        else
        {
            if (alertRoot != null && alertRoot.activeSelf) alertRoot.SetActive(false);
            if (anyWaypointsVisible) HideWaypoints();
            HideNpcSlots();
            HideWeaponSlots();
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
                var slot = slots[used++];
                UpdateSlot(slot, snap, camPos, dist, showBoxes, cornersOnly, showSkeleton, showNames, showHealth, showToolsDist, themeIdx);
            }

            for (var i = used; i < MaxSlots; i++)
            {
                if (slots[i].Root.activeSelf)
                    slots[i].Root.SetActive(false);
                if (slots[i].SkeletonRoot.activeSelf)
                    slots[i].SkeletonRoot.SetActive(false);
            }
            anyVisible = used > 0;

            if (!loggedFirstActive && used > 0)
            {
                loggedFirstActive = true;
                log.Msg($"Avelis ESP: active frame rendered ({used} player(s), chams={chamsApplied}).");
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

        if (settings.EspTracers.On)
        {
            var tracerMat = snap.IsHost ? hostAccentMat : accentMat;
            if (slot.Tracer == null)
            {
                var tracerGo = new GameObject("TracerLine");
                tracerGo.transform.SetParent(slot.Root.transform, false);
                slot.Tracer = tracerGo.AddComponent<LineRenderer>();
                slot.Tracer.useWorldSpace = true;
                slot.Tracer.positionCount = 2;
                slot.Tracer.shadowCastingMode = ShadowCastingMode.Off;
                slot.Tracer.receiveShadows = false;
            }
            if (tracerMat != null && slot.Tracer.sharedMaterial != tracerMat)
                slot.Tracer.sharedMaterial = tracerMat;
            slot.Tracer.enabled = true;
            var trWidth = Mathf.Clamp(dist * .0007f, .002f, .010f);
            slot.Tracer.startWidth = trWidth;
            slot.Tracer.endWidth = trWidth * .5f;
            var tracerCol = snap.IsHost ? HostGold : ThemeColors[themeIdx];
            slot.Tracer.startColor = new Color(tracerCol.r, tracerCol.g, tracerCol.b, .82f);
            slot.Tracer.endColor = new Color(tracerCol.r, tracerCol.g, tracerCol.b, .20f);
            slot.Tracer.SetPosition(0, camPos - Vector3.up * .12f);
            slot.Tracer.SetPosition(1, center);
        }
        else if (slot.Tracer != null && slot.Tracer.enabled)
        {
            slot.Tracer.enabled = false;
        }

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

            if (MathF.Abs(ratio - slot.LastHp) > .01f || slot.LastSmallId != snap.SmallId)
            {
                slot.LastHp = ratio;
                var hpMat = ratio > .60f ? hpGreenMat! : (ratio > .25f ? hpYellowMat! : hpRedMat!);
                if (slot.HpFill.sharedMaterial != hpMat)
                    slot.HpFill.sharedMaterial = hpMat;
            }
        }

        var charSize = Mathf.Clamp(dist * .0026f, .0065f, .072f);
        var textPad = Mathf.Clamp(dist * .014f, .04f, .35f);

        if (slot.NameText.gameObject.activeSelf != showNames)
            slot.NameText.gameObject.SetActive(showNames);
        if (showNames)
        {
            slot.NameText.transform.localPosition = new Vector3(0f, halfH + textPad, -.004f);
            slot.NameText.characterSize = charSize;
            var safeName = snap.Name ?? "";
            if (slot.LastSmallId != snap.SmallId || slot.LastName != safeName || slot.LastIsHost != snap.IsHost || slot.LastTheme != themeIdx)
            {
                slot.LastName = safeName;
                slot.LastIsHost = snap.IsHost;
                slot.NameText.text = snap.IsHost ? $"[HOST] {safeName}" : safeName;
                slot.NameText.color = snap.IsHost ? HostGold : Color.white;
            }
        }

        if (slot.InfoText.gameObject.activeSelf != showToolsDist)
            slot.InfoText.gameObject.SetActive(showToolsDist);
        if (showToolsDist)
        {
            slot.InfoText.transform.localPosition = new Vector3(0f, -halfH - textPad, -.004f);
            slot.InfoText.characterSize = charSize * .84f;
            var meters = Mathf.RoundToInt(dist);
            var tool = snap.HeldTool ?? "";
            if (slot.LastSmallId != snap.SmallId || slot.LastMeters != meters || slot.LastTool != tool || slot.LastTheme != themeIdx)
            {
                slot.LastMeters = meters;
                slot.LastTool = tool;
                slot.InfoText.text = string.IsNullOrEmpty(tool) ? $"{meters}m" : $"{tool} · {meters}m";
                slot.InfoText.color = string.IsNullOrEmpty(tool) ? SubInfoColor : ThemeColors[themeIdx];
            }
        }

        UpdateSkeleton(slot, snap, camPos, dist, showSkeleton);

        slot.LastSmallId = snap.SmallId;
        slot.LastTheme = themeIdx;
    }

    private void UpdateSkeleton(EspSlot slot, FusionTools.EspPlayerSnapshot snap, Vector3 camPos, float dist, bool showSkeleton)
    {
        if (!showSkeleton || !GameApi.Alive(snap.Head))
        {
            if (slot.SkeletonRoot.activeSelf) slot.SkeletonRoot.SetActive(false);
            return;
        }
        if (!slot.SkeletonRoot.activeSelf) slot.SkeletonRoot.SetActive(true);

        var skelMat = snap.IsHost ? hostAccentMat! : accentMat!;
        var width = Mathf.Clamp(dist * .0024f, .006f, .036f);
        var bones = snap.Bones;

        for (var i = 0; i < 17; i++)
        {
            var b = bones[i];
            if (GameApi.Alive(b))
            {
                var pos = b!.position;
                jointPositions[i] = float.IsFinite(pos.x) && float.IsFinite(pos.y) && float.IsFinite(pos.z) ? pos : null;
            }
            else
            {
                jointPositions[i] = null;
            }
        }

        var headTr = snap.Head!;
        var headPos = headTr.position;
        if (!float.IsFinite(headPos.x) || !float.IsFinite(headPos.y) || !float.IsFinite(headPos.z))
        {
            if (slot.SkeletonRoot.activeSelf) slot.SkeletonRoot.SetActive(false);
            return;
        }

        jointPositions[4] ??= headPos;
        var h = Mathf.Clamp(snap.AvatarHeight, .55f, 3.8f);
        var up = Vector3.up;
        var fwd = Vector3.ProjectOnPlane(headTr.forward, up);
        if (fwd.sqrMagnitude < .001f) fwd = Vector3.forward;
        fwd.Normalize();
        var right = Vector3.Cross(up, fwd).normalized;

        jointPositions[3] ??= headPos - up * (h * .08f); // Neck
        var chestPos = jointPositions[2] ??= headPos - up * (h * .22f); // Chest
        jointPositions[1] ??= headPos - up * (h * .37f); // Spine
        var hipsPos = jointPositions[0] ??= headPos - up * (h * .52f); // Hips

        if (!jointPositions[5].HasValue) jointPositions[5] = chestPos - right * (h * .13f);
        if (!jointPositions[6].HasValue && jointPositions[7].HasValue)
            jointPositions[6] = Vector3.Lerp(jointPositions[5].Value, jointPositions[7].Value, .52f);

        if (!jointPositions[8].HasValue) jointPositions[8] = chestPos + right * (h * .13f);
        if (!jointPositions[9].HasValue && jointPositions[10].HasValue)
            jointPositions[9] = Vector3.Lerp(jointPositions[8].Value, jointPositions[10].Value, .52f);

        if (!jointPositions[11].HasValue && !jointPositions[12].HasValue && !jointPositions[13].HasValue)
        {
            jointPositions[11] = hipsPos - right * (h * .085f);
            jointPositions[12] = jointPositions[11]!.Value - up * (h * .23f);
            jointPositions[13] = jointPositions[12]!.Value - up * (h * .22f);
        }
        if (!jointPositions[14].HasValue && !jointPositions[15].HasValue && !jointPositions[16].HasValue)
        {
            jointPositions[14] = hipsPos + right * (h * .085f);
            jointPositions[15] = jointPositions[14]!.Value - up * (h * .23f);
            jointPositions[16] = jointPositions[15]!.Value - up * (h * .22f);
        }

        for (var i = 0; i < BoneSegments; i++)
        {
            var seg = slot.BoneLines[i];
            var (idxA, idxB, fallbackA) = BoneConnections[i];
            var optA = jointPositions[idxA];
            if (!optA.HasValue && fallbackA >= 0) optA = jointPositions[fallbackA];
            var optB = jointPositions[idxB];

            if (!optA.HasValue || !optB.HasValue)
            {
                if (seg.gameObject.activeSelf) seg.gameObject.SetActive(false);
                continue;
            }

            var pA = optA.Value;
            var pB = optB.Value;
            var delta = pB - pA;
            var sqrLen = delta.sqrMagnitude;
            if (!float.IsFinite(sqrLen) || sqrLen < 0.0001f || sqrLen > 16f)
            {
                if (seg.gameObject.activeSelf) seg.gameObject.SetActive(false);
                continue;
            }

            var len = MathF.Sqrt(sqrLen);
            var segUp = delta / len;
            var mid = (pA + pB) * .5f;
            var toCam = camPos - mid;
            var segRight = Vector3.Cross(segUp, toCam);
            if (segRight.sqrMagnitude < 1e-6f) segRight = Vector3.Cross(segUp, Vector3.right);
            if (segRight.sqrMagnitude < 1e-6f) segRight = Vector3.forward;
            var segForward = Vector3.Cross(segRight.normalized, segUp);

            if (!seg.gameObject.activeSelf) seg.gameObject.SetActive(true);
            if (seg.sharedMaterial != skelMat) seg.sharedMaterial = skelMat;
            seg.transform.SetPositionAndRotation(mid, Quaternion.LookRotation(segForward, segUp));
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

    private void SyncChams()
    {
        if (chamPlayerMat == null || chamHostMat == null) return;

        try
        {
            foreach (var snap in snapshots)
            {
                var avatar = GameApi.Alive(snap.Avatar) ? snap.Avatar : snap.RigManager;
                if (!GameApi.Alive(avatar)) continue;

                var idKey = (int)snap.SmallId;
                if (!trackedAvatars.TryGetValue(idKey, out var entry) || !GameApi.Alive(entry.Avatar) || entry.Avatar != avatar || entry.Renderers.Length == 0)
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
        }
    }

    private void UpdateNpcEsp(Vector3 camPos)
    {
        if (Time.unscaledTime >= nextNpcScan)
        {
            nextNpcScan = Time.unscaledTime + .45f;
            ScanNpcs();
        }

        var used = 0;
        for (var i = 0; i < activeNpcs.Count && used < 16; i++)
        {
            var (npc, name, pos) = activeNpcs[i];
            if (!GameApi.Alive(npc) || !npc.gameObject.activeInHierarchy) continue;
            var curPos = npc.transform.position;
            var delta = curPos - camPos;
            var dist = delta.magnitude;
            if (dist > settings.EspRange.Value || dist < .25f) continue;

            var slot = GetOrCreateWorldTagSlot(npcSlots, used, "Avelis_NpcTag_");
            slot.Root.SetActive(true);
            var toCam = curPos - camPos;
            toCam.y = 0f;
            var rot = toCam.sqrMagnitude > .001f ? Quaternion.LookRotation(toCam.normalized, Vector3.up) : Quaternion.identity;
            slot.Root.transform.SetPositionAndRotation(curPos + Vector3.up * 1.35f, rot);
            slot.Label.characterSize = Mathf.Clamp(dist * .0025f, .014f, .040f);
            slot.Label.text = $"{name} [{(int)dist}m]";
            slot.Label.color = new Color(1f, .45f, .35f, .95f);
            used++;
        }
        for (var i = used; i < npcSlots.Count; i++)
            if (npcSlots[i].Root.activeSelf) npcSlots[i].Root.SetActive(false);
    }

    private void UpdateWeaponEsp(Vector3 camPos)
    {
        if (Time.unscaledTime >= nextWeaponScan)
        {
            nextWeaponScan = Time.unscaledTime + .60f;
            ScanWeapons();
        }

        var used = 0;
        for (var i = 0; i < activeWeapons.Count && used < 16; i++)
        {
            var (gun, name, pos) = activeWeapons[i];
            if (!GameApi.Alive(gun) || !gun.gameObject.activeInHierarchy) continue;
            var curPos = gun.transform.position;
            var delta = curPos - camPos;
            var dist = delta.magnitude;
            if (dist > settings.EspRange.Value || dist < .15f) continue;

            var slot = GetOrCreateWorldTagSlot(weaponSlots, used, "Avelis_WpnTag_");
            slot.Root.SetActive(true);
            var toCam = curPos - camPos;
            toCam.y = 0f;
            var rot = toCam.sqrMagnitude > .001f ? Quaternion.LookRotation(toCam.normalized, Vector3.up) : Quaternion.identity;
            slot.Root.transform.SetPositionAndRotation(curPos + Vector3.up * .22f, rot);
            slot.Label.characterSize = Mathf.Clamp(dist * .0022f, .012f, .036f);
            slot.Label.text = $"{name} [{(int)dist}m]";
            slot.Label.color = new Color(.45f, .85f, 1f, .92f);
            used++;
        }
        for (var i = used; i < weaponSlots.Count; i++)
            if (weaponSlots[i].Root.activeSelf) weaponSlots[i].Root.SetActive(false);
    }

    private WorldTagSlot GetOrCreateWorldTagSlot(List<WorldTagSlot> list, int index, string prefix)
    {
        while (list.Count <= index)
        {
            if (worldTagsRoot == null)
            {
                worldTagsRoot = new GameObject("Avelis_WorldTagsRoot");
                Object.DontDestroyOnLoad(worldTagsRoot);
            }
            var root = new GameObject($"{prefix}{list.Count}");
            root.transform.SetParent(worldTagsRoot.transform, false);
            var textMesh = root.AddComponent<TextMesh>();
            textMesh.alignment = TextAlignment.Center;
            textMesh.anchor = TextAnchor.MiddleCenter;
            textMesh.fontSize = 24;
            var mr = root.GetComponent<MeshRenderer>();
            list.Add(new WorldTagSlot { Root = root, Label = textMesh, LabelRenderer = mr });
        }
        return list[index];
    }

    private void HideNpcSlots()
    {
        for (var i = 0; i < npcSlots.Count; i++)
            if (npcSlots[i].Root != null && npcSlots[i].Root.activeSelf) npcSlots[i].Root.SetActive(false);
    }

    private void HideWeaponSlots()
    {
        for (var i = 0; i < weaponSlots.Count; i++)
            if (weaponSlots[i].Root != null && weaponSlots[i].Root.activeSelf) weaponSlots[i].Root.SetActive(false);
    }

    private void ScanNpcs()
    {
        activeNpcs.Clear();
        try
        {
            var puppetType = GameApi.Marrow("PuppetMasta.PuppetMaster");
            if (puppetType == null) return;
            var nativeType = Il2CppInterop.Runtime.Il2CppType.From(puppetType);
            var found = Object.FindObjectsOfType(nativeType);
            if (found == null) return;
            var count = 0;
            for (var i = 0; i < found.Length && count < 16; i++)
            {
                var comp = found[i].TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy || player.PartOfRig(comp.transform)) continue;
                var n = comp.gameObject.name.Replace("(Clone)", "").Trim();
                activeNpcs.Add((comp, n, comp.transform.position));
                count++;
            }
        }
        catch { }
    }

    private void ScanWeapons()
    {
        activeWeapons.Clear();
        try
        {
            var gunType = GameApi.Marrow("Gun");
            if (gunType == null) return;
            var nativeType = Il2CppInterop.Runtime.Il2CppType.From(gunType);
            var found = Object.FindObjectsOfType(nativeType);
            if (found == null) return;
            var count = 0;
            var heldL = player.HeldLeft;
            var heldR = player.HeldRight;
            for (var i = 0; i < found.Length && count < 16; i++)
            {
                var comp = found[i].TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy) continue;
                if (comp.gameObject == heldL || comp.gameObject == heldR) continue;
                if (player.PartOfRig(comp.transform)) continue;
                var n = comp.gameObject.name.Replace("(Clone)", "").Trim();
                activeWeapons.Add((comp, n, comp.transform.position));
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
    }

    private void BuildPool()
    {
        try
        {
            // Overlay ESP quads/lines: Hidden/Internal-Colored supports _ZTest = Always on Quest URP;
            // GUI/Text Shader also has ZTest Always built in so boxes/skeletons/tracers draw through walls.
            var quadShader = FindAnyShader(
                "Hidden/Internal-Colored",
                "GUI/Text Shader",
                "Sprites/Default",
                "Universal Render Pipeline/Unlit",
                "Unlit/Color") ?? FindBuiltinTextShader();

            if (quadShader == null)
            {
                initFailed = true;
                log.Warning("Avelis ESP: no compatible Quest unlit/sprite shader found.");
                return;
            }

            // Chams use a skinned/URP-compatible shader (avoid Hidden/Internal-Colored on SkinnedMeshRenderer).
            var chamShader = FindChamShader();

            poolRoot = new GameObject("Avelis Hub BL · Visuals ESP");
            Object.DontDestroyOnLoad(poolRoot);

            unitQuad = CreateUnitQuad();
            fillMat = MakeMat(quadShader, new Color(.015f, .020f, .032f, .24f), 4500, overlay: true);
            shadowMat = MakeMat(quadShader, new Color(.01f, .01f, .015f, .92f), 4501, overlay: true);
            accentMat = MakeMat(quadShader, ThemeColors[0], 4503, overlay: true);
            hostAccentMat = MakeMat(quadShader, HostGold, 4504, overlay: true);
            hpBgMat = MakeMat(quadShader, new Color(.015f, .018f, .025f, .92f), 4501, overlay: true);
            hpGreenMat = MakeMat(quadShader, new Color(.18f, .90f, .44f, .96f), 4503, overlay: true);
            hpYellowMat = MakeMat(quadShader, new Color(.96f, .78f, .20f, .96f), 4503, overlay: true);
            hpRedMat = MakeMat(quadShader, new Color(.96f, .24f, .28f, .96f), 4503, overlay: true);

            if (chamShader != null)
            {
                chamPlayerMat = MakeMat(chamShader, new Color(ThemeColors[0].r, ThemeColors[0].g, ThemeColors[0].b, 1f), 3950, overlay: true, emissive: true);
                chamHostMat = MakeMat(chamShader, new Color(HostGold.r, HostGold.g, HostGold.b, 1f), 3950, overlay: true, emissive: true);
            }

            for (var i = 0; i < MaxSlots; i++)
                slots[i] = CreateSlot(i);

            built = true;
            log.Msg($"Avelis ESP: initialized 24-slot VR renderer (quad={quadShader.name}, chams={chamShader?.name ?? "unavailable"}).");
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
        slot.NameText = MakeText(slot.Tr, "Name", TextAnchor.LowerCenter, out slot.NameRenderer);
        slot.InfoText = MakeText(slot.Tr, "Info", TextAnchor.UpperCenter, out slot.InfoRenderer);
        if (slot.NameRenderer != null && slot.NameRenderer.material != null)
        {
            slot.NameRenderer.material.renderQueue = 4510;
            assets.Add(slot.NameRenderer.material);
        }
        if (slot.InfoRenderer != null && slot.InfoRenderer.material != null)
        {
            slot.InfoRenderer.material.renderQueue = 4510;
            assets.Add(slot.InfoRenderer.material);
        }
        return slot;
    }

    private MeshRenderer MakeQuad(Transform parent, string name, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var mf = go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mf.sharedMesh = unitQuad;
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    private static TextMesh MakeText(Transform parent, string name, TextAnchor anchor, out MeshRenderer? mr)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var tm = go.AddComponent<TextMesh>();
        mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }
        tm.fontSize = 42;
        tm.characterSize = .02f;
        tm.anchor = anchor;
        tm.alignment = TextAlignment.Center;
        tm.richText = false;
        tm.color = Color.white;
        return tm;
    }

    private void ApplyThemeColors(Color color)
    {
        SetMatColor(accentMat, color);
        SetMatColor(chamPlayerMat, new Color(color.r, color.g, color.b, 1f), emissive: true);
        SetMatColor(statsBorderMat, new Color(color.r, color.g, color.b, .42f));
    }

    private Material MakeMat(Shader shader, Color color, int queue, bool overlay = false, bool emissive = false)
    {
        var mat = new Material(shader);
        assets.Add(mat);
        mat.renderQueue = queue;
        if (overlay)
        {
            try
            {
                if (shader.name.Contains("Text", StringComparison.OrdinalIgnoreCase) && mat.HasProperty("_MainTex"))
                    mat.mainTexture = Texture2D.whiteTexture;
                if (mat.HasProperty("_ZTest")) mat.SetInt("_ZTest", (int)CompareFunction.Always);
                if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
                if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", (int)CullMode.Off);
                if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }
            catch { }
        }
        SetMatColor(mat, color, emissive);
        return mat;
    }

    private static void SetMatColor(Material? mat, Color color, bool emissive = false)
    {
        if (mat == null) return;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        if (emissive && mat.HasProperty("_EmissionColor"))
        {
            try
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * 1.4f);
            }
            catch { }
        }
    }

    private static Shader? FindShader(string name)
    {
        try
        {
            var shader = Shader.Find(name);
            if (shader != null && shader.isSupported)
                return shader;

            var loaded = Resources.FindObjectsOfTypeAll<Shader>();
            if (loaded != null)
            {
                for (var i = 0; i < loaded.Length; i++)
                {
                    var s = loaded[i];
                    if (s != null && s.isSupported && string.Equals(s.name, name, StringComparison.OrdinalIgnoreCase))
                        return s;
                }
            }
        }
        catch { }
        return null;
    }

    private static Shader? FindAnyShader(params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var s = FindShader(names[i]);
            if (s != null) return s;
        }
        return null;
    }

    private static Shader? FindBuiltinTextShader()
    {
        try
        {
            var font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (font != null && font.material != null && font.material.shader != null && font.material.shader.isSupported)
                return font.material.shader;
        }
        catch { }
        return null;
    }

    private static Shader? FindChamShader()
    {
        var direct = FindAnyShader(
            "Universal Render Pipeline/Unlit",
            "URP/Unlit",
            "Unlit/Color",
            "Universal Render Pipeline/Simple Lit",
            "Universal Render Pipeline/Lit",
            "Sprites/Default",
            "SLZ/LitMAS/LitMAS",
            "Marrow/Lit");
        if (direct != null) return direct;

        try
        {
            var shaders = Resources.FindObjectsOfTypeAll<Shader>();
            if (shaders != null)
            {
                for (var i = 0; i < shaders.Length; i++)
                {
                    var s = shaders[i];
                    if (s == null || !s.isSupported) continue;
                    var n = s.name;
                    if (string.IsNullOrEmpty(n)) continue;
                    if (n.Contains("Internal-Colored", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("Text Shader", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (n.Contains("Unlit", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("Universal Render Pipeline", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("LitMAS", StringComparison.OrdinalIgnoreCase))
                        return s;
                }
            }
        }
        catch { }
        return null;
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
            nextStatsUpdate = Time.unscaledTime + .25f;
            var ping = fusion.GetPing();
            var players = fusion.PlayerCount;
            var entities = fusion.TrackedNetworkSpawnCount;
            var pingStr = fusion.IsNetworked() ? $"{ping}ms" : "Solo";
            statsText!.text = $"{Mathf.RoundToInt(smoothedFps)} FPS · {pingStr} · {players}P · {entities}E";
            FitStatsPanel();
        }

        // Dead-center of the HUD, a touch below the aim point so the crosshair stays
        // readable. Anchored to the head every frame, the glass card can never drift out
        // of the central field of view and needs no head movement to read.
        var pos = head.position + head.forward * 1.0f - head.up * 0.14f;
        statsRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildStatsOverlay()
    {
        try
        {
            var quadShader = FindShader("Sprites/Default")
                ?? FindShader("Universal Render Pipeline/Unlit")
                ?? FindShader("Unlit/Color");
            if (quadShader == null)
            {
                statsInitFailed = true;
                log.Warning("Avelis stats overlay: no compatible Quest unlit/sprite shader found.");
                return;
            }
            var quad = CreateUnitQuad();

            var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
            var accent = ThemeColors[themeIdx];

            // Glassmorphism card, matching the dark-glass reference style: soft shadow
            // halo, translucent charcoal glass panel, thin accent border, light text.
            statsGlowMat = MakeMat(quadShader, new Color(.008f, .012f, .022f, .30f), 2988);
            statsGlassMat = MakeMat(quadShader, new Color(.024f, .030f, .042f, .55f), 2990);
            statsBorderMat = MakeMat(quadShader, new Color(accent.r, accent.g, accent.b, .42f), 2992);

            statsRoot = new GameObject("Avelis_StatsOverlay");
            assets.Add(statsRoot);

            statsGlow = MakeStatsQuad(statsRoot.transform, "Glow", quad, statsGlowMat!, -0.004f);
            statsPanel = MakeStatsQuad(statsRoot.transform, "Glass", quad, statsGlassMat!, -0.002f);
            for (var i = 0; i < statsBorders.Length; i++)
                statsBorders[i] = MakeStatsQuad(statsRoot.transform, $"Border{i}", quad, statsBorderMat!, 0f);

            var textGo = new GameObject("Value");
            textGo.transform.SetParent(statsRoot.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, .001f);
            statsText = textGo.AddComponent<TextMesh>();
            statsText.fontSize = 34;
            statsText.characterSize = .0032f;
            statsText.alignment = TextAlignment.Center;
            statsText.anchor = TextAnchor.MiddleCenter;
            statsText.richText = false;
            statsText.color = new Color(.88f, .92f, .99f, .97f);
            statsText.text = "";
            statsTextMr = textGo.GetComponent<MeshRenderer>();
            if (statsTextMr != null)
            {
                statsTextMr.shadowCastingMode = ShadowCastingMode.Off;
                statsTextMr.receiveShadows = false;
                var textShader = FindAnyShader("GUI/Text Shader", "Universal Render Pipeline/Unlit");
                if (textShader != null) statsTextMr.material.shader = textShader;
            }
        }
        catch (Exception ex)
        {
            statsInitFailed = true;
            log.Warning("Avelis stats overlay init failed: " + ex.GetBaseException().Message);
            statsRoot = null;
            statsText = null;
        }
    }

    private MeshRenderer MakeStatsQuad(Transform parent, string name, Mesh quad, Material mat, float z)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, 0f, z);
        var mf = go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mf.sharedMesh = quad;
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    private void FitStatsPanel()
    {
        if (statsPanel == null || statsGlow == null || statsTextMr == null) return;

        // Size the glass card from the generated TextMesh bounds (mesh-local == local
        // units because the overlay root has scale 1), with generous glass padding.
        var mesh = statsTextMr.GetComponent<MeshFilter>()?.sharedMesh;
        var size = mesh != null ? mesh.bounds.size : new Vector3(.20f, .016f, 0f);
        var w = Mathf.Max(.06f, size.x + .028f);
        var h = Mathf.Max(.02f, size.y + .012f);

        statsPanel.transform.localScale = new Vector3(w, h, 1f);
        statsGlow.transform.localScale = new Vector3(w + .018f, h + .018f, 1f);

        var b = Mathf.Max(.0012f, h * .06f);
        SetQuad(statsBorders[0], new Vector3(0f, h * .5f - b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(statsBorders[1], new Vector3(0f, -h * .5f + b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(statsBorders[2], new Vector3(-w * .5f + b * .5f, 0f, 0f), new Vector3(b, h, 1f));
        SetQuad(statsBorders[3], new Vector3(w * .5f - b * .5f, 0f, 0f), new Vector3(b, h, 1f));
    }

    private static void SetQuad(MeshRenderer? renderer, Vector3 position, Vector3 scale)
    {
        if (renderer == null) return;
        renderer.transform.localPosition = position;
        renderer.transform.localScale = scale;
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
            FitAlertPanel();
        }

        var yDrop = settings.StatsOverlay.On ? 0.21f : 0.14f;
        var pos = head.position + head.forward * 1.0f - head.up * yDrop;
        alertRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildAlertBanner()
    {
        try
        {
            var quadShader = FindShader("Sprites/Default")
                ?? FindShader("Universal Render Pipeline/Unlit")
                ?? FindShader("Unlit/Color");
            if (quadShader == null)
            {
                alertInitFailed = true;
                return;
            }
            var quad = CreateUnitQuad();

            alertGlowMat = MakeMat(quadShader, new Color(.22f, .02f, .03f, .34f), 2993);
            alertGlassMat = MakeMat(quadShader, new Color(.050f, .022f, .028f, .72f), 2995);
            alertBorderMat = MakeMat(quadShader, new Color(.98f, .30f, .24f, .86f), 2997);

            alertRoot = new GameObject("Avelis_ThreatBanner");
            Object.DontDestroyOnLoad(alertRoot);
            assets.Add(alertRoot);

            alertGlow = MakeStatsQuad(alertRoot.transform, "Glow", quad, alertGlowMat!, -0.004f);
            alertPanel = MakeStatsQuad(alertRoot.transform, "Glass", quad, alertGlassMat!, -0.002f);
            for (var i = 0; i < alertBorders.Length; i++)
                alertBorders[i] = MakeStatsQuad(alertRoot.transform, $"Border{i}", quad, alertBorderMat!, 0f);

            var textGo = new GameObject("AlertText");
            textGo.transform.SetParent(alertRoot.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, .001f);
            alertText = textGo.AddComponent<TextMesh>();
            alertText.fontSize = 32;
            alertText.characterSize = .0027f;
            alertText.alignment = TextAlignment.Center;
            alertText.anchor = TextAnchor.MiddleCenter;
            alertText.richText = false;
            alertText.color = new Color(1.00f, .92f, .92f, .98f);
            alertText.text = "";
            alertTextMr = textGo.GetComponent<MeshRenderer>();
            if (alertTextMr != null)
            {
                alertTextMr.shadowCastingMode = ShadowCastingMode.Off;
                alertTextMr.receiveShadows = false;
                var textShader = FindAnyShader("GUI/Text Shader", "Universal Render Pipeline/Unlit");
                if (textShader != null) alertTextMr.material.shader = textShader;
            }
        }
        catch (Exception ex)
        {
            alertInitFailed = true;
            log.Warning("Avelis alert banner init failed: " + ex.GetBaseException().Message);
            alertRoot = null;
            alertText = null;
        }
    }

    private void FitAlertPanel()
    {
        if (alertPanel == null || alertGlow == null || alertTextMr == null) return;
        var mesh = alertTextMr.GetComponent<MeshFilter>()?.sharedMesh;
        var size = mesh != null ? mesh.bounds.size : new Vector3(.34f, .034f, 0f);
        var w = Mathf.Max(.14f, size.x + .034f);
        var h = Mathf.Max(.032f, size.y + .018f);

        alertPanel.transform.localScale = new Vector3(w, h, 1f);
        alertGlow.transform.localScale = new Vector3(w + .020f, h + .020f, 1f);

        var b = Mathf.Max(.0016f, h * .055f);
        SetQuad(alertBorders[0], new Vector3(0f, h * .5f - b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(alertBorders[1], new Vector3(0f, -h * .5f + b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(alertBorders[2], new Vector3(-w * .5f + b * .5f, 0f, 0f), new Vector3(b, h, 1f));
        SetQuad(alertBorders[3], new Vector3(w * .5f - b * .5f, 0f, 0f), new Vector3(b, h, 1f));
    }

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

            var beamWidth = Mathf.Clamp(dist * .0035f, .025f, .18f);
            slot.Beam.transform.localPosition = new Vector3(0f, 6.5f, 0f);
            slot.Beam.transform.localScale = new Vector3(beamWidth, 13f, 1f);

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
                slot.Label.color = isSelf ? new Color(.45f, 1.0f, .72f, .98f) : new Color(.45f, .92f, 1.0f, .98f);
            }
            slot.Label.characterSize = Mathf.Clamp(dist * .0025f, .007f, .068f);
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
            var quadShader = FindShader("Sprites/Default")
                ?? FindShader("Universal Render Pipeline/Unlit")
                ?? FindShader("Unlit/Color");
            if (quadShader == null)
            {
                waypointsInitFailed = true;
                return;
            }

            waypointRoot = new GameObject("Avelis_SquadWaypoints");
            Object.DontDestroyOnLoad(waypointRoot);
            assets.Add(waypointRoot);

            waypointQuad = CreateUnitQuad();
            wpRemoteMat = MakeMat(quadShader, new Color(.20f, .88f, 1.00f, .52f), 2980);
            wpSelfMat = MakeMat(quadShader, new Color(.24f, .96f, .58f, .52f), 2980);

            var wpTextShader = FindAnyShader("GUI/Text Shader", "Universal Render Pipeline/Unlit");
            for (var i = 0; i < MaxWaypoints; i++)
            {
                var go = new GameObject($"Waypoint_{i}");
                go.transform.SetParent(waypointRoot.transform, false);
                go.SetActive(false);

                var slot = new WaypointSlot { Root = go, Tr = go.transform };
                slot.Beam = MakeStatsQuad(slot.Tr, "Beam", waypointQuad, wpRemoteMat!, 0f);
                slot.Marker = MakeStatsQuad(slot.Tr, "Marker", waypointQuad, wpRemoteMat!, 0f);
                slot.Label = MakeText(slot.Tr, "Label", TextAnchor.LowerCenter, out var mr);
                if (mr != null && wpTextShader != null)
                    mr.material.shader = wpTextShader;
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
    }
}
