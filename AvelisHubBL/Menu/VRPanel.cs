using AvelisHubBL.Core;
using AvelisHubBL.Features;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Menu;

/// <summary>
/// Renders the Avelis V2 wrist-anchored VR menu in BONELAB.
/// Layout and color tokens load from the embedded Menu/Glass.html resource via
/// GlassUi; icons and matte surfaces are procedurally generated for Quest IL2CPP.
/// </summary>
internal sealed class VrPanel(HubMenu menu, PlayerTools player, MelonLogger.Instance log) : IDisposable
{
    private const float OpenSeconds = .16f;
    private const float OpenStartScale = .92f;
    private const float WristBaseScale = .35f;
    private const float IntroWidth = 1.020f;
    private const float ReadyHoldSeconds = .55f;
    private const string Unavailable = "VR panel unavailable this session. Use Bone Menu and check Latest.log.";

    private static readonly string[] SectionIcons =
    {
        "user-round", "crosshair", "package", "move", "globe",
        "users-round", "eye", "wrench", "sliders-horizontal"
    };

    private static readonly string[] KeyboardRows =
    {
        "1234567890",
        "QWERTYUIOP",
        "ASDFGHJKL",
        "ZXCVBNM-_."
    };

    private enum TextRole { Fixed, Primary, Muted, Quiet, Accent, OnAccent }

    private GlassUi ui = new();
    private int RowsPerPage = 4;

    // ── V7 geometry — Avelis × NullUI (Vind UI Reborn layout) ───────────
    // Window 640×460 px-equivalents at 1 px = 1.7 mm. Values mirror the
    // verified design spec (scripts/v7_layout.py, preview avelis-v7-preview.png):
    // grouped sidebar + bottom dock, secondary tab bar, hero stat card,
    // 46 px row cards, uppercase micro-labels. Text sizes passed to Text()
    // are in the same px units (Text() converts 1:1 to world units).
    private const float Px = .0017f;
    private const float WindowWidth = 640f * Px;
    private static readonly float WindowLeft = -WindowWidth * .5f;
    private const float WindowCenterX = 0f;
    private const float PanelHeight = 460f * Px;
    private const float ShellRadius = 16f * Px;
    private const float TopbarHeight = 52f * Px;
    private static readonly float TopbarMidY = PanelHeight * .5f - TopbarHeight * .5f;
    private const float MarginX = 14f * Px;
    // Sidebar
    private const float SidebarWidth = 132f * Px;
    private const float NavItemHeight = 30f * Px;
    private const float NavPitch = 32f * Px;
    private const float NavLabelHeight = 12f * Px;
    private const float NavIconSize = 16f * Px;
    private static readonly float SidebarDividerX = WindowLeft + SidebarWidth;
    // Sidebar groups: (label, category indices). Order: 0 Player, 1 Weapons,
    // 2 Spawning, 3 Movement, 4 World, 5 NPCs, 6 Visuals, 7 Fusion, 8 Settings.
    private static readonly (string Label, int[] Cats)[] SidebarGroups =
    {
        ("Menu", new[] { 0, 1, 3, 4 }),
        ("Systems", new[] { 2, 5, 6 }),
        ("Server", new[] { 7, 8 }),
    };
    private static readonly float DockY = -PanelHeight * .5f + 12f * Px + 13f * Px;
    private const float DockIconSize = 26f * Px;
    private const float DockGap = 8f * Px;
    // Content
    private static readonly float ContentLeftX = WindowLeft + SidebarWidth + 18f * Px;
    private static readonly float ContentRightX = WindowLeft + WindowWidth - MarginX;
    public static readonly float ContentWidth = ContentRightX - ContentLeftX;
    private static readonly float ContentCenterX = ContentLeftX + ContentWidth * .5f;
    // Secondary tab bar
    private static readonly float TabBarY = PanelHeight * .5f - TopbarHeight - 22f * Px;
    private const float TabHeight = 28f * Px;
    private const float TabPadX = 13f * Px;
    private const float TabGap = 8f * Px;
    // Hero card (Player Overview)
    private static readonly float HeroY = TabBarY - TabHeight * .5f - 20f * Px - HeroHeight * .5f;
    private const float HeroHeight = 128f * Px;
    private const float HeroTileGap = 10f * Px;
    // Internals: greeting 36px + 2×35px tiles + 10px gap + 12px bottom pad.
    private static readonly float HeroGridTop = HeroY + HeroHeight * .5f - 36f * Px;
    private static readonly float HeroGridBottom = HeroY - HeroHeight * .5f + 12f * Px;
    private static readonly float HeroTileH = (HeroGridTop - HeroGridBottom - HeroTileGap) * .5f;
    private static readonly float HeroTileW = (ContentWidth - 2f * 14f * Px - 2f * HeroTileGap) / 3f;
    // Rows: hero pages start below the hero; other pages start below the tabs.
    // Hero→rows gap is 20px so the section micro-label fits between them.
    // Hero pages show 3 rows — a 4th would collide with the footer.
    private static readonly float RowsY0Hero = HeroY - HeroHeight * .5f - 20f * Px - 23f * Px;
    private static readonly float RowsY0Plain = TabBarY - TabHeight * .5f - 18f * Px - 23f * Px;
    private const float RowHeight = 46f * Px;
    private const float RowPitch = 50f * Px;
    private const float SectionLabelGap = 26f * Px;
    // Footer
    private const float FooterY = -14f * Px;
    private static float HeaderBtnX(int fromRight) => WindowLeft + WindowWidth - MarginX - 13f * Px - fromRight * (26f * Px + 6f * Px);

    private Color Bright = new(.973f, .976f, .984f);
    private Color Muted = new(.624f, .643f, .698f);
    private Color Quiet = new(.392f, .412f, .467f);
    private Color AccentText = new(.231f, .510f, .965f);
    private Color OnAccentText = Color.white;

    private sealed record Target(Rect Bounds, Action<float> Select, MeshRenderer? Surface,
        HubMenu.HubRow? SliderRow = null, HubSettings.Setting? SliderSetting = null);

    private sealed class RippleInstance
    {
        public GameObject Root = null!;
        public MeshRenderer Renderer = null!;
        public Material Material = null!;
        public bool Active;
        public float StartedAt;
    }

    private sealed record RowView(
        GameObject Root,
        MeshRenderer Surface,
        TextMesh Label,
        TextMesh Detail,
        MeshRenderer ChipBg,
        TextMesh ChipText,
        MeshRenderer ToggleKnob,
        MeshRenderer? DotsIcon,
        MeshRenderer Track,
        MeshRenderer TrackFill,
        MeshRenderer Thumb,
        MeshRenderer MinusBtn,
        TextMesh MinusLabel,
        MeshRenderer PlusBtn,
        TextMesh PlusLabel);

    private sealed record ModuleEntry(int SectionIndex, HubMenu.HubRow Row);

    private readonly List<Object> assets = new();
    private readonly Dictionary<(float Width, float Height, float Radius), Mesh> roundedMeshes = new();
    private readonly Dictionary<MeshRenderer, Vector3> restScales = new();
    private readonly List<Target> targets = new();
    private readonly List<RowView> rows = new();
    private readonly float[] toggleKnobTargetX = new float[8];
    private readonly float[] toggleKnobCurrentX = new float[8];
    private readonly bool[] toggleKnobVisible = new bool[8];
    private readonly List<RippleInstance> ripplePool = new();
    private readonly List<(TextMesh Mesh, TextRole Role)> themedTexts = new();
    private readonly List<(Texture2D Texture, byte[] Glyph, string Role)> iconTextures = new();

    private readonly MeshRenderer[] navTiles = new MeshRenderer[SectionIcons.Length];
    private readonly MeshRenderer[] navIcons = new MeshRenderer[SectionIcons.Length];
    private readonly TextMesh[] navLabels = new TextMesh[SectionIcons.Length];
    private readonly Material[] navIconMats = new Material[SectionIcons.Length];
    private readonly Material[] navIconActiveMats = new Material[SectionIcons.Length];

    private readonly MeshRenderer[] langCards = new MeshRenderer[5];
    private readonly TextMesh[] langCardTitles = new TextMesh[5];
    private readonly List<(string Key, Rect Bounds, MeshRenderer Surface)> keyTargets = new();

    private GameObject? root;
    private Transform? hubRoot, introRoot, rowsRoot, keyboardRoot, cursor, cursorReadoutRoot, introProgressBar;
    private TextMesh? heading, caption, message, pagination, queryView, themeLabel, cursorReadoutText;
    private TextMesh? introTitle, introPrompt, introSub, introBackLabel, introNextLabel, introSkipLabel;
    private TextMesh? rightHandTitle, rightHandDetail, leftHandTitle, leftHandDetail, readyBanner;

    private MeshRenderer? headerSearchBtn, headerSearchIcon, headerGearBtn, headerPinBtn, headerPinIcon, headerCloseBtn, themePill;
    private MeshRenderer? pageBack, pageForward, rightHandCard, leftHandCard, introBackBtn, introNextBtn, introSkipBtn;
    private MeshRenderer? cursorReadoutBg;
    private MeshRenderer? focusedSurface, pressBounceSurface;
    private LineRenderer? beam;
    private AudioSource? audioSource;
    private AudioClip? tapClip, openClip, readyClip;
    private Mesh quad = null!;

    // V7 structure: secondary tabs, hero stat card, dock, group labels
    private Transform? heroRoot;
    private readonly TextMesh?[] tabLabels = new TextMesh?[3];
    private readonly MeshRenderer?[] tabTiles = new MeshRenderer?[3];
    private readonly float[] tabLabelWidths = new float[3];
    private readonly TextMesh?[] heroTileLabels = new TextMesh?[6];
    private readonly TextMesh?[] heroTileValues = new TextMesh?[6];
    private readonly MeshRenderer?[] heroTileRenderers = new MeshRenderer?[6];
    private readonly MeshRenderer?[] dockTiles = new MeshRenderer?[3];
    private readonly Material?[] dockIconMats = new Material?[3];
    private readonly List<TextMesh> sidebarGroupLabels = new();
    private TextMesh? heroTitle, heroSub, sectionLabel;
    private int contentTab;          // 0 Overview, 1 Gameplay, 2 Utilities
    private float fpsSmoothed = 90f;

    private Material obsidian = null!, rail = null!, headerBg = null!, kbPanel = null!, rim = null!, divider = null!,
        card = null!, activeNav = null!, hover = null!, pillOff = null!, pillOn = null!, actionPill = null!,
        white = null!, knobDark = null!, track = null!, accent = null!, accentSoft = null!;
    private Material? iconPrimaryMat, iconAccentMat, pinMutedMat, pinWhiteMat, searchMutedMat, searchWhiteMat;
    private Material? unfocusedMaterial;

    private float openedAt, readyStartedAt, currentScale = WristBaseScale;
    private float pressBounceStart = -10f, lastDraggedValue;
    private int sectionIndex, pageIndex, seenRevision = -1, introStep;
    private bool dirty = true, failed, settling, introMode, snapPoseNextFrame, hasWristOffset, pointerHitActive, pinnedInWorld;
    private Vector3 smoothedWristOffset, lastPointerCursorLocal, pinnedWorldPosition;
    private Target? draggingTarget;
    private HubMenu.HubRow? editing;
    private bool moduleSearchMode;
    private string query = "";
    private string moduleFilter = "";

    internal bool Visible => !failed && root != null && root.activeSelf;
    private float TargetScale => WristBaseScale * menu.Settings.PanelScale.Value;

    internal string Toggle()
    {
        if (failed) return Unavailable;
        var stage = "opening";
        try
        {
            if (Visible)
            {
                stage = "closing";
                Deactivate();
                return "VR panel closed.";
            }
            var head = player.Head;
            if (!player.CanInput || head == null) return "VR controller or head tracking is unavailable.";
            var firstOpen = root == null;
            if (firstOpen)
            {
                stage = "building the layout";
                Build();
            }
            stage = "positioning and drawing";
            introMode = !menu.Settings.IntroCompleted.On;
            if (introMode) introStep = 0;

            currentScale = TargetScale;
            hasWristOffset = false;
            if (!SyncWristPose(head, currentScale, smoothOffset: false))
            {
                var ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (ahead.sqrMagnitude < .01f) ahead = Vector3.forward;
                ahead = ahead.normalized;
                root!.transform.SetPositionAndRotation(head.position + ahead * .72f - Vector3.up * .12f, Quaternion.LookRotation(ahead));
            }

            if (!firstOpen) SyncThemeFromSettings();
            Draw();
            stage = "activating the layout";
            if (firstOpen) log.Msg("VR panel V3: activating Avelis × NullUI wrist window.");
            root!.transform.localScale = Vector3.one * (currentScale * OpenStartScale);
            openedAt = Time.unscaledTime;
            settling = true;
            snapPoseNextFrame = true;
            pointerHitActive = false;
            player.ResetSelect();
            root.SetActive(true);
            PlaySound(openClip, .42f);
            return "VR panel open.";
        }
        catch (Exception exception)
        {
            Fail(stage, exception);
            return Unavailable;
        }
    }

    internal string RestartIntro()
    {
        menu.Settings.IntroCompleted.Value = 0f;
        introMode = true;
        introStep = 0;
        dirty = true;
        if (!Visible)
            return Toggle();
        Draw();
        PlaySound(openClip, .4f);
        return "Onboarding setup opened.";
    }

    internal string ToggleTheme()
    {
        menu.Settings.LightTheme.Value = menu.Settings.LightTheme.On ? 0f : 1f;
        menu.Settings.Save();
        var next = menu.Settings.ThemeName;
        var label = next == "dark" ? "Dark" : "Light";
        ui.SetTheme(next);
        menu.Invalidate();
        if (root == null)
            return $"Theme: {label}. Open the panel to see it.";
        try
        {
            ApplyThemeColors();
            ApplyThemeMaterials();
            ApplyThemeTexts();
            dirty = true;
            PlaySound(tapClip, .4f);
            player.PulseHaptic(.02f, .22f);
            return $"Theme: {label}.";
        }
        catch (Exception exception)
        {
            Fail("switching the theme", exception);
            return Unavailable;
        }
    }

    private void SyncThemeFromSettings()
    {
        var desired = menu.Settings.ThemeName;
        if (ui.Theme == desired) return;
        ui.SetTheme(desired);
        if (root == null) return;
        ApplyThemeColors();
        ApplyThemeMaterials();
        ApplyThemeTexts();
        dirty = true;
    }

    internal void Hide()
    {
        if (failed) return;
        try { Deactivate(); }
        catch (Exception exception) { Fail("hiding the layout", exception); }
    }

    private void Deactivate()
    {
        SetFocus(null);
        ResetPressBounce();
        draggingTarget = null;
        pinnedInWorld = false;
        settling = false;
        hasWristOffset = false;
        pointerHitActive = false;
        player.ResetSelect();
        foreach (var r in ripplePool)
        {
            r.Active = false;
            if (r.Root != null) r.Root.SetActive(false);
        }
        if (root != null) root.SetActive(false);
        if (cursor != null) cursor.gameObject.SetActive(false);
        if (cursorReadoutRoot != null) cursorReadoutRoot.gameObject.SetActive(false);
        if (beam != null) beam.enabled = false;
        editing = null;
        moduleSearchMode = false;
    }

    internal void Update()
    {
        try
        {
            // FPS sampling for the hero stat tile (smoothed, cheap).
            if (Time.unscaledDeltaTime > 0f)
            {
                var instant = 1f / Time.unscaledDeltaTime;
                fpsSmoothed = fpsSmoothed < 1f ? instant : Mathf.Lerp(fpsSmoothed, instant, .05f);
            }
            UpdateVisible();
        }
        catch (Exception exception) { Fail("updating the view", exception); }
    }

    internal void LateUpdate()
    {
        if (!Visible) return;
        try
        {
            var head = player.Head;
            if (head == null) return;
            SyncWristPose(head, currentScale, smoothOffset: false);
            if (pointerHitActive && beam != null && beam.enabled && cursor != null)
            {
                var aim = player.Aim;
                if (aim != null)
                {
                    beam.SetPosition(0, aim.position + aim.forward * .035f);
                    beam.SetPosition(1, root!.transform.TransformPoint(lastPointerCursorLocal));
                }
            }
        }
        catch (Exception exception) { Fail("syncing the wrist pose", exception); }
    }

    private void UpdateVisible()
    {
        if (!Visible) return;
        var head = player.Head;
        if (head == null)
        {
            Hide();
            return;
        }

        var desiredScale = TargetScale;
        if (settling)
        {
            var progress = Mathf.Clamp01((Time.unscaledTime - openedAt) / OpenSeconds);
            var remaining = 1f - progress;
            var ease = 1f - (1f - OpenStartScale) * remaining * remaining * remaining;
            currentScale = desiredScale * ease;
            root!.transform.localScale = Vector3.one * currentScale;
            if (progress >= 1f)
            {
                settling = false;
                currentScale = desiredScale;
            }
        }
        else
        {
            currentScale = Mathf.Lerp(currentScale, desiredScale, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
            root!.transform.localScale = Vector3.one * currentScale;
        }

        if (snapPoseNextFrame)
        {
            SyncWristPose(head, currentScale, smoothOffset: false);
            snapPoseNextFrame = false;
        }
        else
        {
            SyncWristPose(head, currentScale, smoothOffset: true);
        }

        if (introMode && introStep == 2)
        {
            var elapsed = Time.unscaledTime - readyStartedAt;
            var pct = Mathf.Clamp01(elapsed / ReadyHoldSeconds);
            SetIntroProgress(.68f + .32f * pct);
            if (elapsed >= ReadyHoldSeconds)
            {
                menu.Settings.IntroCompleted.Value = 1f;
                menu.Settings.Save();
                introMode = false;
                dirty = true;
                menu.Invalidate();
            }
        }

        if (settling) return;

        UpdateAnimations();
        SyncThemeFromSettings();
        var selectPressed = player.ConsumeSelect();
        var selectHeld = player.IsSelectHeld();
        if (dirty || seenRevision != menu.Revision) Draw();

        var aim = player.Aim;
        if (aim == null)
        {
            draggingTarget = null;
            SetFocus(null);
            pointerHitActive = false;
            cursor!.gameObject.SetActive(false);
            if (beam != null) beam.enabled = false;
            return;
        }
        var origin = aim.position;
        var direction = aim.forward;
        var localOrigin = root.transform.InverseTransformPoint(origin);
        var localDirection = root.transform.InverseTransformDirection(direction);
        var localDistance = localDirection.z <= .001f ? -1f : (-.024f - localOrigin.z) / localDirection.z;
        var worldDistance = localDistance * currentScale;
        var point = localOrigin + localDirection * localDistance;
        var hit = worldDistance is > .03f and < 3.5f && ActiveShellContains(point);
        pointerHitActive = hit;
        cursor!.gameObject.SetActive(hit);
        if (beam != null) beam.enabled = hit;
        if (!hit)
        {
            draggingTarget = null;
            SetFocus(null);
            if (cursorReadoutRoot != null) cursorReadoutRoot.gameObject.SetActive(false);
            return;
        }
        lastPointerCursorLocal = new Vector3(point.x, point.y, -.027f);
        cursor.localPosition = lastPointerCursorLocal;
        if (beam != null)
        {
            beam.SetPosition(0, origin + direction * .035f);
            beam.SetPosition(1, root.transform.TransformPoint(lastPointerCursorLocal));
        }

        // #3 Continuous Slider Dragging
        if (draggingTarget != null)
        {
            if (!selectHeld || draggingTarget.SliderSetting == null || draggingTarget.SliderRow == null)
            {
                draggingTarget = null;
            }
            else
            {
                var setting = draggingTarget.SliderSetting;
                var part = Mathf.Clamp01(Mathf.InverseLerp(draggingTarget.Bounds.xMin, draggingTarget.Bounds.xMax, point.x));
                var raw = Mathf.Lerp(setting.Minimum, setting.Maximum, part);
                var snapped = Math.Clamp(setting.Minimum + MathF.Round((raw - setting.Minimum) / setting.Step) * setting.Step, setting.Minimum, setting.Maximum);
                ShowCursorReadout(setting.Value.ToString("0.##"));
                if (MathF.Abs(snapped - lastDraggedValue) > 1e-5f)
                {
                    lastDraggedValue = snapped;
                    menu.Activate(draggingTarget.SliderRow, snapped);
                    player.PulseHaptic(.008f, .10f);
                    dirty = true;
                }
                return;
            }
        }

        var position = new Vector2(point.x, point.y);
        foreach (var target in targets)
        {
            if (!target.Bounds.Contains(position)) continue;
            SetFocus(target.Surface, playFeedback: true);

            if (target.SliderSetting != null)
            {
                var hoverPart = Mathf.Clamp01(Mathf.InverseLerp(target.Bounds.xMin, target.Bounds.xMax, point.x));
                var preview = Math.Clamp(
                    target.SliderSetting.Minimum + MathF.Round((Mathf.Lerp(target.SliderSetting.Minimum, target.SliderSetting.Maximum, hoverPart) - target.SliderSetting.Minimum) / target.SliderSetting.Step) * target.SliderSetting.Step,
                    target.SliderSetting.Minimum, target.SliderSetting.Maximum);
                ShowCursorReadout(preview.ToString("0.##"));
            }
            else if (cursorReadoutRoot != null)
            {
                cursorReadoutRoot.gameObject.SetActive(false);
            }

            if (!selectPressed) return;

            var fraction = Mathf.InverseLerp(target.Bounds.xMin, target.Bounds.xMax, point.x);
            PlaySound(tapClip, .45f);
            player.PulseHaptic(.028f, .30f);
            SpawnRipple(point.x, point.y);
            TriggerPressBounce(target.Surface);
            if (target.SliderSetting != null)
            {
                draggingTarget = target;
                lastDraggedValue = target.SliderSetting.Value;
            }
            target.Select(fraction);
            dirty = true;
            return;
        }
        SetFocus(null);
        if (cursorReadoutRoot != null) cursorReadoutRoot.gameObject.SetActive(false);
    }

    private void ShowCursorReadout(string text)
    {
        if (cursorReadoutRoot == null || cursorReadoutText == null) return;
        cursorReadoutRoot.gameObject.SetActive(true);
        cursorReadoutText.text = text;
    }

    private bool SyncWristPose(Transform head, float scale, bool smoothOffset)
    {
        if (root == null) return false;

        if (pinnedInWorld)
        {
            var toPinned = pinnedWorldPosition - head.position;
            if (toPinned.sqrMagnitude < .0025f)
            {
                toPinned = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (toPinned.sqrMagnitude < .001f) toPinned = Vector3.forward;
            }
            root.transform.SetPositionAndRotation(pinnedWorldPosition, Quaternion.LookRotation(toPinned.normalized, Vector3.up));
            return true;
        }

        var wrist = player.MenuWrist;
        if (wrist == null)
            return false;

        var flatForward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (flatForward.sqrMagnitude < .01f) flatForward = Vector3.forward;
        flatForward = flatForward.normalized;
        var headRight = Vector3.Cross(Vector3.up, flatForward).normalized;
        var inwardSign = player.IsRightWrist ? -1f : 1f;

        var lift = .148f * (scale / WristBaseScale);
        var inward = .072f * inwardSign * (scale / WristBaseScale);
        var forwardNudge = .028f * (scale / WristBaseScale);

        var targetOffset = Vector3.up * lift + headRight * inward + flatForward * forwardNudge;
        if (!smoothOffset || !hasWristOffset)
        {
            smoothedWristOffset = targetOffset;
            hasWristOffset = true;
        }
        else
        {
            var blend = 1f - Mathf.Exp(-24f * Time.unscaledDeltaTime);
            smoothedWristOffset = Vector3.Lerp(smoothedWristOffset, targetOffset, blend);
        }

        // Anchor directly to wrist.position (zero world-space lag during high-speed flight)
        var position = wrist.position + smoothedWristOffset;
        var toPanel = position - head.position;
        if (toPanel.sqrMagnitude < .0025f) toPanel = flatForward;
        var rotation = Quaternion.LookRotation(toPanel.normalized, Vector3.up);
        root.transform.SetPositionAndRotation(position, rotation);
        return true;
    }

    private void TogglePinInWorld()
    {
        pinnedInWorld = !pinnedInWorld;
        if (pinnedInWorld)
        {
            if (root != null)
            {
                pinnedWorldPosition = root.transform.position;
            }
            else if (player.Head is { } head)
            {
                var fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (fwd.sqrMagnitude < .001f) fwd = Vector3.forward;
                pinnedWorldPosition = head.position + fwd.normalized * .68f;
            }
            menu.SetStatus("Panel pinned in world space.");
        }
        else
        {
            hasWristOffset = false;
            snapPoseNextFrame = true;
            menu.SetStatus("Panel returned to wrist anchor.");
        }
    }

    private void SetFocus(MeshRenderer? surface, bool playFeedback = false)
    {
        if (ReferenceEquals(focusedSurface, surface)) return;
        if (focusedSurface != null)
        {
            if (unfocusedMaterial != null) focusedSurface.sharedMaterial = unfocusedMaterial;
            RestoreRestScale(focusedSurface);
        }
        focusedSurface = surface;
        unfocusedMaterial = surface != null ? surface.sharedMaterial : null;
        if (surface != null)
        {
            surface.sharedMaterial = hover;
            if (playFeedback)
            {
                player.PulseHaptic(.014f, .11f);
                PlaySound(tapClip, .16f);
            }
        }
    }

    private void RecordRestScale(MeshRenderer? r)
    {
        if (r != null) restScales[r] = r.transform.localScale;
    }

    private void RestoreRestScale(MeshRenderer? r)
    {
        if (r != null && restScales.TryGetValue(r, out var s))
            r.transform.localScale = s;
    }

    private void TriggerPressBounce(MeshRenderer? surface)
    {
        if (pressBounceSurface != null && !ReferenceEquals(pressBounceSurface, surface))
            RestoreRestScale(pressBounceSurface);
        pressBounceSurface = surface;
        pressBounceStart = Time.unscaledTime;
    }

    private void ResetPressBounce()
    {
        RestoreRestScale(pressBounceSurface);
        pressBounceSurface = null;
    }

    private void SpawnRipple(float x, float y)
    {
        if (ripplePool.Count == 0) return;
        RippleInstance? slot = null;
        var oldestTime = float.MaxValue;
        for (var i = 0; i < ripplePool.Count; i++)
        {
            var r = ripplePool[i];
            if (!r.Active) { slot = r; break; }
            if (r.StartedAt < oldestTime) { oldestTime = r.StartedAt; slot = r; }
        }
        if (slot == null) return;
        slot.Active = true;
        slot.StartedAt = Time.unscaledTime;
        slot.Root.transform.localPosition = new Vector3(x, y, -.023f);
        slot.Root.transform.localScale = new Vector3(.018f, .018f, 1f);
        var tint = Color.Lerp(AccentText, Color.white, .32f);
        slot.Material.color = new Color(tint.r, tint.g, tint.b, .62f);
        slot.Root.SetActive(true);
    }

    private void UpdateAnimations()
    {
        var dt = Time.unscaledDeltaTime;
        var smooth = 1f - Mathf.Exp(-18f * dt);

        // #4 Animated toggle pill knobs
        if (!introMode)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (!toggleKnobVisible[i] || !rows[i].Root.activeSelf) continue;
                toggleKnobCurrentX[i] = Mathf.Lerp(toggleKnobCurrentX[i], toggleKnobTargetX[i], smooth);
                rows[i].ToggleKnob.transform.localPosition = new Vector3(toggleKnobCurrentX[i], 0f, -.013f);
            }
        }

        // #2 Focus hover scale + #4 Press bounce dip
        if (focusedSurface != null && restScales.TryGetValue(focusedSurface, out var hoverRest))
        {
            var targetHover = hoverRest * 1.016f;
            focusedSurface.transform.localScale = Vector3.Lerp(focusedSurface.transform.localScale, targetHover, smooth);
        }

        if (pressBounceSurface != null)
        {
            var elapsed = Time.unscaledTime - pressBounceStart;
            const float bounceDuration = .11f;
            if (elapsed >= bounceDuration)
            {
                if (ReferenceEquals(pressBounceSurface, focusedSurface) && restScales.TryGetValue(pressBounceSurface, out var fr))
                    pressBounceSurface.transform.localScale = fr * 1.016f;
                else
                    RestoreRestScale(pressBounceSurface);
                pressBounceSurface = null;
            }
            else if (restScales.TryGetValue(pressBounceSurface, out var baseScale))
            {
                var dip = 1f - .038f * MathF.Sin((elapsed / bounceDuration) * MathF.PI);
                pressBounceSurface.transform.localScale = baseScale * dip;
            }
        }

        // #1 Pooled click ripple waves
        const float rippleDuration = .26f;
        for (var i = 0; i < ripplePool.Count; i++)
        {
            var r = ripplePool[i];
            if (!r.Active) continue;
            var t = (Time.unscaledTime - r.StartedAt) / rippleDuration;
            if (t >= 1f)
            {
                r.Active = false;
                r.Root.SetActive(false);
                continue;
            }
            var ease = 1f - (1f - t) * (1f - t);
            var size = Mathf.Lerp(.018f, .118f, ease);
            r.Root.transform.localScale = new Vector3(size, size, 1f);
            var tint = Color.Lerp(AccentText, Color.white, .32f);
            r.Material.color = new Color(tint.r, tint.g, tint.b, (1f - t) * .60f);
        }
    }

    private void Build()
    {
        log.Msg("VR panel V3: building Avelis × NullUI (Vind UI Reborn) wrist window.");
        var textureShader = FindShader("Sprites/Default");
        var colorShader = FindShader("Universal Render Pipeline/Unlit") ?? FindShader("Unlit/Color") ?? textureShader;
        if (colorShader == null) throw new InvalidOperationException("No supported unlit shader is available for the VR panel.");
        var surfaceShader = textureShader ?? colorShader;

        ui = GlassUi.Load(log);
        ui.SetTheme(menu.Settings.ThemeName);
        // V7: 4 row slots built; hero pages bind only 3 (footer clearance).
        RowsPerPage = 4;
        ApplyThemeColors();

        root = new GameObject("Avelis Hub BL · Wrist Panel");
        root.SetActive(false);
        Object.DontDestroyOnLoad(root);
        quad = CreateQuad();

        rim = Material(surfaceShader, Color.white, 2990);
        obsidian = Material(surfaceShader, Color.white, 2992);
        rail = Material(surfaceShader, Color.white, 2992);
        headerBg = Material(surfaceShader, Color.white, 2994);
        divider = Material(surfaceShader, Color.white, 2994);
        kbPanel = Material(surfaceShader, Color.white, 2995);
        card = Material(surfaceShader, Color.white, 2996);
        activeNav = Material(surfaceShader, Color.white, 2996);
        accentSoft = Material(surfaceShader, Color.white, 2996);
        hover = Material(surfaceShader, Color.white, 2997);
        accent = Material(surfaceShader, Color.white, 2997);
        pillOff = Material(surfaceShader, Color.white, 2998);
        pillOn = Material(surfaceShader, Color.white, 2998);
        actionPill = Material(surfaceShader, Color.white, 2998);
        track = Material(surfaceShader, Color.white, 2998);
        white = Material(colorShader, Color.white, 3002);
        // Vind/NullUI switch knob: near-black dot on the white ON pill.
        knobDark = Material(colorShader, Color.white, 3003);

        if (textureShader != null)
        {
            iconPrimaryMat = CreateIconMaterial("gear", "primary", textureShader);
            iconAccentMat = CreateIconMaterial("avelis-bars", "accent", textureShader);
            pinMutedMat = CreateIconMaterial("pin", "muted", textureShader);
            pinWhiteMat = CreateIconMaterial("pin", "white", textureShader);
            searchMutedMat = CreateIconMaterial("search", "muted", textureShader);
            searchWhiteMat = CreateIconMaterial("search", "white", textureShader);
        }

        ApplyThemeMaterials();

        var panel = root.transform;
        hubRoot = Child(panel, "Avelis V2 Wrist Layout");
        BuildHubLayout(hubRoot, textureShader);

        introRoot = Child(panel, "Intro Layout");
        introRoot.gameObject.SetActive(false);
        BuildIntroLayout(introRoot);

        // #1 Pooled click ripple quads
        var ringTex = GlassTextures.Ring();
        for (var i = 0; i < 6; i++)
        {
            var mat = new Material(surfaceShader) { renderQueue = 3004, mainTexture = ringTex, color = AccentText };
            assets.Add(mat);
            var ripple = Tile(panel, 0f, 0f, .02f, .02f, -.023f, mat);
            ripple.gameObject.SetActive(false);
            ripplePool.Add(new RippleInstance { Root = ripple.gameObject, Renderer = ripple, Material = mat });
        }

        // #3 Unscaled Cursor root + dot + floating slider readout badge
        cursor = Child(panel, "Cursor");
        Tile(cursor, 0f, 0f, .013f, .013f, 0f, white, .006f);
        cursorReadoutRoot = Child(cursor, "CursorReadout");
        cursorReadoutBg = Tile(cursorReadoutRoot, .048f, .024f, .062f, .024f, .001f, headerBg, .005f);
        cursorReadoutText = Themed(cursorReadoutRoot, .048f, .024f, "", .0105f, TextRole.Primary, TextAnchor.MiddleCenter);
        cursorReadoutText.transform.localPosition = new Vector3(.048f, .024f, -.002f);
        cursorReadoutRoot.gameObject.SetActive(false);
        cursor.gameObject.SetActive(false);

        BuildBeam(panel);
        BuildAudio(root);
    }

    private void ApplyThemeColors()
    {
        // V6 NullUI text roles: Text #f0f0f0, TextDim #96969b, quiet #6b6b71.
        Bright = ui.Color("text-primary", new Color(.941f, .941f, .941f));
        Muted = ui.Color("text-muted", new Color(.588f, .588f, .608f));
        Quiet = ui.Color("text-quiet", new Color(.420f, .420f, .443f));
        AccentText = ui.Color("text-accent", Color.white);
        OnAccentText = ui.Theme == "light" ? Color.white : new Color(.071f, .071f, .071f);
    }

    private void ApplyThemeMaterials()
    {
        // V6 NullUI palette (from Vind UI Reborn source): Background #101010,
        // Surface #181818, cards white@4% with white@5% hairline strokes,
        // dividers white@6%, selected tab white@12%, accent = pure white.
        // All surfaces fully opaque for crisp text in VR.
        rim.mainTexture = GlassTextures.Solid(ui.ColorWith("rim-glow-tint", "rim-glow-alpha", new Color(.169f, .169f, .169f), 1f));
        obsidian.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-shell-tint", "glass-shell-alpha", new Color(.063f, .063f, .063f), 1f));
        rail.mainTexture = GlassTextures.Solid(ui.ColorWith("glass-rail-tint", "glass-rail-alpha", new Color(.063f, .063f, .063f), 1f));
        headerBg.mainTexture = GlassTextures.Solid(ui.ColorWith("glass-header-tint", "glass-header-alpha", new Color(.094f, .094f, .094f), 1f));
        divider.mainTexture = GlassTextures.Solid(ui.ColorWith("divider-tint", "divider-alpha", new Color(.137f, .137f, .137f), 1f));
        kbPanel.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-keyboard-tint", "glass-keyboard-alpha", new Color(.094f, .094f, .094f), 1f));
        card.mainTexture = GlassTextures.Solid(ui.ColorWith("glass-card-tint", "glass-card-alpha", new Color(.110f, .110f, .118f), 1f));
        activeNav.mainTexture = GlassTextures.Solid(ui.ColorWith("accent-nav-tint", "accent-nav-alpha", new Color(.180f, .180f, .180f), 1f));
        hover.mainTexture = GlassTextures.Solid(ui.ColorWith("hover-tint", "hover-alpha", new Color(.149f, .149f, .149f), 1f));
        pillOff.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-off-tint", "toggle-off-alpha", new Color(.137f, .149f, .145f), 1f));
        pillOn.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-on", "toggle-on-alpha", Color.white, 1f));
        actionPill.mainTexture = GlassTextures.Solid(ui.ColorWith("action-pill-tint", "action-pill-alpha", new Color(.141f, .141f, .141f), 1f));
        track.mainTexture = GlassTextures.Solid(ui.ColorWith("track-tint", "track-alpha", new Color(.165f, .165f, .165f), 1f));
        accent.mainTexture = GlassTextures.Solid(ui.ColorWith("accent", "accent-alpha", Color.white, 1f));
        accentSoft.mainTexture = GlassTextures.Solid(ui.ColorWith("accent-soft-tint", "accent-soft-alpha", new Color(1f, 1f, 1f), .12f));

        var thumb = ui.Color("thumb-tint", new Color(.941f, .941f, .941f));
        thumb.a = 1f;
        white.mainTexture = GlassTextures.Solid(thumb);

        // NullUI switch knob: near-black #121212 on the white ON pill,
        // off-white #e2e6e4 on the neutral OFF pill.
        var knob = ui.Theme == "light" ? new Color(.93f, .93f, .93f) : new Color(.071f, .071f, .071f);
        knobDark.mainTexture = GlassTextures.Solid(knob);

        foreach (var (texture, glyph, role) in iconTextures)
        {
            var tint = role switch
            {
                "accent" => AccentText,
                "primary" => Bright,
                "white" => Color.white,
                _ => Muted
            };
            GlassTextures.PaintGlyph(texture, glyph, tint);
        }
    }

    private void ApplyThemeTexts()
    {
        foreach (var (mesh, role) in themedTexts)
            if (mesh != null) mesh.color = RoleColor(role);
    }

    private Color RoleColor(TextRole role) => role switch
    {
        TextRole.Primary => Bright,
        TextRole.Muted => Muted,
        TextRole.Quiet => Quiet,
        TextRole.Accent => AccentText,
        TextRole.OnAccent => OnAccentText,
        _ => Color.white
    };

    // V7 sidebar: groups of nav items, each led by an uppercase micro-label.
    // Walks the same sequence as SidebarGroups, yielding (kind, y, index).
    private IEnumerable<(string Kind, float Y, int Index)> SidebarRows()
    {
        var y = PanelHeight * .5f - 46f * Px;
        foreach (var (label, cats) in SidebarGroups)
        {
            yield return ("label", y, -1);
            y -= NavLabelHeight * .5f + NavItemHeight * .5f + 3f * Px;
            foreach (var c in cats)
            {
                yield return ("nav", y, c);
                y -= NavPitch;
            }
            y -= 6f * Px;
        }
    }

    private static float RowY(int index) => RowsY0Hero - index * RowPitch;

    private void BuildHubLayout(Transform panel, Shader? textureShader)
    {
        log.Msg("VR panel V3: building Avelis × NullUI layout — grouped sidebar, dock, tabs, hero, cards.");

        // ── Window: #101010 rounded 16px shell + hairline stroke ──
        Tile(panel, WindowCenterX, 0f, WindowWidth + .0034f, PanelHeight + .0034f, .005f, rim, ShellRadius + .0017f);
        Tile(panel, WindowCenterX, 0f, WindowWidth, PanelHeight, .003f, obsidian, ShellRadius);

        // ── Topbar (52px): AVELIS V3 wordmark left, 26px ctl buttons right ──
        var wordmark = WordmarkMaterial(textureShader);
        if (wordmark != null)
        {
            // Height 20px, width follows the 10.32:1 aspect; baseline centered.
            const float markH = 20f;
            var markW = markH * AvelisWordmark.Width / (float)AvelisWordmark.Height;
            Tile(panel, WindowLeft + MarginX + markW * .5f * Px, TopbarMidY, markW * Px, markH * Px, -.010f, wordmark);
        }
        else
        {
            // Texture path unavailable — keep the V3 branding as a text label.
            Themed(panel, WindowLeft + MarginX + 2f * Px, TopbarMidY, "AVELIS V3", 12f * Px, TextRole.Primary, TextAnchor.MiddleLeft);
        }

        headerSearchBtn = Tile(panel, HeaderBtnX(0), TopbarMidY, 26f * Px, 26f * Px, -.006f, actionPill, 7f * Px); RecordRestScale(headerSearchBtn);
        headerGearBtn   = Tile(panel, HeaderBtnX(1), TopbarMidY, 26f * Px, 26f * Px, -.006f, actionPill, 7f * Px); RecordRestScale(headerGearBtn);
        headerPinBtn    = Tile(panel, HeaderBtnX(2), TopbarMidY, 26f * Px, 26f * Px, -.006f, actionPill, 7f * Px); RecordRestScale(headerPinBtn);
        headerCloseBtn  = Tile(panel, HeaderBtnX(3), TopbarMidY, 26f * Px, 26f * Px, -.006f, actionPill, 7f * Px); RecordRestScale(headerCloseBtn);
        if (textureShader != null)
        {
            if (searchMutedMat != null)
                headerSearchIcon = Tile(panel, HeaderBtnX(0), TopbarMidY, 13f * Px, 13f * Px, -.010f, searchMutedMat);
            if (CreateIconMaterial("gear", "muted", textureShader) is { } gearMat)
                Tile(panel, HeaderBtnX(1), TopbarMidY, 13f * Px, 13f * Px, -.010f, gearMat);
            if (pinMutedMat != null)
                headerPinIcon = Tile(panel, HeaderBtnX(2), TopbarMidY, 14f * Px, 14f * Px, -.010f, pinMutedMat);
            if (CreateIconMaterial("close", "muted", textureShader) is { } closeMat)
                Tile(panel, HeaderBtnX(3), TopbarMidY, 12f * Px, 12f * Px, -.010f, closeMat);
        }

        // ── Sidebar: grouped nav with micro-labels + full-height divider ──
        Tile(panel, SidebarDividerX, (-PanelHeight * .5f + 8f * Px + PanelHeight * .5f - TopbarHeight + 6f * Px) * .5f,
            .0017f, PanelHeight - 8f * Px - TopbarHeight + 6f * Px + 14f * Px, -.004f, divider);

        foreach (var (kind, y, index) in SidebarRows())
        {
            if (kind == "label")
            {
                var labelMesh = Themed(panel, WindowLeft + MarginX + 2f * Px, y, "", 7f * Px, TextRole.Quiet);
                labelMesh.anchor = TextAnchor.MiddleLeft;
                labelMesh.text = "";
                sidebarGroupLabels.Add(labelMesh);
                continue;
            }
            var ordinate = y;
            navTiles[index] = Tile(panel, WindowLeft + SidebarWidth * .5f, ordinate, SidebarWidth - 2f * MarginX, NavItemHeight, -.006f, rail, 9f * Px);
            RecordRestScale(navTiles[index]);
            navLabels[index] = Themed(panel, WindowLeft + MarginX + 26f * Px, ordinate, menu.Sections[index].Title, 9.5f * Px, TextRole.Muted);
            navLabels[index].anchor = TextAnchor.MiddleLeft;

            if (textureShader != null)
            {
                navIconMats[index] = CreateIconMaterial(SectionIcons[index], "muted", textureShader)!;
                navIconActiveMats[index] = CreateIconMaterial(SectionIcons[index], "primary", textureShader)!;
                navIcons[index] = Tile(panel, WindowLeft + MarginX + 12f * Px, ordinate, NavIconSize, NavIconSize, -.010f, navIconMats[index]);
            }
        }

        // ── Bottom dock: pinned utility buttons (theme, audio, pin) ──
        for (var i = 0; i < 3; i++)
        {
            var x = WindowLeft + MarginX + 13f * Px + i * (DockIconSize + DockGap);
            var dock = Tile(panel, x, DockY, DockIconSize, DockIconSize, -.006f, actionPill, 8f * Px);
            RecordRestScale(dock);
            dockTiles[i] = dock;
        }
        // Dock icons: brush = theme, note = audio, pin = world-pin
        if (textureShader != null)
        {
            dockIconMats[0] = CreateIconMaterial("gear", "muted", textureShader);
            dockIconMats[1] = CreateIconMaterial("sliders-horizontal", "muted", textureShader);
            dockIconMats[2] = pinMutedMat;
            for (var i = 0; i < 3; i++)
                if (dockIconMats[i] != null)
                    Tile(panel, WindowLeft + MarginX + 13f * Px + i * (DockIconSize + DockGap), DockY,
                        13f * Px, 13f * Px, -.010f, dockIconMats[i]!);
        }

        // ── Secondary tab bar: filled active pill (Vind style) ──
        var tabSpecs = new[] { "Overview", "Gameplay", "Utilities" };
        var tabX = ContentLeftX + 12f * Px;
        for (var i = 0; i < tabSpecs.Length; i++)
        {
            var w = TabPadX * 2f + tabSpecs[i].Length * 5.6f * Px;
            tabTiles[i] = Tile(panel, tabX + w * .5f, TabBarY, w, TabHeight, -.007f, rail, 8f * Px);
            RecordRestScale(tabTiles[i]);
            tabLabels[i] = Themed(panel, tabX + w * .5f, TabBarY, tabSpecs[i], 9.5f * Px, TextRole.Muted, TextAnchor.MiddleCenter);
            tabLabelWidths[i] = w;
            tabX += w + TabGap;
        }

        // Context line (search/filter status) sits right of the tab bar.
        heading = Themed(panel, tabX + 6f * Px, TabBarY, "", 9f * Px, TextRole.Muted);
        heading.anchor = TextAnchor.MiddleLeft;
        caption = Themed(panel, ContentLeftX, TabBarY + TabHeight * .5f + 10f * Px, "", 7.5f * Px, TextRole.Quiet);
        caption.anchor = TextAnchor.MiddleLeft;

        // ── Hero card (Player Overview): greeting + 6 stat tiles ──
        heroRoot = Child(panel, "Hero card");
        heroRoot.gameObject.SetActive(false);
        Tile(heroRoot, ContentCenterX, HeroY, ContentWidth, HeroHeight, -.006f, card, 10f * Px);
        heroTitle = Themed(heroRoot, ContentLeftX + 14f * Px, HeroY + HeroHeight * .5f - 13f * Px, "", 12f * Px, TextRole.Primary);
        heroTitle.anchor = TextAnchor.MiddleLeft;
        heroSub = Themed(heroRoot, ContentLeftX + 14f * Px, HeroY + HeroHeight * .5f - 27f * Px, "", 8.5f * Px, TextRole.Muted);
        heroSub.anchor = TextAnchor.MiddleLeft;
        for (var i = 0; i < 6; i++)
        {
            var col = i % 3;
            var row = i / 3;
            var x = ContentLeftX + 14f * Px + HeroTileW * .5f + col * (HeroTileW + HeroTileGap);
            var y = HeroGridTop - HeroTileH * .5f - row * (HeroTileH + HeroTileGap);
            heroTileRenderers[i] = Tile(heroRoot, x, y, HeroTileW, HeroTileH, -.008f, rail, 8f * Px);
            heroTileLabels[i] = Themed(heroRoot, x, y + HeroTileH * .5f - 7f * Px, "", 6.5f * Px, TextRole.Quiet, TextAnchor.MiddleCenter);
            heroTileValues[i] = Themed(heroRoot, x, y - 5f * Px, "", 9f * Px, TextRole.Primary, TextAnchor.MiddleCenter);
        }

        // ── Section label above rows (uppercase micro-label) ──
        sectionLabel = Themed(panel, ContentLeftX + 2f * Px, 0f, "", 7f * Px, TextRole.Muted);
        sectionLabel.anchor = TextAnchor.MiddleLeft;

        // ── Module rows: BaseCards (radius 8, 46px tall, 50px pitch) ──
        rowsRoot = Child(panel, "Module rows");
        for (var index = 0; index < RowsPerPage; index++)
        {
            var line = Child(rowsRoot, "Module row");
            line.localPosition = new Vector3(0f, RowY(index), 0f);

            var surface = Tile(line, ContentCenterX, 0f, ContentWidth, RowHeight, -.007f, card, 9f * Px); RecordRestScale(surface);
            var label = Themed(line, 14f * Px, 5f * Px, "", 9.5f * Px, TextRole.Primary);
            label.anchor = TextAnchor.MiddleLeft;
            var detail = Themed(line, 14f * Px, -8f * Px, "", 8f * Px, TextRole.Muted);
            detail.anchor = TextAnchor.MiddleLeft;

            // NullUI switch: 40×22 pill, radius 11
            var chipBg = Tile(line, 0f, 0f, 40f * Px, 22f * Px, -.010f, actionPill, 8f * Px);
            var chipText = Themed(line, 0f, 0f, "", 8f * Px, TextRole.Primary, TextAnchor.MiddleCenter);
            var toggleKnob = Tile(line, 0f, 0f, 16f * Px, 16f * Px, -.013f, white, 8f * Px);
            toggleKnob.gameObject.SetActive(false);
            toggleKnobCurrentX[index] = 0f;
            toggleKnobTargetX[index] = 0f;

            MeshRenderer? dotsIcon = null;

            // NullUI slider: value chip right, thin track at card bottom
            var minusBtn = Tile(line, 0f, 0f, 30f * Px, 30f * Px, -.010f, actionPill, 8f * Px); RecordRestScale(minusBtn);
            var minusLabel = Themed(line, 0f, 0f, "−", 12f * Px, TextRole.Primary, TextAnchor.MiddleCenter);
            var trackBar = Tile(line, 0f, -15f * Px, ContentWidth - 28f * Px, 4f * Px, -.009f, track, 2f * Px);
            var trackFill = Tile(line, 0f, -15f * Px, .010f, 4f * Px, -.010f, accent, 2f * Px);
            var thumb = Tile(line, 0f, -15f * Px, 10f * Px, 14f * Px, -.012f, white, 3f * Px);
            var plusBtn = Tile(line, 0f, 0f, 30f * Px, 30f * Px, -.010f, actionPill, 8f * Px); RecordRestScale(plusBtn);
            var plusLabel = Themed(line, 0f, 0f, "+", 12f * Px, TextRole.Primary, TextAnchor.MiddleCenter);

            rows.Add(new RowView(
                line.gameObject, surface, label, detail, chipBg, chipText, toggleKnob, dotsIcon,
                trackBar, trackFill, thumb, minusBtn, minusLabel, plusBtn, plusLabel));
        }

        // ── Footer: hint left, theme pill + pagination right ──
        message = Themed(panel, WindowLeft + MarginX, FooterY, "", 7f * Px, TextRole.Quiet);
        message.anchor = TextAnchor.MiddleLeft;

        pageBack = Tile(panel, ContentRightX - 12f * Px, FooterY, 26f * Px, 22f * Px, -.007f, actionPill, 7f * Px); RecordRestScale(pageBack);
        pageForward = Tile(panel, ContentRightX - 44f * Px, FooterY, 26f * Px, 22f * Px, -.007f, actionPill, 7f * Px); RecordRestScale(pageForward);
        Themed(panel, ContentRightX - 12f * Px, FooterY, "‹", 11f * Px, TextRole.Primary, TextAnchor.MiddleCenter);
        Themed(panel, ContentRightX - 44f * Px, FooterY, "›", 11f * Px, TextRole.Primary, TextAnchor.MiddleCenter);
        pagination = Themed(panel, ContentRightX - 30f * Px, FooterY, "", 8f * Px, TextRole.Muted, TextAnchor.MiddleCenter);

        themePill = Tile(panel, ContentRightX - 150f * Px, FooterY, 92f * Px, 22f * Px, -.007f, card, 7f * Px); RecordRestScale(themePill);
        themeLabel = Themed(panel, ContentRightX - 150f * Px, FooterY, "Theme: Dark", 7.5f * Px, TextRole.Muted, TextAnchor.MiddleCenter);
    }

    private void BuildIntroLayout(Transform panel)
    {
        // NullUI-styled onboarding: same 560×360 window shell as the hub.
        Tile(panel, 0f, 0f, IntroWidth + .0034f, PanelHeight + .0034f, .005f, rim, ShellRadius + .0017f);
        Tile(panel, 0f, 0f, IntroWidth, PanelHeight, .003f, obsidian, ShellRadius);

        var top = PanelHeight * .5f;
        Themed(panel, -.445f, top - 30f * Px, "AVELIS V3", .0155f, TextRole.Primary);
        Themed(panel, .445f, top - 30f * Px, "v" + Main.Version, .0105f, TextRole.Quiet, TextAnchor.MiddleRight);
        introTitle = Themed(panel, -.445f, top - 78f * Px, "", .0185f, TextRole.Primary);
        introSub = Themed(panel, -.445f, top - 104f * Px, "", .0110f, TextRole.Muted);

        Tile(panel, 0f, top - 122f * Px, .890f, .005f, -.005f, divider, .0025f);
        introProgressBar = Tile(panel, -.445f, top - 122f * Px, .890f, .005f, -.007f, accent, .0025f).transform;

        introPrompt = Themed(panel, -.445f, top - 148f * Px, "", .0125f, TextRole.Primary);

        for (var i = 0; i < 5; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var x = col == 0 ? -.228f : .228f;
            var y = top - 178f * Px - row * 48f * Px;
            if (i == 4) x = 0f;
            langCards[i] = Tile(panel, x, y, .430f, .038f, -.007f, card, 8f * Px); RecordRestScale(langCards[i]);
            langCardTitles[i] = Themed(panel, x, y, HubLocale.LanguageNames[i], .0125f, TextRole.Primary, TextAnchor.MiddleCenter);
        }

        rightHandCard = Tile(panel, -.228f, -.036f, .435f, .150f, -.007f, card, 8f * Px); RecordRestScale(rightHandCard);
        rightHandTitle = Themed(panel, -.228f, .004f, "", .0155f, TextRole.Primary, TextAnchor.MiddleCenter);
        rightHandDetail = Themed(panel, -.228f, -.048f, "", .0105f, TextRole.Muted, TextAnchor.MiddleCenter);

        leftHandCard = Tile(panel, .228f, -.036f, .435f, .150f, -.007f, card, 8f * Px); RecordRestScale(leftHandCard);
        leftHandTitle = Themed(panel, .228f, .004f, "", .0155f, TextRole.Primary, TextAnchor.MiddleCenter);
        leftHandDetail = Themed(panel, .228f, -.048f, "", .0105f, TextRole.Muted, TextAnchor.MiddleCenter);

        readyBanner = Themed(panel, 0f, -.035f, "", .0165f, TextRole.Accent, TextAnchor.MiddleCenter);

        Tile(panel, 0f, -.222f, .890f, .0014f, -.004f, divider);
        introSkipBtn = Tile(panel, -.350f, -.262f, .190f, .038f, -.007f, actionPill, 8f * Px); RecordRestScale(introSkipBtn);
        introSkipLabel = Themed(panel, -.350f, -.262f, "", .0115f, TextRole.Muted, TextAnchor.MiddleCenter);

        introBackBtn = Tile(panel, .110f, -.262f, .190f, .038f, -.007f, actionPill, 8f * Px); RecordRestScale(introBackBtn);
        introBackLabel = Themed(panel, .110f, -.262f, "", .0115f, TextRole.Primary, TextAnchor.MiddleCenter);

        introNextBtn = Tile(panel, .335f, -.262f, .220f, .038f, -.007f, accent, 8f * Px); RecordRestScale(introNextBtn);
        introNextLabel = Themed(panel, .335f, -.262f, "", .0122f, TextRole.OnAccent, TextAnchor.MiddleCenter);
    }

    private void SetIntroProgress(float fraction)
    {
        if (introProgressBar == null) return;
        fraction = Mathf.Clamp(fraction, .05f, 1f);
        var y = PanelHeight * .5f - 122f * Px;
        var width = .890f * fraction;
        introProgressBar.localScale = new Vector3(width, .005f, 1f);
        introProgressBar.localPosition = new Vector3(-.445f + width * .5f, y, -.007f);
    }

    private void BuildKeyboard()
    {
        log.Msg("VR panel V3: building NullUI search keyboard.");
        keyboardRoot = Child(hubRoot!, "Search keyboard");
        keyboardRoot.gameObject.SetActive(false);

        // Keyboard overlay covers the content zone between tab bar and footer.
        var kbTop = TabBarY - TabHeight * .5f - 10f * Px;
        var kbBottom = FooterY + 18f * Px;
        var kbH = kbTop - kbBottom;
        Tile(keyboardRoot, ContentCenterX, (kbTop + kbBottom) * .5f, ContentWidth + 4f * Px, kbH, -.012f, kbPanel, 10f * Px);

        var queryY = kbTop - 26f * Px;
        Tile(keyboardRoot, ContentCenterX, queryY, ContentWidth - 20f * Px, 30f * Px, -.014f, card, 8f * Px);
        queryView = Themed(keyboardRoot, ContentLeftX + 14f * Px, queryY, "", 10f * Px, TextRole.Primary);
        queryView.anchor = TextAnchor.MiddleLeft;

        for (var row = 0; row < KeyboardRows.Length; row++)
        {
            var keys = KeyboardRows[row];
            var y = queryY - 34f * Px - row * 44f * Px;
            for (var col = 0; col < keys.Length; col++)
            {
                var x = ContentLeftX + ContentWidth * .5f + (col - (keys.Length - 1) * .5f) * 52f * Px;
                BuildKey(keys[col].ToString(), x, y, 48f * Px, false);
            }
        }

        var actionY = queryY - 34f * Px - 4 * 44f * Px;
        BuildKey("Cancel", ContentLeftX + 42f * Px, actionY, 72f * Px, false);
        BuildKey("Space", ContentLeftX + 122f * Px, actionY, 112f * Px, false);
        BuildKey("Delete", ContentLeftX + 242f * Px, actionY, 72f * Px, false);
        BuildKey("Clear", ContentLeftX + 322f * Px, actionY, 66f * Px, false);
        BuildKey("Apply", ContentLeftX + 396f * Px, actionY, 72f * Px, true);
    }

    private void BuildKey(string key, float x, float y, float width, bool primary)
    {
        var surface = Tile(keyboardRoot!, x, y, width, 38f * Px, -.015f, primary ? accent : actionPill, 8f * Px);
        RecordRestScale(surface);
        Themed(keyboardRoot!, x, y, key, 10f * Px, primary ? TextRole.OnAccent : TextRole.Primary, TextAnchor.MiddleCenter);
        keyTargets.Add((key, Box(x, y, width, 38f * Px), surface));
    }

    private void BuildBeam(Transform panel)
    {
        var pointer = Child(panel, "Controller pointer").gameObject;
        try
        {
            var line = pointer.AddComponent<LineRenderer>();
            if (line == null) throw new InvalidOperationException("LineRenderer is unavailable.");
            line.enabled = false;
            line.sharedMaterial = white;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = .0016f;
            line.endWidth = .0012f;
            beam = line;
        }
        catch (Exception exception)
        {
            Object.Destroy(pointer);
            log.Warning($"VR panel: using cursor without pointer beam: {exception.GetBaseException().Message}");
        }
    }

    private void BuildAudio(GameObject host)
    {
        try
        {
            audioSource = host.AddComponent<AudioSource>();
            if (audioSource == null) return;
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;
            audioSource.volume = .35f;
            tapClip = CreateToneClip("AvelisTap", 880f, 1180f, .028f, .18f);
            openClip = CreateToneClip("AvelisOpen", 440f, 660f, .16f, .20f);
            readyClip = CreateToneClip("AvelisReady", 523.25f, 783.99f, .28f, .24f);
        }
        catch (Exception ex)
        {
            log.Warning("VR panel: UI audio disabled: " + ex.GetBaseException().Message);
            audioSource = null;
        }
    }

    private AudioClip CreateToneClip(string name, float startHz, float endHz, float seconds, float gain)
    {
        const int rate = 44100;
        var count = Math.Max(64, (int)(rate * seconds));
        var data = new float[count];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var time = i / (float)rate;
            var freq = Mathf.Lerp(startHz, endHz, t);
            var env = Mathf.Sin(Mathf.Min(1f, t * 12f) * MathF.PI * .5f) * Mathf.Exp(-4.5f * t);
            var wave = Mathf.Sin(2f * MathF.PI * freq * time) + .35f * Mathf.Sin(2f * MathF.PI * (freq * 1.5f) * time);
            data[i] = wave * env * gain;
        }
        var clip = AudioClip.Create(name, count, 1, rate, false);
        clip.SetData(new Il2CppStructArray<float>(data), 0);
        assets.Add(clip);
        return clip;
    }

    private void PlaySound(AudioClip? clip, float volumeScale)
    {
        if (audioSource == null || clip == null || !menu.Settings.UiAudio.On) return;
        try { audioSource.PlayOneShot(clip, volumeScale); }
        catch { }
    }

    /// <summary>
    /// V7 hero card (Vind "System Info" pattern): greeting line plus a 3×2
    /// grid of live stat tiles. Values refresh whenever the panel redraws.
    /// </summary>
    private void DrawHero()
    {
        if (heroRoot == null) return;

        var hour = DateTime.Now.Hour;
        var greeting = hour switch
        {
            < 5 => "Up late",
            < 12 => "Good morning",
            < 18 => "Good afternoon",
            _ => "Good evening",
        };
        heroTitle!.text = $"{greeting}, Operator";
        heroSub!.text = Clip(menu.RuntimeStatus, 60);

        var (ping, players, networked, avatar) = menu.SessionStats();
        var health = player.HealthRegenLabel;
        var tiles = new (string Label, string Value)[]
        {
            ("FPS", Mathf.RoundToInt(fpsSmoothed).ToString()),
            ("PING", networked ? $"{ping} ms" : "—"),
            ("PLAYERS", networked ? players.ToString() : "Solo"),
            ("HEALTH", Clip(health, 12)),
            ("AVATAR", Clip(avatar, 14)),
            ("MODE", networked ? "Fusion" : "Solo"),
        };
        for (var i = 0; i < 6 && i < tiles.Length; i++)
        {
            heroTileLabels[i]!.text = tiles[i].Label;
            heroTileValues[i]!.text = tiles[i].Value;
        }
    }

    private List<ModuleEntry> BuildFilteredEntries()
    {
        var list = new List<ModuleEntry>();
        var needle = moduleFilter.Trim();
        for (var s = 0; s < menu.Sections.Length; s++)
        {
            foreach (var r in menu.Sections[s].Rows)
            {
                if (needle.Length == 0 || r.Title.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    list.Add(new ModuleEntry(s, r));
            }
        }
        return list;
    }

    private void Draw()
    {
        SetFocus(null);
        dirty = false;
        seenRevision = menu.Revision;
        targets.Clear();

        if (hubRoot != null) hubRoot.gameObject.SetActive(!introMode);
        if (introRoot != null) introRoot.gameObject.SetActive(introMode);

        if (introMode)
        {
            DrawIntro();
            return;
        }

        var lang = HubLocale.Clamp(menu.Settings);
        var section = menu.Sections[sectionIndex];
        var secTitle = HubLocale.SectionTitle(lang, sectionIndex, section.Title);
        var secDesc = HubLocale.SectionDesc(lang, sectionIndex, section.Description);

        if (headerPinBtn != null)
        {
            headerPinBtn.sharedMaterial = pinnedInWorld ? accent : actionPill;
            if (headerPinIcon != null && pinMutedMat != null)
                headerPinIcon.sharedMaterial = pinnedInWorld && pinWhiteMat != null ? pinWhiteMat : pinMutedMat;
            Add(HeaderBtnX(2), TopbarMidY, 26f * Px, 26f * Px, TogglePinInWorld, headerPinBtn);
        }

        // Topbar control buttons (NullUI: search, settings, pin, close)
        if (headerSearchBtn != null)
        {
            headerSearchBtn.sharedMaterial = moduleSearchMode ? accent : actionPill;
            if (headerSearchIcon != null && searchMutedMat != null)
                headerSearchIcon.sharedMaterial = moduleSearchMode && searchWhiteMat != null ? searchWhiteMat : searchMutedMat;
            Add(HeaderBtnX(0), TopbarMidY, 26f * Px, 26f * Px, () =>
            {
                editing = null;
                moduleSearchMode = true;
                query = moduleFilter;
            }, headerSearchBtn);
        }
        if (headerGearBtn != null)
        {
            Add(HeaderBtnX(1), TopbarMidY, 26f * Px, 26f * Px, () =>
            {
                editing = null;
                moduleSearchMode = false;
                moduleFilter = "";
                sectionIndex = menu.Sections.Length - 1;
                pageIndex = 0;
                contentTab = 0;
            }, headerGearBtn);
        }
        if (headerCloseBtn != null) Add(HeaderBtnX(3), TopbarMidY, 26f * Px, 26f * Px, Deactivate, headerCloseBtn);

        if (themePill != null && themeLabel != null)
        {
            themeLabel.text = ui.Theme == "dark" ? "Theme: Dark" : "Theme: Light";
            Add(ContentRightX - 150f * Px, FooterY, 92f * Px, 22f * Px, () => ToggleTheme(), themePill);
        }

        // Dock buttons (V7): theme, audio, world-pin
        for (var i = 0; i < 3; i++)
        {
            var dockIndex = i;
            var x = WindowLeft + MarginX + 13f * Px + i * (DockIconSize + DockGap);
            Add(x, DockY, DockIconSize, DockIconSize, () =>
            {
                switch (dockIndex)
                {
                    case 0:
                        ToggleTheme();
                        break;
                    case 1:
                        menu.Settings.UiAudio.Value = menu.Settings.UiAudio.On ? 0f : 1f;
                        menu.Settings.Save();
                        menu.SetStatus(menu.Settings.UiAudio.On ? "UI audio on." : "UI audio muted.");
                        PlaySound(tapClip, .4f);
                        break;
                    default:
                        TogglePinInWorld();
                        break;
                }
            }, dockTiles[i]);
            if (dockTiles[i] != null)
                dockTiles[i]!.sharedMaterial = dockIndex switch
                {
                    0 => ui.Theme == "light" ? accent : actionPill,
                    1 => menu.Settings.UiAudio.On ? actionPill : accent,
                    _ => pinnedInWorld ? accent : actionPill,
                };
        }

        // Grouped sidebar items (V7): group micro-labels + nav pills
        var groupIndex = 0;
        foreach (var (kind, y, index) in SidebarRows())
        {
            if (kind == "label")
            {
                if (groupIndex < sidebarGroupLabels.Count)
                {
                    var (label, _) = SidebarGroups[groupIndex];
                    sidebarGroupLabels[groupIndex].text = label.ToUpperInvariant();
                }
                groupIndex++;
                continue;
            }
            var tab = index;
            var isActive = !moduleSearchMode && moduleFilter.Length == 0 && tab == sectionIndex;
            navTiles[index].sharedMaterial = isActive ? activeNav : rail;
            navLabels[index].text = HubLocale.SectionTitle(lang, index, menu.Sections[index].Title);
            navLabels[index].color = isActive ? Bright : Muted;
            if (navIcons[index] != null)
                navIcons[index].sharedMaterial = isActive ? navIconActiveMats[index] : navIconMats[index];
            Add(WindowLeft + SidebarWidth * .5f, y, SidebarWidth - 2f * MarginX, NavItemHeight, () =>
            {
                sectionIndex = tab;
                pageIndex = 0;
                contentTab = 0;
                editing = null;
                moduleSearchMode = false;
                moduleFilter = "";
            }, navTiles[index]);
        }

        // Secondary tab bar (V7): Overview / Gameplay / Utilities
        var tabX = ContentLeftX + 12f * Px;
        var tabNames = new[] { "Overview", "Gameplay", "Utilities" };
        for (var i = 0; i < 3; i++)
        {
            var captured = i;
            var w = TabPadX * 2f + tabNames[i].Length * 5.6f * Px;
            var active = i == contentTab;
            if (tabTiles[i] != null)
                tabTiles[i]!.sharedMaterial = active ? activeNav : rail;
            if (tabLabels[i] != null)
                tabLabels[i]!.color = active ? Bright : Muted;
            var cx = tabX + w * .5f;
            Add(cx, TabBarY, w, TabHeight, () =>
            {
                contentTab = captured;
                pageIndex = 0;
            }, tabTiles[i]);
            tabX += w + TabGap;
        }

        var filteringModules = moduleFilter.Length > 0 && !moduleSearchMode;

        if (moduleSearchMode)
        {
            heading!.text = "· searching all categories";
            caption!.text = "";
        }
        else if (editing != null)
        {
            heading!.text = $"· {Clip(HubLocale.SearchTitle(lang), 24)}";
            caption!.text = Clip(HubLocale.SearchHint(lang, menu.Settings.LeftHanded.On), 30);
        }
        else if (filteringModules)
        {
            heading!.text = $"· filter: {Clip(moduleFilter, 14)}";
            caption!.text = "Select any category to clear";
        }
        else
        {
            heading!.text = "";
            caption!.text = "";
        }

        var statusText = string.IsNullOrWhiteSpace(menu.Status) ? HubLocale.ControlHint(menu.Settings) : menu.Status;
        message!.text = Clip(statusText, 50);

        var showKeyboard = editing != null || moduleSearchMode;
        if (showKeyboard && keyboardRoot == null) BuildKeyboard();
        rowsRoot!.gameObject.SetActive(!showKeyboard);
        if (keyboardRoot != null) keyboardRoot.gameObject.SetActive(showKeyboard);

        if (showKeyboard)
        {
            queryView!.text = query.Length == 0 ? "Type to filter…" : Clip(query, 42);
            pagination!.text = "KEYS";
            pageBack!.sharedMaterial = actionPill;
            pageForward!.sharedMaterial = actionPill;
            foreach (var key in keyTargets)
            {
                var name = key.Key;
                targets.Add(new Target(key.Bounds, _ => UseKey(name), key.Surface));
            }
            return;
        }

        // V7 entries: the secondary tab filters rows. Overview shows a hero
        // card (Player) + first rows; Gameplay = gameplay rows; Utilities =
        // non-gameplay rows. Search/filter overrides the tabs.
        List<ModuleEntry> entries;
        if (filteringModules)
            entries = BuildFilteredEntries();
        else if (contentTab > 0)
            entries = section.Rows
                .Where(r => menu.Enabled(r) || r.Setting != null)
                .Where(r => (contentTab == 1) == r.Gameplay)
                .Select(r => new ModuleEntry(sectionIndex, r)).ToList();
        else
            entries = section.Rows.Select(r => new ModuleEntry(sectionIndex, r)).ToList();

        // V7: hero card + section label + rows shift depending on page type.
        var heroVisible = contentTab == 0 && !filteringModules && moduleSearchMode == false && editing == null && sectionIndex == 0;
        if (heroRoot != null) heroRoot.gameObject.SetActive(heroVisible);

        // Hero pages show one row fewer (footer clearance).
        var effectiveRows = heroVisible ? 3 : 4;
        var pages = Math.Max(1, (entries.Count + effectiveRows - 1) / effectiveRows);
        pageIndex = Mathf.Clamp(pageIndex, 0, pages - 1);
        pagination!.text = $"{pageIndex + 1} / {pages}";
        pageBack!.sharedMaterial = pageIndex > 0 ? activeNav : actionPill;
        pageForward!.sharedMaterial = pageIndex + 1 < pages ? activeNav : actionPill;
        if (pageIndex > 0) Add(ContentRightX - 12f * Px, FooterY, 26f * Px, 22f * Px, () => pageIndex--, pageBack);
        if (pageIndex + 1 < pages) Add(ContentRightX - 44f * Px, FooterY, 26f * Px, 22f * Px, () => pageIndex++, pageForward);

        var rowsTop = heroVisible ? RowsY0Hero : RowsY0Plain;
        if (sectionLabel != null)
        {
            // Label sits in the gap above the rows: 4px + 7px label + 4px.
            var labelY = rowsTop + RowHeight * .5f + 8f * Px;
            sectionLabel.transform.localPosition = new Vector3(ContentLeftX + 2f * Px, labelY, -.018f);
            sectionLabel.text = heroVisible ? "QUICK ACTIONS" : contentTab == 2 ? "UTILITIES" : "GAMEPLAY";
            sectionLabel.color = Muted;
        }
        if (heroVisible) DrawHero();

        // NullUI switch geometry: 40×22 pill anchored 14px from the card's
        // right edge; 16px knob inset 3px / 19px when on.
        var switchRight = ContentLeftX + ContentWidth - 14f * Px;
        var switchLeft = switchRight - 40f * Px;
        var switchMidX = (switchRight + switchLeft) * .5f;
        var knobOn = switchRight - 19f * Px;
        var knobOff = switchLeft + 3f * Px;

        for (var index = 0; index < rows.Count; index++)
        {
            var view = rows[index];
            if (heroVisible && index >= 3)
            {
                view.Root.SetActive(false);
                toggleKnobVisible[index] = false;
                view.ToggleKnob.gameObject.SetActive(false);
                continue;
            }
            var entryIndex = pageIndex * effectiveRows + index;
            view.Root.SetActive(entryIndex < entries.Count);
            if (entryIndex >= entries.Count)
            {
                toggleKnobVisible[index] = false;
                view.ToggleKnob.gameObject.SetActive(false);
                continue;
            }

            var row = entries[entryIndex].Row;
            var detail = row.Value?.Invoke();
            var available = menu.Enabled(row);
            var ordinate = rowsTop - index * RowPitch;
            view.Root.transform.localPosition = new Vector3(0f, ordinate, 0f);

            var isToggle = row.Setting?.Toggle == true;
            var isSlider = row.Setting?.Toggle == false;
            var isToggleOn = isToggle && row.Setting!.On && available;

            // NullUI BaseCard: white@4% surface, hairline stroke. The ON
            // state is shown by the switch itself, never by the label.
            view.Surface.sharedMaterial = card;
            view.Label.text = Clip(row.Title, isSlider ? 24 : 30);
            view.Label.color = !available ? Quiet : Bright;
            view.Label.transform.localPosition = new Vector3(14f * Px, string.IsNullOrEmpty(detail) ? 0f : 5f * Px, -.018f);

            view.Detail.text = Clip(detail ?? "", isSlider ? 26 : 34);
            view.Detail.color = isToggleOn ? new Color(1f, 1f, 1f, .82f) : Muted;
            view.Detail.transform.localPosition = new Vector3(14f * Px, -8f * Px, -.018f);

            view.Track.gameObject.SetActive(isSlider);
            view.TrackFill.gameObject.SetActive(isSlider);
            view.Thumb.gameObject.SetActive(isSlider);
            view.MinusBtn.gameObject.SetActive(isSlider);
            view.MinusLabel.gameObject.SetActive(isSlider);
            view.PlusBtn.gameObject.SetActive(isSlider);
            view.PlusLabel.gameObject.SetActive(isSlider);
            if (view.DotsIcon != null) view.DotsIcon.gameObject.SetActive(false);

            if (row.Setting is { } setting)
            {
                if (setting.Toggle)
                {
                    // NullUI switch: 40×22 pill, radius 11, right-inset 14px.
                    view.ChipBg.transform.localPosition = new Vector3(switchMidX, 0f, -.010f);
                    view.ChipBg.transform.localScale = new Vector3(40f * Px, 22f * Px, 1f);
                    view.ChipBg.sharedMaterial = isToggleOn ? pillOn : pillOff;
                    view.ChipText.gameObject.SetActive(false);
                    if (available)
                    {
                        toggleKnobVisible[index] = true;
                        toggleKnobTargetX[index] = setting.On ? knobOn : knobOff;
                        view.ToggleKnob.gameObject.SetActive(true);
                        view.ToggleKnob.transform.localPosition = new Vector3(toggleKnobCurrentX[index], 0f, -.013f);
                        view.ToggleKnob.sharedMaterial = setting.On ? knobDark : white;
                        view.ToggleKnob.transform.localScale = new Vector3(16f * Px, 16f * Px, 1f);
                        Add(ContentCenterX, ordinate, ContentWidth, RowHeight, () => menu.Activate(row, setting.On ? 0f : 1f), view.Surface);
                    }
                    else
                    {
                        toggleKnobVisible[index] = false;
                        view.ToggleKnob.gameObject.SetActive(false);
                    }
                }
                else
                {
                    toggleKnobVisible[index] = false;
                    view.ToggleKnob.gameObject.SetActive(false);

                    // NullUI slider: value chip top-right, thin white
                    // track hugging the card bottom (-15px).
                    var rate = Mathf.InverseLerp(setting.Minimum, setting.Maximum, setting.Value);
                    var trackLeft = 14f * Px;
                    var trackWidth = ContentWidth - 28f * Px;
                    var fillWidth = Mathf.Max(4f * Px, trackWidth * rate);

                    view.ChipBg.transform.localPosition = new Vector3(ContentWidth - 36f * Px, 11f * Px, -.010f);
                    view.ChipBg.transform.localScale = new Vector3(58f * Px, 20f * Px, 1f);
                    view.ChipBg.sharedMaterial = actionPill;
                    view.ChipText.gameObject.SetActive(true);
                    view.ChipText.transform.localPosition = new Vector3(ContentWidth - 36f * Px, 11f * Px, -.018f);
                    view.ChipText.color = available ? Muted : Color.Lerp(Muted, Quiet, .35f);
                    view.ChipText.text = available ? HubMenu.Format(setting) : "Lock";

                    view.Track.transform.localScale = new Vector3(trackWidth, 4f * Px, 1f);
                    view.Track.transform.localPosition = new Vector3(trackLeft + trackWidth * .5f, -15f * Px, -.009f);
                    view.TrackFill.transform.localScale = new Vector3(fillWidth, 4f * Px, 1f);
                    view.TrackFill.transform.localPosition = new Vector3(trackLeft + fillWidth * .5f, -15f * Px, -.010f);
                    view.Thumb.transform.localPosition = new Vector3(trackLeft + trackWidth * rate, -15f * Px, -.012f);
                    view.Thumb.sharedMaterial = available ? white : divider;
                    view.Thumb.transform.localScale = new Vector3(10f * Px, 14f * Px, 1f);

                    var minusX = ContentWidth - 22f * Px;
                    var plusX = ContentWidth - 150f * Px;
                    view.MinusBtn.transform.localPosition = new Vector3(minusX, -2f * Px, -.010f);
                    view.MinusLabel.transform.localPosition = new Vector3(minusX, -2f * Px, -.018f);
                    view.PlusBtn.transform.localPosition = new Vector3(plusX, -2f * Px, -.010f);
                    view.PlusLabel.transform.localPosition = new Vector3(plusX, -2f * Px, -.018f);
                    view.MinusLabel.color = view.PlusLabel.color = available ? Bright : Quiet;

                    if (available)
                    {
                        Add(ContentLeftX + minusX, ordinate - 11f * Px, 30f * Px, 30f * Px, () => menu.Activate(row, setting.Value - setting.Step), view.MinusBtn);
                        Add(ContentLeftX + plusX, ordinate - 11f * Px, 30f * Px, 30f * Px, () => menu.Activate(row, setting.Value + setting.Step), view.PlusBtn);
                        targets.Add(new Target(Box(ContentCenterX, ordinate, ContentWidth, RowHeight), part => menu.Activate(row, Mathf.Lerp(setting.Minimum, setting.Maximum, part)), null, row, setting));
                    }
                }
            }
            else
            {
                toggleKnobVisible[index] = false;
                view.ToggleKnob.gameObject.SetActive(false);
                view.ChipText.gameObject.SetActive(false);

                var isSearchAction = available && row.Search != null;
                // NullUI action rows end in a small filled chip (radius 8).
                var chipX = isSearchAction ? ContentLeftX + ContentWidth - 44f * Px : ContentLeftX + ContentWidth - 36f * Px;
                var chipW = isSearchAction ? 60f * Px : 44f * Px;
                view.ChipBg.transform.localPosition = new Vector3(chipX, 0f, -.010f);
                view.ChipBg.transform.localScale = new Vector3(chipW, 22f * Px, 1f);
                view.ChipBg.sharedMaterial = available ? actionPill : pillOff;

                if (available)
                {
                    view.ChipText.gameObject.SetActive(true);
                    view.ChipText.transform.localPosition = new Vector3(chipX, 0f, -.018f);
                    view.ChipText.color = Bright;
                    view.ChipText.text = isSearchAction ? "Search" : "Run";
                    Add(ContentCenterX, ordinate, ContentWidth, RowHeight, () =>
                    {
                        if (row.Search != null)
                        {
                            editing = row;
                            moduleSearchMode = false;
                            query = detail ?? "";
                        }
                        else
                        {
                            menu.Activate(row);
                        }
                    }, view.Surface);
                }
            }
        }
    }

    private void DrawIntro()
    {
        var lang = HubLocale.Clamp(menu.Settings);
        var leftHanded = menu.Settings.LeftHanded.On;

        introTitle!.text = HubLocale.IntroTitle(lang);
        introSub!.text = HubLocale.Welcome(lang);
        introPrompt!.text = introStep switch
        {
            0 => HubLocale.Step1Prompt(lang),
            1 => HubLocale.Step2Prompt(lang),
            _ => HubLocale.Ready(lang)
        };

        var showLang = introStep == 0;
        var showHand = introStep == 1;
        var showReady = introStep == 2;

        for (var i = 0; i < 5; i++)
        {
            langCards[i].gameObject.SetActive(showLang);
            langCardTitles[i].gameObject.SetActive(showLang);
            if (!showLang) continue;
            var picked = i == lang;
            langCards[i].sharedMaterial = picked ? accent : card;
            langCardTitles[i].color = picked ? OnAccentText : Bright;
            var choice = i;
            var col = i % 2;
            var row = i / 2;
            var x = i == 4 ? 0f : (col == 0 ? -.228f : .228f);
            var y = .026f - row * .076f;
            Add(x, y, .430f, .058f, () =>
            {
                menu.Settings.Language.Value = choice;
                menu.Settings.Save();
                menu.Invalidate();
            }, langCards[i]);
        }

        rightHandCard!.gameObject.SetActive(showHand);
        rightHandTitle!.gameObject.SetActive(showHand);
        rightHandDetail!.gameObject.SetActive(showHand);
        leftHandCard!.gameObject.SetActive(showHand);
        leftHandTitle!.gameObject.SetActive(showHand);
        leftHandDetail!.gameObject.SetActive(showHand);

        if (showHand)
        {
            rightHandTitle.text = HubLocale.HandTitle(lang, false);
            rightHandDetail.text = HubLocale.HandDetail(lang, false);
            leftHandTitle.text = HubLocale.HandTitle(lang, true);
            leftHandDetail.text = HubLocale.HandDetail(lang, true);

            rightHandCard.sharedMaterial = !leftHanded ? accent : card;
            rightHandTitle.color = !leftHanded ? OnAccentText : Bright;
            rightHandDetail.color = !leftHanded ? new Color(1f, 1f, 1f, .85f) : Muted;

            leftHandCard.sharedMaterial = leftHanded ? accent : card;
            leftHandTitle.color = leftHanded ? OnAccentText : Bright;
            leftHandDetail.color = leftHanded ? new Color(1f, 1f, 1f, .85f) : Muted;

            Add(-.228f, -.036f, .435f, .180f, () =>
            {
                menu.Settings.LeftHanded.Value = 0f;
                menu.Settings.WristAnchor.Value = 0f;
                menu.Settings.Save();
                menu.SetStatus(HubLocale.ControlHint(menu.Settings));
            }, rightHandCard);
            Add(.228f, -.036f, .435f, .180f, () =>
            {
                menu.Settings.LeftHanded.Value = 1f;
                menu.Settings.WristAnchor.Value = 0f;
                menu.Settings.Save();
                menu.SetStatus(HubLocale.ControlHint(menu.Settings));
            }, leftHandCard);
        }

        readyBanner!.gameObject.SetActive(showReady);
        if (showReady) readyBanner.text = HubLocale.Ready(lang);

        introSkipBtn!.gameObject.SetActive(introStep < 2);
        introSkipLabel!.gameObject.SetActive(introStep < 2);
        introBackBtn!.gameObject.SetActive(introStep == 1);
        introBackLabel!.gameObject.SetActive(introStep == 1);
        introNextBtn!.gameObject.SetActive(introStep < 2);
        introNextLabel!.gameObject.SetActive(introStep < 2);

        if (introStep == 0)
        {
            SetIntroProgress(.34f);
            introSkipLabel.text = HubLocale.Skip(lang);
            introNextLabel.text = HubLocale.Continue(lang);
            Add(-.350f, -.272f, .190f, .046f, CompleteIntroNow, introSkipBtn);
            Add(.335f, -.272f, .220f, .046f, () => { introStep = 1; }, introNextBtn);
        }
        else if (introStep == 1)
        {
            SetIntroProgress(.68f);
            introSkipLabel.text = HubLocale.Skip(lang);
            introBackLabel.text = HubLocale.Back(lang);
            introNextLabel.text = HubLocale.Launch(lang);
            Add(-.350f, -.272f, .190f, .046f, CompleteIntroNow, introSkipBtn);
            Add(.110f, -.272f, .190f, .046f, () => { introStep = 0; }, introBackBtn);
            Add(.335f, -.272f, .220f, .046f, () =>
            {
                introStep = 2;
                readyStartedAt = Time.unscaledTime;
                PlaySound(readyClip, .50f);
                player.PulseHaptic(.05f, .45f);
            }, introNextBtn);
        }
        else
        {
            SetIntroProgress(1f);
        }
    }

    private void CompleteIntroNow()
    {
        menu.Settings.IntroCompleted.Value = 1f;
        menu.Settings.Save();
        introMode = false;
        PlaySound(readyClip, .4f);
        menu.Invalidate();
    }

    private void UseKey(string key)
    {
        switch (key)
        {
            case "Cancel":
                editing = null;
                moduleSearchMode = false;
                break;
            case "Apply":
                if (moduleSearchMode)
                {
                    moduleFilter = query.Trim();
                    moduleSearchMode = false;
                    pageIndex = 0;
                }
                else if (editing != null)
                {
                    menu.Activate(editing, search: query);
                    editing = null;
                }
                break;
            case "Delete":
                if (query.Length > 0) query = query[..^1];
                break;
            case "Clear":
                query = "";
                if (moduleSearchMode) moduleFilter = "";
                break;
            default:
                if (query.Length < 48) query += key == "Space" ? " " : key;
                break;
        }
    }

    private TextMesh Themed(Transform parent, float x, float y, string text, float size, TextRole role, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        // V4: global readability boost — every label ~20% larger than V3.
        var mesh = Text(parent, x, y, text, size * 1.20f, RoleColor(role), anchor);
        themedTexts.Add((mesh, role));
        return mesh;
    }

    private void Add(float x, float y, float width, float height, Action select, MeshRenderer? surface) =>
        targets.Add(new Target(Box(x, y, width, height), _ => select(), surface));

    private static Rect Box(float x, float y, float width, float height) => new(x - width / 2f, y - height / 2f, width, height);

    private bool ActiveShellContains(Vector3 point) => introMode
        ? InRoundedRect(point.x, point.y, IntroWidth, PanelHeight, ShellRadius)
        : InRoundedRect(point.x - WindowCenterX, point.y, WindowWidth, PanelHeight, ShellRadius);

    private static bool InRoundedRect(float dx, float dy, float width, float height, float radius)
    {
        var cornerX = Mathf.Max(0f, Mathf.Abs(dx) - (width * .5f - radius));
        var cornerY = Mathf.Max(0f, Mathf.Abs(dy) - (height * .5f - radius));
        return cornerX * cornerX + cornerY * cornerY <= radius * radius;
    }

    private Material? CreateIconMaterial(string name, string role, Shader shader)
    {
        var content = IconGlyphs.Get(name);
        if (content == null || content.Length != 1024) return null;
        var texture = new Texture2D(32, 32, TextureFormat.RGBA32, false, false);
        assets.Add(texture);
        var tint = role switch
        {
            "accent" => AccentText,
            "primary" => Bright,
            "white" => Color.white,
            _ => Muted
        };
        GlassTextures.PaintGlyph(texture, content, tint);
        var material = Material(shader, Color.white, 3003);
        material.mainTexture = texture;
        iconTextures.Add((texture, content, role));
        return material;
    }

    /// <summary>
    /// Decodes the embedded AVELIS V3 wordmark (4-bit alpha mask, RLE) into a
    /// white-on-transparent RGBA texture on Sprites/Default, which honors the
    /// alpha and multiplies by the tint. Returns null when textures are
    /// unavailable so the caller can fall back.
    /// </summary>
    private Material? WordmarkMaterial(Shader? shader)
    {
        if (shader == null) return null;
        try
        {
            const int w = AvelisWordmark.Width;
            const int h = AvelisWordmark.Height;
            log.Msg($"VR panel: wordmark decoding {w}x{h} mask ({AvelisWordmark.Mask.Length} hex chars).");

            // Decode RLE ((run, nibble) pairs) into a bottom-up RGBA buffer:
            // Unity's first pixel is the bottom-left, the mask's is top-left.
            var pixels = new byte[w * h * 4];
            var hex = AvelisWordmark.Mask;
            var dst = 0;
            for (var pair = 0; pair < hex.Length; pair += 4)
            {
                var run = Convert.ToByte(hex.Substring(pair, 2), 16);
                var nibble = Convert.ToByte(hex.Substring(pair + 2, 2), 16);
                var alpha = (byte)(nibble * 17); // 0..15 → 0..255
                for (var r = 0; r < run; r++)
                {
                    // dst walks top-down in mask order; map to bottom-up rows.
                    var maskIndex = dst;
                    var row = maskIndex / w;                 // 0 = top
                    var col = maskIndex - row * w;
                    var bottomRow = h - 1 - row;
                    var o = (bottomRow * w + col) * 4;
                    pixels[o] = 255;
                    pixels[o + 1] = 255;
                    pixels[o + 2] = 255;
                    pixels[o + 3] = alpha;
                    dst++;
                }
            }

            log.Msg("VR panel: wordmark mask decoded; creating texture.");
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            assets.Add(texture);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            // Same upload pattern as GlassTextures (proven on-device).
            texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
            texture.Apply(false, true);
            log.Msg("VR panel: wordmark texture uploaded; creating material.");

            var material = Material(shader, Color.white, 3003);
            material.mainTexture = texture;
            log.Msg("VR panel: wordmark ready.");
            return material;
        }
        catch (Exception exception)
        {
            log.Warning($"VR panel: wordmark texture failed: {exception.GetBaseException().Message}");
            return null;
        }
    }

    private Shader? FindShader(string name)
    {
        try
        {
            var shader = Shader.Find(name);
            return shader != null && shader.isSupported ? shader : null;
        }
        catch (Exception exception)
        {
            log.Warning($"VR panel: shader {name} is unavailable: {exception.GetBaseException().Message}");
            return null;
        }
    }

    private Material Material(Shader shader, Color color, int queue)
    {
        var material = new Material(shader);
        assets.Add(material);
        material.renderQueue = queue;
        material.mainTexture = GlassTextures.Solid(color);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        else if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
        return material;
    }

    private Mesh CreateQuad() => CreateMesh(new Vector3[]
    {
        new(-.5f, -.5f, 0f), new(-.5f, .5f, 0f), new(.5f, .5f, 0f), new(.5f, -.5f, 0f)
    }, new[] { 0, 1, 2, 0, 2, 3 });

    private Mesh RoundedMesh(float width, float height, float radius)
    {
        var shape = (width, height, radius);
        if (roundedMeshes.TryGetValue(shape, out var cached)) return cached;
        const int cornerSteps = 6;
        const int perimeter = 4 * (cornerSteps + 1);
        var vertices = new Vector3[perimeter + 1];
        var triangles = new int[perimeter * 3];
        var radiusX = Mathf.Min(.49f, radius / width);
        var radiusY = Mathf.Min(.49f, radius / height);
        for (var corner = 0; corner < 4; corner++)
        {
            var centerX = (.5f - radiusX) * (corner < 2 ? 1f : -1f);
            var centerY = (.5f - radiusY) * (corner is 0 or 3 ? 1f : -1f);
            for (var step = 0; step <= cornerSteps; step++)
            {
                var angle = MathF.PI * .5f * (1f - corner - step / (float)cornerSteps);
                var index = corner * (cornerSteps + 1) + step;
                vertices[index + 1] = new Vector3(centerX + radiusX * MathF.Cos(angle), centerY + radiusY * MathF.Sin(angle), 0f);
                triangles[index * 3 + 1] = index + 1;
                triangles[index * 3 + 2] = (index + 1) % perimeter + 1;
            }
        }
        var mesh = CreateMesh(vertices, triangles);
        roundedMeshes.Add(shape, mesh);
        return mesh;
    }

    private Mesh CreateMesh(Vector3[] vertices, int[] triangles)
    {
        var uv = new Vector2[vertices.Length];
        for (var index = 0; index < vertices.Length; index++)
            uv[index] = new Vector2(vertices[index].x + .5f, vertices[index].y + .5f);
        var mesh = new Mesh();
        assets.Add(mesh);
        mesh.vertices = new Il2CppStructArray<Vector3>(vertices);
        mesh.uv = new Il2CppStructArray<Vector2>(uv);
        mesh.triangles = new Il2CppStructArray<int>(triangles);
        return mesh;
    }

    private static Transform Child(Transform parent, string name)
    {
        var child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }

    private MeshRenderer Tile(Transform parent, float x, float y, float width, float height, float depth, Material material, float radius = 0f)
    {
        var tile = Child(parent, "Tile");
        tile.localPosition = new Vector3(x, y, depth);
        tile.localScale = new Vector3(width, height, 1f);
        var filter = tile.gameObject.AddComponent<MeshFilter>();
        var renderer = tile.gameObject.AddComponent<MeshRenderer>();
        if (filter == null || renderer == null) throw new InvalidOperationException("Cannot add the VR panel mesh components.");
        filter.sharedMesh = radius > 0f ? RoundedMesh(width, height, radius) : quad;
        renderer.sharedMaterial = material;
        return renderer;
    }

    private static TextMesh Text(Transform parent, float x, float y, string text, float size, Color color, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        var item = Child(parent, "Label");
        item.localPosition = new Vector3(x, y, -.018f);
        var mesh = item.gameObject.AddComponent<TextMesh>();
        if (mesh == null) throw new InvalidOperationException("TextMesh is unavailable for VR panel labels.");
        // Rendered line height = characterSize × fontSize / 10 world units.
        // Divide by 4.8 (not 10) because Unity's bitmap font metrics make the
        // visible glyph box ~2.08× the point size; this was measured so that a
        // "size" of S renders text whose em box is exactly S world units tall,
        // keeping typography and geometry on the same coordinate scale.
        mesh.fontSize = 48;
        mesh.characterSize = size / 4.8f;
        mesh.anchor = anchor;
        mesh.alignment = anchor is TextAnchor.MiddleCenter or TextAnchor.UpperCenter or TextAnchor.LowerCenter
            ? TextAlignment.Center
            : anchor is TextAnchor.MiddleRight or TextAnchor.UpperRight or TextAnchor.LowerRight
                ? TextAlignment.Right
                : TextAlignment.Left;
        mesh.richText = false;
        mesh.color = color;
        mesh.text = text;
        return mesh;
    }

    private static string Clip(string value, int length)
    {
        if (value.AsSpan().Contains('\n') || value.AsSpan().Contains('\r')) value = value.Replace('\n', ' ').Replace('\r', ' ');
        return value.Length <= length ? value : value[..(length - 1)] + "…";
    }

    private void Fail(string stage, Exception exception)
    {
        failed = true;
        log.Error($"VR panel failed while {stage}; Bone Menu remains available. {exception}");
        try { Dispose(); }
        catch (Exception cleanup) { log.Warning($"VR panel cleanup failed: {cleanup.GetBaseException().Message}"); }
    }

    public void Dispose()
    {
        var panelRoot = root;
        root = null;
        if (panelRoot != null)
        {
            panelRoot.SetActive(false);
            Object.Destroy(panelRoot);
        }
        foreach (var asset in assets) if (asset != null) Object.Destroy(asset);
        assets.Clear();
        roundedMeshes.Clear();
        restScales.Clear();
        ripplePool.Clear();
        themedTexts.Clear();
        iconTextures.Clear();
    }
}
