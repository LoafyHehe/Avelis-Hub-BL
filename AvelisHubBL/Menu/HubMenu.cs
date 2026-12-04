using AvelisHubBL.Core;
using AvelisHubBL.Features;
using BoneLib.BoneMenu;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Menu;

internal sealed class HubMenu
{
    internal sealed record Section(string Title, string Description, HubRow[] Rows);
    internal sealed record HubRow(string Title, HubSettings.Setting? Setting = null, Func<string>? Invoke = null,
        Func<string>? Value = null, Func<bool>? Available = null, bool Gameplay = true, Action<string>? Search = null);

    private readonly Func<bool> canAct;
    private readonly Func<string> currentRuntimeStatus;
    private readonly FusionTools fusion;
    private readonly AvatarTools avatars;
    private readonly List<Action> syncBone = new();
    private Page? root;
    private int boneRevision = -1;

    internal HubSettings Settings { get; }
    internal Section[] Sections { get; }
    internal int Revision { get; private set; }
    internal string Status { get; private set; }
    internal string RuntimeStatus => currentRuntimeStatus();

    internal HubMenu(HubSettings settings, PlayerTools player, WeaponTools weapons, SpawnTools spawn, AvatarTools avatars, LevelTools levels, FusionTools fusion, FusionDefense defense, Func<bool> canAct,
        Func<string> currentRuntimeStatus, Func<string> panel, Func<string> restartIntro, Func<string> resetPlayer, Func<string> resetWorld)
    {
        Settings = settings;
        Status = HubLocale.ControlHint(settings);
        this.canAct = canAct;
        this.currentRuntimeStatus = currentRuntimeStatus;
        this.fusion = fusion;
        this.avatars = avatars;
        var chooseCrate = new HubRow("Search by name or barcode", Value: () => spawn.Query, Available: () => spawn.CanBrowse,
            Gameplay: false, Search: text => SetStatus(spawn.Search(text)));
        var spawnSelected = Do("Spawn selected", spawn.SpawnSelected, () => spawn.CanSpawn, value: () => spawn.SelectedCrate);
        var prevCrate = Do("Previous result", () => spawn.Browse(-1), gameplay: false);
        var nextCrate = Do("Next result", () => spawn.Browse(1), gameplay: false);
        var scan = Do("Refresh warehouse", spawn.Refresh, () => spawn.CanBrowse, gameplay: false, value: () => spawn.Progress);
        var previousObject = Do("Previous tracked object", () => spawn.SelectTracked(-1), gameplay: false);
        var nextObject = Do("Next tracked object", () => spawn.SelectTracked(1), gameplay: false, value: () => spawn.SelectedObject);

        var searchAvatar = new HubRow("Search avatar crate", Value: () => avatars.Query, Available: () => avatars.CanBrowse,
            Gameplay: false, Search: text => SetStatus(avatars.Search(text)));
        var searchLevel = new HubRow("Search level crate", Value: () => levels.Query, Available: () => levels.CanBrowse,
            Gameplay: false, Search: text => SetStatus(levels.Search(text)));

        Sections = new[]
        {
            new Section("Player", "God mode, rig recovery, stats, avatar swapper, climb and loadouts", new[]
            {
                Option("God mode (Solo & Fusion)", settings.God, () => player.CanGod),
                Do("Health regen override", player.CycleHealthRegenOverride, () => fusion.CanRegenerationOverride, gameplay: false, value: () => player.HealthRegenLabel),
                Do("Restore health", player.Heal, () => player.CanHeal),
                Do("Ragdoll / Unragdoll", player.ToggleRagdoll, () => player.CanRagdoll, value: () => player.IsRagdolled ? "Ragdolled" : "Standing"),
                Option("Arm-control ragdoll (legs limp)", settings.ArmControlRagdoll, () => player.CanRagdoll),
                Do("Unstuck hands & posture", player.UnstuckHands),
                Option("Quicksilver bullet-time", settings.Quicksilver, () => player.CanQuicksilver),
                Option("Telekinesis (Force grab)", settings.Telekinesis),
                Option("Telekinesis range (m)", settings.TelekinesisRange),
                Option("Laser eyes", settings.LaserEyes),
                Option("Laser eyes damage", settings.LaserEyesDamage),
                Option("Laser beam width", settings.LaserEyesWidth),
                Option("Climb any surface", settings.ClimbAnySurface),
                Option("Strength multiplier", settings.Strength, () => player.CanStrength),
                Option("Vitality multiplier", settings.Vitality, () => player.CanVitality),
                Option("Jump multiplier", settings.Jump, () => player.CanJump),
                Option("Speed multiplier", settings.Speed, () => player.CanSpeed),
                Option("Freeze player", settings.Freeze),
                Do("Equip Loadout 1", () => avatars.EquipLoadout(1, b => spawn.SpawnBarcode(b)), value: () => avatars.GetLoadoutSummary(1)),
                Do("Save current as Loadout 1", () => avatars.SaveLoadout(1, null, weapons.GetHeldWeaponName(false), weapons.GetHeldWeaponName(true))),
                Do("Equip Loadout 2", () => avatars.EquipLoadout(2, b => spawn.SpawnBarcode(b)), value: () => avatars.GetLoadoutSummary(2)),
                Do("Save current as Loadout 2", () => avatars.SaveLoadout(2, null, weapons.GetHeldWeaponName(false), weapons.GetHeldWeaponName(true))),
                searchAvatar,
                Do("Previous avatar", () => avatars.Browse(-1), () => avatars.CanBrowse, gameplay: false, value: () => avatars.SelectedAvatar),
                Do("Next avatar", () => avatars.Browse(1), () => avatars.CanBrowse, gameplay: false, value: () => avatars.SelectedAvatar),
                Do("Swap avatar (no BodyLog)", avatars.SwapSelected, () => avatars.CanSwap, value: () => avatars.SelectedAvatar),
                Do("Reset avatar override", avatars.ResetAvatar, () => avatars.CanSwap),
                Option("Custom avatar height", settings.CustomHeight),
                Option("Avatar height (m)", settings.AvatarHeight),
                Do("Reset player overrides", resetPlayer)
            }),
            new Section("Weapons", "Gun tuner, bottomless magazine, muzzle velocity and ammo reserves", new[]
            {
                Option("Infinite reserve ammo", settings.Reserve, () => weapons.CanReserve),
                Do("Fill ammo reserves (2000×)", () => weapons.FillReserves(2000), () => weapons.CanFillReserves),
                Option("Bottomless magazine", settings.Magazine, () => weapons.CanMagazine),
                Option("Refill empty magazine", settings.Reload, () => weapons.CanReload),
                Option("Explosive bullets (impact blast)", settings.ExplosiveBullets),
                Option("Hitmarkers & audio chime", settings.Hitmarkers),
                Option("Weightless guns & super grip", settings.WeightlessGuns),
                Option("No recoil", settings.Recoil, () => weapons.CanRecoil),
                Option("Full-auto trigger", settings.FullAuto),
                Option("Silent aim", settings.SilentAim, () => weapons.CanSilentAim),
                Option("Silent aim FOV (deg)", settings.SilentAimFov, () => weapons.CanSilentAim),
                Option("Fire rate multiplier", settings.FireRate, () => weapons.CanRapid),
                Option("Muzzle velocity multiplier", settings.MuzzleVelocity),
                Option("Damage multiplier", settings.Damage, () => weapons.CanDamage),
                Do("Inspect weapon & ammo", weapons.Describe, () => weapons.CanInspect),
                Do("Reset weapon overrides", () =>
                {
                    settings.Reserve.Reset(); settings.Magazine.Reset(); settings.Recoil.Reset();
                    settings.Damage.Reset(); settings.FireRate.Reset(); settings.MuzzleVelocity.Reset();
                    settings.FullAuto.Reset(); settings.SilentAim.Reset(); settings.SilentAimFov.Reset();
                    settings.Reload.Reset();
                    weapons.Reset();
                    return "Weapon overrides restored.";
                })
            }),
            new Section("Spawning", "Solo & Fusion asset spawning (1-150 count), inspector and safe prop cleanup", new[]
            {
                Do("Next crate category", () => spawn.SetCategory((SpawnTools.Kind)(((int)spawn.Category + 1) % Enum.GetValues<SpawnTools.Kind>().Length)),
                    () => spawn.CanBrowse, gameplay: false, value: () => spawn.Category.ToString()),
                Do("Pin / unpin favorite crate", spawn.ToggleFavoriteSelected, () => spawn.CanBrowse, gameplay: false, value: () => spawn.SelectedFavoriteState),
                scan, chooseCrate, prevCrate, nextCrate,
                Option("Mass spawn count (1-150)", settings.SpawnCount),
                spawnSelected,
                Do("Spawn recent item", () => spawn.SpawnRecent(0), value: () => spawn.RecentList.Count > 0 ? spawn.RecentList[0].Title : "No recent"),
                Do("Inspect aimed prop", spawn.InspectAimedObject),
                Do("Despawn aimed prop", spawn.DespawnAimed, () => spawn.CanSpawn),
                Option("Distance (m)", settings.SpawnDistance), Option("Yaw (degrees)", settings.SpawnYaw),
                Option("Place on surface", settings.SpawnFloor), previousObject, nextObject,
                Do("Undo last spawn", () => spawn.UndoLast()),
                Do("Remove selected", () => spawn.RemoveSelected()),
                Do("Despawn my Fusion spawns", fusion.DespawnMySpawns, () => fusion.IsNetworked() && fusion.CanNetworkDespawn, gameplay: false),
                Do("Leave Fusion Server & Clear All", () => { var r = fusion.LeaveServer(); var c = spawn.DeleteEverything(); return $"{r} · {c}"; }, () => fusion.IsNetworked(), gameplay: false),
                Do("Delete Everything", spawn.DeleteEverything)
            }),
            new Section("Movement", "Flight modes, noclip, aim teleport, and drop-marker checkpoints", new[]
            {
                Option("Flight", settings.Flight, () => player.CanFly),
                Do("Flight mode", player.CycleFlightMode, () => player.CanFly, gameplay: false, value: () => player.FlightModeLabel),
                Option("Flight speed (m/s)", settings.FlySpeed, () => player.CanFly),
                Option("Flight boost mult", settings.FlightBoostMult, () => player.CanFly),
                Option("Noclip", settings.Noclip, () => player.CanFly),
                Option("Infinite air-jump", settings.InfiniteAirJump), Do("Teleport to aim", player.Teleport, () => player.CanTeleport),
                Option("Teleport range (m)", settings.Teleport, () => player.CanTeleport),
                Do("Drop checkpoint marker", () => player.SaveCheckpoint(1, true), () => player.CanTeleport, value: () => player.SavedPositionLabel),
                Do("Return to checkpoint", () => player.ReturnToCheckpoint(1), () => player.CanTeleport && player.HasSavedPosition, value: () => player.SavedPositionLabel),
                Do("Clear checkpoint markers", player.ClearCheckpointMarkers, () => player.HasSavedPosition),
                Option("Climb any surface", settings.ClimbAnySurface),
                Option("Speed multiplier", settings.Speed, () => player.CanSpeed),
                Option("Jump multiplier", settings.Jump, () => player.CanJump), Option("Gravity multiplier", settings.Gravity)
            }),
            new Section("World", "Level switcher, prop physics and nearby cleanup", new[]
            {
                searchLevel,
                Do("Previous level", () => levels.Browse(-1), () => levels.CanBrowse, gameplay: false, value: () => levels.SelectedLevel),
                Do("Next level", () => levels.Browse(1), () => levels.CanBrowse, gameplay: false, value: () => levels.SelectedLevel),
                Do("Load / switch level", () => levels.LoadSelected(false), () => levels.CanLoad, value: () => levels.SelectedLevel),
                Option("Gravity multiplier", settings.Gravity), Option("Time scale", settings.TimeScale), previousObject, nextObject,
                Option("Object scale", settings.ObjectScale), Option("Object yaw", settings.ObjectYaw),
                Do("Apply scale and rotation", () => spawn.Manipulate(false)), Do("Move selected to aim", () => spawn.Manipulate(true)),
                Do("Restore selected transform", spawn.ResetSelected),
                Do("Launch aimed/selected prop", spawn.LaunchSelected),
                Do("Bring props to aim", spawn.BringAllToAim),
                Do("Scatter nearby props", spawn.ScatterProps),
                Do("Clear nearby loose props", spawn.ClearNearbyLooseProps),
                Do("Freeze tracked NPCs", () => spawn.FreezeNpc(true, true)),
                Do("Unfreeze tracked NPCs", () => spawn.FreezeNpc(false, true)), Do("Remove tracked NPCs", () => spawn.Cleanup(true)),
                Do("Clear tracked spawns", () => spawn.Cleanup()), Do("Reset world overrides", resetWorld)
            }),
            new Section("NPCs", "Browse tagged NPC crates; manage this hub's spawns", new[]
            {
                Do("Browse NPC crates", () => spawn.SetCategory(SpawnTools.Kind.NPCs), () => spawn.CanBrowse, gameplay: false,
                    value: () => spawn.Category == SpawnTools.Kind.NPCs ? spawn.SelectedCrate : $"{spawn.NpcCrateCount} NPC crates · Run to browse"),
                chooseCrate, prevCrate, nextCrate,
                Do("Spawn selected NPC", () => spawn.Category == SpawnTools.Kind.NPCs ? spawn.SpawnSelected() : "Choose Browse NPC crates first.",
                    () => spawn.CanSpawn, value: () => spawn.Category == SpawnTools.Kind.NPCs ? spawn.SelectedCrate : "Select NPC crates"),
                Do("Select next spawned NPC", spawn.SelectNpc, gameplay: false, value: () => spawn.SelectedObject),
                Do("Freeze selected", () => spawn.FreezeNpc(true, false)), Do("Unfreeze selected", () => spawn.FreezeNpc(false, false)),
                Do("Inspect selected", spawn.DescribeNpc), Do("Remove selected", () => spawn.RemoveSelected(true)), Do("Remove tracked NPCs", () => spawn.Cleanup(true))
            }),
            new Section("Visuals", "Quest-optimized ESP: chams, boxes, HP, tools & distance", new[]
            {
                Option("ESP enabled", settings.EspEnabled, gameplay: false),
                Option("Stats overlay (FPS/Ping/Entities)", settings.StatsOverlay, gameplay: false),
                Option("Player Chams (unlit glow)", settings.EspChams, gameplay: false),
                Option("2D Boxes", settings.EspBoxes, gameplay: false),
                Option("Corner-only boxes", settings.EspCornerBoxes, gameplay: false),
                Option("Skeleton ESP", settings.EspSkeleton, gameplay: false),
                Option("Snapline Tracers", settings.EspTracers, gameplay: false),
                Option("NPC ESP & Distance", settings.EspNpcs, gameplay: false),
                Option("Weapon ESP & Distance", settings.EspWeapons, gameplay: false),
                Option("Head Flashlight / Night Vision", settings.HeadFlashlight),
                Option("Flashlight Intensity", settings.FlashlightIntensity),
                Option("Name tags", settings.EspNames, gameplay: false),
                Option("Health bars", settings.EspHealth, gameplay: false),
                Option("Tools & distance", settings.EspToolsDistance, gameplay: false),
                Do("ESP accent theme", () =>
                {
                    settings.EspTheme.Value = ((int)MathF.Round(settings.EspTheme.Value) + 1) % HubLocale.EspThemeNames.Length;
                    settings.Save();
                    return "ESP theme: " + HubLocale.EspThemeName(settings);
                }, gameplay: false, value: () => HubLocale.EspThemeName(settings)),
                Option("ESP max range (m)", settings.EspRange, gameplay: false)
            }),
            new Section("Fusion Ops", "Lobby defense, threat alerts, admin tools, waypoints & moderation", new[]
            {
                Do("Fusion status", fusion.LobbyDetails, gameplay: false, value: fusion.SessionLabel),
                Do("Leave Fusion Server & Clear All", () => { var r = fusion.LeaveServer(); var c = spawn.DeleteEverything(); return $"{r} · {c}"; }, () => fusion.IsNetworked(), gameplay: false),
                Do("Threat Alert · View Details", defense.ViewActiveThreatDetails, gameplay: false, value: defense.ActiveAlertSummary),
                Do("Alert Action: Leave Lobby", () => defense.LeaveLobby(), () => fusion.IsNetworked(), gameplay: false),
                Do("Alert Action: Ignore Warning", defense.IgnoreActiveWarning, () => fusion.IsNetworked(), gameplay: false),
                Do("Clear local player isolations", defense.ClearAllIsolations, () => fusion.IsNetworked(), gameplay: false),
                Do("Protection mode", defense.CycleProtectionMode, gameplay: false, value: () => defense.ProtectionLabel),
                Option("HUD threat banner", settings.HudThreatAlerts, gameplay: false),
                Do("Anti-Teleport shield", defense.CycleAntiTeleportShield, gameplay: false, value: () => defense.AntiTeleportLabel),
                Option("Anti-Blind shield", settings.AntiBlindShield, gameplay: false),
                Option("Anti-Forced-Ragdoll shield", settings.AntiForcedRagdollShield, gameplay: false),
                Option("Client spawn limit (5s)", settings.ClientSpawnLimit, gameplay: false),
                Option("Auto-leave on Tier-1 crash", settings.AutoLeaveOnCrash, gameplay: false),
                Option("Host spawn quota /5s (0=Off)", settings.HostSpawnQuota, gameplay: false),
                Option("Host auto-clean spam props", settings.HostAutoCleanSpam, gameplay: false),
                Option("Host auto-kick Tier-1 (Opt-In)", settings.HostAutoKickOffenders, gameplay: false),
                Option("Share my waypoints (Opt-In)", settings.WaypointSyncEnabled, gameplay: false),
                Option("Show squad waypoints", settings.ShowSquadWaypoints, gameplay: false),
                Do("Share waypoint at aim", () => ShareWaypointAtAim(player, defense), () => fusion.IsNetworked() && settings.WaypointSyncEnabled.On, value: defense.WaypointSummary),
                Do("Share waypoint at feet", () => ShareWaypointAtFeet(player, defense), () => fusion.IsNetworked() && settings.WaypointSyncEnabled.On, value: defense.WaypointSummary),
                Do("Teleport to squad waypoint", () => fusion.TeleportToSharedWaypoint(player), () => fusion.IsNetworked() && player.CanTeleport && defense.RemoteWaypointCount > 0),
                Do("Clear my shared waypoint", defense.ClearMyWaypoint, () => settings.WaypointSyncEnabled.On || defense.HasLocalWaypoint, gameplay: false),
                Do("Check spawn & lobby rules", () => fusion.InspectSpawnCompatibility(spawn.SelectedBarcode, spawn.SelectedTitle, spawn.SelectedSingleplayerOnly), gameplay: false),
                Do("Clear blind / knockout screen", fusion.ClearBlindAndKnockout, () => fusion.Detected, gameplay: false),
                new("Edit Fusion nickname", Value: fusion.GetLocalNickname, Available: () => fusion.CanClientIdentity, Gameplay: false, Search: text => SetStatus(fusion.SetLocalNickname(text))),
                new("Edit Fusion bio", Value: fusion.GetLocalDescription, Available: () => fusion.CanClientIdentity, Gameplay: false, Search: text => SetStatus(fusion.SetLocalDescription(text))),
                Do("Nickname visibility", fusion.CycleNicknameVisibility, () => fusion.CanClientIdentity, gameplay: false, value: fusion.NicknameVisibilityLabel),
                Do("Nametag color preset", fusion.CycleNametagColorPreset, () => fusion.CanClientIdentity, gameplay: false, value: fusion.NametagColorLabel),
                Do("Client nametags", fusion.ToggleClientNameTags, () => fusion.CanClientIdentity, gameplay: false, value: fusion.ClientNameTagsLabel),
                Do("Mute local mic (Fusion)", fusion.ToggleMicMuted, () => fusion.CanVoicePrefs, gameplay: false, value: fusion.MicMutedLabel),
                Do("Deafen voice audio", fusion.ToggleDeafened, () => fusion.CanVoicePrefs, gameplay: false, value: fusion.DeafenedLabel),
                Do("Muted mic indicator", fusion.ToggleMutedIndicator, () => fusion.CanVoicePrefs, gameplay: false, value: fusion.MutedIndicatorLabel),
                Do("Global voice volume", fusion.CycleMicVolume, () => fusion.CanVoicePrefs, gameplay: false, value: fusion.MicVolumeLabel),
                Do("Damage / slap player", () => fusion.DamageSelectedPlayer(25f), () => fusion.IsNetworked() && fusion.CanPlayerDamage, value: () => fusion.SelectedPlayerName),
                Do("Lock local movement", fusion.ToggleLocalMovementLock, () => fusion.CanLocalControls, value: fusion.LocalMovementLockLabel),
                Do("Disable local inventory", fusion.ToggleLocalInventoryLock, () => fusion.CanLocalControls, value: fusion.LocalInventoryLockLabel),
                Do("Disable local interaction", fusion.ToggleLocalInteractionLock, () => fusion.CanLocalControls, value: fusion.LocalInteractionLockLabel),
                Do("Disable SlowMo locally", fusion.ToggleLocalSlowMoLock, () => fusion.CanLocalControls, value: fusion.LocalSlowMoLockLabel),
                Do("Cycle Fusion player", fusion.CyclePlayer, gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Inspect Fusion player", () => fusion.InspectSelected(player), gameplay: false, value: () => fusion.SelectedPlayerName),
                Option("Follow / Orbit selected player", settings.FollowPlayer, () => fusion.IsNetworked()),
                Option("Orbit mode (circular path)", settings.FollowOrbit, () => fusion.IsNetworked() && settings.FollowPlayer.On),
                Option("Follow distance (m)", settings.FollowDistance, () => fusion.IsNetworked() && settings.FollowPlayer.On),
                Do("Steal player avatar", () => fusion.StealSelectedAvatar(avatars), () => fusion.IsNetworked() && avatars.CanSwap, value: () => fusion.SelectedPlayerName),
                Do("Reset stolen avatar", avatars.ResetAvatar, () => avatars.CanSwap),
                Do("Mute / unmute player", fusion.ToggleMuteSelected, () => fusion.IsNetworked(), gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Mute all / Unmute all", fusion.ToggleMuteAll, () => fusion.IsNetworked(), gameplay: false, value: () => fusion.MuteAllActive ? "ALL MUTED" : "Active"),
                Do("Spawn log", fusion.SpawnLogSummary, () => fusion.SpawnLogCount > 0, gameplay: false),
                Do("Clear spawn log", fusion.ClearSpawnLog, () => fusion.SpawnLogCount > 0, gameplay: false),
                Do("Export spawn log", fusion.ExportSpawnLog, () => fusion.SpawnLogCount > 0, gameplay: false),
                Do("Ghost scan", fusion.GhostScan, () => fusion.IsNetworked(), gameplay: false),
                Do("Verify moderation source", () => fusion.CurrentTarget() is { } t
                    ? fusion.VerifyModerationSource(t)
                    : "No target selected.", gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Spoof check", fusion.SpoofCheck, () => fusion.IsNetworked(), gameplay: false),
                Do("Health watch", fusion.HealthWatch, () => fusion.IsNetworked(), gameplay: false),
                Do("Ammo / held item watch", fusion.AmmoWatch, () => fusion.IsNetworked(), gameplay: false),
                Do("Who spawned this?", () => fusion.WhoSpawnedAimed(player), () => fusion.IsNetworked(), gameplay: false),
                Do("Despawn by owner (Host)", () => fusion.CurrentTarget() is { } t
                    ? fusion.DespawnByOwner(t)
                    : "No target selected.", () => fusion.IsNetworked() && fusion.CanNetworkDespawn && fusion.IsLocalHost(), gameplay: false),
                Do("Teleport to Fusion player", () => fusion.TeleportToTarget(player), () => player.CanTeleport || (fusion.IsNetworked() && fusion.CanBringPlayer), value: () => fusion.SelectedPlayerName),
                Do("Bring Fusion player here", () => fusion.BringTargetHere(player), () => fusion.IsNetworked() && fusion.CanBringPlayer, gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Gather all Fusion players", () => fusion.GatherAllHere(player), () => fusion.IsNetworked() && fusion.CanBringPlayer, gameplay: false),
                Do("Switch / request level", () => levels.LoadSelected(false), () => fusion.IsNetworked() && levels.CanLoad, gameplay: false, value: () => levels.SelectedLevel),
                Do("Lobby Mortality (Host)", fusion.ToggleServerMortality, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerMortalityLabel),
                Do("Lobby Friendly Fire (Host)", fusion.ToggleServerFriendlyFire, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerFriendlyFireLabel),
                Do("Lobby Knockout (Host)", fusion.ToggleServerKnockout, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerKnockoutLabel),
                Do("Knockout duration (Host)", fusion.CycleServerKnockoutLength, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerKnockoutLengthLabel),
                Do("Player Constraining (Host)", fusion.ToggleServerConstraining, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerConstrainingLabel),
                Do("Lobby SlowMo Mode (Host)", fusion.CycleServerSlowMoMode, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerSlowMoModeLabel),
                Do("Lobby Max Players (Host)", fusion.CycleServerMaxPlayers, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerMaxPlayersLabel),
                Do("Max Avatar Height (Host)", fusion.CycleServerMaxAvatarHeight, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerMaxHeightLabel),
                Do("Server Voice Chat (Host)", fusion.ToggleServerVoiceChat, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerVoiceChatLabel),
                Do("Server Nametags (Host)", fusion.ToggleServerNameTags, () => fusion.IsNetworked() && fusion.CanServerRules && fusion.IsLocalHost(), gameplay: false, value: fusion.ServerNameTagsLabel),
                Do("Cycle player role (Host)", fusion.CycleSelectedPlayerRole, () => fusion.IsNetworked() && fusion.CanManagePermissions && fusion.IsLocalHost(), gameplay: false,
                    value: fusion.SelectedPlayerRoleLabel),
                Do("Lobby Teleport perm (Host)", fusion.ToggleTeleportPermission, () => fusion.IsNetworked() && fusion.CanManagePermissions && fusion.IsLocalHost(), gameplay: false,
                    value: () => fusion.TeleportPermLabel),
                Do("Lobby Kick perm (Host)", fusion.CycleKickingPermission, () => fusion.IsNetworked() && fusion.CanManagePermissions && fusion.IsLocalHost(), gameplay: false,
                    value: () => fusion.KickPermLabel),
                Do("Lobby Ban perm (Host)", fusion.CycleBanningPermission, () => fusion.IsNetworked() && fusion.CanManagePermissions && fusion.IsLocalHost(), gameplay: false,
                    value: () => fusion.BanPermLabel),
                Do("Lock Dev Tools (Host)", fusion.ToggleDevToolsLock, () => fusion.IsNetworked() && fusion.CanDevToolsLock && fusion.IsLocalHost(), gameplay: false,
                    value: () => fusion.IsDevToolsLocked() ? "LOCKED" : "Open"),
                Do("Lock Constrainer (Host)", fusion.ToggleConstrainerLock, () => fusion.IsNetworked() && fusion.CanDevToolsLock && fusion.IsLocalHost(), gameplay: false,
                    value: () => fusion.IsConstrainerLocked() ? "LOCKED" : "Open"),
                Do("Spawn on Fusion player", () => fusion.CurrentTarget() is { } target
                    ? spawn.SpawnAt(target.Position, target.Rotation, 1)
                    : (fusion.IsNetworked() ? "No remote Fusion player found." : "Join a Fusion session first."),
                    () => spawn.CanSpawn, value: () => spawn.SelectedCrate),
                Do("Mass spawn on player (custom count)", () => fusion.CurrentTarget() is { } target
                    ? spawn.SpawnAt(target.Position, target.Rotation, (int)settings.SpawnCount.Value)
                    : (fusion.IsNetworked() ? "No remote Fusion player found." : "Join a Fusion session first."),
                    () => spawn.CanSpawn, value: () => $"{spawn.SelectedCrate} ({(int)settings.SpawnCount.Value}x)"),
                Do("Spawn ring on player (custom count)", () => fusion.CurrentTarget() is { } target
                    ? spawn.SpawnRingAt(target.Position, target.Rotation, (int)settings.SpawnCount.Value)
                    : (fusion.IsNetworked() ? "No remote Fusion player found." : "Join a Fusion session first."),
                    () => spawn.CanSpawn, value: () => $"{spawn.SelectedCrate} ({(int)settings.SpawnCount.Value}x)"),
                Do("Fusion SlowMo pulse", fusion.PulseSlowMo, () => fusion.IsNetworked() && fusion.CanSlowMoPulse, gameplay: false),
                Do("Despawn my Fusion spawns", fusion.DespawnMySpawns, () => fusion.IsNetworked() && fusion.CanNetworkDespawn, gameplay: false),
                Do("Despawn all Fusion props (Host)", fusion.DespawnAllProps, () => fusion.IsNetworked() && fusion.CanDespawnAll && fusion.IsLocalHost(), gameplay: false),
                Do("Kick Fusion player", fusion.KickSelected, () => fusion.IsNetworked() && fusion.CanKickBan, gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Ban Fusion player", fusion.BanSelected, () => fusion.IsNetworked() && fusion.CanKickBan, gameplay: false, value: () => fusion.SelectedPlayerName),
                Do("Clear tracked spawns", () => spawn.Cleanup()), Do("Reset player overrides", resetPlayer), Do("Reset world overrides", resetWorld),
                Do("About Avelis Hub BL", () => $"Avelis Hub BL {Main.Version} · by Avelis · Quest / LemonLoader 0.6.5.1 · BoneLib", gameplay: false),
                Do("Controller help", () => HubLocale.ControlHint(settings), gameplay: false)
            }),
            new Section("Settings", "Language, wrist anchor, handedness and saved defaults", new[]
            {
                Do("Language", () =>
                {
                    settings.Language.Value = (HubLocale.Clamp(settings) + 1) % HubLocale.LanguageNames.Length;
                    settings.Save();
                    return "Language: " + HubLocale.LangName(settings);
                }, gameplay: false, value: () => HubLocale.LangName(settings)),
                Option("Left-handed mode", settings.LeftHanded, gameplay: false),
                Do("Wrist anchor", () =>
                {
                    settings.WristAnchor.Value = ((int)MathF.Round(settings.WristAnchor.Value) + 1) % 3;
                    settings.Save();
                    return "Wrist anchor: " + HubLocale.WristLabel(settings);
                }, gameplay: false, value: () => HubLocale.WristLabel(settings)),
                Option("Wrist scale", settings.PanelScale, gameplay: false),
                Option("UI audio", settings.UiAudio, gameplay: false),
                Do("Menu accent color", () =>
                {
                    settings.MenuAccentColor.Value = ((int)MathF.Round(settings.MenuAccentColor.Value) + 1) % HubLocale.MenuAccentColorNames.Length;
                    settings.Save();
                    return "Accent: " + HubLocale.MenuAccentColorName(settings);
                }, gameplay: false, value: () => HubLocale.MenuAccentColorName(settings)),
                Option("Floating toast notifications", settings.HudToasts, gameplay: false),
                Option("Controller quick-binds (Stick+Stick=God)", settings.QuickBinds, gameplay: false),
                Do("Config profile slot", () =>
                {
                    settings.ActiveProfile.Value = ((int)MathF.Round(settings.ActiveProfile.Value) % 3) + 1;
                    settings.Save();
                    return $"Active profile: #{MathF.Round(settings.ActiveProfile.Value)}";
                }, gameplay: false, value: () => $"Profile #{MathF.Round(settings.ActiveProfile.Value)}"),
                Do("Save config profile", () => settings.SaveProfile((int)MathF.Round(settings.ActiveProfile.Value)), gameplay: false),
                Do("Load config profile", () => settings.LoadProfile((int)MathF.Round(settings.ActiveProfile.Value)), gameplay: false),
                Do("Run intro setup", restartIntro, () => player.CanInput, gameplay: false),
                Do("Save settings", () => { settings.Save(); return "Settings saved."; }, gameplay: false),
                Do("Load saved settings", () => { settings.Load(); return "Saved settings loaded."; }, gameplay: false),
                Do("Restore defaults and save", () => { settings.Defaults(); settings.Save(); return "Default settings restored and saved."; }, gameplay: false),
                Do("Toggle VR panel", panel, () => player.CanInput, gameplay: false)
            })
        };
    }

    internal bool Enabled(HubRow row) => row.Available?.Invoke() != false && (!row.Gameplay || canAct());
    internal void Invalidate() => Revision++;

    private static string ShareWaypointAtAim(PlayerTools player, FusionDefense defense)
    {
        var head = player.Head;
        if (head == null) return "Local player rig not ready.";
        if (!player.TryRay(head.position, head.forward, 45f, out var hit))
            return "Aim at a surface within 45m to place waypoint.";
        return defense.ShareWaypointAt(hit.point + Vector3.up * .06f, "Aim");
    }

    private static string ShareWaypointAtFeet(PlayerTools player, FusionDefense defense)
    {
        var head = player.Head;
        if (head == null) return "Local player rig not ready.";
        var pos = player.TryRay(head.position, Vector3.down, 4f, out var floor)
            ? floor.point + Vector3.up * .05f
            : head.position - Vector3.up * 1.15f;
        return defense.ShareWaypointAt(pos, "Rally");
    }

    private static HubRow Option(string title, HubSettings.Setting setting, Func<bool>? available = null, bool gameplay = true) =>
        new(title, setting, Available: available, Gameplay: gameplay);
    private static HubRow Do(string title, Func<string> invoke, Func<bool>? available = null, bool gameplay = true, Func<string>? value = null) =>
        new(title, Invoke: invoke, Value: value, Available: available, Gameplay: gameplay);

    internal void Activate(HubRow row, float? set = null, string? search = null)
    {
        if (!Enabled(row))
        {
            SetStatus(row.Available?.Invoke() == false ? row.Value?.Invoke() ?? "Not available on this game assembly." : RuntimeStatus);
            return;
        }
        try
        {
            if (row.Setting is { } setting && set.HasValue)
            {
                setting.Value = set.Value;
                SetStatus($"{row.Title}: {Format(setting)}");
            }
            else if (row.Search != null && search != null)
                row.Search(search);
            else if (row.Invoke != null)
                SetStatus(row.Invoke());
        }
        catch (Exception exception)
        {
            MelonLogger.Warning($"Avelis: {row.Title} failed: {exception.GetBaseException().Message}");
            SetStatus($"Could not complete {row.Title}. See Latest.log.");
        }
    }

    internal void SetStatus(string text)
    {
        Status = text;
        Invalidate();
    }

    /// <summary>
    /// Live session stats for the V7 hero card (Vind "System Info" pattern).
    /// Reads are cheap and safe to call every redraw.
    /// </summary>
    internal (int Ping, int Players, bool Networked, string Avatar) SessionStats()
    {
        var networked = fusion.IsNetworked();
        return (
            networked ? fusion.GetPing() : 0,
            networked ? fusion.PlayerCount : 1,
            networked,
            avatars.SelectedAvatar
        );
    }

    internal static string Format(HubSettings.Setting setting) => setting.Toggle ? setting.On ? "ON" : "OFF" : setting.Value.ToString("0.##");

    internal void TryAttach()
    {
        if (root != null || Page.Root == null)
            return;
        root = Page.Root.CreatePage("Avelis Hub BL", Color.white);
        foreach (var section in Sections)
        {
            var page = root.CreatePage(section.Title, Color.white, 10);
            var status = page.CreateFunction("Status", Color.gray, () => BoneLib.BoneMenu.Menu.DisplayDialog("Avelis Hub BL", Status + "\n" + RuntimeStatus));
            syncBone.Add(() => SetLabel(status, "Status: " + RuntimeStatus));
            foreach (var row in section.Rows)
            {
                if (row.Available?.Invoke() == false && row.Setting != null)
                    continue;
                if (row.Setting is { Toggle: true } toggle)
                {
                    var element = page.CreateBool(row.Title, Color.white, toggle.On, value => Activate(row, value ? 1f : 0f));
                    syncBone.Add(() => { if (element.Value != toggle.On) element.Value = toggle.On; });
                }
                else if (row.Setting is { } number)
                {
                    var element = page.CreateFloat(row.Title, Color.white, number.Value, number.Step, number.Minimum, number.Maximum, value => Activate(row, value));
                    syncBone.Add(() => { if (element.Value != number.Value) element.Value = number.Value; });
                }
                else if (row.Search != null && row.Available?.Invoke() != false)
                {
                    var element = page.CreateString(row.Title, Color.white, row.Value?.Invoke() ?? "", value => Activate(row, search: value));
                    syncBone.Add(() => { var text = row.Value?.Invoke() ?? ""; if (element.Value != text) element.Value = text; });
                }
                else if (row.Invoke != null && row.Available?.Invoke() != false)
                {
                    var element = page.CreateFunction(row.Title, Color.white, () =>
                    {
                        Activate(row);
                        if (row.Value == null)
                            BoneLib.BoneMenu.Menu.DisplayDialog("Avelis Hub BL", Status);
                    });
                    if (row.Value != null)
                        syncBone.Add(() => SetLabel(element, row.Title + " · " + row.Value()));
                }
            }
        }
        SyncBoneMenu();
    }

    private static void SetLabel(Element element, string label)
    {
        if (label != element.ElementName) element.ElementName = label;
    }

    internal void SyncBoneMenu()
    {
        if (root == null || boneRevision == Revision) return;
        boneRevision = Revision;
        foreach (var sync in syncBone) sync();
    }

    internal void Detach()
    {
        if (root != null)
            Page.Root.RemovePage(root);
        root = null;
        syncBone.Clear();
    }
}
