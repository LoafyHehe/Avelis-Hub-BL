using MelonLoader;

namespace AvelisHubBL.Core;

internal sealed class HubSettings
{
    private const float Enabled = 1f;
    private readonly MelonPreferences_Category category = MelonPreferences.CreateCategory("AvelisHubBL", "Avelis Hub BL");
    private readonly List<Setting> entries = new();
    private readonly List<Setting> gameplayEntries = new();
    private readonly MelonPreferences_Entry<string> favoriteBarcodesEntry;
    private readonly HashSet<string> favoriteBarcodes = new(StringComparer.OrdinalIgnoreCase);

    internal Setting God = null!, Reserve = null!, Magazine = null!, Recoil = null!, Freeze = null!, Jump = null!, Speed = null!,
        Strength = null!, Vitality = null!, Flight = null!, FlySpeed = null!, FlightMode = null!, FlightBoostMult = null!, Noclip = null!,
        Teleport = null!, Gravity = null!, TimeScale = null!, Quicksilver = null!,
        Telekinesis = null!, TelekinesisRange = null!, LaserEyes = null!, LaserEyesDamage = null!, LaserEyesWidth = null!,
        ArmControlRagdoll = null!, HealthRegenOverride = null!,
        Damage = null!, FireRate = null!, Reload = null!, MuzzleVelocity = null!, FullAuto = null!, SilentAim = null!, SilentAimFov = null!,
        ClimbAnySurface = null!, DevToolsUnlocked = null!,
        SpawnDistance = null!, SpawnCount = null!, SpawnYaw = null!,
        SpawnFloor = null!, ObjectScale = null!, ObjectYaw = null!, CustomHeight = null!, AvatarHeight = null!;

    internal Setting ExplosiveBullets = null!, Hitmarkers = null!, WeightlessGuns = null!, InfiniteAirJump = null!,
        EspTracers = null!, EspNpcs = null!, EspWeapons = null!,
        HeadFlashlight = null!, FlashlightIntensity = null!,
        FollowPlayer = null!, FollowOrbit = null!, FollowDistance = null!,
        HudToasts = null!, QuickBinds = null!, MenuAccentColor = null!, ActiveProfile = null!;

    internal Setting IntroCompleted = null!, Language = null!, LeftHanded = null!, WristAnchor = null!, PanelScale = null!, UiAudio = null!, LightTheme = null!,
        EspEnabled = null!, EspChams = null!, EspBoxes = null!, EspCornerBoxes = null!, EspSkeleton = null!, EspNames = null!, EspHealth = null!,
        EspToolsDistance = null!, EspRange = null!, EspTheme = null!, StatsOverlay = null!;

    internal Setting ProtectionMode = null!, HudThreatAlerts = null!, ClientSpawnLimit = null!, AntiTeleportShield = null!, AntiBlindShield = null!,
        AntiForcedRagdollShield = null!, AutoLeaveOnCrash = null!, HostSpawnQuota = null!, HostAutoCleanSpam = null!, HostAutoKickOffenders = null!,
        WaypointSyncEnabled = null!, ShowSquadWaypoints = null!, AutoGenerateBits = null!;

    internal string ThemeName => LightTheme.On ? "light" : "dark";

    private readonly MelonPreferences_Entry<string>[] loadoutEntries = new MelonPreferences_Entry<string>[5];
    private readonly MelonPreferences_Entry<string>[] presetEntries = new MelonPreferences_Entry<string>[4];
    private readonly MelonPreferences_Entry<string>[] profileEntries = new MelonPreferences_Entry<string>[3];
    private readonly MelonPreferences_Entry<string> recentSpawnsEntry;

    internal HubSettings()
    {
        God = Toggle("GodMode");
        Reserve = Toggle("InfiniteReserve");
        Magazine = Toggle("InfiniteMagazine");
        Recoil = Toggle("NoRecoil");
        Freeze = Toggle("FreezePlayer");
        Jump = Number("JumpMultiplier", 1f, 1f, 4f, .25f);
        Speed = Number("SpeedMultiplier", 1f, .5f, 3f, .25f);
        Strength = Number("StrengthMultiplier", 1f, .5f, 4f, .25f);
        Vitality = Number("VitalityMultiplier", 1f, .5f, 4f, .25f);
        Flight = Toggle("Flight");
        FlySpeed = Number("FlightSpeed", 6f, 1f, 16f, .5f);
        FlightMode = Number("FlightMode", 0f, 0f, 3f, 1f); // 0=3D Look, 1=Hand-Aimed, 2=Flat XZ, 3=Flap/Thruster
        FlightBoostMult = Number("FlightBoostMultiplier", 2f, 1f, 4f, .25f);
        Noclip = Toggle("Noclip");
        Teleport = Number("TeleportDistance", 5f, 1f, 25f, 1f);
        Gravity = Number("GravityMultiplier", 1f, .25f, 2f, .25f);
        TimeScale = Number("TimeScale", 1f, .25f, 1.5f, .25f);
        Quicksilver = Toggle("QuicksilverMode");
        Telekinesis = Toggle("Telekinesis");
        TelekinesisRange = Number("TelekinesisRange", 18f, 6f, 40f, 2f);
        LaserEyes = Toggle("LaserEyes");
        LaserEyesDamage = Number("LaserEyesDamage", 12f, 2f, 50f, 2f);
        LaserEyesWidth = Number("LaserEyesWidth", .025f, .01f, .08f, .005f);
        ArmControlRagdoll = Toggle("ArmControlRagdoll");
        HealthRegenOverride = Number("HealthRegenOverride", 0f, 0f, 2f, 1f); // 0=Default, 1=Force ON, 2=Force OFF
        Damage = Number("DamageMultiplier", 1f, .25f, 4f, .25f);
        FireRate = Number("FireRateMultiplier", 1f, 1f, 3f, .25f);
        MuzzleVelocity = Number("MuzzleVelocityMultiplier", 1f, .5f, 5f, .25f);
        FullAuto = Toggle("FullAuto");
        SilentAim = Toggle("SilentAim");
        SilentAimFov = Number("SilentAimFov", 45f, 15f, 180f, 15f);
        Reload = Toggle("AutoRefill");
        ClimbAnySurface = Toggle("ClimbAnySurface");
        DevToolsUnlocked = Toggle("DevToolsUnlocked");
        SpawnDistance = Number("SpawnDistance", 2f, 1f, 10f, .5f);
        SpawnCount = Number("Mass Spawn Count", 1f, 1f, 150f, 1f);
        SpawnYaw = Number("SpawnYaw", 0f, -180f, 180f, 15f);
        SpawnFloor = Toggle("PlaceOnSurface");
        ObjectScale = Number("ObjectScale", 1f, .5f, 2f, .25f);
        ObjectYaw = Number("ObjectYaw", 0f, -180f, 180f, 15f);
        CustomHeight = Toggle("CustomAvatarHeight");
        AvatarHeight = Number("AvatarHeightMeters", 1.7f, .4f, 3.5f, .1f);

        IntroCompleted = PreferenceToggle("IntroCompleted", 0f);
        Language = PreferenceNumber("Language", 0f, 0f, 4f, 1f);
        LeftHanded = PreferenceToggle("LeftHanded", 0f);
        WristAnchor = PreferenceNumber("WristAnchor", 0f, 0f, 2f, 1f); // 0=Auto (Opposite Hand), 1=Left Wrist, 2=Right Wrist
        PanelScale = PreferenceNumber("WristPanelScale", 1f, .7f, 1.4f, .1f);
        UiAudio = PreferenceToggle("UiAudio", 1f);
        LightTheme = PreferenceToggle("LightTheme", 0f);

        EspEnabled = PreferenceToggle("EspEnabled", 0f);
        EspChams = PreferenceToggle("EspChams", 1f);
        EspBoxes = PreferenceToggle("EspBoxes", 1f);
        EspCornerBoxes = PreferenceToggle("EspCornerBoxes", 1f);
        EspSkeleton = PreferenceToggle("EspSkeleton", 1f);
        EspNames = PreferenceToggle("EspNames", 1f);
        EspHealth = PreferenceToggle("EspHealth", 1f);
        EspToolsDistance = PreferenceToggle("EspToolsDistance", 1f);
        EspRange = PreferenceNumber("EspRange", 80f, 15f, 150f, 5f);
        EspTheme = PreferenceNumber("EspTheme", 0f, 0f, 4f, 1f);
        StatsOverlay = PreferenceToggle("StatsOverlay", 0f);

        // Multiplayer Defense, Balanced Shield (default=1), Host Admin & Opt-In Waypoints
        ProtectionMode = PreferenceNumber("ProtectionMode", 1f, 0f, 2f, 1f); // 0=Alert Only, 1=Balanced Shield, 2=Strict
        HudThreatAlerts = PreferenceToggle("HudThreatAlerts", 1f);
        ClientSpawnLimit = PreferenceNumber("ClientSpawnLimit", 12f, 4f, 40f, 2f);
        AntiTeleportShield = PreferenceNumber("AntiTeleportShield", 1f, 0f, 2f, 1f); // 0=Off, 1=Block Non-Host, 2=Block All Remote
        AntiBlindShield = PreferenceToggle("AntiBlindShield", 1f);
        AntiForcedRagdollShield = PreferenceToggle("AntiForcedRagdollShield", 1f);
        AutoLeaveOnCrash = PreferenceToggle("AutoLeaveOnCrash", 0f);
        HostSpawnQuota = PreferenceNumber("HostSpawnQuota", 14f, 0f, 40f, 2f); // 0=Unlimited
        HostAutoCleanSpam = PreferenceToggle("HostAutoCleanSpam", 1f);
        WaypointSyncEnabled = PreferenceToggle("WaypointSyncEnabled", 0f);
        ShowSquadWaypoints = PreferenceToggle("ShowSquadWaypoints", 1f);
        AutoGenerateBits = PreferenceToggle("AutoGenerateBits", 0f);

        ExplosiveBullets = Toggle("ExplosiveBullets");
        Hitmarkers = PreferenceToggle("Hitmarkers", 1f);
        WeightlessGuns = Toggle("WeightlessGuns");
        InfiniteAirJump = Toggle("InfiniteAirJump");

        EspTracers = PreferenceToggle("EspTracers", 0f);
        EspNpcs = PreferenceToggle("EspNpcs", 0f);
        EspWeapons = PreferenceToggle("EspWeapons", 0f);

        HeadFlashlight = Toggle("HeadFlashlight");
        FlashlightIntensity = Number("FlashlightIntensity", 1.8f, .5f, 5f, .25f);

        FollowPlayer = Toggle("FollowPlayer");
        FollowOrbit = Toggle("FollowOrbit");
        FollowDistance = Number("FollowDistance", 3f, 1f, 12f, .5f);

        HudToasts = PreferenceToggle("HudToasts", 1f);
        QuickBinds = PreferenceToggle("QuickBinds", 1f);
        MenuAccentColor = PreferenceNumber("MenuAccentColor", 0f, 0f, 5f, 1f); // 0=Blue, 1=Cyan, 2=Purple, 3=Crimson, 4=Emerald, 5=Gold
        ActiveProfile = PreferenceNumber("ActiveProfile", 1f, 1f, 3f, 1f);

        favoriteBarcodesEntry = category.CreateEntry("FavoriteSpawnBarcodes", "");
        for (var i = 0; i < 5; i++)
            loadoutEntries[i] = category.CreateEntry($"Loadout_{i + 1}", "");
        for (var i = 0; i < 4; i++)
            presetEntries[i] = category.CreateEntry($"SpawnPreset_{i + 1}", "");
        for (var i = 0; i < 3; i++)
            profileEntries[i] = category.CreateEntry($"ConfigProfile_{i + 1}", "");
        recentSpawnsEntry = category.CreateEntry("RecentSpawns", "");
        LoadFavorites();
    }

    internal string GetLoadout(int slot)
    {
        var idx = Math.Clamp(slot - 1, 0, 4);
        return loadoutEntries[idx].Value ?? "";
    }

    internal void SetLoadout(int slot, string data)
    {
        var idx = Math.Clamp(slot - 1, 0, 4);
        loadoutEntries[idx].Value = data ?? "";
        Save();
    }

    internal string GetPreset(int slot)
    {
        var idx = Math.Clamp(slot - 1, 0, 3);
        return presetEntries[idx].Value ?? "";
    }

    internal void SetPreset(int slot, string data)
    {
        var idx = Math.Clamp(slot - 1, 0, 3);
        presetEntries[idx].Value = data ?? "";
        Save();
    }

    internal string SaveProfile(int slot)
    {
        var idx = Math.Clamp(slot - 1, 0, 2);
        var list = new List<string>(gameplayEntries.Count);
        foreach (var entry in gameplayEntries)
            list.Add(entry.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        profileEntries[idx].Value = string.Join(";", list);
        Save();
        return $"Profile #{slot} saved.";
    }

    internal string LoadProfile(int slot)
    {
        var idx = Math.Clamp(slot - 1, 0, 2);
        var raw = profileEntries[idx].Value ?? "";
        if (string.IsNullOrWhiteSpace(raw)) return $"Profile #{slot} is empty.";
        var parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Min(parts.Length, gameplayEntries.Count); i++)
        {
            if (float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val))
                gameplayEntries[i].Value = val;
        }
        Save();
        return $"Profile #{slot} loaded.";
    }

    internal string RecentSpawnsRaw
    {
        get => recentSpawnsEntry.Value ?? "";
        set { recentSpawnsEntry.Value = value ?? ""; Save(); }
    }

    internal void SetRecentSpawnsBuffered(string value) => recentSpawnsEntry.Value = value ?? "";

    internal bool IsFavorite(string barcode) => !string.IsNullOrWhiteSpace(barcode) && favoriteBarcodes.Contains(barcode);

    internal int FavoriteCount => favoriteBarcodes.Count;

    internal bool ToggleFavorite(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return false;
        var added = favoriteBarcodes.Add(barcode);
        if (!added) favoriteBarcodes.Remove(barcode);
        favoriteBarcodesEntry.Value = string.Join("|", favoriteBarcodes.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        Save();
        return added;
    }

    private void LoadFavorites()
    {
        favoriteBarcodes.Clear();
        var raw = favoriteBarcodesEntry.Value ?? "";
        foreach (var part in raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            favoriteBarcodes.Add(part);
    }

    private Setting Toggle(string key) => Number(key, 0f, 0f, Enabled, Enabled, true);

    private Setting Number(string key, float initial, float min, float max, float step, bool toggle = false)
    {
        var setting = new Setting(category.CreateEntry(key, initial), initial, min, max, step, toggle);
        entries.Add(setting);
        gameplayEntries.Add(setting);
        return setting;
    }

    private Setting PreferenceToggle(string key, float initial) => PreferenceNumber(key, initial, 0f, Enabled, Enabled, true);

    private Setting PreferenceNumber(string key, float initial, float min, float max, float step, bool toggle = false)
    {
        var setting = new Setting(category.CreateEntry(key, initial), initial, min, max, step, toggle);
        entries.Add(setting);
        return setting;
    }

    internal void Save() => MelonPreferences.Save();

    internal void Load()
    {
        MelonPreferences.Load();
        LoadFavorites();
    }

    internal void Defaults()
    {
        foreach (var setting in gameplayEntries)
            setting.Reset();
        PanelScale.Reset();
        UiAudio.Reset();
        LightTheme.Reset();
    }

    internal sealed class Setting(MelonPreferences_Entry<float> entry, float initial, float min, float max, float step, bool toggle)
    {
        internal float Minimum => min;
        internal float Maximum => max;
        internal float Step => step;
        internal bool Toggle => toggle;
        internal bool On => Value >= Enabled;
        internal float Value
        {
            get => Normalize(entry.Value);
            set => entry.Value = Normalize(value);
        }
        private float Normalize(float value) => float.IsFinite(value)
            ? Math.Clamp(min + MathF.Round((Math.Clamp(value, min, max) - min) / step) * step, min, max) : initial;
        internal void Reset() => Value = initial;
    }
}
