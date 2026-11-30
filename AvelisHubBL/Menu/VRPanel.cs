using AvelisHubBL.Core;
using AvelisHubBL.Features;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Menu;

internal sealed class VrPanel(HubMenu menu, PlayerTools player, MelonLogger.Instance log) : IDisposable
{
    private const float OpenSeconds = .18f;
    private const float OpenStartScale = .92f;
    private const float WristBaseScale = .36f;
    private const float IntroWidth = 1.185f;
    private const float ReadyHoldSeconds = .60f;
    private const string Unavailable = "VR panel unavailable this session. Use Bone Menu and check Latest.log.";
    private static readonly string[] Icons = { "user-round", "crosshair", "package", "move", "globe", "users-round", "eye", "wrench", "sliders-horizontal" };
    private static readonly string[] Keyboard = { "1234567890", "QWERTYUIOP", "ASDFGHJKL", "ZXCVBNM-_." };

    /// <summary>Which theme slot a label takes its color from, so theme swaps recolor it.</summary>
    private enum TextRole { Fixed, Primary, Muted, Quiet, Accent }

    // Liquid Glass theme — every value below is loaded from the embedded
    // Menu/Glass.html markup at Build time; these initializers are only the
    // safe fallbacks used if the theme fails to parse.
    private GlassUi ui = new();
    private int RowsPerPage = 8; // Adjusted for new row height
    private float SidebarWidth = .200f, PanelHeight = .665f, ShellRadius = .018f;
    private float MainCenterX = .155f, MainWidth = .895f;
    private Color Bright = Color.white;
    private Color Muted = new(.76f, .79f, .84f);
    private Color Quiet = new(.52f, .56f, .62f);
    private Color AccentText = new(0f, 1f, .53f);

    private sealed record Target(Rect Bounds, Action<float> Select, MeshRenderer? Surface);
    private sealed record RowView(GameObject Root, MeshRenderer Surface, TextMesh Label, TextMesh Detail, TextMesh Value,
        MeshRenderer Switch, MeshRenderer SwitchThumb, MeshRenderer Track, MeshRenderer Thumb, TextMesh Minus, TextMesh Plus);

    private readonly List<Object> assets = new();
    private readonly Dictionary<(float Width, float Height, float Radius), Mesh> roundedMeshes = new();
    private readonly List<Target> targets = new();
    private readonly List<RowView> rows = new();
    private readonly List<(TextMesh Mesh, TextRole Role)> themedTexts = new();
    private readonly List<(Texture2D Texture, byte[] Glyph)> iconTextures = new();
    private readonly MeshRenderer[] navTiles = new MeshRenderer[Icons.Length];
    private readonly TextMesh[] navLabels = new TextMesh[Icons.Length];
    private readonly TextMesh[] navChevrons = new TextMesh[Icons.Length];
    private readonly MeshRenderer[] langCards = new MeshRenderer[5];
    private readonly TextMesh[] langCardTitles = new TextMesh[5];
    private readonly List<(string Key, Rect Bounds, MeshRenderer Surface)> keyTargets = new();

    private GameObject? root;
    private Transform? hubRoot, introRoot, rowsRoot, keyboardRoot, cursor, introProgressBar;
    private TextMesh? railSubtitle, heading, caption, message, pagination, queryView;
    private TextMesh? hudStatus, hudFusion, hudModules;
    private TextMesh? introTitle, introPrompt, introSub, introBackLabel, introNextLabel, introSkipLabel;
    private TextMesh? rightHandTitle, rightHandDetail, leftHandTitle, leftHandDetail, readyBanner;
    private MeshRenderer? pageBack, pageForward, rightHandCard, leftHandCard, introBackBtn, introNextBtn, introSkipBtn;
    private MeshRenderer? winMinBtn, winCloseBtn;
    private MeshRenderer? themePill;
    private TextMesh? themeLabel;
    private MeshRenderer? focusedSurface;
    private LineRenderer? beam;
    private AudioSource? audioSource;
    private AudioClip? tapClip, openClip, readyClip;
    private Mesh quad = null!;
    private Material obsidian = null!, rail = null!, kbPanel = null!, rim = null!, divider = null!, card = null!, activeNav = null!, hover = null!,
        pillOff = null!, pillOn = null!, actionPill = null!, white = null!, track = null!, accent = null!, accentSoft = null!;
    private Material? unfocusedMaterial;
    private float openedAt, readyStartedAt, currentScale = WristBaseScale;
    private int sectionIndex, pageIndex, seenRevision = -1, introStep;
    private bool dirty = true, failed, settling, introMode, snapPoseNextFrame;
    private HubMenu.HubRow? editing;
    private string query = "";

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
            if (ComputeWristPose(head, currentScale, out var pos, out var rot))
                root!.transform.SetPositionAndRotation(pos, rot);
            else
            {
                var ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (ahead.sqrMagnitude < .01f) ahead = Vector3.forward;
                ahead = ahead.normalized;
                root!.transform.SetPositionAndRotation(head.position + ahead * .72f - Vector3.up * .12f, Quaternion.LookRotation(ahead));
            }

            if (!firstOpen) SyncThemeFromSettings();
            Draw();
            stage = "activating the layout";
            if (firstOpen) log.Msg("VR panel: activating the wrist-anchored view.");
            root!.transform.localScale = Vector3.one * (currentScale * OpenStartScale);
            openedAt = Time.unscaledTime;
            settling = true;
            snapPoseNextFrame = true;
            player.ResetSelect();
            root.SetActive(true);
            PlaySound(openClip, .45f);
            if (firstOpen) log.Msg("VR panel: first open complete.");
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

    /// <summary>
    /// Switches between the light and dark Liquid Glass themes. Surfaces and
    /// labels re-skin instantly — no rebuild — and the choice is remembered.
    /// </summary>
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
        settling = false;
        player.ResetSelect();
        if (root != null) root.SetActive(false);
        if (cursor != null) cursor.gameObject.SetActive(false);
        if (beam != null) beam.enabled = false;
        editing = null;
    }

    internal void Update()
    {
        try { UpdateVisible(); }
        catch (Exception exception) { Fail("updating the view", exception); }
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

        // Continuously anchor smoothly to the player's wrist (left wrist by default)
        if (ComputeWristPose(head, currentScale, out var targetPos, out var targetRot))
        {
            if (snapPoseNextFrame)
            {
                root.transform.SetPositionAndRotation(targetPos, targetRot);
                snapPoseNextFrame = false;
            }
            else
            {
                var blend = 1f - Mathf.Exp(-20f * Time.unscaledDeltaTime);
                root.transform.SetPositionAndRotation(
                    Vector3.Lerp(root.transform.position, targetPos, blend),
                    Quaternion.Slerp(root.transform.rotation, targetRot, blend));
            }
        }

        // Intro Step 2 calibration completion sweep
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

        SyncThemeFromSettings();
        var selectPressed = player.ConsumeSelect();
        if (dirty || seenRevision != menu.Revision) Draw();

        var aim = player.Aim;
        if (aim == null)
        {
            SetFocus(null);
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
        cursor!.gameObject.SetActive(hit);
        if (beam != null) beam.enabled = hit;
        if (!hit)
        {
            SetFocus(null);
            return;
        }
        cursor.localPosition = new Vector3(point.x, point.y, -.027f);
        if (beam != null)
        {
            beam.SetPosition(0, origin + direction * .035f);
            beam.SetPosition(1, root.transform.TransformPoint(cursor.localPosition));
        }
        var position = new Vector2(point.x, point.y);
        foreach (var target in targets)
        {
            if (!target.Bounds.Contains(position)) continue;
            SetFocus(target.Surface, playFeedback: true);
            if (!selectPressed) return;
            var fraction = Mathf.InverseLerp(target.Bounds.xMin, target.Bounds.xMax, point.x);
            PlaySound(tapClip, .45f);
            player.PulseHaptic(.028f, .30f);
            target.Select(fraction);
            dirty = true;
            return;
        }
        SetFocus(null);
    }

    private bool ComputeWristPose(Transform head, float scale, out Vector3 position, out Quaternion rotation)
    {
        var wrist = player.MenuWrist;
        if (wrist == null)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            return false;
        }

        var flatForward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (flatForward.sqrMagnitude < .01f) flatForward = Vector3.forward;
        flatForward = flatForward.normalized;
        var headRight = Vector3.Cross(Vector3.up, flatForward).normalized;
        var inwardSign = player.IsRightWrist ? -1f : 1f;

        // Float crisply just above and slightly inward from the forearm/wrist so the hand stays clear.
        var lift = .145f * (scale / WristBaseScale);
        var inward = .062f * inwardSign * (scale / WristBaseScale);
        var forwardNudge = .025f * (scale / WristBaseScale);

        position = wrist.position + Vector3.up * lift + headRight * inward + flatForward * forwardNudge;
        var toPanel = position - head.position;
        if (toPanel.sqrMagnitude < .0025f) toPanel = flatForward;
        rotation = Quaternion.LookRotation(toPanel.normalized, Vector3.up);
        return true;
    }

    private void SetFocus(MeshRenderer? surface, bool playFeedback = false)
    {
        if (ReferenceEquals(focusedSurface, surface)) return;
        if (focusedSurface != null && unfocusedMaterial != null) focusedSurface.sharedMaterial = unfocusedMaterial;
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

    private void Build()
    {
        log.Msg("VR panel: loading the Liquid Glass theme and preparing shaders.");
        var textureShader = FindShader("Sprites/Default");
        var colorShader = FindShader("Universal Render Pipeline/Unlit") ?? FindShader("Unlit/Color") ?? textureShader;
        if (colorShader == null) throw new InvalidOperationException("No supported unlit shader is available for the VR panel.");
        var glassShader = textureShader ?? colorShader;

        // The embedded HTML file drives the whole design: layout metrics,
        // typography colors, glass translucency, sheen angle and rim strength.
        ui = GlassUi.Load(log);
        ui.SetTheme(menu.Settings.ThemeName);
        RowsPerPage = ui.RowsPerPage;
        SidebarWidth = ui.Float("layout-sidebar-width", .200f);
        PanelHeight = ui.Float("layout-panel-height", .665f);
        ShellRadius = ui.Float("layout-radius-shell", .018f);
        MainCenterX = ui.Float("layout-panel-center-x", .155f);
        MainWidth = ui.Float("layout-panel-width", .895f);
        ApplyThemeColors();

        root = new GameObject("Avelis Hub BL · Wrist Panel");
        root.SetActive(false);
        Object.DontDestroyOnLoad(root);
        quad = CreateQuad();

        // Procedural Liquid Glass surfaces: a diagonal specular sheen and a
        // bright rim baked into the texture. Sprites/Default ignores material
        // colors and blends premultiplied, so every surface carries its own
        // premultiplied sRGB texture; ApplyThemeMaterials fills them in from
        // the active theme and can re-fill them live when the theme changes.
        rim = Material(glassShader, Color.white, 2990);
        obsidian = Material(glassShader, Color.white, 2992);
        rail = Material(glassShader, Color.white, 2992);
        divider = Material(glassShader, Color.white, 2994);
        kbPanel = Material(glassShader, Color.white, 2995);
        card = Material(glassShader, Color.white, 2996);
        activeNav = Material(glassShader, Color.white, 2996);
        accentSoft = Material(glassShader, Color.white, 2996);
        hover = Material(glassShader, Color.white, 2997);
        pillOff = Material(glassShader, Color.white, 2998);
        pillOn = Material(glassShader, Color.white, 2998);
        actionPill = Material(glassShader, Color.white, 2998);
        track = Material(glassShader, Color.white, 2998);
        accent = Material(glassShader, Color.white, 2998);
        white = Material(colorShader, Color.white, 3002);
        ApplyThemeMaterials();

        var panel = root.transform;
        hubRoot = Child(panel, "Hub layout");
        BuildHubLayout(hubRoot, textureShader);

        introRoot = Child(panel, "Intro layout");
        introRoot.gameObject.SetActive(false);
        BuildIntroLayout(introRoot);

        cursor = Tile(panel, 0f, 0f, .014f, .014f, -.026f, white, .0068f).transform;
        cursor.gameObject.SetActive(false);
        BuildBeam(panel);
        BuildAudio(root);
    }

    /// <summary>Resolves the four typography colors from the active theme.</summary>
    private void ApplyThemeColors()
    {
        Bright = ui.Color("text-primary", Color.white);
        Muted = ui.Color("text-muted", new Color(.76f, .79f, .84f));
        Quiet = ui.Color("text-quiet", new Color(.52f, .56f, .62f));
        AccentText = ui.Color("text-accent", new Color(0f, 1f, .53f));
    }

    /// <summary>
    /// (Re)fills every shared surface material from the active theme. Because
    /// Sprites/Default ignores _Color, swapping mainTexture is all it takes to
    /// re-skin every tile that references these materials.
    /// </summary>
    private void ApplyThemeMaterials()
    {
        rim.mainTexture = GlassTextures.Solid(ui.ColorWith("rim-glow-tint", "rim-glow-alpha", new Color(0f, 1f, .53f, .22f), .18f));
        obsidian.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-shell-tint", "glass-shell-alpha", new Color(.014f, .016f, .022f, .96f), .8f));
        rail.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-rail-tint", "glass-rail-alpha", new Color(.020f, .023f, .031f, .965f), .74f));
        divider.mainTexture = GlassTextures.Solid(ui.ColorWith("divider-tint", "divider-alpha", new Color(1f, 1f, 1f, .08f), .08f));
        kbPanel.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Shell, ui, ui.ColorWith("glass-keyboard-tint", "glass-keyboard-alpha", new Color(.022f, .025f, .034f, .97f), .90f));
        card.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Card, ui, ui.ColorWith("glass-card-tint", "glass-card-alpha", new Color(.044f, .049f, .062f, .88f), .10f));
        activeNav.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Card, ui, ui.ColorWith("accent", "accent-nav-alpha", new Color(0f, .45f, .25f, .45f), .38f));
        hover.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Card, ui, ui.ColorWith("hover-tint", "hover-alpha", new Color(.08f, .18f, .12f, .94f), .26f));
        pillOff.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-off-tint", "toggle-off-alpha", new Color(.10f, .12f, .15f, .96f), .22f));
        pillOn.mainTexture = GlassTextures.Solid(ui.ColorWith("toggle-on", "toggle-on-alpha", new Color(0f, 1f, .53f, .98f), .96f));
        actionPill.mainTexture = GlassTextures.Glass(GlassTextures.Kind.Card, ui, ui.ColorWith("action-pill-tint", "action-pill-alpha", new Color(.095f, .11f, .145f, .95f), .14f));
        track.mainTexture = GlassTextures.Solid(ui.ColorWith("track-tint", "track-alpha", new Color(1f, 1f, 1f, .22f), .22f));
        accent.mainTexture = GlassTextures.Solid(ui.ColorWith("accent", "accent-alpha", new Color(0f, 1f, .53f, .96f), .85f));
        accentSoft.mainTexture = GlassTextures.Solid(ui.ColorWith("accent", "accent-soft-alpha", new Color(0f, .55f, .30f, .40f), .30f));

        var thumb = ui.Color("thumb-tint", Color.white);
        thumb.a = 1f;
        white.mainTexture = GlassTextures.Solid(thumb);

        foreach (var (texture, glyph) in iconTextures) PaintIcon(texture, glyph);
    }

    /// <summary>Recolors every registered label from the active theme.</summary>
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
        _ => Color.white
    };

    private void BuildHubLayout(Transform panel, Shader? textureShader)
    {
        log.Msg("VR panel: building Avelis Hub BL interface.");

        // Detached left navigation rail
        Tile(panel, -SidebarWidth / 2f, 0f, SidebarWidth + .004f, PanelHeight + .004f, .005f, rim, ShellRadius + .002f);
        Tile(panel, -SidebarWidth / 2f, 0f, SidebarWidth, PanelHeight, .003f, rail, ShellRadius);

        // Avelis Hub brand header
        Themed(panel, -.570f, .284f, "AHBL", .022f, TextRole.Primary);
        Tile(panel, -.476f, .284f, .044f, .020f, -.006f, accentSoft, .004f);
        Themed(panel, -.476f, .284f, "BL", .0115f, TextRole.Accent, TextAnchor.MiddleCenter);
        railSubtitle = Themed(panel, -.570f, .256f, "QUEST // MOD MENU", .011f, TextRole.Quiet);
        Tile(panel, -SidebarWidth / 2f, .238f, SidebarWidth - .020f, .0012f, -.004f, divider);

        // Sidebar category tabs with right chevrons
        for (var index = 0; index < Icons.Length; index++)
        {
            var ordinate = .202f - index * .044f;
            navTiles[index] = Tile(panel, -SidebarWidth / 2f, ordinate, SidebarWidth - .020f, .038f, -.006f, rail, .006f);
            navLabels[index] = Themed(panel, -.520f, ordinate, menu.Sections[index].Title, .0145f, TextRole.Muted);
            navChevrons[index] = Themed(panel, -.350f, ordinate, "›", .015f, TextRole.Quiet, TextAnchor.MiddleCenter);
        }

        // Bottom settings shortcut
        Tile(panel, -SidebarWidth / 2f, -.205f, SidebarWidth - .020f, .0012f, -.004f, divider);
        themePill = Tile(panel, -SidebarWidth / 2f, -.256f, SidebarWidth - .020f, .056f, -.006f, card, .006f);
        Tile(panel, -.550f, -.256f, .034f, .034f, -.009f, activeNav, .008f);
        Themed(panel, -.550f, -.256f, "⚙️", .015f, TextRole.Primary, TextAnchor.MiddleCenter);
        Themed(panel, -.518f, -.247f, "Settings", .0135f, TextRole.Primary);
        themeLabel = Themed(panel, -.518f, -.266f, "● Theme: Dark", .0105f, TextRole.Accent);

        // Main glass window
        var mainX = (MainWidth / 2f) - (SidebarWidth / 2f);
        Tile(panel, mainX, 0f, MainWidth + .004f, PanelHeight + .004f, .005f, rim, ShellRadius + .002f);
        Tile(panel, mainX, 0f, MainWidth, PanelHeight, .003f, obsidian, ShellRadius);

        // Window Titlebar
        Themed(panel, -.250f, .292f, "BONELAB - Avelis Hub BL", .0165f, TextRole.Primary);
        winMinBtn = Tile(panel, .522f, .292f, .036f, .026f, -.006f, actionPill, .005f);
        Themed(panel, .522f, .292f, "—", .014f, TextRole.Muted, TextAnchor.MiddleCenter);
        winCloseBtn = Tile(panel, .566f, .292f, .036f, .026f, -.006f, actionPill, .005f);
        Themed(panel, .566f, .292f, "✕", .014f, TextRole.Muted, TextAnchor.MiddleCenter);
        Tile(panel, mainX, .270f, MainWidth - .010f, .0012f, -.004f, divider);

        // HUD Status Cards
        Tile(panel, -.130f, .232f, .260f, .050f, -.006f, card, .006f);
        Themed(panel, -.245f, .244f, "STATUS:", .0095f, TextRole.Quiet);
        hudStatus = Themed(panel, -.245f, .224f, "Armed · Guarded", .0125f, TextRole.Primary);

        Tile(panel, .155f, .232f, .260f, .050f, -.006f, card, .006f);
        Themed(panel, .040f, .244f, "LABFUSION:", .0095f, TextRole.Quiet);
        hudFusion = Themed(panel, .040f, .224f, "GWDEVSHT (1/10)", .0125f, TextRole.Primary);

        Tile(panel, .440f, .232f, .260f, .050f, -.006f, card, .006f);
        Themed(panel, .325f, .244f, "ACTIVE MODULES:", .0095f, TextRole.Quiet);
        hudModules = Themed(panel, .325f, .224f, "0 Running", .0125f, TextRole.Accent);

        // Comment Divider
        heading = Themed(panel, -.250f, .184f, "// Player //", .0165f, TextRole.Accent);
        caption = Themed(panel, .010f, .184f, "", .0115f, TextRole.Quiet);
        Tile(panel, mainX, .164f, MainWidth - .010f, .0012f, -.004f, divider);

        // Control rows
        rowsRoot = Child(panel, "Control rows");
        for (var index = 0; index < RowsPerPage; index++)
        {
            var line = Child(rowsRoot, "Control row");
            line.localPosition = new Vector3(0f, .130f - index * .056f, 0f);
            var surface = Tile(line, mainX, 0f, MainWidth - .010f, .048f, -.007f, card, .006f);
            var label = Themed(line, -.240f, 0f, "", .0155f, TextRole.Primary);
            var detail = Themed(line, -.240f, -.011f, "", .011f, TextRole.Muted);
            var value = Themed(line, .456f, 0f, "", .013f, TextRole.Muted, TextAnchor.MiddleRight);
            var toggleTrack = Tile(line, .508f, 0f, .058f, .024f, -.010f, pillOff, .004f);
            var toggleThumb = Tile(line, .492f, 0f, .018f, .018f, -.012f, white, .003f);
            var trackBar = Tile(line, .295f, 0f, .180f, .005f, -.009f, track, .0025f);
            var thumb = Tile(line, .295f, 0f, .015f, .015f, -.011f, white, .003f);
            var minus = Themed(line, .175f, 0f, "−", .018f, TextRole.Primary, TextAnchor.MiddleCenter);
            var plus = Themed(line, .415f, 0f, "+", .018f, TextRole.Primary, TextAnchor.MiddleCenter);
            rows.Add(new RowView(line.gameObject, surface, label, detail, value, toggleTrack, toggleThumb, trackBar, thumb, minus, plus));
        }

        // Bottom footer
        Tile(panel, mainX, -.205f, MainWidth - .010f, .0012f, -.004f, divider);
        message = Themed(panel, -.250f, -.244f, "", .0115f, TextRole.Quiet);

        pageBack = Tile(panel, .410f, -.244f, .054f, .028f, -.007f, actionPill, .005f);
        pageForward = Tile(panel, .544f, -.244f, .054f, .028f, -.007f, actionPill, .005f);
        Themed(panel, .410f, -.245f, "‹", .018f, TextRole.Primary, TextAnchor.MiddleCenter);
        Themed(panel, .544f, -.245f, "›", .018f, TextRole.Primary, TextAnchor.MiddleCenter);
        pagination = Themed(panel, .477f, -.245f, "", .012f, TextRole.Muted, TextAnchor.MiddleCenter);

        if (textureShader != null) BuildIcons(panel, textureShader);
    }

    private void BuildIntroLayout(Transform panel)
    {
        Tile(panel, 0f, 0f, IntroWidth + .005f, PanelHeight + .005f, .005f, rim, ShellRadius + .002f);
        Tile(panel, 0f, 0f, IntroWidth, PanelHeight, .003f, obsidian, ShellRadius);

        Themed(panel, -.515f, .265f, "AVELIS HUB BL", .014f, TextRole.Accent);
        Themed(panel, .515f, .265f, "Quest · " + Main.Version, .013f, TextRole.Quiet, TextAnchor.MiddleRight);
        introTitle = Themed(panel, -.515f, .220f, "", .027f, TextRole.Primary);
        introSub = Themed(panel, -.515f, .180f, "", .0135f, TextRole.Muted);

        // Animated progress bar
        Tile(panel, 0f, .140f, 1.03f, .006f, -.005f, divider, .003f);
        introProgressBar = Tile(panel, -.515f, .140f, 1.03f, .006f, -.007f, accent, .003f).transform;

        introPrompt = Themed(panel, -.515f, .098f, "", .0165f, TextRole.Primary);

        // Step 0: 5 Language cards (2 columns)
        for (var i = 0; i < 5; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var x = col == 0 ? -.260f : .260f;
            var y = .022f - row * .076f;
            if (i == 4) x = 0f;
            langCards[i] = Tile(panel, x, y, .490f, .060f, -.007f, card, .018f);
            langCardTitles[i] = Themed(panel, x, y, HubLocale.LanguageNames[i], .018f, TextRole.Primary, TextAnchor.MiddleCenter);
        }

        // Step 1: 2 Handedness cards (side by side)
        rightHandCard = Tile(panel, -.260f, -.038f, .495f, .185f, -.007f, card, .024f);
        rightHandTitle = Themed(panel, -.260f, .002f, "", .022f, TextRole.Primary, TextAnchor.MiddleCenter);
        rightHandDetail = Themed(panel, -.260f, -.056f, "", .013f, TextRole.Muted, TextAnchor.MiddleCenter);

        leftHandCard = Tile(panel, .260f, -.038f, .495f, .185f, -.007f, card, .024f);
        leftHandTitle = Themed(panel, .260f, .002f, "", .022f, TextRole.Primary, TextAnchor.MiddleCenter);
        leftHandDetail = Themed(panel, .260f, -.056f, "", .013f, TextRole.Muted, TextAnchor.MiddleCenter);

        // Step 2: Ready banner
        readyBanner = Themed(panel, 0f, -.035f, "", .023f, TextRole.Accent, TextAnchor.MiddleCenter);

        Tile(panel, 0f, -.215f, 1.03f, .0012f, -.004f, divider);
        introSkipBtn = Tile(panel, -.405f, -.264f, .210f, .048f, -.007f, actionPill, .018f);
        introSkipLabel = Themed(panel, -.405f, -.264f, "", .015f, TextRole.Muted, TextAnchor.MiddleCenter);

        introBackBtn = Tile(panel, .135f, -.264f, .210f, .048f, -.007f, actionPill, .018f);
        introBackLabel = Themed(panel, .135f, -.264f, "", .015f, TextRole.Primary, TextAnchor.MiddleCenter);

        introNextBtn = Tile(panel, .390f, -.264f, .250f, .048f, -.007f, accent, .018f);
        introNextLabel = Themed(panel, .390f, -.264f, "", .016f, TextRole.Primary, TextAnchor.MiddleCenter);
    }

    private void SetIntroProgress(float fraction)
    {
        if (introProgressBar == null) return;
        fraction = Mathf.Clamp(fraction, .05f, 1f);
        var width = 1.03f * fraction;
        introProgressBar.localScale = new Vector3(width, .006f, 1f);
        introProgressBar.localPosition = new Vector3(-.515f + width * .5f, .140f, -.007f);
    }

    private void BuildKeyboard()
    {
        log.Msg("VR panel: building the search keyboard.");
        keyboardRoot = Child(hubRoot!, "Search keyboard");
        keyboardRoot.gameObject.SetActive(false);
        Tile(keyboardRoot, MainCenterX, -.015f, .818f, .385f, -.012f, kbPanel, .026f);
        Tile(keyboardRoot, MainCenterX, .120f, .774f, .044f, -.013f, card, .020f);
        queryView = Themed(keyboardRoot, -.212f, .120f, "", .017f, TextRole.Primary);
        for (var row = 0; row < Keyboard.Length; row++)
            for (var column = 0; column < Keyboard[row].Length; column++)
                BuildKey(Keyboard[row][column].ToString(), -.145f + .064f * (column + (10 - Keyboard[row].Length) * .5f), .062f - row * .043f, .054f);
        BuildKey("Cancel", -.145f, -.134f, .098f);
        BuildKey("Space", .006f, -.134f, .156f);
        BuildKey("Delete", .148f, -.134f, .100f);
        BuildKey("Clear", .263f, -.134f, .092f);
        BuildKey("Search", .414f, -.134f, .156f);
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
            log.Warning($"VR panel: using the cursor without a pointer beam: {exception.GetBaseException().Message}");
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

        if (railSubtitle != null)
            railSubtitle.text = (player.IsRightWrist ? "Right Wrist" : "Left Wrist") + " · v" + Main.Version;

        // Window controls
        if (winCloseBtn != null) Add(.566f, .292f, .036f, .026f, () => Deactivate(), winCloseBtn);
        if (winMinBtn != null) Add(.522f, .292f, .036f, .026f, () => Deactivate(), winMinBtn);

        // Update live HUD stats
        var activeCount = 0;
        foreach (var sec in menu.Sections)
        {
            foreach (var r in sec.Rows)
            {
                if (r.Setting?.On == true) activeCount++;
            }
        }
        if (hudModules != null) hudModules.text = activeCount + " Running";
        if (hudStatus != null) hudStatus.text = activeCount > 0 ? activeCount + " Active" : "Armed · Guarded";
        if (hudFusion != null) hudFusion.text = "GWDEVSHT (1/10)";

        heading!.text = editing == null ? "// " + secTitle + " //" : "// " + HubLocale.SearchTitle(lang) + " //";
        caption!.text = editing == null
            ? Clip(secDesc, 54)
            : Clip(HubLocale.SearchHint(lang, menu.Settings.LeftHanded.On), 54);

        var statusText = menu.Status;
        if (string.IsNullOrWhiteSpace(statusText))
            statusText = "● X + Y to close · L-Wrist · R-Trigger to select";
        message!.text = Clip(statusText, 54);

        for (var index = 0; index < Icons.Length; index++)
        {
            var tab = index;
            var isActive = tab == sectionIndex;
            navTiles[index].sharedMaterial = isActive ? activeNav : rail;
            navLabels[index].text = HubLocale.SectionTitle(lang, index, menu.Sections[index].Title);
            navLabels[index].color = isActive ? AccentText : Muted;
            if (navChevrons[index] != null) navChevrons[index].color = isActive ? AccentText : Quiet;
            Add(-SidebarWidth / 2f, .202f - tab * .044f, SidebarWidth - .020f, .038f, () => { sectionIndex = tab; pageIndex = 0; editing = null; }, navTiles[index]);
        }

        // Theme switch / settings pill
        if (themePill != null && themeLabel != null)
        {
            themeLabel.text = ui.Theme == "dark" ? "● Theme: Dark" : "● Theme: Light";
            Add(-SidebarWidth / 2f, -.256f, SidebarWidth - .020f, .056f, () => ToggleTheme(), themePill);
        }

        var showKeyboard = editing != null;
        if (showKeyboard && keyboardRoot == null) BuildKeyboard();
        rowsRoot!.gameObject.SetActive(!showKeyboard);
        if (keyboardRoot != null) keyboardRoot.gameObject.SetActive(showKeyboard);
        if (showKeyboard)
        {
            queryView!.text = query.Length == 0 ? "Type to search…" : Clip(query, 48);
            pagination!.text = "FILTER";
            foreach (var key in keyTargets)
            {
                var name = key.Key;
                targets.Add(new Target(key.Bounds, _ => UseKey(name), key.Surface));
            }
            return;
        }

        var pages = (section.Rows.Length + RowsPerPage - 1) / RowsPerPage;
        pageIndex = Mathf.Clamp(pageIndex, 0, pages - 1);
        pagination!.text = $"{pageIndex + 1} / {pages}";
        pageBack!.sharedMaterial = pageIndex > 0 ? activeNav : card;
        pageForward!.sharedMaterial = pageIndex + 1 < pages ? activeNav : card;
        if (pageIndex > 0) Add(.410f, -.244f, .054f, .028f, () => pageIndex--, pageBack);
        if (pageIndex + 1 < pages) Add(.544f, -.244f, .054f, .028f, () => pageIndex++, pageForward);

        for (var index = 0; index < rows.Count; index++)
        {
            var view = rows[index];
            var rowIndex = pageIndex * RowsPerPage + index;
            view.Root.SetActive(rowIndex < section.Rows.Length);
            if (rowIndex >= section.Rows.Length) continue;
            var row = section.Rows[rowIndex];
            var detail = row.Value?.Invoke();
            var available = menu.Enabled(row);
            var surface = available ? view.Surface : null;
            var ordinate = .130f - index * .056f;
            view.Label.text = Clip(row.Title, 32);
            view.Label.color = available ? Bright : Quiet;
            view.Label.transform.localPosition = new Vector3(-.240f, string.IsNullOrEmpty(detail) ? 0f : .009f, -.018f);
            view.Detail.text = Clip(detail ?? "", 46);
            view.Detail.transform.localPosition = new Vector3(-.240f, -.011f, -.018f);

            var isToggle = row.Setting?.Toggle == true;
            var isSlider = row.Setting?.Toggle == false;
            var isAction = row.Setting == null;
            view.Switch.gameObject.SetActive(isToggle || isAction);
            view.SwitchThumb.gameObject.SetActive(isToggle);
            view.Track.gameObject.SetActive(isSlider);
            view.Thumb.gameObject.SetActive(isSlider);
            view.Plus.gameObject.SetActive(isSlider);
            view.Minus.gameObject.SetActive(isSlider);
            view.Value.color = available ? Bright : Quiet;

            if (row.Setting is { } setting)
            {
                view.Value.text = available ? HubMenu.Format(setting) : "Locked";
                if (setting.Toggle)
                {
                    view.Surface.sharedMaterial = setting.On && available ? activeNav : card;
                    view.Value.anchor = TextAnchor.MiddleRight;
                    view.Value.alignment = TextAlignment.Right;
                    view.Value.transform.localPosition = new Vector3(.456f, 0f, -.018f);
                    view.Switch.transform.localPosition = new Vector3(.508f, 0f, -.010f);
                    view.Switch.transform.localScale = new Vector3(.058f, .024f, 1f);
                    view.Switch.sharedMaterial = setting.On && available ? pillOn : pillOff;
                    view.SwitchThumb.transform.localPosition = new Vector3(setting.On && available ? .522f : .494f, 0f, -.012f);
                    view.SwitchThumb.transform.localScale = new Vector3(.018f, .018f, 1f);
                    Add((MainWidth / 2f) - (SidebarWidth / 2f), ordinate, MainWidth - .010f, .048f, () => menu.Activate(row, setting.On ? 0f : 1f), surface);
                }
                else
                {
                    view.Surface.sharedMaterial = card;
                    view.Value.anchor = TextAnchor.MiddleRight;
                    view.Value.alignment = TextAlignment.Right;
                    view.Value.transform.localPosition = new Vector3(.546f, 0f, -.018f);
                    var rate = Mathf.InverseLerp(setting.Minimum, setting.Maximum, setting.Value);
                    view.Thumb.transform.localPosition = new Vector3(.205f + .180f * rate, 0f, -.011f);
                    view.Thumb.sharedMaterial = available ? white : divider;
                    view.Plus.color = view.Minus.color = available ? Bright : Quiet;
                    Add(.175f, ordinate, .044f, .048f, () => menu.Activate(row, setting.Value - setting.Step), surface);
                    Add(.415f, ordinate, .044f, .048f, () => menu.Activate(row, setting.Value + setting.Step), surface);
                    targets.Add(new Target(Box(.295f, ordinate, .180f, .048f), part => menu.Activate(row, Mathf.Lerp(setting.Minimum, setting.Maximum, part)), surface));
                }
            }
            else
            {
                view.Surface.sharedMaterial = card;
                view.Switch.transform.localPosition = new Vector3(.508f, 0f, -.010f);
                view.Switch.transform.localScale = new Vector3(.096f, .026f, 1f);
                view.Switch.sharedMaterial = available ? actionPill : pillOff;
                view.Value.anchor = TextAnchor.MiddleCenter;
                view.Value.alignment = TextAlignment.Center;
                view.Value.transform.localPosition = new Vector3(.508f, 0f, -.018f);
                view.Value.text = !available ? "Locked" : row.Search != null ? "Search ›" : "Execute";
                Add((MainWidth / 2f) - (SidebarWidth / 2f), ordinate, MainWidth - .010f, .048f, () =>
                {
                    if (row.Search != null)
                    {
                        editing = row;
                        query = detail ?? "";
                    }
                    else
                        menu.Activate(row);
                }, surface);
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
            langCards[i].sharedMaterial = picked ? accentSoft : card;
            langCardTitles[i].color = picked ? Bright : Muted;
            var col = i % 2;
            var row = i / 2;
            var x = i == 4 ? 0f : (col == 0 ? -.260f : .260f);
            var y = .022f - row * .076f;
            var chosen = i;
            Add(x, y, .490f, .060f, () => { menu.Settings.Language.Value = chosen; }, langCards[i]);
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

            rightHandCard.sharedMaterial = !leftHanded ? accentSoft : card;
            rightHandTitle.color = !leftHanded ? Bright : Muted;
            leftHandCard.sharedMaterial = leftHanded ? accentSoft : card;
            leftHandTitle.color = leftHanded ? Bright : Muted;

            Add(-.260f, -.038f, .495f, .185f, () =>
            {
                menu.Settings.LeftHanded.Value = 0f;
                menu.Settings.WristAnchor.Value = 0f;
                snapPoseNextFrame = true;
            }, rightHandCard);
            Add(.260f, -.038f, .495f, .185f, () =>
            {
                menu.Settings.LeftHanded.Value = 1f;
                menu.Settings.WristAnchor.Value = 0f;
                snapPoseNextFrame = true;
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
            Add(-.405f, -.264f, .210f, .048f, CompleteIntroNow, introSkipBtn);
            Add(.390f, -.264f, .250f, .048f, () => { introStep = 1; }, introNextBtn);
        }
        else if (introStep == 1)
        {
            SetIntroProgress(.68f);
            introSkipLabel.text = HubLocale.Skip(lang);
            introBackLabel.text = HubLocale.Back(lang);
            introNextLabel.text = HubLocale.Launch(lang);
            Add(-.405f, -.264f, .210f, .048f, CompleteIntroNow, introSkipBtn);
            Add(.135f, -.264f, .210f, .048f, () => { introStep = 0; }, introBackBtn);
            Add(.390f, -.264f, .250f, .048f, () =>
            {
                introStep = 2;
                readyStartedAt = Time.unscaledTime;
                PlaySound(readyClip, .55f);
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
            case "Cancel": editing = null; break;
            case "Search":
                if (editing != null) menu.Activate(editing, search: query);
                editing = null;
                break;
            case "Delete": if (query.Length > 0) query = query[..^1]; break;
            case "Clear": query = ""; break;
            default: if (query.Length < 48) query += key == "Space" ? " " : key; break;
        }
    }

    private void BuildKey(string key, float x, float y, float width)
    {
        var surface = Tile(keyboardRoot!, x, y, width, .035f, -.015f, actionPill, .012f);
        Themed(keyboardRoot!, x, y, key, .0145f, TextRole.Primary, TextAnchor.MiddleCenter);
        keyTargets.Add((key, Box(x, y, width, .035f), surface));
    }

    /// <summary>Creates a label whose color follows the active theme.</summary>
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
        : InRoundedRect(point.x - (-SidebarWidth / 2f), point.y, SidebarWidth, PanelHeight, ShellRadius) ||
          InRoundedRect(point.x - ((MainWidth / 2f) - (SidebarWidth / 2f)), point.y, MainWidth, PanelHeight, ShellRadius);

    private static bool InRoundedRect(float dx, float dy, float width, float height, float radius)
    {
        var cornerX = Mathf.Max(0f, Mathf.Abs(dx) - (width * .5f - radius));
        var cornerY = Mathf.Max(0f, Mathf.Abs(dy) - (height * .5f - radius));
        return cornerX * cornerX + cornerY * cornerY <= radius * radius;
    }

    private void BuildIcons(Transform panel, Shader shader)
    {
        log.Msg("VR panel: loading optional navigation icons.");
        try
        {
            for (var index = 0; index < Icons.Length; index++)
                if (Icon(Icons[index], shader) is { } material)
                    Tile(panel, -.550f, .202f - index * .044f, .018f, .018f, -.010f, material);
        }
        catch (Exception exception)
        {
            log.Warning($"VR panel: some navigation icons are unavailable: {exception.GetBaseException().Message}");
        }
    }

    private Material? Icon(string name, Shader shader)
    {
        var content = IconGlyphs.Get(name);
        if (content == null || content.Length != 1024) return null;
        var texture = new Texture2D(32, 32, TextureFormat.RGBA32, false);
        assets.Add(texture);
        PaintIcon(texture, content);
        var material = Material(shader, Color.white, 3002);
        material.mainTexture = texture;
        iconTextures.Add((texture, content));
        return material;
    }

    /// <summary>Rasterizes one glyph into its texture using the theme's icon/thumb color.</summary>
    private void PaintIcon(Texture2D texture, byte[] glyph)
    {
        var tint = ui.Color("thumb-tint", Color.white);
        var pixels = new byte[glyph.Length * 4];
        var tr = Mathf.Clamp01(tint.r);
        var tg = Mathf.Clamp01(tint.g);
        var tb = Mathf.Clamp01(tint.b);
        for (var index = 0; index < glyph.Length; index++)
        {
            var alphaByte = glyph[index];
            var offset = index * 4;
            if (alphaByte == 0)
            {
                pixels[offset] = 0;
                pixels[offset + 1] = 0;
                pixels[offset + 2] = 0;
                pixels[offset + 3] = 0;
                continue;
            }
            pixels[offset] = (byte)(tr * alphaByte + .5f);
            pixels[offset + 1] = (byte)(tg * alphaByte + .5f);
            pixels[offset + 2] = (byte)(tb * alphaByte + .5f);
            pixels[offset + 3] = alphaByte;
        }
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
        texture.Apply(false, false);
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
        // BoneLab's Sprites/Default shader ignores material._Color — the tint
        // lives in the texture instead. Keep the shader color white so shaders
        // that DO honor it never double-darken the surface.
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
        var radiusX = radius / width;
        var radiusY = radius / height;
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
        themedTexts.Clear();
        iconTextures.Clear();
    }
}
