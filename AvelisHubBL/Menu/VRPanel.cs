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
    private const float SidebarCenterX = -.355f;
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
    private int RowsPerPage = 7;
    private float SidebarWidth = .265f;
    private float MainWidth = .690f;
    private float MainCenterX = .140f;
    private float PanelHeight = .680f;
    private float ShellRadius = .014f;

    private Color Bright = new(.945f, .953f, .965f);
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
    private readonly MeshRenderer[] navChevrons = new MeshRenderer[SectionIcons.Length];
    private readonly TextMesh[] navLabels = new TextMesh[SectionIcons.Length];
    private readonly Material[] navIconMats = new Material[SectionIcons.Length];
    private readonly Material[] navIconActiveMats = new Material[SectionIcons.Length];

    private readonly MeshRenderer[] langCards = new MeshRenderer[5];
    private readonly TextMesh[] langCardTitles = new TextMesh[5];
    private readonly List<(string Key, Rect Bounds, MeshRenderer Surface)> keyTargets = new();

    private GameObject? root;
    private Transform? hubRoot, introRoot, rowsRoot, keyboardRoot, cursor, cursorReadoutRoot, introProgressBar;
    private TextMesh? heading, caption, message, pagination, queryView, themeLabel, wristBadgeLabel, cursorReadoutText;
    private TextMesh? introTitle, introPrompt, introSub, introBackLabel, introNextLabel, introSkipLabel;
    private TextMesh? rightHandTitle, rightHandDetail, leftHandTitle, leftHandDetail, readyBanner;

    private MeshRenderer? headerSearchBtn, headerSearchIcon, headerGearBtn, headerPinBtn, headerPinIcon, headerCloseBtn, footerCloseBtn, themePill;
    private MeshRenderer? pageBack, pageForward, rightHandCard, leftHandCard, introBackBtn, introNextBtn, introSkipBtn;
    private MeshRenderer? colIconRenderer, navIndicatorPill, cursorReadoutBg;
    private MeshRenderer? focusedSurface, pressBounceSurface;
    private LineRenderer? beam;
    private AudioSource? audioSource;
    private AudioClip? tapClip, openClip, readyClip;
    private Mesh quad = null!;

    private Material obsidian = null!, rail = null!, headerBg = null!, kbPanel = null!, rim = null!, divider = null!,
        card = null!, activeNav = null!, hover = null!, pillOff = null!, pillOn = null!, actionPill = null!,
        white = null!, knobDark = null!, track = null!, accent = null!, accentSoft = null!;
    private Material? iconPrimaryMat, iconMutedMat, iconAccentMat, iconWhiteMat, pinMutedMat, pinWhiteMat, searchMutedMat, searchWhiteMat;
    private Material? unfocusedMaterial;

    private float openedAt, readyStartedAt, currentScale = WristBaseScale;
    private float navIndicatorY = SidebarRowY(0), pressBounceStart = -10f, lastDraggedValue;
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
            if (firstOpen) log.Msg("VR panel: activating Avelis V2 wrist interface.");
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
        try { UpdateVisible(); }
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

        // #2 Sliding sidebar active indicator pill
        if (navIndicatorPill != null)
        {
            var showIndicator = !introMode && !moduleSearchMode && moduleFilter.Length == 0;
            navIndicatorPill.gameObject.SetActive(showIndicator);
            if (showIndicator)
            {
                var targetY = SidebarRowY(Math.Clamp(sectionIndex, 0, SectionIcons.Length - 1));
                navIndicatorY = Mathf.Lerp(navIndicatorY, targetY, smooth);
                navIndicatorPill.transform.localPosition = new Vector3(-.481f, navIndicatorY, -.011f);
            }
        }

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
        log.Msg("VR panel: loading Avelis V2 theme and building wrist panels.");
        var textureShader = FindShader("Sprites/Default");
        var colorShader = FindShader("Universal Render Pipeline/Unlit") ?? FindShader("Unlit/Color") ?? textureShader;
        if (colorShader == null) throw new InvalidOperationException("No supported unlit shader is available for the VR panel.");
        var surfaceShader = textureShader ?? colorShader;

        ui = GlassUi.Load(log);
        ui.SetTheme(menu.Settings.ThemeName);
        RowsPerPage = Mathf.Clamp(ui.RowsPerPage, 5, 7);
        SidebarWidth = ui.Float("layout-sidebar-width", .265f);
        MainWidth = ui.Float("layout-panel-width", .690f);
        MainCenterX = ui.Float("layout-panel-center-x", .140f);
        PanelHeight = ui.Float("layout-panel-height", .680f);
        ShellRadius = ui.Float("layout-radius-shell", .014f);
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
            iconMutedMat = CreateIconMaterial("dots-vertical", "muted", textureShader);
            iconAccentMat = CreateIconMaterial("avelis-bars", "accent", textureShader);
            iconWhiteMat = CreateIconMaterial("dots-vertical", "white", textureShader);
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
        Bright = ui.Color("text-primary", new Color(.945f, .953f, .965f));
        Muted = ui.Color("text-muted", new Color(.624f, .643f, .698f));
        Quiet = ui.Color("text-quiet", new Color(.392f, .412f, .467f));
        AccentText = ui.Color("text-accent", new Color(.231f, .510f, .965f));
        OnAccentText = Color.white;
    }

    private void ApplyThemeMaterials()
    {
        rim.mainTexture = GlassTextures.Solid(ui.ColorWith("rim-glow-tint", "rim-glow-alpha", new Color(.165f, .165f, .192f), .95f));
        obsidian.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-shell-tint", "glass-shell-alpha", new Color(.094f, .094f, .110f), .97f));
        rail.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-rail-tint", "glass-rail-alpha", new Color(.094f, .094f, .110f), .98f));
        headerBg.mainTexture = GlassTextures.Solid(ui.ColorWith("glass-header-tint", "glass-header-alpha", new Color(.078f, .078f, .094f), .98f));
        divider.mainTexture = GlassTextures.Solid(ui.ColorWith("divider-tint", "divider-alpha", new Color(.153f, .153f, .180f), .95f));
        kbPanel.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-keyboard-tint", "glass-keyboard-alpha", new Color(.078f, .078f, .094f), .98f));
        card.mainTexture = GlassTextures.Solid(ui.ColorWith("glass-card-tint", "glass-card-alpha", new Color(.118f, .118f, .137f), .94f));
        activeNav.mainTexture = GlassTextures.Solid(ui.ColorWith("accent-nav-tint", "accent-nav-alpha", new Color(.110f, .133f, .200f), .96f));
        hover.mainTexture = GlassTextures.Solid(ui.ColorWith("hover-tint", "hover-alpha", new Color(.157f, .157f, .184f), .96f));
        pillOff.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-off-tint", "toggle-off-alpha", new Color(.169f, .169f, .200f), .96f));
        pillOn.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-on", "toggle-on-alpha", new Color(.184f, .435f, .929f), .98f));
        actionPill.mainTexture = GlassTextures.Solid(ui.ColorWith("action-pill-tint", "action-pill-alpha", new Color(.145f, .145f, .173f), .96f));
        track.mainTexture = GlassTextures.Solid(ui.ColorWith("track-tint", "track-alpha", new Color(.169f, .169f, .200f), .98f));
        accent.mainTexture = GlassTextures.Solid(ui.ColorWith("accent", "accent-alpha", new Color(.145f, .388f, .922f), .98f));
        accentSoft.mainTexture = GlassTextures.Solid(ui.ColorWith("accent-soft-tint", "accent-soft-alpha", new Color(.145f, .388f, .922f), .24f));

        var thumb = ui.Color("thumb-tint", new Color(.945f, .953f, .965f));
        thumb.a = 1f;
        white.mainTexture = GlassTextures.Solid(thumb);

        // Vind switch knob: near-black on the white ON pill, so it stays
        // visible against the new white toggle. Mirrors the theme: dark knob
        // for dark themes, light for the light theme.
        var knob = ui.Theme == "light" ? new Color(.93f, .93f, .93f) : new Color(.07f, .07f, .07f);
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

    private static float SidebarRowY(int index) => index < 5
        ? .226f - index * .042f
        : -.014f - (index - 5) * .042f;

    private float RowY(int index) => .206f - index * .068f;

    private void BuildHubLayout(Transform panel, Shader? textureShader)
    {
        log.Msg("VR panel: building Avelis V2 dual-panel wrist layout.");

        // 1. Left Main Sidebar Window
        Tile(panel, SidebarCenterX, 0f, SidebarWidth + .004f, PanelHeight + .004f, .005f, rim, ShellRadius + .002f);
        Tile(panel, SidebarCenterX, 0f, SidebarWidth, PanelHeight, .003f, rail, ShellRadius);

        // Header brand: AVELIS [V2] + Search & Gear buttons
        Themed(panel, -.474f, .296f, "AVELIS", .0185f, TextRole.Primary);
        Tile(panel, -.354f, .296f, .034f, .020f, -.006f, accent, .004f);
        Themed(panel, -.354f, .296f, "V2", .0110f, TextRole.OnAccent, TextAnchor.MiddleCenter);

        headerSearchBtn = Tile(panel, -.290f, .296f, .028f, .028f, -.005f, actionPill, .005f); RecordRestScale(headerSearchBtn);
        headerGearBtn = Tile(panel, -.254f, .296f, .028f, .028f, -.005f, actionPill, .005f); RecordRestScale(headerGearBtn);
        if (textureShader != null)
        {
            if (searchMutedMat != null)
                headerSearchIcon = Tile(panel, -.290f, .296f, .015f, .015f, -.010f, searchMutedMat);
            if (CreateIconMaterial("gear", "muted", textureShader) is { } gearMat)
                Tile(panel, -.254f, .296f, .015f, .015f, -.010f, gearMat);
        }

        Tile(panel, SidebarCenterX, .258f, SidebarWidth - .004f, .0014f, -.004f, divider);

        // MISC divider strip between World (index 4) and NPCs (index 5)
        Tile(panel, SidebarCenterX, .022f, SidebarWidth - .004f, .025f, -.004f, headerBg);
        Themed(panel, -.468f, .022f, "MISC", .010f, TextRole.Quiet);

        // Category rows (0..4 main, 5..8 misc)
        for (var index = 0; index < SectionIcons.Length; index++)
        {
            var ordinate = SidebarRowY(index);
            navTiles[index] = Tile(panel, SidebarCenterX, ordinate, SidebarWidth - .016f, .037f, -.006f, rail, .006f);
            RecordRestScale(navTiles[index]);
            navLabels[index] = Themed(panel, -.438f, ordinate, menu.Sections[index].Title, .0138f, TextRole.Muted);

            if (textureShader != null)
            {
                navIconMats[index] = CreateIconMaterial(SectionIcons[index], "muted", textureShader)!;
                navIconActiveMats[index] = CreateIconMaterial(SectionIcons[index], "accent", textureShader)!;
                navIcons[index] = Tile(panel, -.460f, ordinate, .016f, .016f, -.010f, navIconMats[index]);
                var chevMat = CreateIconMaterial("chevron-right", "muted", textureShader);
                if (chevMat != null) navChevrons[index] = Tile(panel, -.246f, ordinate, .013f, .013f, -.010f, chevMat);
            }
        }
        // #2 Sliding active sidebar tab indicator pill
        navIndicatorPill = Tile(panel, -.481f, SidebarRowY(0), .0055f, .024f, -.011f, accent, .0025f);

        // Theme toggle row above bottom footer
        themePill = Tile(panel, SidebarCenterX, -.222f, SidebarWidth - .016f, .036f, -.006f, card, .006f); RecordRestScale(themePill);
        themeLabel = Themed(panel, -.466f, -.222f, "Theme: Dark", .0125f, TextRole.Muted);

        // Sidebar footer bar with Close button + Wrist label + 3-bar emblem
        Tile(panel, SidebarCenterX, -.258f, SidebarWidth - .004f, .0014f, -.004f, divider);
        footerCloseBtn = Tile(panel, -.456f, -.298f, .032f, .028f, -.006f, actionPill, .005f); RecordRestScale(footerCloseBtn);
        wristBadgeLabel = Themed(panel, -.432f, -.298f, "L-WRIST", .0105f, TextRole.Quiet);
        if (textureShader != null)
        {
            if (CreateIconMaterial("close", "muted", textureShader) is { } closeSideMat)
                Tile(panel, -.456f, -.298f, .013f, .013f, -.010f, closeSideMat);
            if (iconAccentMat != null)
                Tile(panel, -.250f, -.298f, .018f, .018f, -.010f, iconAccentMat);
        }

        // 2. Right Category Column Window
        Tile(panel, MainCenterX, 0f, MainWidth + .004f, PanelHeight + .004f, .005f, rim, ShellRadius + .002f);
        Tile(panel, MainCenterX, 0f, MainWidth, PanelHeight, .003f, obsidian, ShellRadius);

        // Column header
        if (textureShader != null && navIconMats[0] != null)
            colIconRenderer = Tile(panel, -.175f, .296f, .018f, .018f, -.010f, navIconActiveMats[0]);
        heading = Themed(panel, -.152f, .296f, "Player", .0165f, TextRole.Primary);
        caption = Themed(panel, -.024f, .296f, "", .0110f, TextRole.Quiet);

        // #5 Pin / Float in world space button beside Close
        headerPinBtn = Tile(panel, .416f, .296f, .028f, .028f, -.006f, actionPill, .005f); RecordRestScale(headerPinBtn);
        if (pinMutedMat != null)
            headerPinIcon = Tile(panel, .416f, .296f, .016f, .016f, -.010f, pinMutedMat);

        headerCloseBtn = Tile(panel, .456f, .296f, .030f, .028f, -.006f, actionPill, .005f); RecordRestScale(headerCloseBtn);
        if (textureShader != null)
        {
            if (CreateIconMaterial("close", "muted", textureShader) is { } closeColMat)
                Tile(panel, .456f, .296f, .013f, .013f, -.010f, closeColMat);
        }
        Tile(panel, MainCenterX, .258f, MainWidth - .004f, .0014f, -.004f, divider);

        // Module Rows (RowsPerPage = 7, strictly bounded inside [+0.235f .. -0.231f])
        rowsRoot = Child(panel, "Module rows");
        var rowWidth = MainWidth - .024f;
        for (var index = 0; index < RowsPerPage; index++)
        {
            var line = Child(rowsRoot, "Module row");
            line.localPosition = new Vector3(0f, RowY(index), 0f);

            var surface = Tile(line, MainCenterX, 0f, rowWidth, .056f, -.007f, card, .007f); RecordRestScale(surface);
            var label = Themed(line, -.172f, 0f, "", .0150f, TextRole.Primary);
            var detail = Themed(line, -.172f, -.012f, "", .0105f, TextRole.Muted);

            // Right-side status/action chip + animated toggle pill knob + ⋮ dots
            var chipBg = Tile(line, .404f, 0f, .056f, .029f, -.010f, actionPill, .005f);
            var chipText = Themed(line, .404f, 0f, "", .0110f, TextRole.Primary, TextAnchor.MiddleCenter);
            var toggleKnob = Tile(line, .378f, 0f, .016f, .018f, -.013f, white, .008f);
            toggleKnob.gameObject.SetActive(false);
            toggleKnobCurrentX[index] = .378f;
            toggleKnobTargetX[index] = .378f;

            MeshRenderer? dotsIcon = null;
            if (iconMutedMat != null)
                dotsIcon = Tile(line, .451f, 0f, .015f, .015f, -.011f, iconMutedMat);

            // Slider controls (blue fill track + thumb + steppers + value badge)
            var minusBtn = Tile(line, .156f, 0f, .034f, .032f, -.010f, actionPill, .005f); RecordRestScale(minusBtn);
            var minusLabel = Themed(line, .156f, 0f, "−", .016f, TextRole.Primary, TextAnchor.MiddleCenter);
            var trackBar = Tile(line, .268f, 0f, .166f, .006f, -.009f, track, .003f);
            var trackFill = Tile(line, .268f, 0f, .083f, .006f, -.010f, accent, .003f);
            var thumb = Tile(line, .268f, 0f, .014f, .020f, -.012f, white, .004f);
            var plusBtn = Tile(line, .380f, 0f, .034f, .032f, -.010f, actionPill, .005f); RecordRestScale(plusBtn);
            var plusLabel = Themed(line, .380f, 0f, "+", .016f, TextRole.Primary, TextAnchor.MiddleCenter);

            rows.Add(new RowView(
                line.gameObject, surface, label, detail, chipBg, chipText, toggleKnob, dotsIcon,
                trackBar, trackFill, thumb, minusBtn, minusLabel, plusBtn, plusLabel));
        }

        // Bottom footer
        Tile(panel, MainCenterX, -.258f, MainWidth - .004f, .0014f, -.004f, divider);
        message = Themed(panel, -.175f, -.298f, "", .0112f, TextRole.Quiet);

        pageBack = Tile(panel, .354f, -.298f, .042f, .028f, -.007f, actionPill, .005f); RecordRestScale(pageBack);
        pageForward = Tile(panel, .456f, -.298f, .042f, .028f, -.007f, actionPill, .005f); RecordRestScale(pageForward);
        Themed(panel, .354f, -.299f, "‹", .017f, TextRole.Primary, TextAnchor.MiddleCenter);
        Themed(panel, .456f, -.299f, "›", .017f, TextRole.Primary, TextAnchor.MiddleCenter);
        pagination = Themed(panel, .405f, -.299f, "", .0115f, TextRole.Muted, TextAnchor.MiddleCenter);
    }

    private void BuildIntroLayout(Transform panel)
    {
        Tile(panel, 0f, 0f, IntroWidth + .004f, PanelHeight + .004f, .005f, rim, ShellRadius + .002f);
        Tile(panel, 0f, 0f, IntroWidth, PanelHeight, .003f, obsidian, ShellRadius);

        Themed(panel, -.445f, .275f, "AVELIS", .020f, TextRole.Primary);
        Tile(panel, -.316f, .275f, .036f, .021f, -.006f, accent, .004f);
        Themed(panel, -.316f, .275f, "V2", .0115f, TextRole.OnAccent, TextAnchor.MiddleCenter);

        Themed(panel, .445f, .275f, "Quest · " + Main.Version, .0125f, TextRole.Quiet, TextAnchor.MiddleRight);
        introTitle = Themed(panel, -.445f, .225f, "", .025f, TextRole.Primary);
        introSub = Themed(panel, -.445f, .186f, "", .013f, TextRole.Muted);

        Tile(panel, 0f, .148f, .890f, .006f, -.005f, divider, .003f);
        introProgressBar = Tile(panel, -.445f, .148f, .890f, .006f, -.007f, accent, .003f).transform;

        introPrompt = Themed(panel, -.445f, .105f, "", .0155f, TextRole.Primary);

        for (var i = 0; i < 5; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var x = col == 0 ? -.228f : .228f;
            var y = .026f - row * .076f;
            if (i == 4) x = 0f;
            langCards[i] = Tile(panel, x, y, .430f, .058f, -.007f, card, .010f); RecordRestScale(langCards[i]);
            langCardTitles[i] = Themed(panel, x, y, HubLocale.LanguageNames[i], .0175f, TextRole.Primary, TextAnchor.MiddleCenter);
        }

        rightHandCard = Tile(panel, -.228f, -.036f, .435f, .180f, -.007f, card, .012f); RecordRestScale(rightHandCard);
        rightHandTitle = Themed(panel, -.228f, .004f, "", .021f, TextRole.Primary, TextAnchor.MiddleCenter);
        rightHandDetail = Themed(panel, -.228f, -.052f, "", .0125f, TextRole.Muted, TextAnchor.MiddleCenter);

        leftHandCard = Tile(panel, .228f, -.036f, .435f, .180f, -.007f, card, .012f); RecordRestScale(leftHandCard);
        leftHandTitle = Themed(panel, .228f, .004f, "", .021f, TextRole.Primary, TextAnchor.MiddleCenter);
        leftHandDetail = Themed(panel, .228f, -.052f, "", .0125f, TextRole.Muted, TextAnchor.MiddleCenter);

        readyBanner = Themed(panel, 0f, -.035f, "", .022f, TextRole.Accent, TextAnchor.MiddleCenter);

        Tile(panel, 0f, -.222f, .890f, .0014f, -.004f, divider);
        introSkipBtn = Tile(panel, -.350f, -.272f, .190f, .046f, -.007f, actionPill, .008f); RecordRestScale(introSkipBtn);
        introSkipLabel = Themed(panel, -.350f, -.272f, "", .0145f, TextRole.Muted, TextAnchor.MiddleCenter);

        introBackBtn = Tile(panel, .110f, -.272f, .190f, .046f, -.007f, actionPill, .008f); RecordRestScale(introBackBtn);
        introBackLabel = Themed(panel, .110f, -.272f, "", .0145f, TextRole.Primary, TextAnchor.MiddleCenter);

        introNextBtn = Tile(panel, .335f, -.272f, .220f, .046f, -.007f, accent, .008f); RecordRestScale(introNextBtn);
        introNextLabel = Themed(panel, .335f, -.272f, "", .0155f, TextRole.OnAccent, TextAnchor.MiddleCenter);
    }

    private void SetIntroProgress(float fraction)
    {
        if (introProgressBar == null) return;
        fraction = Mathf.Clamp(fraction, .05f, 1f);
        var width = .890f * fraction;
        introProgressBar.localScale = new Vector3(width, .006f, 1f);
        introProgressBar.localPosition = new Vector3(-.445f + width * .5f, .148f, -.007f);
    }

    private void BuildKeyboard()
    {
        log.Msg("VR panel: building Avelis V2 search keyboard.");
        keyboardRoot = Child(hubRoot!, "Search keyboard");
        keyboardRoot.gameObject.SetActive(false);

        Tile(keyboardRoot, MainCenterX, -.005f, .654f, .445f, -.012f, kbPanel, .012f);
        Tile(keyboardRoot, MainCenterX, .160f, .616f, .046f, -.014f, card, .008f);
        queryView = Themed(keyboardRoot, -.150f, .160f, "", .0155f, TextRole.Primary);

        for (var row = 0; row < KeyboardRows.Length; row++)
        {
            var keys = KeyboardRows[row];
            var y = .090f - row * .048f;
            for (var col = 0; col < keys.Length; col++)
            {
                var x = MainCenterX + (col - (keys.Length - 1) * .5f) * .058f;
                BuildKey(keys[col].ToString(), x, y, .051f, false);
            }
        }

        BuildKey("Cancel", -.108f, -.136f, .092f, false);
        BuildKey("Space", .018f, -.136f, .134f, false);
        BuildKey("Delete", .144f, -.136f, .092f, false);
        BuildKey("Clear", .248f, -.136f, .090f, false);
        BuildKey("Apply", .372f, -.136f, .132f, true);
    }

    private void BuildKey(string key, float x, float y, float width, bool primary)
    {
        var surface = Tile(keyboardRoot!, x, y, width, .038f, -.015f, primary ? accent : actionPill, .007f);
        RecordRestScale(surface);
        Themed(keyboardRoot!, x, y, key, .0135f, primary ? TextRole.OnAccent : TextRole.Primary, TextAnchor.MiddleCenter);
        keyTargets.Add((key, Box(x, y, width, .038f), surface));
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

        if (wristBadgeLabel != null)
            wristBadgeLabel.text = pinnedInWorld ? "PINNED" : (player.IsRightWrist ? "R-WRIST" : "L-WRIST");

        if (headerPinBtn != null)
        {
            headerPinBtn.sharedMaterial = pinnedInWorld ? accent : actionPill;
            if (headerPinIcon != null && pinMutedMat != null)
                headerPinIcon.sharedMaterial = pinnedInWorld && pinWhiteMat != null ? pinWhiteMat : pinMutedMat;
            Add(.416f, .296f, .028f, .028f, TogglePinInWorld, headerPinBtn);
        }

        // Header & footer icon targets
        if (headerSearchBtn != null)
        {
            headerSearchBtn.sharedMaterial = moduleSearchMode ? accent : actionPill;
            if (headerSearchIcon != null && searchMutedMat != null)
                headerSearchIcon.sharedMaterial = moduleSearchMode && searchWhiteMat != null ? searchWhiteMat : searchMutedMat;
            Add(-.290f, .296f, .028f, .028f, () =>
            {
                editing = null;
                moduleSearchMode = true;
                query = moduleFilter;
            }, headerSearchBtn);
        }
        if (headerGearBtn != null)
        {
            Add(-.254f, .296f, .028f, .028f, () =>
            {
                editing = null;
                moduleSearchMode = false;
                moduleFilter = "";
                sectionIndex = menu.Sections.Length - 1;
                pageIndex = 0;
            }, headerGearBtn);
        }
        if (footerCloseBtn != null) Add(-.456f, -.298f, .032f, .028f, Deactivate, footerCloseBtn);
        if (headerCloseBtn != null) Add(.456f, .296f, .030f, .028f, Deactivate, headerCloseBtn);

        if (themePill != null && themeLabel != null)
        {
            themeLabel.text = ui.Theme == "dark" ? "Theme: Dark" : "Theme: Light";
            Add(SidebarCenterX, -.222f, SidebarWidth - .016f, .036f, () => ToggleTheme(), themePill);
        }

        // Sidebar category items
        for (var index = 0; index < SectionIcons.Length; index++)
        {
            var tab = index;
            var isActive = !moduleSearchMode && moduleFilter.Length == 0 && tab == sectionIndex;
            navTiles[index].sharedMaterial = isActive ? activeNav : rail;
            navLabels[index].text = HubLocale.SectionTitle(lang, index, menu.Sections[index].Title);
            navLabels[index].color = isActive ? AccentText : Muted;
            if (navIcons[index] != null)
                navIcons[index].sharedMaterial = isActive ? navIconActiveMats[index] : navIconMats[index];
            Add(SidebarCenterX, SidebarRowY(index), SidebarWidth - .016f, .037f, () =>
            {
                sectionIndex = tab;
                pageIndex = 0;
                editing = null;
                moduleSearchMode = false;
                moduleFilter = "";
            }, navTiles[index]);
        }

        var filteringModules = moduleFilter.Length > 0 && !moduleSearchMode;
        if (colIconRenderer != null)
            colIconRenderer.sharedMaterial = filteringModules && iconAccentMat != null ? iconAccentMat : navIconActiveMats[sectionIndex];

        if (moduleSearchMode)
        {
            heading!.text = "Search Modules";
            caption!.text = "Filter across all categories";
        }
        else if (editing != null)
        {
            heading!.text = HubLocale.SearchTitle(lang);
            caption!.text = Clip(HubLocale.SearchHint(lang, menu.Settings.LeftHanded.On), 30);
        }
        else if (filteringModules)
        {
            heading!.text = $"Filter: {Clip(moduleFilter, 14)}";
            caption!.text = "Click any category to clear";
        }
        else
        {
            heading!.text = secTitle;
            caption!.text = Clip(secDesc, 52);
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

        var entries = filteringModules
            ? BuildFilteredEntries()
            : section.Rows.Select(r => new ModuleEntry(sectionIndex, r)).ToList();

        var pages = Math.Max(1, (entries.Count + RowsPerPage - 1) / RowsPerPage);
        pageIndex = Mathf.Clamp(pageIndex, 0, pages - 1);
        pagination!.text = $"{pageIndex + 1} / {pages}";
        pageBack!.sharedMaterial = pageIndex > 0 ? activeNav : actionPill;
        pageForward!.sharedMaterial = pageIndex + 1 < pages ? activeNav : actionPill;
        if (pageIndex > 0) Add(.354f, -.298f, .042f, .028f, () => pageIndex--, pageBack);
        if (pageIndex + 1 < pages) Add(.456f, -.298f, .042f, .028f, () => pageIndex++, pageForward);

        for (var index = 0; index < rows.Count; index++)
        {
            var view = rows[index];
            var entryIndex = pageIndex * RowsPerPage + index;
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
            var ordinate = RowY(index);

            var isToggle = row.Setting?.Toggle == true;
            var isSlider = row.Setting?.Toggle == false;
            var isToggleOn = isToggle && row.Setting!.On && available;

            // Vind cards keep one surface either way; the ON state is shown by
            // the switch itself, so the label never needs accent treatment.
            view.Surface.sharedMaterial = card;
            view.Label.text = Clip(row.Title, isSlider ? 24 : 34);
            view.Label.color = !available ? Quiet : Bright;
            view.Label.transform.localPosition = new Vector3(-.172f, string.IsNullOrEmpty(detail) ? 0f : .009f, -.018f);

            view.Detail.text = Clip(detail ?? "", isSlider ? 26 : 38);
            view.Detail.color = isToggleOn ? new Color(1f, 1f, 1f, .82f) : Muted;
            view.Detail.transform.localPosition = new Vector3(-.172f, -.012f, -.018f);

            view.Track.gameObject.SetActive(isSlider);
            view.TrackFill.gameObject.SetActive(isSlider);
            view.Thumb.gameObject.SetActive(isSlider);
            view.MinusBtn.gameObject.SetActive(isSlider);
            view.MinusLabel.gameObject.SetActive(isSlider);
            view.PlusBtn.gameObject.SetActive(isSlider);
            view.PlusLabel.gameObject.SetActive(isSlider);
            if (view.DotsIcon != null)
            {
                var showDots = !isSlider && iconWhiteMat != null && iconMutedMat != null;
                view.DotsIcon.gameObject.SetActive(showDots);
                if (showDots) view.DotsIcon.sharedMaterial = isToggleOn ? iconWhiteMat! : iconMutedMat!;
            }

            if (row.Setting is { } setting)
            {
                if (setting.Toggle)
                {
                    view.ChipBg.transform.localPosition = new Vector3(.398f, 0f, -.010f);
                    view.ChipBg.transform.localScale = new Vector3(.068f, .027f, 1f);
                    // Vind iOS switch: ON = white pill + dark knob, OFF = dark
                    // pill + light knob. The white pill is accent-driven
                    // (--toggle-on), so the chip bg keeps the soft overlay.
                    view.ChipBg.sharedMaterial = isToggleOn ? pillOn : pillOff;
                    if (available)
                    {
                        toggleKnobVisible[index] = true;
                        toggleKnobTargetX[index] = setting.On ? .418f : .378f;
                        view.ToggleKnob.gameObject.SetActive(true);
                        view.ToggleKnob.transform.localPosition = new Vector3(toggleKnobCurrentX[index], 0f, -.013f);
                        view.ToggleKnob.sharedMaterial = setting.On ? knobDark : white;
                        view.ChipText.transform.localPosition = new Vector3(setting.On ? .383f : .413f, 0f, -.018f);
                        view.ChipText.color = isToggleOn ? Bright : Muted;
                        view.ChipText.text = setting.On ? "ON" : "OFF";
                        Add(MainCenterX, ordinate, MainWidth - .024f, .056f, () => menu.Activate(row, setting.On ? 0f : 1f), view.Surface);
                    }
                    else
                    {
                        toggleKnobVisible[index] = false;
                        view.ToggleKnob.gameObject.SetActive(false);
                        view.ChipText.transform.localPosition = new Vector3(.398f, 0f, -.018f);
                        view.ChipText.color = Color.Lerp(Muted, Quiet, .35f);
                        view.ChipText.text = "Lock";
                    }
                }
                else
                {
                    toggleKnobVisible[index] = false;
                    view.ToggleKnob.gameObject.SetActive(false);

                    var rate = Mathf.InverseLerp(setting.Minimum, setting.Maximum, setting.Value);
                    var trackLeft = .268f - .166f * .5f;
                    var fillWidth = Mathf.Max(.004f, .166f * rate);

                    view.TrackFill.transform.localScale = new Vector3(fillWidth, .006f, 1f);
                    view.TrackFill.transform.localPosition = new Vector3(trackLeft + fillWidth * .5f, 0f, -.010f);
                    view.Thumb.transform.localPosition = new Vector3(trackLeft + .166f * rate, 0f, -.012f);
                    view.Thumb.sharedMaterial = available ? white : divider;

                    view.MinusLabel.color = view.PlusLabel.color = available ? Bright : Quiet;
                    view.ChipBg.transform.localPosition = new Vector3(.438f, 0f, -.010f);
                    view.ChipBg.transform.localScale = new Vector3(.058f, .029f, 1f);
                    view.ChipBg.sharedMaterial = actionPill;
                    view.ChipText.transform.localPosition = new Vector3(.438f, 0f, -.018f);
                    view.ChipText.color = available ? Bright : Color.Lerp(Muted, Quiet, .35f);
                    view.ChipText.text = available ? HubMenu.Format(setting) : "Lock";

                    if (available)
                    {
                        Add(.156f, ordinate, .034f, .044f, () => menu.Activate(row, setting.Value - setting.Step), view.MinusBtn);
                        Add(.380f, ordinate, .034f, .044f, () => menu.Activate(row, setting.Value + setting.Step), view.PlusBtn);
                        targets.Add(new Target(Box(.268f, ordinate, .166f, .050f), part => menu.Activate(row, Mathf.Lerp(setting.Minimum, setting.Maximum, part)), null, row, setting));
                    }
                }
            }
            else
            {
                toggleKnobVisible[index] = false;
                view.ToggleKnob.gameObject.SetActive(false);

                var isSearchAction = available && row.Search != null;
                var chipX = isSearchAction ? .390f : .396f;
                var chipW = isSearchAction ? .086f : .074f;
                view.ChipBg.transform.localPosition = new Vector3(chipX, 0f, -.010f);
                view.ChipBg.transform.localScale = new Vector3(chipW, .029f, 1f);
                view.ChipBg.sharedMaterial = available ? actionPill : pillOff;
                view.ChipText.transform.localPosition = new Vector3(chipX, 0f, -.018f);
                view.ChipText.color = available ? Bright : Color.Lerp(Muted, Quiet, .35f);
                view.ChipText.text = !available ? "Lock" : isSearchAction ? "Search" : "Run";

                if (available)
                {
                    Add(MainCenterX, ordinate, MainWidth - .024f, .056f, () =>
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
        var mesh = Text(parent, x, y, text, size, RoleColor(role), anchor);
        themedTexts.Add((mesh, role));
        return mesh;
    }

    private void Add(float x, float y, float width, float height, Action select, MeshRenderer? surface) =>
        targets.Add(new Target(Box(x, y, width, height), _ => select(), surface));

    private static Rect Box(float x, float y, float width, float height) => new(x - width / 2f, y - height / 2f, width, height);

    private bool ActiveShellContains(Vector3 point) => introMode
        ? InRoundedRect(point.x, point.y, IntroWidth, PanelHeight, ShellRadius)
        : InRoundedRect(point.x - SidebarCenterX, point.y, SidebarWidth, PanelHeight, ShellRadius) ||
          InRoundedRect(point.x - MainCenterX, point.y, MainWidth, PanelHeight, ShellRadius);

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
        mesh.fontSize = 48;
        mesh.characterSize = size * .31f;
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
