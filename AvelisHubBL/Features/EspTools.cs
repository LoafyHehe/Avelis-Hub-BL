using AvelisHubBL.Core;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Features;

internal sealed class EspTools(HubSettings settings, PlayerTools player, FusionTools fusion, MelonLogger.Instance log) : IDisposable
{
    private const int MaxPlayerSlots = 24;
    private const int MaxWaypoints = 8;
    private const int MaxWorldTags = 16;
    private const int MaxBatchQuads = 2048;
    private const float SlowRefreshInterval = 0.25f;
    private const float WorldScanInterval = 1.25f;
    private const float BaseTextCharacterSize = 0.01f;

    private static readonly Color[] ThemeColors =
    {
        new(.18f, .86f, 1.00f, .96f),
        new(.24f, .54f, 1.00f, .96f),
        new(.98f, .24f, .32f, .96f),
        new(.20f, .92f, .52f, .96f),
        new(.98f, .76f, .20f, .96f),
    };

    private static readonly Color HostGold = new(1.00f, .80f, .22f, .98f);
    private static readonly Color SubInfoColor = new(.84f, .88f, .95f, .96f);
    private static readonly Color NpcAccentColor = new(1.00f, .42f, .30f, .95f);
    private static readonly Color WeaponAccentColor = new(.42f, .86f, 1.00f, .94f);
    private static readonly Color32 OutlineDark = new(6, 9, 15, 232);
    private static readonly Color32 HpBackColor = new(8, 11, 17, 226);

    private struct QuadCmd
    {
        internal Vector3 A, B, C, D;
        internal Color32 Col;
    }

    private sealed class MeshBucket
    {
        internal readonly Il2CppStructArray<Vector3> Verts;
        internal readonly Il2CppStructArray<Color32> Colors;
        internal readonly Il2CppStructArray<Vector2> Uvs;
        internal readonly Il2CppStructArray<int> Tris;

        internal MeshBucket(int capacity)
        {
            var vertCount = capacity * 4;
            Verts = new Il2CppStructArray<Vector3>(vertCount);
            Colors = new Il2CppStructArray<Color32>(vertCount);
            Uvs = new Il2CppStructArray<Vector2>(vertCount);
            Tris = new Il2CppStructArray<int>(capacity * 6);

            for (var q = 0; q < capacity; q++)
            {
                var vBase = q * 4;
                Uvs[vBase] = new Vector2(0f, 0f);
                Uvs[vBase + 1] = new Vector2(0f, 1f);
                Uvs[vBase + 2] = new Vector2(1f, 1f);
                Uvs[vBase + 3] = new Vector2(1f, 0f);

                var iBase = q * 6;
                Tris[iBase] = vBase;
                Tris[iBase + 1] = vBase + 1;
                Tris[iBase + 2] = vBase + 2;
                Tris[iBase + 3] = vBase;
                Tris[iBase + 4] = vBase + 2;
                Tris[iBase + 5] = vBase + 3;
            }
        }
    }

    private sealed class BatchMesh
    {
        private const int LayerFill = 0;
        private const int LayerShadow = 1;
        private const int LayerAccent = 2;
        private static readonly int[] BucketCapacities = { 32, 64, 128, 256, 512, 1024, MaxBatchQuads };

        internal readonly GameObject Root;
        internal readonly MeshRenderer Renderer;
        internal readonly Mesh Mesh;
        private readonly List<QuadCmd> fills = new(128);
        private readonly List<QuadCmd> shadows = new(512);
        private readonly List<QuadCmd> accents = new(768);
        private readonly MeshBucket?[] buckets = new MeshBucket?[BucketCapacities.Length];

        internal int TotalQuads => fills.Count + shadows.Count + accents.Count;

        internal BatchMesh(Transform parent, Material mat, List<Object> assetTracker)
        {
            Root = new GameObject("Avelis_EspBatchMesh");
            Root.transform.SetParent(parent, false);

            var mf = Root.AddComponent<MeshFilter>();
            Renderer = Root.AddComponent<MeshRenderer>();
            Renderer.sharedMaterial = mat;
            Renderer.shadowCastingMode = ShadowCastingMode.Off;
            Renderer.receiveShadows = false;
            Renderer.enabled = false;

            Mesh = new Mesh();
            Mesh.MarkDynamic();
            Mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            assetTracker.Add(Mesh);
            mf.sharedMesh = Mesh;
        }

        internal void BeginFrame()
        {
            fills.Clear();
            shadows.Clear();
            accents.Clear();
        }

        internal void AddFillQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 col) =>
            AddQuad(LayerFill, a, b, c, d, col);

        internal void AddFillRect(Vector3 center, Vector3 right, Vector3 up, float w, float h, Color32 col)
        {
            var hr = right * (w * 0.5f);
            var hu = up * (h * 0.5f);
            AddQuad(LayerFill, center - hr - hu, center - hr + hu, center + hr + hu, center + hr - hu, col);
        }

        internal void AddShadowRect(Vector3 center, Vector3 right, Vector3 up, float w, float h, Color32 col)
        {
            var hr = right * (w * 0.5f);
            var hu = up * (h * 0.5f);
            AddQuad(LayerShadow, center - hr - hu, center - hr + hu, center + hr + hu, center + hr - hu, col);
        }

        internal void AddAccentRect(Vector3 center, Vector3 right, Vector3 up, float w, float h, Color32 col)
        {
            var hr = right * (w * 0.5f);
            var hu = up * (h * 0.5f);
            AddQuad(LayerAccent, center - hr - hu, center - hr + hu, center + hr + hu, center + hr - hu, col);
        }

        internal void AddOutlinedRect(
            Vector3 center, Vector3 right, Vector3 up, float w, float h,
            float pad, Color32 accentColor, Color32 shadowColor)
        {
            if (pad > 0f && shadowColor.a > 0)
                AddShadowRect(center, right, up, w + pad, h + pad, shadowColor);
            AddAccentRect(center, right, up, w, h, accentColor);
        }

        internal void AddSegment(
            Vector3 pA, Vector3 pB, Vector3 camPos, float width, Color32 color,
            float outlineExtraWidth = 0f, Color32 outlineColor = default)
        {
            var delta = pB - pA;
            var sq = delta.sqrMagnitude;
            if (!float.IsFinite(sq) || sq < 1e-6f) return;

            var invLen = 1f / MathF.Sqrt(sq);
            var dir = delta * invLen;
            var mid = (pA + pB) * 0.5f;
            var toCam = camPos - mid;

            var side = Vector3.Cross(dir, toCam);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.Cross(dir, Vector3.right);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.Cross(dir, Vector3.up);
            if (side.sqrMagnitude < 1e-6f) return;
            side.Normalize();

            var hw = side * (width * 0.5f);
            AddQuad(LayerAccent, pA - hw, pB - hw, pB + hw, pA + hw, color);

            if (outlineExtraWidth > 0f && outlineColor.a > 0)
            {
                var ohw = side * ((width + outlineExtraWidth) * 0.5f);
                var ext = dir * (outlineExtraWidth * 0.45f);
                var oa = pA - ext;
                var ob = pB + ext;
                AddQuad(LayerShadow, oa - ohw, ob - ohw, ob + ohw, oa + ohw, outlineColor);
            }
        }

        internal void AddDiamond(
            Vector3 center, Vector3 right, Vector3 up, float radius, Color32 color,
            float outlinePad = 0f, Color32 outlineColor = default)
        {
            if (outlinePad > 0f && outlineColor.a > 0)
            {
                var or = radius + outlinePad;
                AddQuad(LayerShadow,
                    center - up * or, center - right * or, center + up * or, center + right * or, outlineColor);
            }
            AddQuad(LayerAccent,
                center - up * radius, center - right * radius, center + up * radius, center + right * radius, color);
        }

        internal void AddFillDiamond(Vector3 center, Vector3 right, Vector3 up, float radius, Color32 color)
        {
            AddQuad(LayerFill,
                center - up * radius, center - right * radius, center + up * radius, center + right * radius, color);
        }

        private void AddQuad(int layer, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 col)
        {
            if (TotalQuads >= MaxBatchQuads) return;
            var cmd = new QuadCmd { A = a, B = b, C = c, D = d, Col = col };
            if (layer == LayerFill) fills.Add(cmd);
            else if (layer == LayerShadow) shadows.Add(cmd);
            else accents.Add(cmd);
        }

        // FIX: don't Clear(false) then SetTriangles on a submesh that may not exist.
        // FIX: never trust Renderer/Mesh after Il2Cpp GC.
        internal void Flush(Vector3 camPos)
        {
            try
            {
                if (!Core.GameApi.Alive(Renderer) || !Core.GameApi.Alive(Mesh))
                {
                    if (Core.GameApi.Alive(Renderer)) Renderer.enabled = false;
                    return;
                }

                var quadCount = Math.Min(TotalQuads, MaxBatchQuads);
                if (quadCount <= 0)
                {
                    if (Renderer.enabled) Renderer.enabled = false;
                    return;
                }

                var bucketIdx = 0;
                while (bucketIdx < BucketCapacities.Length - 1 && BucketCapacities[bucketIdx] < quadCount)
                    bucketIdx++;

                var bucket = buckets[bucketIdx] ??= new MeshBucket(BucketCapacities[bucketIdx]);

                var v = 0;
                CopyLayer(fills, bucket, ref v);
                CopyLayer(shadows, bucket, ref v);
                CopyLayer(accents, bucket, ref v);

                var vertCount = quadCount * 4;
                var indexCount = quadCount * 6;

                Mesh.Clear();
                Mesh.subMeshCount = 1;
                Mesh.SetVertices(bucket.Verts, 0, vertCount);
                Mesh.SetUVs(0, bucket.Uvs, 0, vertCount);
                Mesh.SetColors(bucket.Colors, 0, vertCount);
                Mesh.SetTriangles(bucket.Tris, 0, indexCount, 0, false, 0);
                Mesh.bounds = new Bounds(camPos, new Vector3(10000f, 10000f, 10000f));

                if (!Renderer.enabled) Renderer.enabled = true;
            }
            catch
            {
                // Never let a bad mesh state propagate — hide and try again next frame.
                try { if (Core.GameApi.Alive(Renderer)) Renderer.enabled = false; } catch { }
            }
        }

        private static void CopyLayer(List<QuadCmd> list, MeshBucket bucket, ref int v)
        {
            var verts = bucket.Verts;
            var colors = bucket.Colors;
            for (var i = 0; i < list.Count; i++)
            {
                var q = list[i];
                verts[v] = q.A;
                verts[v + 1] = q.B;
                verts[v + 2] = q.C;
                verts[v + 3] = q.D;
                colors[v] = q.Col;
                colors[v + 1] = q.Col;
                colors[v + 2] = q.Col;
                colors[v + 3] = q.Col;
                v += 4;
            }
        }
    }

    private sealed class PlayerLabelSlot
    {
        internal GameObject Root = null!;
        internal Transform Tr = null!;
        internal TextMesh NameText = null!;
        internal MeshRenderer? NameMr;
        internal TextMesh InfoText = null!;
        internal MeshRenderer? InfoMr;
        internal int LastSmallId = -1;
        internal string LastName = "";
        internal bool LastIsHost;
        internal string LastTool = "";
        internal int LastMeters = -1;
        internal int LastTheme = -1;
    }

    private sealed class SimpleLabelSlot
    {
        internal GameObject Root = null!;
        internal Transform Tr = null!;
        internal TextMesh Label = null!;
        internal MeshRenderer? Mr;
        internal string LastText = "";
        internal int LastMeters = -1;
        internal bool LastFlag;
    }

    private sealed class ChamBackup(
        byte smallId, Component avatar, Renderer renderer, Material[] originalMaterials,
        SkinnedMeshRenderer? skinned, bool origUpdateWhenOffscreen)
    {
        internal byte SmallId { get; } = smallId;
        internal Component Avatar { get; } = avatar;
        internal Renderer Renderer { get; } = renderer;
        internal Material[] OriginalMaterials { get; } = originalMaterials;
        internal SkinnedMeshRenderer? Skinned { get; } = skinned;
        internal bool OrigUpdateWhenOffscreen { get; } = origUpdateWhenOffscreen;
    }

    private sealed class TrackedAvatarEntry(Component avatar, Renderer[] renderers, float nextRescanAt)
    {
        internal Component Avatar { get; } = avatar;
        internal Renderer[] Renderers { get; set; } = renderers;
        internal float NextRescanAt { get; set; } = nextRescanAt;
    }

    private readonly List<FusionTools.EspPlayerSnapshot> snapshots = new(MaxPlayerSlots);
    private readonly List<Object> assets = new();
    private readonly Vector3?[] jointPositions = new Vector3?[EspMath.JointCount];
    private readonly PlayerLabelSlot?[] playerLabels = new PlayerLabelSlot?[MaxPlayerSlots];
    private readonly List<SimpleLabelSlot> npcLabels = new(MaxWorldTags);
    private readonly List<SimpleLabelSlot> weaponLabels = new(MaxWorldTags);
    private readonly SimpleLabelSlot?[] waypointLabels = new SimpleLabelSlot?[MaxWaypoints];
    private readonly List<FusionDefense.SharedWaypoint> waypointBuffer = new(MaxWaypoints);

    private readonly Dictionary<byte, TrackedAvatarEntry> trackedAvatars = new();
    private readonly Dictionary<int, ChamBackup> chamBackups = new();
    private readonly Dictionary<int, Il2CppReferenceArray<Material>> playerMatArrays = new();
    private readonly Dictionary<int, Il2CppReferenceArray<Material>> hostMatArrays = new();
    private readonly HashSet<byte> seenChamPlayers = new();
    private readonly List<byte> staleAvatarPlayers = new();
    private readonly List<int> staleBackupKeys = new();

    private readonly List<(Component Comp, string Name, float DistSq)> scanTemp = new(32);
    private readonly List<(Component Npc, string Name)> activeNpcs = new(MaxWorldTags);
    private readonly List<(Component Gun, string Name)> activeWeapons = new(MaxWorldTags);

    private GameObject? rootObj;
    private GameObject? playerLabelsRoot;
    private GameObject? npcLabelsRoot;
    private GameObject? weaponLabelsRoot;
    private GameObject? waypointLabelsRoot;
    private BatchMesh? batchMesh;
    private Texture2D? whiteTex;
    private Shader? overlayShader;
    private Material? batchMat, chamPlayerMat, chamHostMat, textOverlayMat;

    private bool coreBuilt, coreInitFailed, loggedFirstActive, loggedFirstChams, chamsApplied, triedTextShaderUpgrade;
    private float nextSlowRefresh, nextNpcScan, nextWeaponScan;
    private float smoothedFps = 90f, nextStatsUpdate;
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

    // FIX: outer safety net. An uncaught exception in Update tick kills the render
    // loop permanently on Quest — better to hide & recover.
    internal void Update(bool allowed)
    {
        try { UpdateInternal(allowed); }
        catch (Exception ex)
        {
            log.Warning("Avelis ESP outer update error: " + ex.GetBaseException().Message);
            try { HideWorldVisuals(); } catch { }
            try { if (chamsApplied) RestoreAllChams(); } catch { }
        }
    }

    private void UpdateInternal(bool allowed)
    {
        var head = player.Head;
        if (!GameApi.Alive(head))
        {
            HideAllVisuals(hideHud: true);
            if (chamsApplied) RestoreAllChams();
            return;
        }

        UpdateStatsOverlay(head!);
        UpdateAlertBanner(head!);

        var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
        if (themeIdx != appliedTheme)
        {
            appliedTheme = themeIdx;
            ApplyThemeColors(ThemeColors[themeIdx]);
        }

        var wantWaypoints = allowed && settings.ShowSquadWaypoints.On && fusion.IsNetworked() && fusion.Defense != null && fusion.Defense.HasAnyWaypoint;
        var wantNpcs = allowed && settings.EspNpcs.On;
        var wantWeapons = allowed && settings.EspWeapons.On;
        var wantPlayerEsp = allowed && settings.EspEnabled.On && fusion.IsNetworked();

        if (!wantWaypoints && !wantNpcs && !wantWeapons && !wantPlayerEsp)
        {
            HideWorldVisuals();
            if (chamsApplied) RestoreAllChams();
            return;
        }

        if (!coreBuilt)
        {
            if (coreInitFailed) return;
            BuildCore();
            if (!coreBuilt || batchMesh == null) return;
        }
        else
        {
            EnsureOverlayAssetsAlive(themeIdx);
        }

        batchMesh!.BeginFrame();
        var camPos = head!.position;
        var camFwd = head.forward;
        if (!EspMath.IsFinite(camPos))
        {
            HideWorldVisuals();
            if (chamsApplied) RestoreAllChams();
            return;
        }

        try
        {
            if (wantPlayerEsp) RenderPlayerEsp(camPos, camFwd, themeIdx);
            else { HidePlayerLabels(); if (chamsApplied) RestoreAllChams(); }

            if (wantWaypoints) RenderWaypoints(camPos, camFwd); else HideSimpleLabels(waypointLabels);
            if (wantNpcs) RenderNpcs(camPos, camFwd); else HideSimpleLabels(npcLabels);
            if (wantWeapons) RenderWeapons(camPos, camFwd, wantPlayerEsp); else HideSimpleLabels(weaponLabels);

            batchMesh.Flush(camPos);
        }
        catch (Exception ex)
        {
            log.Warning("Avelis ESP update recovered after error: " + ex.GetBaseException().Message);
            HideWorldVisuals();
            RestoreAllChams();
        }
    }

    private void RenderPlayerEsp(Vector3 camPos, Vector3 camFwd, int themeIdx)
    {
        var now = Time.unscaledTime;
        var doSlow = now >= nextSlowRefresh;
        if (doSlow) nextSlowRefresh = now + SlowRefreshInterval;

        fusion.FillEspSnapshots(snapshots, doSlow);

        var maxRange = settings.EspRange.Value;
        var maxRangeSq = maxRange * maxRange;

        if (settings.EspChams.On)
        {
            if (doSlow || !chamsApplied) SyncChams(maxRangeSq, camPos, now);
        }
        else if (chamsApplied)
        {
            RestoreAllChams();
        }

        var showBoxes = settings.EspBoxes.On;
        var cornersOnly = settings.EspCornerBoxes.On;
        var showSkeleton = settings.EspSkeleton.On;
        var showTracers = settings.EspTracers.On;
        var showNames = settings.EspNames.On;
        var showHealth = settings.EspHealth.On;
        var showToolsDist = settings.EspToolsDistance.On;

        var themeCol = ThemeColors[themeIdx];
        var theme32 = EspMath.ToColor32(themeCol);
        var host32 = EspMath.ToColor32(HostGold);
        var fillTheme32 = EspMath.WithAlpha(themeCol, 34);
        var fillHost32 = EspMath.WithAlpha(HostGold, 40);
        var tracerOrigin = camPos - (player.Head!.up * 0.24f) + (camFwd * 0.22f);

        var used = 0;

        for (var i = 0; i < snapshots.Count && used < MaxPlayerSlots; i++)
        {
            var snap = snapshots[i];
            if (!GameApi.Alive(snap.Head)) continue;

            var headPos = snap.Head!.position;
            if (!EspMath.IsFinite(headPos)) continue;

            var delta = headPos - camPos;
            var distSq = delta.sqrMagnitude;
            if (!float.IsFinite(distSq) || distSq > maxRangeSq || distSq < 0.25f) continue;

            var dist = MathF.Sqrt(distSq);
            EspMath.ComputeUprightBillboardBasis(camPos, camFwd, headPos, out var right, out var up, out var towardCam);

            // FIX: snap.Bones can be null for a just-joined player.
            if (snap.Bones == null) continue;

            var hasSkeleton = EspMath.ResolveSkeletonJoints(
                snap.Bones, snap.Head, snap.AvatarHeight, jointPositions, out var hasRealBodyBones);
            if (!hasSkeleton) continue;

            EspMath.ComputeJointAlignedBox(
                headPos, snap.AvatarHeight, right, up, jointPositions, hasRealBodyBones,
                out var boxCenter, out var boxW, out var boxH);

            var halfW = boxW * 0.5f;
            var halfH = boxH * 0.5f;
            var accent32 = snap.IsHost ? host32 : theme32;
            var fill32 = snap.IsHost ? fillHost32 : fillTheme32;
            var stroke = Math.Clamp(dist * 0.0022f, 0.0055f, 0.042f);
            var outlinePad = stroke * 0.95f;

            if (showTracers)
            {
                var tracerW = Math.Clamp(dist * 0.0008f, 0.0025f, 0.012f);
                var tracerCol = EspMath.WithAlpha(snap.IsHost ? HostGold : themeCol, 200);
                batchMesh!.AddSegment(tracerOrigin, boxCenter, camPos, tracerW, tracerCol, tracerW * 0.8f, OutlineDark);
            }

            if (showBoxes)
            {
                batchMesh!.AddFillRect(boxCenter, right, up, boxW, boxH, fill32);
                if (cornersOnly)
                {
                    var cLenW = boxW * 0.27f;
                    var cLenH = boxH * 0.23f;
                    var topY = up * halfH;
                    var botY = -topY;
                    var leftX = -right * halfW;
                    var rightX = right * halfW;
                    var offX = right * (cLenW * 0.5f);
                    var offY = up * (cLenH * 0.5f);

                    batchMesh.AddOutlinedRect(boxCenter + leftX + offX + topY, right, up, cLenW, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + leftX + topY - offY, right, up, stroke, cLenH, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + rightX - offX + topY, right, up, cLenW, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + rightX + topY - offY, right, up, stroke, cLenH, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + leftX + offX + botY, right, up, cLenW, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + leftX + botY + offY, right, up, stroke, cLenH, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + rightX - offX + botY, right, up, cLenW, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + rightX + botY + offY, right, up, stroke, cLenH, outlinePad, accent32, OutlineDark);
                }
                else
                {
                    var topY = up * halfH;
                    var botY = -topY;
                    var leftX = -right * halfW;
                    var rightX = right * halfW;

                    batchMesh.AddOutlinedRect(boxCenter + topY, right, up, boxW + stroke, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + botY, right, up, boxW + stroke, stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + leftX, right, up, stroke, boxH + stroke, outlinePad, accent32, OutlineDark);
                    batchMesh.AddOutlinedRect(boxCenter + rightX, right, up, stroke, boxH + stroke, outlinePad, accent32, OutlineDark);
                }
            }

            if (showHealth)
            {
                var barW = Math.Clamp(dist * 0.0032f, 0.008f, 0.056f);
                var barX = -halfW - barW * 1.75f - stroke;
                var ratio = snap.MaxHealth > 0.01f ? Math.Clamp(snap.Health / snap.MaxHealth, 0f, 1f) : 1f;
                var barCenterX = boxCenter + right * barX;

                batchMesh!.AddShadowRect(barCenterX, right, up, barW + outlinePad * 1.4f, boxH + outlinePad * 1.4f, HpBackColor);

                var fillH = MathF.Max(0.01f, boxH * ratio);
                var fillCenter = barCenterX + up * (-halfH + fillH * 0.5f);
                batchMesh.AddAccentRect(fillCenter, right, up, barW, fillH, EspMath.HealthColor32(ratio));
            }

            if (showSkeleton)
            {
                var boneW = Math.Clamp(dist * 0.0023f, 0.0055f, 0.034f);
                var boneOutline = boneW * 0.85f;
                var h = Math.Clamp(snap.AvatarHeight, 0.45f, 4.0f);
                var maxSegSq = MathF.Max(16f, h * h * 2.25f);

                for (var s = 0; s < EspMath.BoneSegmentCount; s++)
                {
                    var (idxA, idxB, fallbackA) = EspMath.BoneConnections[s];
                    var optA = jointPositions[idxA];
                    if (!optA.HasValue && fallbackA >= 0) optA = jointPositions[fallbackA];
                    var optB = jointPositions[idxB];
                    if (!optA.HasValue || !optB.HasValue) continue;

                    var pA = optA.Value;
                    var pB = optB.Value;
                    var segSq = (pB - pA).sqrMagnitude;
                    if (!float.IsFinite(segSq) || segSq < 1e-5f || segSq > maxSegSq) continue;

                    batchMesh!.AddSegment(pA, pB, camPos, boneW, accent32, boneOutline, OutlineDark);
                }

                if (jointPositions[4] is { } headJointPos)
                {
                    var headRadius = Math.Clamp(dist * 0.006f, 0.016f, 0.095f);
                    batchMesh!.AddDiamond(headJointPos, right, up, headRadius, accent32, boneOutline * 0.65f, OutlineDark);
                }
            }

            if (showNames || showToolsDist)
            {
                var labelSlot = GetOrCreatePlayerLabel(used);
                if (labelSlot.Root != null)
                {
                    if (!labelSlot.Root.activeSelf) labelSlot.Root.SetActive(true);

                    var textScale = Math.Clamp(dist * 0.24f, 0.65f, 6.8f);
                    var textPad = Math.Clamp(dist * 0.015f, 0.045f, 0.36f);
                    var rot = Quaternion.LookRotation(-towardCam, up);

                    labelSlot.Tr.SetPositionAndRotation(boxCenter, rot);
                    labelSlot.Tr.localScale = Vector3.one * textScale;

                    var localTopY = (halfH + textPad) / textScale;

                    if (labelSlot.NameText.gameObject.activeSelf != showNames)
                        labelSlot.NameText.gameObject.SetActive(showNames);
                    if (showNames)
                    {
                        labelSlot.NameText.transform.localPosition = new Vector3(0f, localTopY, 0f);
                        var safeName = snap.Name ?? "";
                        if (labelSlot.LastSmallId != snap.SmallId || labelSlot.LastName != safeName || labelSlot.LastIsHost != snap.IsHost)
                        {
                            labelSlot.LastName = safeName;
                            labelSlot.LastIsHost = snap.IsHost;
                            labelSlot.NameText.text = snap.IsHost ? $"[HOST] {safeName}" : safeName;
                            labelSlot.NameText.color = snap.IsHost ? HostGold : Color.white;
                            SyncTextMaterial(labelSlot.NameText, labelSlot.NameMr);
                        }
                    }

                    if (labelSlot.InfoText.gameObject.activeSelf != showToolsDist)
                        labelSlot.InfoText.gameObject.SetActive(showToolsDist);
                    if (showToolsDist)
                    {
                        labelSlot.InfoText.transform.localPosition = new Vector3(0f, -localTopY, 0f);
                        var meters = Mathf.RoundToInt(dist);
                        var tool = snap.HeldTool ?? "";
                        if (labelSlot.LastSmallId != snap.SmallId || labelSlot.LastMeters != meters || labelSlot.LastTool != tool || labelSlot.LastTheme != themeIdx)
                        {
                            labelSlot.LastMeters = meters;
                            labelSlot.LastTool = tool;
                            labelSlot.InfoText.text = string.IsNullOrEmpty(tool)
                                ? EspMath.FormatMeters(meters)
                                : $"{tool} · {EspMath.FormatMeters(meters)}";
                            labelSlot.InfoText.color = string.IsNullOrEmpty(tool) ? SubInfoColor : themeCol;
                            SyncTextMaterial(labelSlot.InfoText, labelSlot.InfoMr);
                        }
                    }

                    labelSlot.LastSmallId = snap.SmallId;
                    labelSlot.LastTheme = themeIdx;
                }
            }
            // FIX: guard activeSelf with Alive — TextMesh gets pooled-destroyed on scene swaps
            else if (playerLabels[used] is { } existingSlot && GameApi.Alive(existingSlot.Root) && existingSlot.Root.activeSelf)
            {
                existingSlot.Root.SetActive(false);
            }

            used++;
        }

        // FIX: same alive guard for unused slots
        for (var i = used; i < MaxPlayerSlots; i++)
        {
            if (playerLabels[i] is { } unusedSlot && GameApi.Alive(unusedSlot.Root) && unusedSlot.Root.activeSelf)
                unusedSlot.Root.SetActive(false);
        }

        if (!loggedFirstActive && used > 0)
        {
            loggedFirstActive = true;
            loggedFirstChams = chamsApplied;
            log.Msg($"Avelis ESP: active frame rendered ({used} player(s), chams={chamsApplied}).");
        }
        else if (!loggedFirstChams && chamsApplied)
        {
            loggedFirstChams = true;
            log.Msg("Avelis ESP: chams material applied.");
        }
    }

    private void RenderWaypoints(Vector3 camPos, Vector3 camFwd)
    {
        var def = fusion.Defense;
        if (def == null) { HideSimpleLabels(waypointLabels); return; }

        def.CopyWaypoints(waypointBuffer);
        if (waypointBuffer.Count == 0) { HideSimpleLabels(waypointLabels); return; }

        var count = Math.Min(waypointBuffer.Count, MaxWaypoints);
        for (var i = 0; i < count; i++)
        {
            var wp = waypointBuffer[i];
            var pos = wp.Position;
            if (!EspMath.IsFinite(pos)) continue;

            var delta = pos - camPos;
            var dist = delta.magnitude;
            var isSelf = wp.OwnerSmallId == 255;

            var beamColor = isSelf ? new Color32(62, 245, 148, 138) : new Color32(52, 224, 255, 138);
            var markerColor = isSelf ? new Color32(115, 255, 184, 245) : new Color32(115, 235, 255, 245);
            var beamW = Math.Clamp(dist * 0.0036f, 0.025f, 0.20f);

            EspMath.ComputeUprightBillboardBasis(camPos, camFwd, pos, out var right, out var up, out var towardCam);
            batchMesh!.AddSegment(pos, pos + up * 13f, camPos, beamW, beamColor);
            var markerRadius = Math.Clamp(dist * 0.015f, 0.16f, 0.72f);
            batchMesh.AddDiamond(pos + up * 0.25f, right, up, markerRadius, markerColor, markerRadius * 0.22f, OutlineDark);

            var slot = GetOrCreateWaypointLabel(i);
            if (slot.Root != null && !slot.Root.activeSelf) slot.Root.SetActive(true);
            if (slot.Root == null) continue;

            var scale = Math.Clamp(dist * 0.26f, 0.7f, 6.8f);
            var labelY = Math.Clamp(dist * 0.04f, 0.85f, 2.8f);
            slot.Tr.SetPositionAndRotation(pos + up * labelY, Quaternion.LookRotation(-towardCam, up));
            slot.Tr.localScale = Vector3.one * scale;

            var meters = Mathf.RoundToInt(dist);
            if (slot.LastMeters != meters || slot.LastFlag != isSelf || !string.Equals(slot.LastText, wp.Label, StringComparison.Ordinal))
            {
                slot.LastMeters = meters;
                slot.LastFlag = isSelf;
                slot.LastText = wp.Label ?? "";
                slot.Label.text = $"[WP] {wp.OwnerName} · {slot.LastText}\n{EspMath.FormatMeters(meters)}";
                slot.Label.color = isSelf ? new Color(.45f, 1.0f, .72f, .98f) : new Color(.45f, .92f, 1.0f, .98f);
                SyncTextMaterial(slot.Label, slot.Mr);
            }
        }

        for (var i = count; i < MaxWaypoints; i++)
            if (waypointLabels[i] is { } unusedWp && GameApi.Alive(unusedWp.Root) && unusedWp.Root.activeSelf)
                unusedWp.Root.SetActive(false);
    }

    private void RenderNpcs(Vector3 camPos, Vector3 camFwd)
    {
        if (Time.unscaledTime >= nextNpcScan)
        {
            nextNpcScan = Time.unscaledTime + WorldScanInterval;
            ScanNpcs(camPos);
        }

        var maxRange = settings.EspRange.Value;
        var maxRangeSq = maxRange * maxRange;
        var used = 0;

        for (var i = 0; i < activeNpcs.Count && used < MaxWorldTags; i++)
        {
            var (npc, name) = activeNpcs[i];
            if (!GameApi.Alive(npc) || !npc.gameObject.activeInHierarchy) continue;

            var pos = npc.transform.position;
            if (!EspMath.IsFinite(pos)) continue;

            var distSq = (pos - camPos).sqrMagnitude;
            if (!float.IsFinite(distSq) || distSq > maxRangeSq || distSq < 0.25f) continue;

            var dist = MathF.Sqrt(distSq);
            EspMath.ComputeUprightBillboardBasis(camPos, camFwd, pos, out var right, out var up, out var towardCam);

            var center = pos + up * 0.9f;
            var pipRadius = Math.Clamp(dist * 0.011f, 0.08f, 0.42f);
            batchMesh!.AddFillDiamond(center, right, up, pipRadius, new Color32(255, 108, 76, 48));
            batchMesh.AddDiamond(center, right, up, pipRadius * 0.55f, EspMath.ToColor32(NpcAccentColor), pipRadius * 0.18f, OutlineDark);

            var slot = GetOrCreateSimpleLabel(npcLabels, ref npcLabelsRoot, "Avelis_NpcLabels", "NpcTag_", used);
            if (slot.Root == null) continue;
            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            slot.Tr.SetPositionAndRotation(pos + up * 1.45f, Quaternion.LookRotation(-towardCam, up));
            slot.Tr.localScale = Vector3.one * Math.Clamp(dist * 0.20f, 0.55f, 4.6f);

            var meters = Mathf.RoundToInt(dist);
            if (slot.LastMeters != meters || !string.Equals(slot.LastText, name, StringComparison.Ordinal))
            {
                slot.LastMeters = meters;
                slot.LastText = name;
                slot.Label.text = $"{name} [{EspMath.FormatMeters(meters)}]";
                slot.Label.color = NpcAccentColor;
                SyncTextMaterial(slot.Label, slot.Mr);
            }
            used++;
        }

        for (var i = used; i < npcLabels.Count; i++)
            if (GameApi.Alive(npcLabels[i].Root) && npcLabels[i].Root.activeSelf)
                npcLabels[i].Root.SetActive(false);
    }

    private void RenderWeapons(Vector3 camPos, Vector3 camFwd, bool haveSnapshots)
    {
        if (Time.unscaledTime >= nextWeaponScan)
        {
            nextWeaponScan = Time.unscaledTime + WorldScanInterval;
            ScanWeapons(camPos, haveSnapshots);
        }

        var maxRange = settings.EspRange.Value;
        var maxRangeSq = maxRange * maxRange;
        var used = 0;

        for (var i = 0; i < activeWeapons.Count && used < MaxWorldTags; i++)
        {
            var (gun, name) = activeWeapons[i];
            if (!GameApi.Alive(gun) || !gun.gameObject.activeInHierarchy) continue;

            var pos = gun.transform.position;
            if (!EspMath.IsFinite(pos)) continue;

            var distSq = (pos - camPos).sqrMagnitude;
            if (!float.IsFinite(distSq) || distSq > maxRangeSq || distSq < 0.15f) continue;

            var dist = MathF.Sqrt(distSq);
            EspMath.ComputeUprightBillboardBasis(camPos, camFwd, pos, out var right, out var up, out var towardCam);

            var pipRadius = Math.Clamp(dist * 0.008f, 0.045f, 0.28f);
            batchMesh!.AddDiamond(pos, right, up, pipRadius, EspMath.ToColor32(WeaponAccentColor), pipRadius * 0.22f, OutlineDark);

            var slot = GetOrCreateSimpleLabel(weaponLabels, ref weaponLabelsRoot, "Avelis_WeaponLabels", "WpnTag_", used);
            if (slot.Root == null) continue;
            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            slot.Tr.SetPositionAndRotation(pos + up * 0.24f, Quaternion.LookRotation(-towardCam, up));
            slot.Tr.localScale = Vector3.one * Math.Clamp(dist * 0.17f, 0.48f, 3.8f);

            var meters = Mathf.RoundToInt(dist);
            if (slot.LastMeters != meters || !string.Equals(slot.LastText, name, StringComparison.Ordinal))
            {
                slot.LastMeters = meters;
                slot.LastText = name;
                slot.Label.text = $"{name} [{EspMath.FormatMeters(meters)}]";
                slot.Label.color = WeaponAccentColor;
                SyncTextMaterial(slot.Label, slot.Mr);
            }
            used++;
        }

        for (var i = used; i < weaponLabels.Count; i++)
            if (GameApi.Alive(weaponLabels[i].Root) && weaponLabels[i].Root.activeSelf)
                weaponLabels[i].Root.SetActive(false);
    }

    private void ScanNpcs(Vector3 camPos)
    {
        activeNpcs.Clear();
        scanTemp.Clear();
        try
        {
            var puppetType = GameApi.Marrow("PuppetMasta.PuppetMaster");
            if (puppetType == null) return;
            var nativeType = Il2CppInterop.Runtime.Il2CppType.From(puppetType);
            var found = Object.FindObjectsOfType(nativeType);
            if (found == null) return;

            for (var i = 0; i < found.Length; i++)
            {
                var rawObj = found[i];
                if (rawObj == null) continue;
                var comp = rawObj.TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy || player.PartOfRig(comp.transform)) continue;
                var pos = comp.transform.position;
                if (!EspMath.IsFinite(pos)) continue;
                var d2 = (pos - camPos).sqrMagnitude;
                var name = comp.gameObject.name.Replace("(Clone)", "", StringComparison.OrdinalIgnoreCase).Trim();
                scanTemp.Add((comp, name, d2));
            }

            scanTemp.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
            var take = Math.Min(scanTemp.Count, MaxWorldTags);
            for (var i = 0; i < take; i++)
                activeNpcs.Add((scanTemp[i].Comp, scanTemp[i].Name));
        }
        catch { }
    }

    private void ScanWeapons(Vector3 camPos, bool haveSnapshots)
    {
        activeWeapons.Clear();
        scanTemp.Clear();
        try
        {
            var gunType = GameApi.Marrow("Gun");
            if (gunType == null) return;
            var nativeType = Il2CppInterop.Runtime.Il2CppType.From(gunType);
            var found = Object.FindObjectsOfType(nativeType);
            if (found == null) return;

            var heldL = player.HeldLeft;
            var heldR = player.HeldRight;

            for (var i = 0; i < found.Length; i++)
            {
                var rawObj = found[i];
                if (rawObj == null) continue;
                var comp = rawObj.TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy) continue;
                if (comp.gameObject == heldL || comp.gameObject == heldR) continue;
                var tr = comp.transform;
                if (player.PartOfRig(tr)) continue;
                if (haveSnapshots && IsPartOfRemoteRig(tr)) continue;

                var pos = tr.position;
                if (!EspMath.IsFinite(pos)) continue;
                var d2 = (pos - camPos).sqrMagnitude;
                var name = comp.gameObject.name.Replace("(Clone)", "", StringComparison.OrdinalIgnoreCase).Trim();
                scanTemp.Add((comp, name, d2));
            }

            scanTemp.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
            var take = Math.Min(scanTemp.Count, MaxWorldTags);
            for (var i = 0; i < take; i++)
                activeWeapons.Add((scanTemp[i].Comp, scanTemp[i].Name));
        }
        catch { }
    }

    private bool IsPartOfRemoteRig(Transform tr)
    {
        for (var i = 0; i < snapshots.Count; i++)
        {
            var rm = snapshots[i].RigManager;
            if (GameApi.Alive(rm) && tr.IsChildOf(rm!.transform))
                return true;
        }
        return false;
    }

    private void SyncChams(float maxRangeSq, Vector3 camPos, float now)
    {
        var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
        EnsureOverlayAssetsAlive(themeIdx);
        if (!GameApi.Alive(chamPlayerMat) || !GameApi.Alive(chamHostMat))
        {
            chamsApplied = false;
            return;
        }

        seenChamPlayers.Clear();
        var anyActive = false;

        for (var i = 0; i < snapshots.Count; i++)
        {
            var snap = snapshots[i];
            if (snap.IsLoading || !GameApi.Alive(snap.Head)) continue;
            var distSq = (snap.Head!.position - camPos).sqrMagnitude;
            if (!float.IsFinite(distSq) || distSq > maxRangeSq || distSq < 0.25f) continue;

            Component? targetRoot = GameApi.Alive(snap.Avatar) ? (Component)snap.Avatar! : snap.RigManager;
            if (!GameApi.Alive(targetRoot) || !targetRoot!.gameObject.activeInHierarchy) continue;

            var idKey = snap.SmallId;
            seenChamPlayers.Add(idKey);

            if (!trackedAvatars.TryGetValue(idKey, out var entry)
                || !GameApi.Alive(entry.Avatar)
                || entry.Avatar != targetRoot
                || entry.Renderers.Length == 0
                || now >= entry.NextRescanAt)
            {
                if (entry != null && (!GameApi.Alive(entry.Avatar) || entry.Avatar != targetRoot))
                    RestorePlayerChams(idKey);

                var renderers = CollectAvatarRenderers(targetRoot!);
                entry = new TrackedAvatarEntry(targetRoot!, renderers, now + 1.5f);
                trackedAvatars[idKey] = entry;
            }

            var targetMat = snap.IsHost ? chamHostMat! : chamPlayerMat!;
            var matCache = snap.IsHost ? hostMatArrays : playerMatArrays;

            for (var rIdx = 0; rIdx < entry.Renderers.Length; rIdx++)
            {
                var r = entry.Renderers[rIdx];
                if (!GameApi.Alive(r)) continue;

                try
                {
                    if (!r.enabled || !r.gameObject.activeInHierarchy) continue;

                    if (r.TryCast<SkinnedMeshRenderer>() is { } smr && !smr.updateWhenOffscreen)
                    {
                        if (!chamBackups.ContainsKey(r.GetInstanceID()))
                            BackupRenderer(idKey, targetRoot!, r, smr);
                        smr.updateWhenOffscreen = true;
                    }

                    var first = r.sharedMaterial;
                    if (first == targetMat)
                    {
                        var curArr = r.sharedMaterials;
                        if (curArr == null || curArr.Length <= 1)
                        {
                            anyActive = true;
                            continue;
                        }
                        var allMatch = true;
                        for (var m = 1; m < curArr.Length; m++)
                            if (curArr[m] != targetMat) { allMatch = false; break; }
                        if (allMatch) { anyActive = true; continue; }
                    }

                    var current = r.sharedMaterials;
                    if (current == null || current.Length == 0) continue;

                    var rId = r.GetInstanceID();
                    if (!chamBackups.ContainsKey(rId))
                    {
                        var orig = new Material[current.Length];
                        for (var m = 0; m < current.Length; m++) orig[m] = current[m];
                        var sk = r.TryCast<SkinnedMeshRenderer>();
                        var origOff = sk != null && sk.updateWhenOffscreen;
                        if (sk != null) sk.updateWhenOffscreen = true;
                        chamBackups[rId] = new ChamBackup(idKey, targetRoot!, r, orig, sk, origOff);
                    }

                    if (!matCache.TryGetValue(current.Length, out var swapped))
                    {
                        swapped = new Il2CppReferenceArray<Material>(current.Length);
                        for (var m = 0; m < current.Length; m++) swapped[m] = targetMat;
                        matCache[current.Length] = swapped;
                    }

                    r.sharedMaterials = swapped;
                    anyActive = true;
                }
                catch { }
            }
        }

        chamsApplied = anyActive;

        if (trackedAvatars.Count > seenChamPlayers.Count)
        {
            staleAvatarPlayers.Clear();
            foreach (var key in trackedAvatars.Keys)
                if (!seenChamPlayers.Contains(key))
                    staleAvatarPlayers.Add(key);

            for (var i = 0; i < staleAvatarPlayers.Count; i++)
            {
                var p = staleAvatarPlayers[i];
                RestorePlayerChams(p);
                trackedAvatars.Remove(p);
            }
        }
    }

    private void BackupRenderer(byte smallId, Component avatar, Renderer r, SkinnedMeshRenderer? smr)
    {
        var current = r.sharedMaterials;
        if (current == null || current.Length == 0) return;
        var orig = new Material[current.Length];
        for (var m = 0; m < current.Length; m++) orig[m] = current[m];
        chamBackups[r.GetInstanceID()] = new ChamBackup(smallId, avatar, r, orig, smr, smr != null && smr.updateWhenOffscreen);
    }

    private static Renderer[] CollectAvatarRenderers(Component root)
    {
        var list = new List<Renderer>(16);
        try
        {
            var skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skinned != null)
                for (var i = 0; i < skinned.Count; i++)
                    if (IsValidChamRenderer(skinned[i])) list.Add(skinned[i]);

            var statics = root.GetComponentsInChildren<MeshRenderer>(true);
            if (statics != null)
                for (var i = 0; i < statics.Count; i++)
                    if (IsValidChamRenderer(statics[i])) list.Add(statics[i]);
        }
        catch { }
        return list.ToArray();
    }

    private static bool IsValidChamRenderer(Renderer? r)
    {
        if (!GameApi.Alive(r)) return false;
        try
        {
            if (r!.shadowCastingMode == ShadowCastingMode.ShadowsOnly) return false;
            if (r.gameObject.layer == 5) return false;
            if (r.GetComponent<TextMesh>() != null) return false;
            if (r.TryCast<TrailRenderer>() != null || r.TryCast<LineRenderer>() != null || r.TryCast<SpriteRenderer>() != null)
                return false;
            return true;
        }
        catch { return false; }
    }

    private void RestorePlayerChams(byte smallId)
    {
        staleBackupKeys.Clear();
        foreach (var pair in chamBackups)
        {
            var b = pair.Value;
            if (b.SmallId != smallId) continue;
            staleBackupKeys.Add(pair.Key);
            RestoreSingleBackup(b);
        }
        for (var i = 0; i < staleBackupKeys.Count; i++)
            chamBackups.Remove(staleBackupKeys[i]);
    }

    internal void RestoreAllChams()
    {
        chamsApplied = false;
        foreach (var pair in chamBackups)
            RestoreSingleBackup(pair.Value);
        chamBackups.Clear();
        trackedAvatars.Clear();
    }

    private static void RestoreSingleBackup(ChamBackup backup)
    {
        if (!GameApi.Alive(backup.Renderer)) return;
        try
        {
            if (backup.Skinned != null && GameApi.Alive(backup.Skinned))
                backup.Skinned.updateWhenOffscreen = backup.OrigUpdateWhenOffscreen;

            var orig = backup.OriginalMaterials;
            if (orig.Length == 0) return;
            var arr = new Il2CppReferenceArray<Material>(orig.Length);
            for (var m = 0; m < orig.Length; m++)
            {
                if (!GameApi.Alive(orig[m])) return;
                arr[m] = orig[m];
            }
            backup.Renderer.sharedMaterials = arr;
        }
        catch { }
    }

    private void BuildCore()
    {
        try
        {
            whiteTex = BuildWhiteTexture();
            var (shader, shaderKind) = ResolveOverlayShader();
            if (shader == null)
            {
                coreInitFailed = true;
                log.Warning("Avelis ESP: no compatible Quest overlay shader found.");
                return;
            }
            overlayShader = shader;

            rootObj = new GameObject("Avelis Hub BL · Visuals ESP");
            Object.DontDestroyOnLoad(rootObj);
            assets.Add(rootObj);

            batchMat = MakeOverlayMaterial(shader, Color.white, 4500);
            batchMesh = new BatchMesh(rootObj.transform, batchMat, assets);

            var initTheme = ThemeColors[Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1)];
            chamPlayerMat = MakeOverlayMaterial(shader, new Color(initTheme.r, initTheme.g, initTheme.b, 0.78f), 4150);
            chamHostMat = MakeOverlayMaterial(shader, new Color(HostGold.r, HostGold.g, HostGold.b, 0.86f), 4150);

            coreBuilt = true;
            log.Msg($"Avelis ESP: initialized batched VR renderer (shader={shader.name} [{shaderKind}]).");
        }
        catch (Exception ex)
        {
            coreInitFailed = true;
            coreBuilt = false;
            log.Warning("Avelis ESP init failed: " + ex.GetBaseException().Message);
        }
    }

    private PlayerLabelSlot GetOrCreatePlayerLabel(int index)
    {
        if (playerLabelsRoot == null && rootObj != null)
        {
            playerLabelsRoot = new GameObject("Avelis_PlayerLabels");
            playerLabelsRoot.transform.SetParent(rootObj.transform, false);
        }

        if (playerLabels[index] is { } existing)
            return existing;

        var go = new GameObject($"PlayerLabel_{index}");
        if (playerLabelsRoot != null) go.transform.SetParent(playerLabelsRoot.transform, false);
        go.SetActive(false);

        var nameTm = MakeWorldText(go.transform, "Name", TextAnchor.LowerCenter, 36, 4520, out var nameMr);
        var infoTm = MakeWorldText(go.transform, "Info", TextAnchor.UpperCenter, 30, 4520, out var infoMr);

        var created = new PlayerLabelSlot
        {
            Root = go,
            Tr = go.transform,
            NameText = nameTm,
            NameMr = nameMr,
            InfoText = infoTm,
            InfoMr = infoMr
        };
        playerLabels[index] = created;
        return created;
    }

    private SimpleLabelSlot GetOrCreateWaypointLabel(int index)
    {
        if (waypointLabelsRoot == null && rootObj != null)
        {
            waypointLabelsRoot = new GameObject("Avelis_WaypointLabels");
            waypointLabelsRoot.transform.SetParent(rootObj.transform, false);
        }

        if (waypointLabels[index] is { } existing)
            return existing;

        var go = new GameObject($"WaypointLabel_{index}");
        if (waypointLabelsRoot != null) go.transform.SetParent(waypointLabelsRoot.transform, false);
        go.SetActive(false);
        var tm = MakeWorldText(go.transform, "Text", TextAnchor.LowerCenter, 34, 4520, out var mr);
        var created = new SimpleLabelSlot { Root = go, Tr = go.transform, Label = tm, Mr = mr };
        waypointLabels[index] = created;
        return created;
    }

    private SimpleLabelSlot GetOrCreateSimpleLabel(
        List<SimpleLabelSlot> list,
        ref GameObject? groupRoot,
        string groupName,
        string prefix,
        int index)
    {
        if (groupRoot == null && rootObj != null)
        {
            groupRoot = new GameObject(groupName);
            groupRoot.transform.SetParent(rootObj.transform, false);
        }

        while (list.Count <= index)
        {
            var go = new GameObject($"{prefix}{list.Count}");
            if (groupRoot != null) go.transform.SetParent(groupRoot.transform, false);
            var tm = MakeWorldText(go.transform, "Text", TextAnchor.MiddleCenter, 32, 4520, out var mr);
            list.Add(new SimpleLabelSlot { Root = go, Tr = go.transform, Label = tm, Mr = mr });
        }
        return list[index];
    }

    private TextMesh MakeWorldText(Transform parent, string name, TextAnchor anchor, int fontSize, int queue, out MeshRenderer? mr)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var tm = go.AddComponent<TextMesh>();
        tm.fontSize = fontSize;
        tm.characterSize = BaseTextCharacterSize;
        tm.anchor = anchor;
        tm.alignment = TextAlignment.Center;
        tm.richText = false;
        tm.color = Color.white;

        mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            TryUpgradeShaderFromTextMesh(tm, mr);
            var shared = EnsureTextOverlayMaterial(tm, mr, queue);
            if (shared != null) mr.sharedMaterial = shared;
        }
        return tm;
    }

    private Material? EnsureTextOverlayMaterial(TextMesh tm, MeshRenderer mr, int queue = 4520)
    {
        if (GameApi.Alive(textOverlayMat))
            return textOverlayMat;

        try
        {
            var source = GameApi.Alive(tm.font) && GameApi.Alive(tm.font.material)
                ? tm.font.material
                : mr.sharedMaterial;
            if (!GameApi.Alive(source))
                return null;

            var mat = new Material(source);
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            mat.renderQueue = queue;
            if (mat.HasProperty("_ZTest"))
                mat.SetInt("_ZTest", (int)CompareFunction.Always);
            assets.Add(mat);
            textOverlayMat = mat;
            return mat;
        }
        catch { return null; }
    }

    private void SyncTextMaterial(TextMesh tm, MeshRenderer? mr)
    {
        if (!GameApi.Alive(mr)) return;
        var mat = EnsureTextOverlayMaterial(tm, mr!);
        if (!GameApi.Alive(mat)) return;

        try
        {
            if (GameApi.Alive(tm.font) && GameApi.Alive(tm.font.material))
            {
                var fontTex = tm.font.material.mainTexture;
                if (GameApi.Alive(fontTex) && mat!.mainTexture != fontTex)
                    mat.mainTexture = fontTex;
            }
            if (mr!.sharedMaterial != mat)
                mr.sharedMaterial = mat;
        }
        catch { }
    }

    private void EnsureOverlayAssetsAlive(int themeIdx)
    {
        if (!GameApi.Alive(whiteTex)) whiteTex = BuildWhiteTexture();
        if (!GameApi.Alive(overlayShader)) overlayShader = ResolveOverlayShader().Shader;
        if (!GameApi.Alive(overlayShader)) return;

        if (!GameApi.Alive(batchMat))
        {
            batchMat = MakeOverlayMaterial(overlayShader!, Color.white, 4500);
            if (batchMesh != null && GameApi.Alive(batchMesh.Renderer))
                batchMesh.Renderer.sharedMaterial = batchMat;
        }

        if (!GameApi.Alive(chamPlayerMat))
        {
            var theme = ThemeColors[Math.Clamp(themeIdx, 0, ThemeColors.Length - 1)];
            chamPlayerMat = MakeOverlayMaterial(overlayShader!, new Color(theme.r, theme.g, theme.b, 0.80f), 4150);
            playerMatArrays.Clear();
        }

        if (!GameApi.Alive(chamHostMat))
        {
            chamHostMat = MakeOverlayMaterial(overlayShader!, new Color(HostGold.r, HostGold.g, HostGold.b, 0.88f), 4150);
            hostMatArrays.Clear();
        }
    }

    private void TryUpgradeShaderFromTextMesh(TextMesh tm, MeshRenderer mr)
    {
        if (triedTextShaderUpgrade || !coreBuilt || overlayShader == null || IsTrueOverlayShader(overlayShader.name))
            return;
        triedTextShaderUpgrade = true;
        try
        {
            var candidate = mr.sharedMaterial != null ? mr.sharedMaterial.shader : null;
            if (!GameApi.Alive(candidate))
                candidate = tm.font != null && tm.font.material != null ? tm.font.material.shader : null;
            if (!GameApi.Alive(candidate) || !candidate!.isSupported || !IsTrueOverlayShader(candidate.name))
                return;

            overlayShader = candidate;
            var themeColor = ThemeColors[Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1)];

            batchMat = MakeOverlayMaterial(candidate, Color.white, 4500);
            if (batchMesh != null && GameApi.Alive(batchMesh.Renderer)) batchMesh.Renderer.sharedMaterial = batchMat;

            chamPlayerMat = MakeOverlayMaterial(candidate, new Color(themeColor.r, themeColor.g, themeColor.b, 0.80f), 4150);
            chamHostMat = MakeOverlayMaterial(candidate, new Color(HostGold.r, HostGold.g, HostGold.b, 0.88f), 4150);
            RestoreAllChams();
            playerMatArrays.Clear();
            hostMatArrays.Clear();
            log.Msg($"Avelis ESP: upgraded overlay shader to {candidate.name}.");
        }
        catch { }
    }

    private static bool IsTrueOverlayShader(string? shaderName) =>
        !string.IsNullOrEmpty(shaderName)
        && (shaderName.Contains("Universal Render Pipeline", StringComparison.OrdinalIgnoreCase)
            || shaderName.Contains("Sprites", StringComparison.OrdinalIgnoreCase)
            || shaderName.Contains("Unlit", StringComparison.OrdinalIgnoreCase)
            || shaderName.Contains("UI", StringComparison.OrdinalIgnoreCase)
            || shaderName.Contains("Text", StringComparison.OrdinalIgnoreCase));

    private void ApplyThemeColors(Color color)
    {
        SetMatColor(chamPlayerMat, new Color(color.r, color.g, color.b, 0.80f));
        SetMatColor(statsBorderMat, new Color(color.r, color.g, color.b, 0.45f));
    }

    private Material MakeOverlayMaterial(Shader shader, Color color, int queue)
    {
        var mat = new Material(shader);
        mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        assets.Add(mat);
        mat.renderQueue = queue;
        try
        {
            if (whiteTex != null)
            {
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", whiteTex);
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", whiteTex);
                mat.mainTexture = whiteTex;
            }
            if (mat.HasProperty("_ZTest")) mat.SetInt("_ZTest", (int)CompareFunction.Always);
            if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
            if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", (int)CullMode.Off);
            if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);

            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        }
        catch { }
        SetMatColor(mat, color);
        return mat;
    }

    private static void SetMatColor(Material? mat, Color color)
    {
        if (mat == null) return;
        try
        {
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        }
        catch { }
    }

    private Texture2D BuildWhiteTexture()
    {
        if (GameApi.Alive(whiteTex)) return whiteTex!;
        try
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false, false);
            tex.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            var pixels = new byte[4 * 4 * 4];
            Array.Fill(pixels, (byte)255);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
            tex.Apply(false, true);
            assets.Add(tex);
            return tex;
        }
        catch { return Texture2D.whiteTexture; }
    }

    private static (Shader? Shader, string Kind) ResolveOverlayShader()
    {
        var urpUnlit = FindShader("Universal Render Pipeline/Unlit");
        if (urpUnlit != null) return (urpUnlit, "URP-Unlit");

        var sprites = FindShader("Sprites/Default");
        if (sprites != null) return (sprites, "Sprites/Default");

        var unlitColor = FindShader("Unlit/Color");
        if (unlitColor != null) return (unlitColor, "Unlit/Color");

        var uiDefault = FindShader("UI/Default");
        if (uiDefault != null) return (uiDefault, "UI/Default");

        var textDirect = FindShader("GUI/Text Shader");
        if (textDirect != null) return (textDirect, "GUI/Text-Direct");

        var fallback = FindAnyShader("Universal Render Pipeline/Unlit", "Sprites/Default", "Unlit/Color", "UI/Default");
        return (fallback, fallback != null ? "Fallback" : "None");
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

    private static Shader? FindAnyShader(params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var s = FindShader(names[i]);
            if (s != null) return s;
        }
        return null;
    }

    private void UpdateStatsOverlay(Transform head)
    {
        if (!settings.StatsOverlay.On)
        {
            if (GameApi.Alive(statsRoot) && statsRoot!.activeSelf) statsRoot.SetActive(false);
            return;
        }

        var dt = Time.unscaledDeltaTime;
        if (dt > 0.0001f) smoothedFps = Mathf.Lerp(smoothedFps, 1f / dt, 0.05f);

        if (statsRoot == null || statsText == null)
        {
            if (statsInitFailed) return;
            BuildStatsOverlay();
            if (statsRoot == null || statsText == null) return;
        }

        if (!GameApi.Alive(statsRoot) || !GameApi.Alive(statsText)) return;
        if (!statsRoot!.activeSelf) statsRoot.SetActive(true);

        if (Time.unscaledTime >= nextStatsUpdate)
        {
            nextStatsUpdate = Time.unscaledTime + 0.25f;
            var ping = fusion.GetPing();
            var players = fusion.PlayerCount;
            var entities = fusion.TrackedNetworkSpawnCount;
            var pingStr = fusion.IsNetworked() ? $"{ping}ms" : "Solo";
            statsText!.text = $"{Mathf.RoundToInt(smoothedFps)} FPS · {pingStr} · {players}P · {entities}E";

            // FIX: FitPanelQuads is now null-safe (bounds read is wrapped).
            FitPanelQuads(statsPanel, statsGlow, statsTextMr, statsBorders,
                          .20f, .016f, .06f, .02f, .028f, .012f, .018f, .06f, .0012f);
        }

        var pos = head.position + head.forward * 1.0f - head.up * 0.14f;
        statsRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildStatsOverlay()
    {
        try
        {
            whiteTex = BuildWhiteTexture();
            var cardShader = overlayShader ?? ResolveOverlayShader().Shader;
            if (cardShader == null)
            {
                statsInitFailed = true;
                log.Warning("Avelis stats overlay: no compatible Quest shader found.");
                return;
            }
            var quad = CreateUnitQuad();

            var themeIdx = Math.Clamp((int)MathF.Round(settings.EspTheme.Value), 0, ThemeColors.Length - 1);
            var accent = ThemeColors[themeIdx];

            statsGlowMat = MakeOverlayMaterial(cardShader, new Color(.008f, .012f, .022f, .32f), 4600);
            statsGlassMat = MakeOverlayMaterial(cardShader, new Color(.024f, .030f, .042f, .62f), 4601);
            statsBorderMat = MakeOverlayMaterial(cardShader, new Color(accent.r, accent.g, accent.b, .45f), 4602);

            statsRoot = new GameObject("Avelis_StatsOverlay");
            Object.DontDestroyOnLoad(statsRoot);
            assets.Add(statsRoot);

            statsGlow = MakeCardQuad(statsRoot.transform, "Glow", quad, statsGlowMat, -0.004f);
            statsPanel = MakeCardQuad(statsRoot.transform, "Glass", quad, statsGlassMat, -0.002f);
            for (var i = 0; i < statsBorders.Length; i++)
                statsBorders[i] = MakeCardQuad(statsRoot.transform, $"Border{i}", quad, statsBorderMat, 0f);

            var textGo = new GameObject("Value");
            textGo.transform.SetParent(statsRoot.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, .001f);
            statsText = textGo.AddComponent<TextMesh>();
            statsText.fontSize = 34;
            statsText.characterSize = 0.0032f;
            statsText.alignment = TextAlignment.Center;
            statsText.anchor = TextAnchor.MiddleCenter;
            statsText.richText = false;
            statsText.color = new Color(.88f, .92f, .99f, .98f);
            statsText.text = "";
            statsTextMr = textGo.GetComponent<MeshRenderer>();
            if (statsTextMr != null)
            {
                statsTextMr.shadowCastingMode = ShadowCastingMode.Off;
                statsTextMr.receiveShadows = false;
                statsTextMr.material.renderQueue = 4605;
                assets.Add(statsTextMr.material);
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

    private void UpdateAlertBanner(Transform head)
    {
        string? text = null;
        try
        {
            text = settings.HudThreatAlerts.On && fusion.IsNetworked() ? fusion.Defense?.ActiveAlertText : null;
        }
        catch { }

        if (string.IsNullOrEmpty(text))
        {
            if (GameApi.Alive(alertRoot) && alertRoot!.activeSelf) alertRoot.SetActive(false);
            lastAlertText = "";
            return;
        }

        if (alertRoot == null || alertText == null)
        {
            if (alertInitFailed) return;
            BuildAlertBanner();
            if (alertRoot == null || alertText == null) return;
        }

        if (!GameApi.Alive(alertRoot) || !GameApi.Alive(alertText)) return;
        if (!alertRoot!.activeSelf) alertRoot.SetActive(true);

        if (!string.Equals(text, lastAlertText, StringComparison.Ordinal))
        {
            lastAlertText = text!;
            alertText.text = text;
            FitPanelQuads(alertPanel, alertGlow, alertTextMr, alertBorders,
                          .34f, .034f, .14f, .032f, .034f, .018f, .020f, .055f, .0016f);
        }

        var yDrop = settings.StatsOverlay.On ? 0.21f : 0.14f;
        var pos = head.position + head.forward * 1.0f - head.up * yDrop;
        alertRoot.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(head.position - pos));
    }

    private void BuildAlertBanner()
    {
        try
        {
            whiteTex = BuildWhiteTexture();
            var cardShader = overlayShader ?? ResolveOverlayShader().Shader;
            if (cardShader == null) { alertInitFailed = true; return; }
            var quad = CreateUnitQuad();

            alertGlowMat = MakeOverlayMaterial(cardShader, new Color(.22f, .02f, .03f, .36f), 4600);
            alertGlassMat = MakeOverlayMaterial(cardShader, new Color(.050f, .022f, .028f, .76f), 4601);
            alertBorderMat = MakeOverlayMaterial(cardShader, new Color(.98f, .30f, .24f, .88f), 4602);

            alertRoot = new GameObject("Avelis_ThreatBanner");
            Object.DontDestroyOnLoad(alertRoot);
            assets.Add(alertRoot);

            alertGlow = MakeCardQuad(alertRoot.transform, "Glow", quad, alertGlowMat, -0.004f);
            alertPanel = MakeCardQuad(alertRoot.transform, "Glass", quad, alertGlassMat, -0.002f);
            for (var i = 0; i < alertBorders.Length; i++)
                alertBorders[i] = MakeCardQuad(alertRoot.transform, $"Border{i}", quad, alertBorderMat, 0f);

            var textGo = new GameObject("AlertText");
            textGo.transform.SetParent(alertRoot.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, .001f);
            alertText = textGo.AddComponent<TextMesh>();
            alertText.fontSize = 32;
            alertText.characterSize = 0.0027f;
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
                alertTextMr.material.renderQueue = 4606;
                assets.Add(alertTextMr.material);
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

    private static MeshRenderer MakeCardQuad(Transform parent, string name, Mesh quad, Material mat, float z)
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

    // FIX: wrap mesh.bounds read — a stripped Il2Cpp TextMesh bounds call can throw.
    private static void FitPanelQuads(
        MeshRenderer? panel, MeshRenderer? glow, MeshRenderer? textMr, MeshRenderer[] borders,
        float fallbackW, float fallbackH, float minW, float minH,
        float padW, float padH, float glowPad, float borderFrac, float minBorder)
    {
        if (panel == null || glow == null || textMr == null) return;

        var size = new Vector3(fallbackW, fallbackH, 0f);
        try
        {
            var mesh = textMr.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh != null) size = mesh.bounds.size;
        }
        catch { }

        var w = Mathf.Max(minW, size.x + padW);
        var h = Mathf.Max(minH, size.y + padH);

        panel.transform.localScale = new Vector3(w, h, 1f);
        glow.transform.localScale = new Vector3(w + glowPad, h + glowPad, 1f);

        var b = Mathf.Max(minBorder, h * borderFrac);
        SetQuad(borders[0], new Vector3(0f, h * .5f - b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(borders[1], new Vector3(0f, -h * .5f + b * .5f, 0f), new Vector3(w, b, 1f));
        SetQuad(borders[2], new Vector3(-w * .5f + b * .5f, 0f, 0f), new Vector3(b, h, 1f));
        SetQuad(borders[3], new Vector3(w * .5f - b * .5f, 0f, 0f), new Vector3(b, h, 1f));
    }

    private static void SetQuad(MeshRenderer? renderer, Vector3 position, Vector3 scale)
    {
        if (renderer == null) return;
        renderer.transform.localPosition = position;
        renderer.transform.localScale = scale;
    }

    private Mesh CreateUnitQuad()
    {
        var mesh = new Mesh();
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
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

    private void HideWorldVisuals()
    {
        if (batchMesh != null && GameApi.Alive(batchMesh.Renderer) && batchMesh.Renderer.enabled)
            batchMesh.Renderer.enabled = false;
        HidePlayerLabels();
        HideSimpleLabels(waypointLabels);
        HideSimpleLabels(npcLabels);
        HideSimpleLabels(weaponLabels);
    }

    private void HideAllVisuals(bool hideHud)
    {
        HideWorldVisuals();
        if (hideHud)
        {
            if (GameApi.Alive(statsRoot) && statsRoot!.activeSelf) statsRoot.SetActive(false);
            if (GameApi.Alive(alertRoot) && alertRoot!.activeSelf) alertRoot.SetActive(false);
        }
    }

    private void HidePlayerLabels()
    {
        for (var i = 0; i < playerLabels.Length; i++)
            if (playerLabels[i] is { } slot && GameApi.Alive(slot.Root) && slot.Root.activeSelf)
                slot.Root.SetActive(false);
    }

    private static void HideSimpleLabels(IReadOnlyList<SimpleLabelSlot?> list)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i] is { } slot && GameApi.Alive(slot.Root) && slot.Root.activeSelf)
                slot.Root.SetActive(false);
    }

    internal void ChangeScene()
    {
        HideAllVisuals(hideHud: true);
        lastAlertText = "";
        RestoreAllChams();
        snapshots.Clear();
        activeNpcs.Clear();
        activeWeapons.Clear();
        waypointBuffer.Clear();
        fusion.ClearEspCache();
        nextSlowRefresh = 0f;
        nextNpcScan = 0f;
        nextWeaponScan = 0f;
        loggedFirstActive = false;
        loggedFirstChams = false;
    }

    public void Dispose()
    {
        // FIX: restore chams BEFORE destroying assets, otherwise backups reference dead materials.
        RestoreAllChams();
        HideAllVisuals(hideHud: true);

        // FIX: destroy the root first so children don't try to reference destroyed meshes/materials mid-fade.
        if (rootObj != null)
        {
            try { rootObj.SetActive(false); Object.Destroy(rootObj); } catch { }
            rootObj = null;
        }

        foreach (var asset in assets)
            if (asset != null) try { Object.Destroy(asset); } catch { }
        assets.Clear();

        snapshots.Clear();
        activeNpcs.Clear();
        activeWeapons.Clear();
        scanTemp.Clear();
        waypointBuffer.Clear();
        npcLabels.Clear();
        weaponLabels.Clear();
        Array.Clear(playerLabels, 0, playerLabels.Length);
        Array.Clear(waypointLabels, 0, waypointLabels.Length);
        playerMatArrays.Clear();
        hostMatArrays.Clear();
        trackedAvatars.Clear();
        chamBackups.Clear();

        batchMesh = null;
        batchMat = null;
        chamPlayerMat = null;
        chamHostMat = null;
        textOverlayMat = null;
        overlayShader = null;
        whiteTex = null;
        playerLabelsRoot = null;
        npcLabelsRoot = null;
        weaponLabelsRoot = null;
        waypointLabelsRoot = null;

        coreBuilt = false;
        coreInitFailed = false;
        triedTextShaderUpgrade = false;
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
