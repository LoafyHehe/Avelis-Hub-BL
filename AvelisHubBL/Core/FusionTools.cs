using System.Collections.Concurrent;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using AvelisHubBL.Features;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Core;

internal sealed class FusionTools
{
    internal sealed record RemotePlayer(
        byte SmallId,
        object PlayerIdObj,
        string Name,
        Vector3 Position,
        Quaternion Rotation,
        bool IsHost,
        string Permission,
        string Avatar,
        bool Muted,
        bool Ghosted = false,
        bool Spoofed = false);

    internal sealed record SpawnEvent(
        float Timestamp,
        string SpawnerName,
        string SpawnerSmallId,
        byte? SpawnerSmallIdValue,
        string Barcode,
        string CrateTitle,
        ushort? EntityId,
        bool TransportMismatch);

    internal sealed class EspPlayerSnapshot
    {
        internal byte SmallId;
        internal object? LastPid;
        internal string Name = "";
        internal bool IsHost;
        internal Transform? Head;
        internal Component? RigManager;
        internal Component? Avatar;
        internal float AvatarHeight = 1.68f;
        internal float Health = 100f;
        internal float MaxHealth = 100f;
        internal string HeldTool = "";
        internal bool IsLoading;
        internal Component? BonesAvatar;
        internal bool BonesComplete;
        internal int BoneRetryCount;
        internal float NextBoneRetryAt;
        internal readonly Transform?[] Bones = new Transform?[17];
    }

    private static readonly int[] SkeletonBoneIds =
    {
        0,  // 0: Hips
        7,  // 1: Spine
        8,  // 2: Chest
        9,  // 3: Neck
        10, // 4: Head
        13, // 5: LeftUpperArm
        15, // 6: LeftLowerArm
        17, // 7: LeftHand
        14, // 8: RightUpperArm
        16, // 9: RightLowerArm
        18, // 10: RightHand
        1,  // 11: LeftUpperLeg
        3,  // 12: LeftLowerLeg
        5,  // 13: LeftFoot
        2,  // 14: RightUpperLeg
        4,  // 15: RightLowerLeg
        6,  // 16: RightFoot
    };

    private Assembly? fusionAssembly;
    private HarmonyLib.Harmony? harmonyInstance;
    private HubSettings? settings;
    private FusionDefense? defense;
    private bool loggedBind, muteAllActive;
    private float nextDefenseScanAt, nextAutoBitsAt;
    private Func<object?, bool>? hasServer, isHost, isClient, levelNetworked;
    private Func<object?, object>? getPlayerIds, getLocalId;
    private Func<object?, byte>? getSmallId, getLocalSmallId;
    private Func<object?, bool>? getPlayerIsMe, getPlayerIsHost, getHasRig, getRigValid;
    private MethodInfo? tryGetPlayerByByte, tryGetPlayerById, networkSpawn, networkDespawn, createSpawnableByBarcode;
    private MethodInfo? getUsernameMethod, tryGetDisplayName, metaGetOrEmpty, metaGetValue;
    private MethodInfo? despawnAllProps, sendPlayerTeleport, sendSlowMoButton, kickUser, banUser, disconnectMethod, getServerCode;
    private MethodInfo? sendLevelRequest, sendLevelLoad, pushServerSettings;
    private Type? spawnRequestInfoType, spawnCallbackInfoType, despawnRequestInfoType, directSpawnableType, localAvatarType;
    private bool networkSpawnDirectArgs;
    private Func<object?, object>? getRigRefs, getHead, getMetadata, getInnerMetadata, getMetadataLoading, getUsernameObj, getUsernameValProp;
    private Func<object?, object>? getNicknameObj, getPermObj, getAvatarTitleObj;
    private Func<object?, object>? getVoiceRig, getVoiceSource, getLobbyInfo, getLobbyName, getLobbyCode, getGamemodeTitle;
    private Func<object?, int>? getLobbyPlayerCount, getLobbyMaxPlayers;
    private Func<object?, AudioSource>? getVoiceAudioSource;
    private Func<object?, string>? getUsername;
    private Func<object?, GameObject>? getCallbackSpawned;
    private Func<object?, object>? getCallbackEntity;
    private Func<object?, ushort>? getEntityId;
    private Func<object?, object>? getEntityOwner, getEntityOwnerId;
    private Func<object?, string>? getPlatformId;
    private Func<object?, object>? getEntityNetworkPlayer;

    // New v0.5.0+ bindings: Avatar, Health/Tools ESP, Levels, DevTools Lock, LocalHealth/Vision/Ragdoll/Permissions
    private PropertyInfo? propAvatarOverride, propHeightOverride, propMortalityOverride, propVitalityOverride, propRegenerationOverride, propVisionBlind;
    private PropertyInfo? propLockedMovement, propDisableInteraction, propDisableSlowMo, propDisableAmmoPouch, propDisableInventory;
    private MethodInfo? localHealthFull, localRagdollToggle, clearConstraintsMethod, localInventorySetAmmo;
    private MethodInfo? preventSpawnGun, modBlacklistCheck, globalBlacklistCheck;
    private Func<object?, object>? getAvatarSetter, getHealthBar, getRigLeftHand, getRigRightHand, getRigHealth;
    private Func<object?, Component>? getRigManager, getRigAvatar;
    private Func<object?, object>? getAvatarAnimator, animAvatar;
    private Func<GameObject, object?>? animLookup;
    private Func<object?, bool>? animIsHuman, animIsActive, animIsInitialized, animHasTransformHierarchy;
    private MethodInfo? getBoneTransform;
    private object?[]? boneArgs;
    private Func<object?, string>? getSetterBarcode;
    private Func<object?, float>? getBarHealth, getBarMaxHealth, getRigCurrHealth, getRigMaxHealth, getAvatarHeight;
    private Func<object?, GameObject>? getHandAttached;
    private Func<object?, object>? getPrefDevTools, getPrefConstrainer, getLobbyDevTools, getLobbyConstrainer;
    private Func<object?, object>? getPrefKicking, getPrefBanning, getPrefTeleportation;
    private Func<object?, object>? getLobbyKicking, getLobbyBanning, getLobbyTeleportation, getLobbyCustomAvatars, getLobbySlowMoMode;
    private Func<object?, bool>? getLobbyMortality, getLobbyKnockout, getLobbyFriendlyFire, getLobbyConstraining, getLobbyNameTags, getLobbyVoiceChat, getEntityIsOwner;
    private Func<object?, int>? getLobbyKnockoutLength;
    private Func<object?, float>? getLobbyMaxAvatarHeight;
    private Action<object, object>? setLobbyDevTools, setLobbyConstrainer, setPrefValueDevTools, setPrefValueConstrainer;
    private Action<object, object>? setLobbyKicking, setLobbyBanning, setLobbyTeleportation;
    private Action<object, object>? setLobbyMortality, setLobbyFriendlyFire, setLobbyKnockout, setLobbyKnockoutLength, setLobbyConstraining, setLobbyMaxAvatarHeight, setLobbyMaxPlayers, setLobbySlowMoMode, setLobbyNameTags, setLobbyVoiceChat;
    private Action<object, object>? setPrefValueKicking, setPrefValueBanning, setPrefValueTeleportation;
    private Type? permLevelEnum, permCmdEnum, slowMoModeEnum, nicknameVisEnum, bodyPartEnum, attackTypeClass, attackDamageEnum;
    private MethodInfo? fetchPermLevel, hasSufficientPerms, hasHigherPerms, trySetPermission, sendPermissionRequest;
    private MethodInfo? sendPlayerDamage, sendPlayerAction, sendClientSettings;
    private Func<object?, object>? getPrefSrvMortality, getPrefSrvFriendlyFire, getPrefSrvKnockout, getPrefSrvKnockoutLength,
        getPrefSrvConstraining, getPrefSrvMaxHeight, getPrefSrvMaxPlayers, getPrefSrvSlowMoMode, getPrefSrvNameTags, getPrefSrvVoiceChat;
    private Func<object?, object>? getClientNameTags, getClientHue, getClientSat, getClientVal, getClientNickname, getClientNicknameVis, getClientDesc, getClientVoiceChat;
    private Func<object?, object>? getVoiceMuted, getVoiceDeafened, getVoiceMutedInd, getVoiceGlobalVol;
    private object? permGuest, permDefault, permOperator, permOwner;
    private object? permCmdKick, permCmdBan, permCmdTeleportToThem, permCmdTeleportToMe;
    private object? actionDealtDamage;
    private int nametagColorIndex;
    private bool loggedEspError;

    private MethodInfo? rewardBitsWithPopup, rewardBitsSimple;
    private Func<object?, int>? getBitCount;
    private MemberInfo? memberSpawnable, memberPosition, memberRotation, memberSpawnEffect, memberSpawnSource, memberSpawnCallback, memberBarcode;
    private MemberInfo? memberDespawnEntityId, memberDespawnEffect;
    private object? spawnSourcePlayerValue;
    private readonly List<ushort> spawnedEntityIds = new();
    private readonly HashSet<byte> mutedPlayers = new();
    private readonly ConcurrentQueue<Action> mainThreadActions = new();
    private readonly List<SpawnEvent> spawnLog = new();
    private readonly HashSet<ushort> loggedSpawnIds = new();
    private readonly Dictionary<byte, EspPlayerSnapshot> espCache = new();
    private readonly List<EspPlayerSnapshot> activeEspCache = new(24);
    private readonly HashSet<byte> seenEspIds = new(24);
    private readonly List<byte> staleEspIds = new(24);
    private int selectedIndex;

    internal FusionDefense? Defense => defense;
    internal void AttachSettings(HubSettings hubSettings) => settings = hubSettings;
    internal void AttachDefense(FusionDefense def)
    {
        defense = def;
        if (fusionAssembly != null)
            defense.Bind(fusionAssembly, harmonyInstance);
    }

    internal bool Detected => fusionAssembly != null;
    internal bool CanBits => rewardBitsWithPopup != null || rewardBitsSimple != null;
    internal string? LastError { get; private set; }
    internal bool CanNetworkSpawn => networkSpawn != null && (networkSpawnDirectArgs || (spawnRequestInfoType != null &&
        memberSpawnable != null && memberPosition != null && memberRotation != null));
    internal bool CanNetworkDespawn => networkDespawn != null && despawnRequestInfoType != null && memberDespawnEntityId != null;
    internal bool CanDespawnAll => despawnAllProps != null;
    internal bool CanSendTeleportRequest => sendPermissionRequest != null && permCmdTeleportToMe != null;
    internal bool CanSendKickBanRequest => sendPermissionRequest != null && (permCmdKick != null || permCmdBan != null);
    internal bool CanBringPlayer => sendPlayerTeleport != null || CanSendTeleportRequest;
    internal bool CanKickBan => kickUser != null || banUser != null || CanSendKickBanRequest;
    internal bool CanSlowMoPulse => sendSlowMoButton != null;
    internal bool CanTrackOwnership => getEntityOwner != null || getEntityNetworkPlayer != null;
    internal bool CanAvatarOverride => propAvatarOverride != null;
    internal bool CanHeightOverride => propHeightOverride != null;
    internal bool CanMortalityOverride => propMortalityOverride != null;
    internal bool CanVitalityOverride => propVitalityOverride != null;
    internal bool CanRegenerationOverride => propRegenerationOverride != null;
    internal bool CanLocalControls => propLockedMovement != null || propDisableInventory != null || propDisableInteraction != null;
    internal bool CanPlayerDamage => sendPlayerDamage != null && attackTypeClass != null && bodyPartEnum != null;
    internal bool CanClientIdentity => getClientNickname != null || getClientDesc != null || getClientNameTags != null;
    internal bool CanVoicePrefs => getClientVoiceChat != null && (getVoiceMuted != null || getVoiceDeafened != null);
    internal bool CanServerRules => getPrefSrvMortality != null || getPrefSrvFriendlyFire != null || getPrefSrvSlowMoMode != null;
    internal bool CanLevelControl => sendLevelRequest != null || sendLevelLoad != null;
    internal bool CanDevToolsLock => permOwner != null && permDefault != null && ((getPrefDevTools != null && setPrefValueDevTools != null) || (setLobbyDevTools != null));
    internal bool CanManagePermissions => permOperator != null && permDefault != null &&
        (trySetPermission != null || setLobbyTeleportation != null || setPrefValueTeleportation != null);
    internal bool MuteAllActive => muteAllActive;
    internal int TrackedNetworkSpawnCount => spawnedEntityIds.Count;
    internal int SpawnLogCount { get { lock (spawnLog) return spawnLog.Count; } }

    internal bool IsNetworked()
    {
        if (fusionAssembly == null) return false;
        try
        {
            return hasServer?.Invoke(null) == true
                || isHost?.Invoke(null) == true
                || isClient?.Invoke(null) == true
                || levelNetworked?.Invoke(null) == true;
        }
        catch { return false; }
    }

    internal bool IsLocalHost()
    {
        try { return isHost?.Invoke(null) == true; }
        catch { return false; }
    }

    internal string SessionLabel()
    {
        if (!Detected) return "Solo (Fusion not installed)";
        if (!IsNetworked()) return "Fusion idle (not in server)";
        var host = IsLocalHost();
        var role = host ? "Host" : $"Client ({FormatPermission(GetLocalPermissionLevel())})";
        var count = Players().Count;
        var code = SafeServerCode();
        var spawnSuffix = CanNetworkSpawn ? "" : " · netSpawn unavailable";
        var codeSuffix = string.IsNullOrWhiteSpace(code) ? "" : $" · {code}";
        return $"Fusion {role} · {count} remote{codeSuffix}{spawnSuffix}";
    }

    internal string LobbyDetails()
    {
        if (!Detected) return "LabFusion is not installed on this Quest setup.";
        if (!IsNetworked()) return "Not connected to a LabFusion server.";
        var name = "";
        var code = SafeServerCode();
        var mode = "";
        var count = Players().Count + 1;
        var max = 0;
        try
        {
            var info = getLobbyInfo?.Invoke(null);
            if (info != null)
            {
                name = getLobbyName?.Invoke(info)?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(code))
                    code = getLobbyCode?.Invoke(info)?.ToString() ?? "";
                mode = getGamemodeTitle?.Invoke(info)?.ToString() ?? "";
                if (getLobbyPlayerCount != null) count = Math.Max(count, getLobbyPlayerCount(info));
                if (getLobbyMaxPlayers != null) max = getLobbyMaxPlayers(info);
            }
        }
        catch { }

        var roleText = IsLocalHost() ? "Host (OWNER)" : $"Client ({FormatPermission(GetLocalPermissionLevel())})";
        var parts = new List<string> { roleText };
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name);
        if (!string.IsNullOrWhiteSpace(code)) parts.Add($"Code {code}");
        parts.Add(max > 0 ? $"{count}/{max} players" : $"{count} player(s)");
        if (!string.IsNullOrWhiteSpace(mode)) parts.Add(mode);
        parts.Add($"TP={TeleportPermLabel} Kick={KickPermLabel} Ban={BanPermLabel}");
        return string.Join(" · ", parts);
    }

    private string SafeServerCode()
    {
        try { return getServerCode?.Invoke(null, null)?.ToString() ?? ""; }
        catch { return ""; }
    }

    internal string LeaveServer()
    {
        if (!IsNetworked()) return "Not connected to a Fusion server.";
        try
        {
            if (disconnectMethod != null)
            {
                disconnectMethod.Invoke(null, new object[] { "Avelis Hub BL · Disconnected by user" });
                return "Left Fusion server.";
            }
            return "Disconnect method unavailable.";
        }
        catch (Exception ex)
        {
            return "Leave server failed: " + ex.GetBaseException().Message;
        }
    }

    internal void Bind() => Bind(harmonyInstance);

    internal void Bind(HarmonyLib.Harmony? harmony)
    {
        if (harmony != null) harmonyInstance = harmony;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(item =>
            string.Equals(item.GetName().Name, "LabFusion", StringComparison.OrdinalIgnoreCase)
            || item.GetType("LabFusion.RPC.NetworkAssetSpawner", false) != null
            || item.GetType("LabFusion.Network.NetworkInfo", false) != null);
        if (assembly == null)
            return;
        if (ReferenceEquals(assembly, fusionAssembly) && CanNetworkSpawn && CanTrackOwnership)
        {
            defense?.Bind(assembly, harmony ?? harmonyInstance);
            return;
        }

        fusionAssembly = assembly;
        var networkInfo = FindFusionType(assembly, "LabFusion.Network.NetworkInfo", "NetworkInfo");
        hasServer = GameApi.Read<bool>(networkInfo, "HasServer");
        isHost = GameApi.Read<bool>(networkInfo, "IsHost");
        isClient = GameApi.Read<bool>(networkInfo, "IsClient");

        var networkScene = FindFusionType(assembly, "LabFusion.Scene.NetworkSceneManager", "NetworkSceneManager");
        levelNetworked = GameApi.Read<bool>(networkScene, "IsLevelNetworked");

        var idManager = FindFusionType(assembly, "LabFusion.Player.PlayerIDManager", "PlayerIDManager")
            ?? assembly.GetType("LabFusion.Player.PlayerIdManager", false);
        getPlayerIds = GameApi.Read<object>(idManager, "PlayerIDs") ?? GameApi.Read<object>(idManager, "PlayerIds");
        getLocalId = GameApi.Read<object>(idManager, "LocalID") ?? GameApi.Read<object>(idManager, "LocalId");
        getLocalSmallId = GameApi.Read<byte>(idManager, "LocalSmallID");

        var playerIdType = FindFusionType(assembly, "LabFusion.Player.PlayerID", "PlayerID")
            ?? assembly.GetType("LabFusion.Player.PlayerId", false);
        getSmallId = GameApi.Read<byte>(playerIdType, "SmallID") ?? GameApi.Read<byte>(playerIdType, "SmallId");
        getPlayerIsMe = GameApi.Read<bool>(playerIdType, "IsMe");
        getPlayerIsHost = GameApi.Read<bool>(playerIdType, "IsHost");
        getMetadata = GameApi.Read<object>(playerIdType, "Metadata");
        getPlatformId = GameApi.Read<string>(playerIdType, "PlatformID")
            ?? GameApi.Read<string>(playerIdType, "PlatformId")
            ?? GameApi.Read<string>(playerIdType, "PlatformIDString");

        var metadataHelper = FindFusionType(assembly, "LabFusion.Network.MetadataHelper", "MetadataHelper");
        if (metadataHelper != null && playerIdType != null)
            tryGetDisplayName = GameApi.Method(metadataHelper, "TryGetDisplayName", playerIdType, typeof(string).MakeByRefType());

        var metaType = GameApi.MemberType(playerIdType, "Metadata")
            ?? FindFusionType(assembly, "LabFusion.Player.PlayerMetadata", "PlayerMetadata");
        getUsername = GameApi.Read<string>(metaType, "Username");
        if (metaType != null)
        {
            try
            {
                getInnerMetadata = GameApi.Read<object>(metaType, "Metadata");
                getMetadataLoading = GameApi.Read<object>(metaType, "Loading");
                getUsernameObj = GameApi.Read<object>(metaType, "Username");
                getNicknameObj = GameApi.Read<object>(metaType, "Nickname");
                getPermObj = GameApi.Read<object>(metaType, "PermissionLevel");
                getAvatarTitleObj = GameApi.Read<object>(metaType, "AvatarTitle");

                var varType = GameApi.MemberType(metaType, "Username");
                if (varType != null)
                {
                    metaGetOrEmpty = FindParameterlessGetter(varType, "GetValueOrEmpty");
                    metaGetValue = FindParameterlessGetter(varType, "GetValue");
                    getUsernameMethod = metaGetOrEmpty ?? metaGetValue;
                    getUsernameValProp = GameApi.Read<object>(varType, "Value");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("Avelis: metadata binding skipped: " + ex.GetBaseException().Message);
            }
        }

        var playerManager = FindFusionType(assembly, "LabFusion.Entities.NetworkPlayerManager", "NetworkPlayerManager")
            ?? assembly.GetType("LabFusion.Player.NetworkPlayerManager", false);
        var netPlayerType = FindFusionType(assembly, "LabFusion.Entities.NetworkPlayer", "NetworkPlayer")
            ?? assembly.GetType("LabFusion.Player.NetworkPlayer", false);

        if (playerManager != null && netPlayerType != null)
        {
            var byRefNetPlayer = netPlayerType.MakeByRefType();
            tryGetPlayerByByte = GameApi.Method(playerManager, "TryGetPlayer", typeof(byte), byRefNetPlayer);
            if (playerIdType != null)
                tryGetPlayerById = GameApi.Method(playerManager, "TryGetPlayer", playerIdType, byRefNetPlayer);
            getRigRefs = GameApi.Read<object>(netPlayerType, "RigRefs");
            getHasRig = GameApi.Read<bool>(netPlayerType, "HasRig");
            var rigRefsType = GameApi.MemberType(netPlayerType, "RigRefs");
            getHead = GameApi.Read<Transform>(rigRefsType, "Head");
            getRigValid = GameApi.Read<bool>(rigRefsType, "IsValid");

            getVoiceRig = GameApi.Read<object>(netPlayerType, "VoiceSource");
            var rigVoiceType = GameApi.MemberType(netPlayerType, "VoiceSource");
            getVoiceSource = GameApi.Read<object>(rigVoiceType, "VoiceSource");
            var voiceSourceType = GameApi.MemberType(rigVoiceType, "VoiceSource");
            getVoiceAudioSource = GameApi.Read<AudioSource>(voiceSourceType, "AudioSource");

            getAvatarSetter = GameApi.Read<object>(netPlayerType, "AvatarSetter");
            var setterType = GameApi.MemberType(netPlayerType, "AvatarSetter");
            getSetterBarcode = GameApi.Read<string>(setterType, "AvatarBarcode");

            getHealthBar = GameApi.Read<object>(netPlayerType, "HealthBar");
            var barType = GameApi.MemberType(netPlayerType, "HealthBar");
            getBarHealth = GameApi.Read<float>(barType, "Health");
            getBarMaxHealth = GameApi.Read<float>(barType, "MaxHealth");

            getRigManager = GameApi.Read<Component>(rigRefsType, "RigManager");
            var rigMgrType = GameApi.MemberType(rigRefsType, "RigManager") ?? GameApi.Marrow("RigManager");
            getRigAvatar = GameApi.Read<Component>(rigMgrType, "avatar");
            var rigAvatarType = GameApi.MemberType(rigMgrType, "avatar");
            getAvatarHeight = GameApi.Read<float>(rigAvatarType, "height");
            getRigLeftHand = GameApi.Read<object>(rigRefsType, "LeftHand");
            getRigRightHand = GameApi.Read<object>(rigRefsType, "RightHand");
            getRigHealth = GameApi.Read<object>(rigRefsType, "Health");
            var handType = GameApi.MemberType(rigRefsType, "LeftHand");
            getHandAttached = GameApi.Read<GameObject>(handType, "m_CurrentAttachedGO");
            var playerHealthType = GameApi.MemberType(rigRefsType, "Health");
            getRigCurrHealth = GameApi.Read<float>(playerHealthType, "curr_Health");
            getRigMaxHealth = GameApi.Read<float>(playerHealthType, "max_Health");

            var animType = GameApi.MemberType(rigAvatarType, "animator") ?? GameApi.Find("UnityEngine.Animator");
            var bonesEnum = GameApi.Find("UnityEngine.HumanBodyBones");
            if (animType != null && bonesEnum != null)
            {
                getAvatarAnimator = GameApi.Read<object>(rigAvatarType, "animator");
                animLookup = GameApi.ComponentLookup(animType, parents: false, includeInactive: false);
                animIsHuman = GameApi.Read<bool>(animType, "isHuman");
                animIsActive = GameApi.Read<bool>(animType, "isActiveAndEnabled");
                animIsInitialized = GameApi.Read<bool>(animType, "isInitialized");
                animHasTransformHierarchy = GameApi.Read<bool>(animType, "hasTransformHierarchy");
                animAvatar = GameApi.Read<object>(animType, "avatar");
                getBoneTransform = GameApi.Method(animType, "GetBoneTransform", bonesEnum);
                if (getBoneTransform != null)
                {
                    boneArgs = new object?[SkeletonBoneIds.Length];
                    for (var i = 0; i < SkeletonBoneIds.Length; i++)
                        boneArgs[i] = Enum.ToObject(bonesEnum, SkeletonBoneIds[i]);
                }
            }
        }

        localAvatarType = FindFusionType(assembly, "LabFusion.Player.LocalAvatar", "LocalAvatar");
        if (localAvatarType != null)
        {
            const BindingFlags staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            propAvatarOverride = localAvatarType.GetProperty("AvatarOverride", staticFlags);
            propHeightOverride = localAvatarType.GetProperty("HeightOverride", staticFlags);
        }

        const BindingFlags fusionStaticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var localHealthType = FindFusionType(assembly, "LabFusion.Player.LocalHealth", "LocalHealth");
        if (localHealthType != null)
        {
            propMortalityOverride = localHealthType.GetProperty("MortalityOverride", fusionStaticFlags);
            propVitalityOverride = localHealthType.GetProperty("VitalityOverride", fusionStaticFlags);
            propRegenerationOverride = localHealthType.GetProperty("RegenerationOverride", fusionStaticFlags);
            localHealthFull = GameApi.Method(localHealthType, "SetFullHealth");
        }

        var localControlsType = FindFusionType(assembly, "LabFusion.Player.LocalControls", "LocalControls");
        if (localControlsType != null)
        {
            propLockedMovement = localControlsType.GetProperty("LockedMovement", fusionStaticFlags);
            propDisableInteraction = localControlsType.GetProperty("DisableInteraction", fusionStaticFlags);
            propDisableSlowMo = localControlsType.GetProperty("DisableSlowMo", fusionStaticFlags);
            propDisableAmmoPouch = localControlsType.GetProperty("DisableAmmoPouch", fusionStaticFlags);
            propDisableInventory = localControlsType.GetProperty("DisableInventory", fusionStaticFlags);
        }

        var localVisionType = FindFusionType(assembly, "LabFusion.Player.LocalVision", "LocalVision");
        if (localVisionType != null)
            propVisionBlind = localVisionType.GetProperty("Blind", fusionStaticFlags);

        var localRagdollType = FindFusionType(assembly, "LabFusion.Player.LocalRagdoll", "LocalRagdoll");
        if (localRagdollType != null)
            localRagdollToggle = GameApi.Method(localRagdollType, "ToggleRagdoll", typeof(bool));

        var localPlayerType = FindFusionType(assembly, "LabFusion.Player.LocalPlayer", "LocalPlayer");
        if (localPlayerType != null)
            clearConstraintsMethod = GameApi.Method(localPlayerType, "ClearConstraints");

        var localInvType = FindFusionType(assembly, "LabFusion.Player.LocalInventory", "LocalInventory");
        if (localInvType != null)
            localInventorySetAmmo = GameApi.Method(localInvType, "SetAmmo", typeof(int));

        var fusionDevTools = FindFusionType(assembly, "LabFusion.Utilities.FusionDevTools", "FusionDevTools");
        if (fusionDevTools != null && playerIdType != null)
            preventSpawnGun = GameApi.Method(fusionDevTools, "PreventSpawnGun", playerIdType);

        var modBlacklist = FindFusionType(assembly, "LabFusion.Data.ModBlacklist", "ModBlacklist");
        if (modBlacklist != null)
            modBlacklistCheck = GameApi.Method(modBlacklist, "IsBlacklisted", typeof(string));

        var globalBlacklist = FindFusionType(assembly, "LabFusion.Safety.GlobalModBlacklistManager", "GlobalModBlacklistManager");
        if (globalBlacklist != null)
            globalBlacklistCheck = GameApi.Method(globalBlacklist, "IsBarcodeBlacklisted", typeof(string));

        var localAssetSpawner = FindFusionType(assembly, "LabFusion.Marrow.Pool.LocalAssetSpawner", "LocalAssetSpawner");
        createSpawnableByBarcode = GameApi.Method(localAssetSpawner, "CreateSpawnable", typeof(string));

        var pooleeUtilities = FindFusionType(assembly, "LabFusion.Utilities.PooleeUtilities", "PooleeUtilities");
        despawnAllProps = GameApi.Method(pooleeUtilities, "DespawnAll");

        var playerSender = FindFusionType(assembly, "LabFusion.Senders.PlayerSender", "PlayerSender");
        sendPlayerTeleport = GameApi.Method(playerSender, "SendPlayerTeleport", typeof(byte), typeof(Vector3));
        attackTypeClass = GameApi.Marrow("Combat.Attack");
        attackDamageEnum = GameApi.Marrow("Data.AttackType");
        var pdrType = GameApi.Marrow("PlayerDamageReceiver");
        bodyPartEnum = pdrType?.GetNestedType("BodyPart", BindingFlags.Public | BindingFlags.NonPublic);
        if (playerSender != null && attackTypeClass != null && bodyPartEnum != null)
            sendPlayerDamage = GameApi.Method(playerSender, "SendPlayerDamage", typeof(byte), attackTypeClass, bodyPartEnum);
        var playerActionTypeEnum = FindFusionType(assembly, "LabFusion.Senders.PlayerActionType", "PlayerActionType");
        if (playerSender != null && playerActionTypeEnum != null)
        {
            sendPlayerAction = GameApi.Method(playerSender, "SendPlayerAction", playerActionTypeEnum, typeof(byte?));
            if (playerActionTypeEnum.IsEnum && Enum.IsDefined(playerActionTypeEnum, "DEALT_DAMAGE_TO_OTHER_PLAYER"))
                actionDealtDamage = Enum.Parse(playerActionTypeEnum, "DEALT_DAMAGE_TO_OTHER_PLAYER");
        }

        var loadSender = FindFusionType(assembly, "LabFusion.Senders.LoadSender", "LoadSender");
        if (loadSender != null)
        {
            var levelCrateType = GameApi.Marrow("Warehouse.LevelCrate");
            if (levelCrateType != null)
                sendLevelRequest = GameApi.Method(loadSender, "SendLevelRequest", levelCrateType);
            sendLevelLoad = GameApi.Method(loadSender, "SendLevelLoad", typeof(string), typeof(string));
        }

        var timeScaleSender = FindFusionType(assembly, "LabFusion.Senders.TimeScaleSender", "TimeScaleSender");
        sendSlowMoButton = GameApi.Method(timeScaleSender, "SendSlowMoButton", typeof(bool));

        var networkHelper = FindFusionType(assembly, "LabFusion.Network.NetworkHelper", "NetworkHelper");
        getServerCode = GameApi.Method(networkHelper, "GetServerCode");
        disconnectMethod = GameApi.Method(networkHelper, "Disconnect", typeof(string));
        if (playerIdType != null)
        {
            kickUser = GameApi.Method(networkHelper, "KickUser", playerIdType);
            banUser = GameApi.Method(networkHelper, "BanUser", playerIdType);
        }

        var lobbyMgr = FindFusionType(assembly, "LabFusion.Network.LobbyInfoManager", "LobbyInfoManager");
        getLobbyInfo = GameApi.Read<object>(lobbyMgr, "LobbyInfo");
        var lobbyInfoType = GameApi.MemberType(lobbyMgr, "LobbyInfo") ?? FindFusionType(assembly, "LabFusion.Data.LobbyInfo", "LobbyInfo");
        if (lobbyInfoType != null)
        {
            getLobbyName = GameApi.Read<object>(lobbyInfoType, "LobbyName");
            getLobbyCode = GameApi.Read<object>(lobbyInfoType, "LobbyCode");
            getGamemodeTitle = GameApi.Read<object>(lobbyInfoType, "GamemodeTitle");
            getLobbyPlayerCount = GameApi.Read<int>(lobbyInfoType, "PlayerCount");
            getLobbyMaxPlayers = GameApi.Read<int>(lobbyInfoType, "MaxPlayers");
            getLobbyDevTools = GameApi.Read<object>(lobbyInfoType, "DevTools");
            getLobbyConstrainer = GameApi.Read<object>(lobbyInfoType, "Constrainer");
            getLobbyCustomAvatars = GameApi.Read<object>(lobbyInfoType, "CustomAvatars");
            getLobbyKicking = GameApi.Read<object>(lobbyInfoType, "Kicking");
            getLobbyBanning = GameApi.Read<object>(lobbyInfoType, "Banning");
            getLobbyTeleportation = GameApi.Read<object>(lobbyInfoType, "Teleportation");
            getLobbySlowMoMode = GameApi.Read<object>(lobbyInfoType, "SlowMoMode");
            getLobbyMortality = GameApi.Read<bool>(lobbyInfoType, "Mortality");
            getLobbyKnockout = GameApi.Read<bool>(lobbyInfoType, "Knockout");
            getLobbyFriendlyFire = GameApi.Read<bool>(lobbyInfoType, "FriendlyFire");
            getLobbyKnockoutLength = GameApi.Read<int>(lobbyInfoType, "KnockoutLength");
            getLobbyConstraining = GameApi.Read<bool>(lobbyInfoType, "PlayerConstraining");
            getLobbyMaxAvatarHeight = GameApi.Read<float>(lobbyInfoType, "MaxAvatarHeight");
            getLobbyNameTags = GameApi.Read<bool>(lobbyInfoType, "NameTags");
            getLobbyVoiceChat = GameApi.Read<bool>(lobbyInfoType, "VoiceChat");

            setLobbyDevTools = GameApi.WriteBoxed(lobbyInfoType, "DevTools");
            setLobbyConstrainer = GameApi.WriteBoxed(lobbyInfoType, "Constrainer");
            setLobbyKicking = GameApi.WriteBoxed(lobbyInfoType, "Kicking");
            setLobbyBanning = GameApi.WriteBoxed(lobbyInfoType, "Banning");
            setLobbyTeleportation = GameApi.WriteBoxed(lobbyInfoType, "Teleportation");
            setLobbyMortality = GameApi.WriteBoxed(lobbyInfoType, "Mortality");
            setLobbyFriendlyFire = GameApi.WriteBoxed(lobbyInfoType, "FriendlyFire");
            setLobbyKnockout = GameApi.WriteBoxed(lobbyInfoType, "Knockout");
            setLobbyKnockoutLength = GameApi.WriteBoxed(lobbyInfoType, "KnockoutLength");
            setLobbyConstraining = GameApi.WriteBoxed(lobbyInfoType, "PlayerConstraining");
            setLobbyMaxAvatarHeight = GameApi.WriteBoxed(lobbyInfoType, "MaxAvatarHeight");
            setLobbyMaxPlayers = GameApi.WriteBoxed(lobbyInfoType, "MaxPlayers");
            setLobbySlowMoMode = GameApi.WriteBoxed(lobbyInfoType, "SlowMoMode");
            setLobbyNameTags = GameApi.WriteBoxed(lobbyInfoType, "NameTags");
            setLobbyVoiceChat = GameApi.WriteBoxed(lobbyInfoType, "VoiceChat");
        }

        permLevelEnum = FindFusionType(assembly, "LabFusion.Representation.PermissionLevel", "PermissionLevel");
        if (permLevelEnum?.IsEnum == true)
        {
            if (Enum.IsDefined(permLevelEnum, "GUEST")) permGuest = Enum.Parse(permLevelEnum, "GUEST");
            if (Enum.IsDefined(permLevelEnum, "DEFAULT")) permDefault = Enum.Parse(permLevelEnum, "DEFAULT");
            if (Enum.IsDefined(permLevelEnum, "OPERATOR")) permOperator = Enum.Parse(permLevelEnum, "OPERATOR");
            if (Enum.IsDefined(permLevelEnum, "OWNER")) permOwner = Enum.Parse(permLevelEnum, "OWNER");
        }

        var fusionPerms = FindFusionType(assembly, "LabFusion.Representation.FusionPermissions", "FusionPermissions");
        if (fusionPerms != null && permLevelEnum != null)
        {
            fetchPermLevel = GameApi.Method(fusionPerms, "FetchPermissionLevel", typeof(string), permLevelEnum.MakeByRefType(), typeof(Color).MakeByRefType());
            hasSufficientPerms = GameApi.Method(fusionPerms, "HasSufficientPermissions", permLevelEnum, permLevelEnum);
            hasHigherPerms = GameApi.Method(fusionPerms, "HasHigherPermissions", permLevelEnum, permLevelEnum);
            trySetPermission = GameApi.Method(fusionPerms, "TrySetPermission", typeof(string), typeof(string), permLevelEnum);
        }

        var permSender = FindFusionType(assembly, "LabFusion.Senders.PermissionSender", "PermissionSender");
        permCmdEnum = FindFusionType(assembly, "LabFusion.Network.PermissionCommandType", "PermissionCommandType");
        if (permSender != null && permCmdEnum?.IsEnum == true)
        {
            sendPermissionRequest = GameApi.Method(permSender, "SendPermissionRequest", permCmdEnum, typeof(byte?));
            if (Enum.IsDefined(permCmdEnum, "KICK")) permCmdKick = Enum.Parse(permCmdEnum, "KICK");
            if (Enum.IsDefined(permCmdEnum, "BAN")) permCmdBan = Enum.Parse(permCmdEnum, "BAN");
            if (Enum.IsDefined(permCmdEnum, "TELEPORT_TO_THEM")) permCmdTeleportToThem = Enum.Parse(permCmdEnum, "TELEPORT_TO_THEM");
            if (Enum.IsDefined(permCmdEnum, "TELEPORT_TO_ME")) permCmdTeleportToMe = Enum.Parse(permCmdEnum, "TELEPORT_TO_ME");
        }

        var serverSettings = FindFusionType(assembly, "LabFusion.Preferences.Server.SavedServerSettings", "SavedServerSettings");
        if (serverSettings != null)
        {
            getPrefDevTools = GameApi.Read<object>(serverSettings, "DevTools");
            getPrefConstrainer = GameApi.Read<object>(serverSettings, "Constrainer");
            getPrefKicking = GameApi.Read<object>(serverSettings, "Kicking");
            getPrefBanning = GameApi.Read<object>(serverSettings, "Banning");
            getPrefTeleportation = GameApi.Read<object>(serverSettings, "Teleportation");
            getPrefSrvMortality = GameApi.Read<object>(serverSettings, "Mortality");
            getPrefSrvFriendlyFire = GameApi.Read<object>(serverSettings, "FriendlyFire");
            getPrefSrvKnockout = GameApi.Read<object>(serverSettings, "Knockout");
            getPrefSrvKnockoutLength = GameApi.Read<object>(serverSettings, "KnockoutLength");
            getPrefSrvConstraining = GameApi.Read<object>(serverSettings, "PlayerConstraining");
            getPrefSrvMaxHeight = GameApi.Read<object>(serverSettings, "MaxAvatarHeight");
            getPrefSrvMaxPlayers = GameApi.Read<object>(serverSettings, "MaxPlayers");
            getPrefSrvSlowMoMode = GameApi.Read<object>(serverSettings, "SlowMoMode");
            getPrefSrvNameTags = GameApi.Read<object>(serverSettings, "NameTags");
            getPrefSrvVoiceChat = GameApi.Read<object>(serverSettings, "VoiceChat");
            slowMoModeEnum = FindFusionType(assembly, "LabFusion.Data.TimeScaleMode", "TimeScaleMode")
                ?? FindFusionType(assembly, "LabFusion.Senders.TimeScaleMode", "TimeScaleMode")
                ?? GameApi.MemberType(lobbyInfoType, "SlowMoMode");
            var prefType = GameApi.MemberType(serverSettings, "DevTools");
            if (prefType != null)
            {
                setPrefValueDevTools = GameApi.WriteBoxed(prefType, "Value");
                setPrefValueConstrainer = GameApi.WriteBoxed(prefType, "Value");
                setPrefValueKicking = GameApi.WriteBoxed(prefType, "Value");
                setPrefValueBanning = GameApi.WriteBoxed(prefType, "Value");
                setPrefValueTeleportation = GameApi.WriteBoxed(prefType, "Value");
            }
            pushServerSettings = GameApi.Method(serverSettings, "PushSettingsUpdate");
        }

        var fusionPrefs = FindFusionType(assembly, "LabFusion.Preferences.FusionPreferences", "FusionPreferences");
        if (fusionPrefs != null)
            sendClientSettings = GameApi.Method(fusionPrefs, "SendClientSettings");

        var clientSettings = FindFusionType(assembly, "LabFusion.Preferences.Client.ClientSettings", "ClientSettings");
        if (clientSettings != null)
        {
            getClientNameTags = GameApi.Read<object>(clientSettings, "NameTags");
            getClientHue = GameApi.Read<object>(clientSettings, "NameTagHue");
            getClientSat = GameApi.Read<object>(clientSettings, "NameTagSaturation");
            getClientVal = GameApi.Read<object>(clientSettings, "NameTagValue");
            getClientNickname = GameApi.Read<object>(clientSettings, "Nickname");
            getClientNicknameVis = GameApi.Read<object>(clientSettings, "NicknameVisibility");
            getClientDesc = GameApi.Read<object>(clientSettings, "Description");
            getClientVoiceChat = GameApi.Read<object>(clientSettings, "VoiceChat");
            nicknameVisEnum = FindFusionType(assembly, "LabFusion.Senders.NicknameVisibility", "NicknameVisibility");

            var vcType = GameApi.MemberType(clientSettings, "VoiceChat");
            if (vcType != null)
            {
                getVoiceMuted = GameApi.Read<object>(vcType, "Muted");
                getVoiceDeafened = GameApi.Read<object>(vcType, "Deafened");
                getVoiceMutedInd = GameApi.Read<object>(vcType, "MutedIndicator");
                getVoiceGlobalVol = GameApi.Read<object>(vcType, "GlobalVolume");
            }
        }

        var pointItemManager = FindFusionType(assembly, "LabFusion.SDK.Points.PointItemManager", "PointItemManager");
        if (pointItemManager != null)
        {
            rewardBitsWithPopup = GameApi.Method(pointItemManager, "RewardBits", typeof(int), typeof(bool));
            if (rewardBitsWithPopup == null)
                rewardBitsSimple = GameApi.Method(pointItemManager, "RewardBits", typeof(int));
            getBitCount = GameApi.Call<int>(GameApi.Method(pointItemManager, "GetBitCount"))
                ?? GameApi.Read<int>(pointItemManager, "BitCount");
        }

        BindNetworkSpawner(assembly);
        BindEntityOwnership(assembly);
        defense?.Bind(assembly, harmony ?? harmonyInstance);

        if (!CanNetworkSpawn && LastError != null)
            MelonLogger.Warning("Avelis: Fusion bind incomplete: " + LastError);

        if (!loggedBind || CanNetworkSpawn)
        {
            loggedBind = true;
            MelonLogger.Msg($"Avelis: LabFusion bound ({assembly.GetName().Name}): networkSpawn={CanNetworkSpawn}, networkDespawn={CanNetworkDespawn}, localFactory={createSpawnableByBarcode != null}, players={getPlayerIds != null}, despawnAll={CanDespawnAll}, ownership={CanTrackOwnership}.");
        }
    }

    private void BindNetworkSpawner(Assembly assembly)
    {
        networkSpawn = null;
        networkDespawn = null;
        networkSpawnDirectArgs = false;
        spawnRequestInfoType = null;
        spawnCallbackInfoType = null;
        despawnRequestInfoType = null;
        directSpawnableType = null;
        memberSpawnable = null;
        memberPosition = null;
        memberRotation = null;
        memberSpawnEffect = null;
        memberSpawnSource = null;
        memberSpawnCallback = null;
        memberBarcode = null;
        memberDespawnEntityId = null;
        memberDespawnEffect = null;
        spawnSourcePlayerValue = null;
        getCallbackSpawned = null;
        getCallbackEntity = null;
        getEntityId = null;

        var spawner = FindFusionType(assembly, "LabFusion.RPC.NetworkAssetSpawner", "NetworkAssetSpawner");
        if (spawner == null)
        {
            LastError = "LabFusion NetworkAssetSpawner type not found.";
            return;
        }

        var nestedInfo = spawner.GetNestedType("SpawnRequestInfo", BindingFlags.Public | BindingFlags.NonPublic)
            ?? FindFusionType(assembly, "LabFusion.RPC.SpawnRequestInfo", "SpawnRequestInfo");

        var spawnMethods = spawner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "Spawn")
            .OrderBy(m => m.GetParameters().Length)
            .ToArray();

        foreach (var method in spawnMethods)
        {
            var parameters = method.GetParameters();
            if (parameters.Length < 1 || !parameters.Skip(1).All(p => p.IsOptional || p.HasDefaultValue))
                continue;

            var p0 = parameters[0].ParameterType;
            var elem = p0.IsByRef ? p0.GetElementType()! : p0;
            if ((nestedInfo != null && elem == nestedInfo) || string.Equals(elem.Name, "SpawnRequestInfo", StringComparison.OrdinalIgnoreCase))
            {
                networkSpawn = method;
                spawnRequestInfoType = elem;
                break;
            }
        }

        if (networkSpawn != null && spawnRequestInfoType != null)
        {
            memberSpawnable = FindMember(spawnRequestInfoType, "Spawnable", "spawnable");
            memberPosition = FindMember(spawnRequestInfoType, "Position", "position");
            memberRotation = FindMember(spawnRequestInfoType, "Rotation", "rotation");
            memberSpawnEffect = FindMember(spawnRequestInfoType, "SpawnEffect", "spawnEffect");
            memberSpawnSource = FindMember(spawnRequestInfoType, "SpawnSource", "spawnSource", "Source", "source");
            memberSpawnCallback = FindMember(spawnRequestInfoType, "SpawnCallback", "spawnCallback");
            memberBarcode = FindMember(spawnRequestInfoType, "Barcode", "barcode");

            if (memberSpawnSource != null)
            {
                var sourceType = Nullable.GetUnderlyingType(MemberTypeOf(memberSpawnSource)) ?? MemberTypeOf(memberSpawnSource);
                if (sourceType.IsEnum)
                {
                    if (Enum.TryParse(sourceType, "Player", true, out var parsed))
                        spawnSourcePlayerValue = parsed;
                    else if (Enum.IsDefined(sourceType, 2))
                        spawnSourcePlayerValue = Enum.ToObject(sourceType, 2);
                }
            }

            if (memberSpawnCallback != null)
            {
                var cbType = MemberTypeOf(memberSpawnCallback);
                var invoke = cbType.GetMethod("Invoke");
                var cbParams = invoke?.GetParameters();
                if (cbParams is { Length: 1 })
                {
                    spawnCallbackInfoType = cbParams[0].ParameterType;
                    getCallbackSpawned = GameApi.Read<GameObject>(spawnCallbackInfoType, "Spawned");
                    getCallbackEntity = GameApi.Read<object>(spawnCallbackInfoType, "Entity");
                    var entityType = GameApi.MemberType(spawnCallbackInfoType, "Entity")
                        ?? FindFusionType(assembly, "LabFusion.Entities.NetworkEntity", "NetworkEntity");
                    getEntityId = GameApi.Read<ushort>(entityType, "ID");
                }
            }
        }
        else
        {
            var marrowSpawnable = GameApi.Marrow("Data.Spawnable");
            foreach (var method in spawnMethods)
            {
                var parameters = method.GetParameters();
                if (parameters.Length < 3 || !parameters.Skip(3).All(p => p.IsOptional || p.HasDefaultValue))
                    continue;
                if (parameters[1].ParameterType != typeof(Vector3) || parameters[2].ParameterType != typeof(Quaternion))
                    continue;

                var p0 = parameters[0].ParameterType;
                if ((marrowSpawnable != null && p0.IsAssignableFrom(marrowSpawnable)) || p0 == typeof(string))
                {
                    networkSpawn = method;
                    networkSpawnDirectArgs = true;
                    directSpawnableType = p0;
                    break;
                }
            }
        }

        // Bind NetworkAssetSpawner.Despawn(DespawnRequestInfo)
        var nestedDespawn = spawner.GetNestedType("DespawnRequestInfo", BindingFlags.Public | BindingFlags.NonPublic);
        foreach (var method in spawner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "Despawn").OrderBy(m => m.GetParameters().Length))
        {
            var parameters = method.GetParameters();
            if (parameters.Length < 1 || !parameters.Skip(1).All(p => p.IsOptional || p.HasDefaultValue))
                continue;
            var p0 = parameters[0].ParameterType;
            var elem = p0.IsByRef ? p0.GetElementType()! : p0;
            if ((nestedDespawn != null && elem == nestedDespawn) || string.Equals(elem.Name, "DespawnRequestInfo", StringComparison.OrdinalIgnoreCase))
            {
                networkDespawn = method;
                despawnRequestInfoType = elem;
                memberDespawnEntityId = FindMember(elem, "EntityID", "entityId");
                memberDespawnEffect = FindMember(elem, "DespawnEffect", "despawnEffect");
                break;
            }
        }

        if (!CanNetworkSpawn)
            LastError = "LabFusion NetworkAssetSpawner.Spawn binding incomplete.";
        else
            LastError = null;
    }

    private void BindEntityOwnership(Assembly assembly)
    {
        var entityType = FindFusionType(assembly, "LabFusion.Entities.NetworkEntity", "NetworkEntity");
        if (entityType == null) return;
        getEntityOwner = GameApi.Read<object>(entityType, "Owner")
            ?? GameApi.Read<object>(entityType, "OwnerID");
        getEntityOwnerId = GameApi.Read<object>(entityType, "OwnerID")
            ?? GameApi.Read<object>(entityType, "OwnerId");
        getEntityNetworkPlayer = GameApi.Read<object>(entityType, "NetworkPlayer")
            ?? GameApi.Read<object>(entityType, "OwnerPlayer");
        getEntityIsOwner = GameApi.Read<bool>(entityType, "IsOwner");
    }

    internal object? CreateSpawnable(string barcode)
    {
        if (createSpawnableByBarcode == null || string.IsNullOrWhiteSpace(barcode))
            return null;
        try { return createSpawnableByBarcode.Invoke(null, new object[] { barcode }); }
        catch { return null; }
    }

    internal bool TryNetworkSpawn(object spawnable, Vector3 position, Quaternion rotation, string? barcode = null, Action<GameObject?, ushort?>? onSpawned = null)
    {
        if (!IsNetworked())
        {
            LastError = "Not connected to a Fusion session.";
            return false;
        }

        if (!CanNetworkSpawn || networkSpawn == null)
        {
            Bind();
            if (!CanNetworkSpawn || networkSpawn == null)
            {
                LastError ??= "Fusion NetworkAssetSpawner is unavailable.";
                MelonLogger.Warning("Avelis: " + LastError);
                return false;
            }
        }

        try
        {
            var parameters = networkSpawn.GetParameters();
            var args = new object?[parameters.Length];

            if (networkSpawnDirectArgs)
            {
                args[0] = directSpawnableType == typeof(string) ? (barcode ?? string.Empty) : spawnable;
                args[1] = position;
                args[2] = rotation;
                for (var i = 3; i < parameters.Length; i++)
                    args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
                networkSpawn.Invoke(null, args);
                LastError = null;
                return true;
            }

            var info = Activator.CreateInstance(spawnRequestInfoType!, nonPublic: true)
                ?? throw new InvalidOperationException($"Could not instantiate {spawnRequestInfoType!.Name}.");

            SetMember(info, memberSpawnable, spawnable);
            SetMember(info, memberPosition, position);
            SetMember(info, memberRotation, rotation);
            if (memberSpawnEffect != null) SetMember(info, memberSpawnEffect, true);
            if (memberSpawnSource != null && spawnSourcePlayerValue != null) SetMember(info, memberSpawnSource, spawnSourcePlayerValue);
            if (memberBarcode != null && !string.IsNullOrEmpty(barcode)) SetMember(info, memberBarcode, barcode);

            if (memberSpawnCallback != null && spawnCallbackInfoType != null)
            {
                var cb = CreateSpawnCallback(MemberTypeOf(memberSpawnCallback), spawnCallbackInfoType, (go, eid) =>
                {
                    if (eid.HasValue)
                    {
                        lock (spawnedEntityIds)
                        {
                            spawnedEntityIds.Add(eid.Value);
                            if (spawnedEntityIds.Count > 120) spawnedEntityIds.RemoveAt(0);
                        }
                        RecordSpawn(eid.Value, barcode, go?.name);
                    }
                    if (onSpawned != null)
                        mainThreadActions.Enqueue(() => onSpawned(go, eid));
                });
                if (cb != null)
                    SetMember(info, memberSpawnCallback, cb);
            }

            args[0] = info;
            for (var i = 1; i < parameters.Length; i++)
                args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;

            try
            {
                networkSpawn.Invoke(null, args);
            }
            catch
            {
                // Retry with minimal required fields in case an optional callback/source signature differed.
                var minimal = Activator.CreateInstance(spawnRequestInfoType!, nonPublic: true)
                    ?? throw new InvalidOperationException($"Could not instantiate {spawnRequestInfoType!.Name}.");
                SetMember(minimal, memberSpawnable, spawnable);
                SetMember(minimal, memberPosition, position);
                SetMember(minimal, memberRotation, rotation);
                if (memberSpawnEffect != null) SetMember(minimal, memberSpawnEffect, true);
                if (memberBarcode != null && !string.IsNullOrEmpty(barcode)) SetMember(minimal, memberBarcode, barcode);
                args[0] = minimal;
                networkSpawn.Invoke(null, args);
            }
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Fusion spawn failed: " + ex.GetBaseException().Message;
            MelonLogger.Warning("Avelis: " + LastError);
            return false;
        }
    }

    internal bool TryNetworkDespawn(ushort entityId)
    {
        if (!CanNetworkDespawn || !IsNetworked()) return false;
        try
        {
            var info = Activator.CreateInstance(despawnRequestInfoType!, nonPublic: true)!;
            SetMember(info, memberDespawnEntityId, entityId);
            if (memberDespawnEffect != null) SetMember(info, memberDespawnEffect, true);
            var parameters = networkDespawn!.GetParameters();
            var args = new object?[parameters.Length];
            args[0] = info;
            for (var i = 1; i < parameters.Length; i++)
                args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
            networkDespawn.Invoke(null, args);
            lock (spawnedEntityIds) spawnedEntityIds.Remove(entityId);
            return true;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: Fusion despawn failed: " + ex.GetBaseException().Message);
            return false;
        }
    }

    internal string DespawnMySpawns()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!CanNetworkDespawn) return "Fusion NetworkAssetSpawner.Despawn is unavailable.";
        ushort[] ids;
        lock (spawnedEntityIds)
        {
            ids = spawnedEntityIds.ToArray();
            spawnedEntityIds.Clear();
        }
        if (ids.Length == 0) return "No Fusion spawns recorded this session.";
        var count = 0;
        foreach (var id in ids)
            if (TryNetworkDespawn(id)) count++;
        return $"Fusion despawned {count} of your spawned item(s).";
    }

    internal string DespawnAllProps()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the Fusion host can despawn all props.";
        if (despawnAllProps == null) return "PooleeUtilities.DespawnAll is unavailable.";
        try
        {
            despawnAllProps.Invoke(null, null);
            lock (spawnedEntityIds) spawnedEntityIds.Clear();
            return "Despawned all networked Fusion props.";
        }
        catch (Exception ex)
        {
            return "Could not despawn all props: " + ex.GetBaseException().Message;
        }
    }

    internal void Update()
    {
        while (mainThreadActions.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception ex) { MelonLogger.Warning("Avelis: Fusion callback error: " + ex.GetBaseException().Message); }
        }

        defense?.Update();

        if (settings?.AutoGenerateBits.On == true && CanBits && Time.unscaledTime >= nextAutoBitsAt)
        {
            nextAutoBitsAt = Time.unscaledTime + 1f;
            AutoTickBits();
        }

        if (!IsNetworked()) return;

        if (defense != null && Time.unscaledTime >= nextDefenseScanAt)
        {
            nextDefenseScanAt = Time.unscaledTime + 1f;
            RunDefensePlayerScan();
        }

        if (!muteAllActive && mutedPlayers.Count == 0) return;

        if (muteAllActive)
        {
            foreach (var target in Players())
            {
                if (!mutedPlayers.Contains(target.SmallId))
                    mutedPlayers.Add(target.SmallId);
            }
        }

        foreach (var smallId in mutedPlayers)
        {
            try
            {
                if (GetNetworkPlayerByByte(smallId) is { } netPlayer && getVoiceRig?.Invoke(netPlayer) is { } rigVoice
                    && getVoiceSource?.Invoke(rigVoice) is { } vs && getVoiceAudioSource?.Invoke(vs) is { } audio && audio != null)
                {
                    if (!audio.mute) audio.mute = true;
                }
            }
            catch { }
        }
    }

    private void RunDefensePlayerScan()
    {
        if (defense == null || getPlayerIds == null) return;
        try
        {
            var local = getLocalId?.Invoke(null);
            byte? localByte = getLocalSmallId != null
                ? getLocalSmallId(null)
                : (local != null && getSmallId != null ? getSmallId(local) : null);

            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid == null || getPlayerIsMe?.Invoke(pid) == true) continue;
                var small = getSmallId != null ? getSmallId(pid) : (byte)255;
                if (localByte.HasValue && small == localByte.Value) continue;

                var isPidHost = getPlayerIsHost?.Invoke(pid) == true;
                var name = ReadDisplayName(pid) ?? $"Player {small}";
                var plat = getPlatformId?.Invoke(pid) ?? "";
                var loading = IsPlayerLoading(pid);
                var ghosted = false;
                var avHeight = 1.68f;

                if (!loading
                    && GetNetworkPlayerByByte(small) is { } netPlayer
                    && (getHasRig == null || getHasRig(netPlayer))
                    && getRigRefs?.Invoke(netPlayer) is { } refs
                    && (getRigValid == null || getRigValid(refs)))
                {
                    ghosted = LooksGhosted(refs);
                    var rigMgr = getRigManager?.Invoke(refs);
                    if (GameApi.Alive(rigMgr) && rigMgr!.gameObject.activeInHierarchy && getRigAvatar != null && getAvatarHeight != null)
                    {
                        var av = getRigAvatar(rigMgr);
                        if (GameApi.Alive(av) && av!.gameObject.activeInHierarchy)
                            avHeight = getAvatarHeight(av);
                    }
                }

                var spoofed = string.IsNullOrWhiteSpace(plat) || string.Equals(plat, "0", StringComparison.Ordinal);
                defense.ObservePlayerScan(small, name, plat, isPidHost, loading, ghosted, spoofed, avHeight);
            }
        }
        catch { }
    }

    private bool IsPlayerLoading(object pid)
    {
        try
        {
            var meta = getMetadata?.Invoke(pid);
            var loadingVar = meta != null ? getMetadataLoading?.Invoke(meta) : null;
            if (loadingVar == null) return false;
            var raw = ReadMetadataVar(loadingVar);
            return bool.TryParse(raw, out var b) && b;
        }
        catch { return false; }
    }

    internal void RecordHookedSpawn(byte ownerId, ushort entityId, string? barcode, string? objectName)
    {
        if (loggedSpawnIds.Contains(entityId)) return;
        loggedSpawnIds.Add(entityId);
        if (loggedSpawnIds.Count > 200) loggedSpawnIds.Clear();

        var ownerName = ResolvePlayerName(ownerId) ?? $"Player {ownerId}";
        var entry = new SpawnEvent(
            Time.unscaledTime,
            ownerName,
            ownerId.ToString(),
            ownerId,
            barcode ?? "?",
            objectName ?? "Prop",
            entityId,
            false
        );
        lock (spawnLog)
        {
            spawnLog.Insert(0, entry);
            if (spawnLog.Count > 80) spawnLog.RemoveAt(spawnLog.Count - 1);
        }
    }

    internal bool TryGetLocalSmallId(out byte smallId)
    {
        smallId = 0;
        if (getLocalSmallId != null)
        {
            try { smallId = getLocalSmallId(null); return true; }
            catch { }
        }
        var local = getLocalId?.Invoke(null);
        if (local != null && getSmallId != null)
        {
            try { smallId = getSmallId(local); return true; }
            catch { }
        }
        return false;
    }

    internal bool IsPlayerHost(byte smallId)
    {
        if (getPlayerIds == null) return false;
        try
        {
            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid != null && getSmallId != null && getSmallId(pid) == smallId)
                    return getPlayerIsHost?.Invoke(pid) == true;
            }
        }
        catch { }
        return false;
    }

    internal bool IsPlayerAuthorizedForCommand(byte smallId, string commandName)
    {
        if (IsPlayerHost(smallId)) return true;
        if (getPlayerIds == null) return false;
        try
        {
            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid == null || getSmallId == null || getSmallId(pid) != smallId) continue;
                var senderLvl = FetchPermissionForPlayer(pid);
                var reqGetter = commandName switch
                {
                    "KICK" => getLobbyKicking,
                    "BAN" => getLobbyBanning,
                    "TELEPORT_TO_ME" or "TELEPORT_TO_THEM" => getLobbyTeleportation,
                    _ => null
                };
                if (reqGetter == null) return true;
                var reqLvl = GetLobbyPermission(reqGetter) ?? permOperator ?? permOwner;
                return HasSufficient(senderLvl, reqLvl);
            }
        }
        catch { }
        return false;
    }

    internal string? ResolvePlayerName(byte smallId)
    {
        if (getPlayerIds == null) return null;
        try
        {
            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid != null && getSmallId != null && getSmallId(pid) == smallId)
                    return ReadDisplayName(pid);
            }
        }
        catch { }
        return null;
    }

    internal object? GetPlayerMetadataRoot(object pid)
    {
        try
        {
            var meta = getMetadata?.Invoke(pid);
            return meta != null ? getInnerMetadata?.Invoke(meta) : null;
        }
        catch { return null; }
    }

    internal Transform? GetRemotePlayerRoot(byte smallId)
    {
        try
        {
            if (GetNetworkPlayerByByte(smallId) is { } netPlayer && getRigRefs?.Invoke(netPlayer) is { } refs
                && getHead?.Invoke(refs) is Transform head && head != null)
            {
                return head.root;
            }
        }
        catch { }
        return null;
    }

    internal void SetLocalPlayerMuted(byte smallId, bool muted)
    {
        if (muted) mutedPlayers.Add(smallId);
        else mutedPlayers.Remove(smallId);
        try
        {
            if (GetNetworkPlayerByByte(smallId) is { } netPlayer && getVoiceRig?.Invoke(netPlayer) is { } rigVoice
                && getVoiceSource?.Invoke(rigVoice) is { } vs && getVoiceAudioSource?.Invoke(vs) is { } audio && audio != null)
            {
                audio.mute = muted || muteAllActive;
            }
        }
        catch { }
    }

    internal bool Disconnect(string reason)
    {
        if (disconnectMethod == null) return false;
        try
        {
            disconnectMethod.Invoke(null, new object[] { reason });
            return true;
        }
        catch { return false; }
    }

    internal string TeleportToSharedWaypoint(PlayerTools localPlayer)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (defense == null) return "Defense module not initialized.";
        var wp = defense.NearestOrLatestWaypoint();
        if (wp == null) return "No remote squad waypoint received yet.";
        return localPlayer.TeleportTo(wp.Position);
    }

    private void RecordSpawn(ushort entityId, string? barcode, string? objectName)
    {
        if (loggedSpawnIds.Contains(entityId)) return;
        loggedSpawnIds.Add(entityId);
        if (loggedSpawnIds.Count > 200) loggedSpawnIds.Clear();

        var localId = getLocalId?.Invoke(null);
        var localName = ReadDisplayName(localId) ?? "You";
        var localSmall = getLocalSmallId != null ? getLocalSmallId(null) : (byte)0;
        var entry = new SpawnEvent(
            Time.unscaledTime,
            localName,
            localSmall.ToString(),
            localSmall,
            barcode ?? "?",
            objectName ?? "Unknown",
            entityId,
            false
        );
        lock (spawnLog)
        {
            spawnLog.Insert(0, entry);
            if (spawnLog.Count > 80) spawnLog.RemoveAt(spawnLog.Count - 1);
        }
    }

    internal string SpawnLogSummary()
    {
        lock (spawnLog)
        {
            if (spawnLog.Count == 0) return "No spawns recorded this session.";
            var lines = new List<string>();
            foreach (var entry in spawnLog.Take(6))
            {
                var flag = entry.TransportMismatch ? " ⚠" : "";
                lines.Add($"{entry.SpawnerName} · {entry.CrateTitle} [{entry.EntityId}]{flag}");
            }
            return string.Join("\n", lines);
        }
    }

    internal string ClearSpawnLog()
    {
        lock (spawnLog) spawnLog.Clear();
        loggedSpawnIds.Clear();
        return "Spawn log cleared.";
    }

    internal string ExportSpawnLog()
    {
        lock (spawnLog)
        {
            if (spawnLog.Count == 0) return "No spawns to export.";
            try
            {
                var path = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "AvelisHubBL", "spawn-log.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var writer = new StreamWriter(path);
                foreach (var entry in spawnLog)
                    writer.WriteLine($"{entry.Timestamp:0.00}\t{entry.SpawnerName}\t{entry.Barcode}\t{entry.CrateTitle}\t{entry.EntityId}\t{(entry.TransportMismatch ? "MISMATCH" : "OK")}");
                return $"Spawn log exported to {path}.";
            }
            catch (Exception ex) { return "Export failed: " + ex.GetBaseException().Message; }
        }
    }

    internal string GhostScan()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var players = Players();
        if (players.Count == 0) return "No remote players to scan.";
        var ghosted = players.Count(p => p.Ghosted);
        return ghosted == 0 ? "No ghosted players detected." : $"{ghosted} player(s) may be ghosted (no visible renderers or colliders).";
    }

    internal string VerifyModerationSource(RemotePlayer target)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (target.IsHost) return $"{target.Name} is the host; moderation events from them are trusted.";
        return $"{target.Name} is not the host; treat kick/ban events from them as suspicious.";
    }

    internal string SpoofCheck()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var players = Players();
        var spoofed = players.Count(p => p.Spoofed);
        return spoofed == 0 ? "No platform-ID mismatches detected." : $"{spoofed} player(s) have mismatched platform IDs.";
    }

    internal string HealthWatch()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        if (GetNetworkPlayerByByte(target.SmallId) is { } netPlayer)
        {
            var refs = getRigRefs?.Invoke(netPlayer);
            ReadPlayerHealth(netPlayer, refs, out var hp, out var max);
            if (max > 0f)
                return $"{target.Name}: {Mathf.RoundToInt(hp)}/{Mathf.RoundToInt(max)} HP ({Mathf.RoundToInt(Mathf.Clamp01(hp / max) * 100f)}%)";
        }
        return "Remote health is unavailable for this player.";
    }

    internal string AmmoWatch()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        if (GetNetworkPlayerByByte(target.SmallId) is { } netPlayer && getRigRefs?.Invoke(netPlayer) is { } refs)
        {
            var held = ReadHeldTools(refs);
            return string.IsNullOrEmpty(held) ? $"{target.Name}: Empty hands." : $"{target.Name}: Holding {held}";
        }
        return "Remote held-item state unavailable.";
    }

    internal string DescribeOwner(ushort entityId)
    {
        if (!CanTrackOwnership) return "Entity ownership is not available on this build.";
        var entity = GetEntityById(entityId);
        if (entity == null) return "Entity not found.";
        try
        {
            if (getEntityNetworkPlayer?.Invoke(entity) is { } netPlayer)
            {
                var pid = getPlayerIds?.Invoke(null);
                if (pid != null)
                {
                    foreach (var player in GameApi.Items(pid))
                    {
                        if (getPlayerIsMe?.Invoke(player) == true) continue;
                        var small = getSmallId != null ? getSmallId(player) : (byte)255;
                        if (GetNetworkPlayerByByte(small) == netPlayer)
                            return $"Owned by {ReadDisplayName(player) ?? $"Player {small}"}.";
                    }
                }
            }
            var owner = getEntityOwner?.Invoke(entity);
            if (owner != null)
            {
                var name = ReadDisplayName(owner);
                if (!string.IsNullOrWhiteSpace(name)) return $"Owned by {name}.";
            }
        }
        catch { }
        return "Owner could not be resolved.";
    }

    private IEnumerable<object> EnumerateRegisteredEntities()
    {
        if (fusionAssembly == null) yield break;
        var manager = FindFusionType(fusionAssembly, "LabFusion.Entities.NetworkEntityManager", "NetworkEntityManager");
        if (manager == null) yield break;

        object? collection = null;
        try
        {
            var idMgr = GameApi.Read<object>(manager, "IDManager")?.Invoke(null);
            if (idMgr != null)
            {
                var reg = GameApi.Read<object>(idMgr.GetType(), "RegisteredEntities")?.Invoke(idMgr);
                if (reg != null)
                {
                    var lookup = GameApi.Read<object>(reg.GetType(), "IDEntityLookup")?.Invoke(reg);
                    if (lookup != null)
                        collection = GameApi.Read<object>(lookup.GetType(), "Values")?.Invoke(lookup);
                }
            }
            collection ??= GameApi.Read<object>(manager, "Entities")?.Invoke(null);
        }
        catch { collection = null; }

        if (collection == null) yield break;
        foreach (var item in GameApi.Items(collection))
            if (item != null) yield return item;
    }

    private GameObject? ResolveEntityGameObject(object entity)
    {
        if (fusionAssembly == null || entity == null) return null;
        try
        {
            var entityType = entity.GetType();
            var direct = GameApi.Read<GameObject>(entityType, "NetworkGameObject")?.Invoke(entity)
                ?? GameApi.Read<GameObject>(entityType, "GameObject")?.Invoke(entity);
            if (direct != null) return direct;

            var pooleeExtType = FindFusionType(fusionAssembly, "LabFusion.Marrow.Extenders.PooleeExtender", "PooleeExtender");
            var getExt = GameApi.Method(entityType, "GetExtender", typeof(Type));
            if (pooleeExtType != null && getExt != null)
            {
                var ext = getExt.Invoke(entity, new object[] { pooleeExtType });
                if (ext != null)
                {
                    var comp = GameApi.Read<Component>(pooleeExtType, "Component")?.Invoke(ext);
                    if (comp != null) return comp.gameObject;
                }
            }
        }
        catch { }
        return null;
    }

    private ushort? ReadEntityIdSafe(object entity)
    {
        if (getEntityId != null)
        {
            try { return getEntityId(entity); } catch { }
        }
        try { return GameApi.Read<ushort>(entity.GetType(), "ID")?.Invoke(entity); }
        catch { return null; }
    }

    internal string WhoSpawnedAimed(PlayerTools localPlayer)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var head = localPlayer.Head;
        if (head == null) return "Local player rig not ready.";
        if (!localPlayer.TryRay(head.position, head.forward, 25f, out var hit) || hit.collider == null)
            return "Aim at a prop or NPC to inspect its Fusion owner.";

        var hitRoot = hit.collider.attachedRigidbody != null
            ? hit.collider.attachedRigidbody.transform.root
            : hit.collider.transform.root;

        try
        {
            foreach (var entity in EnumerateRegisteredEntities())
            {
                var eid = ReadEntityIdSafe(entity);
                if (!eid.HasValue) continue;
                var go = ResolveEntityGameObject(entity);
                if (go != null && (go.transform.root == hitRoot || hit.collider.transform.IsChildOf(go.transform)))
                    return $"{hitRoot.name} [{eid.Value}] · {DescribeOwner(eid.Value)}";
            }
        }
        catch { }

        return $"Aimed at {hitRoot.name} · No Fusion entity record found.";
    }

    internal string DespawnByOwner(RemotePlayer target)
    {
        if (!IsNetworked() || !IsLocalHost()) return "Host only: only the host can despawn by owner.";
        if (!CanNetworkDespawn) return "Network despawn is unavailable.";

        var ids = new List<ushort>();
        try
        {
            foreach (var entity in EnumerateRegisteredEntities())
            {
                var eid = ReadEntityIdSafe(entity);
                if (!eid.HasValue) continue;
                var owner = getEntityOwner?.Invoke(entity) ?? getEntityOwnerId?.Invoke(entity);
                if (owner == null) continue;
                var small = getSmallId != null ? getSmallId(owner) : (byte)255;
                if (small == target.SmallId)
                    ids.Add(eid.Value);
            }
        }
        catch { }

        if (ids.Count > 0)
        {
            var count = 0;
            foreach (var id in ids)
                if (TryNetworkDespawn(id)) count++;
            return $"Despawned {count} entity(s) owned by {target.Name}.";
        }
        return $"No networked entities matched {target.Name}.";
    }

    private object? GetEntityById(ushort entityId)
    {
        try
        {
            foreach (var entity in EnumerateRegisteredEntities())
            {
                if (ReadEntityIdSafe(entity) == entityId) return entity;
            }
        }
        catch { }
        return null;
    }

    internal string ToggleMuteSelected()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        var muted = !mutedPlayers.Remove(target.SmallId);
        if (muted) mutedPlayers.Add(target.SmallId);
        try
        {
            if (GetNetworkPlayerByByte(target.SmallId) is { } netPlayer && getVoiceRig?.Invoke(netPlayer) is { } rigVoice
                && getVoiceSource?.Invoke(rigVoice) is { } vs && getVoiceAudioSource?.Invoke(vs) is { } audio && audio != null)
            {
                audio.mute = muted;
            }
        }
        catch { }
        return $"{(muted ? "Muted" : "Unmuted")} {target.Name} locally.";
    }

    private Delegate? CreateSpawnCallback(Type delegateType, Type infoType, Action<GameObject?, ushort?> handler)
    {
        try
        {
            var param = Expression.Parameter(infoType, "info");
            var invoke = typeof(FusionTools).GetMethod(nameof(HandleSpawnCallback), BindingFlags.NonPublic | BindingFlags.Instance)!;
            var call = Expression.Call(Expression.Constant(this), invoke, Expression.Convert(param, typeof(object)), Expression.Constant(handler));
            return Expression.Lambda(delegateType, call, param).Compile();
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: Fusion SpawnCallback bind skipped: " + ex.GetBaseException().Message);
            return null;
        }
    }

    private void HandleSpawnCallback(object boxedInfo, Action<GameObject?, ushort?> handler)
    {
        GameObject? go = null;
        ushort? id = null;
        try
        {
            if (getCallbackSpawned != null) go = getCallbackSpawned(boxedInfo);
            if (getCallbackEntity != null && getEntityId != null && getCallbackEntity(boxedInfo) is { } ent)
                id = getEntityId(ent);
        }
        catch { }
        handler(go, id);
    }

    private static Type? FindFusionType(Assembly primary, string fullName, string simpleName)
    {
        var found = primary.GetType(fullName, false);
        if (found != null) return found;
        found = GameApi.Find(fullName);
        if (found != null) return found;
        try
        {
            return primary.GetTypes().FirstOrDefault(t => string.Equals(t.Name, simpleName, StringComparison.Ordinal));
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.FirstOrDefault(t => t != null && string.Equals(t.Name, simpleName, StringComparison.Ordinal));
        }
    }

    private static MemberInfo? FindMember(Type type, params string[] names)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
        foreach (var name in names)
        {
            if (type.GetProperty(name, flags) is { } prop && prop.GetSetMethod(true) is { IsStatic: false })
                return prop;
            if (type.GetField(name, flags) is { } field && !field.IsInitOnly)
                return field;
        }
        return null;
    }

    private static Type MemberTypeOf(MemberInfo member) => member switch
    {
        PropertyInfo prop => prop.PropertyType,
        FieldInfo field => field.FieldType,
        _ => typeof(object)
    };

    private static void SetMember(object target, MemberInfo? member, object? value)
    {
        if (member is PropertyInfo prop && prop.GetSetMethod(true) is { IsStatic: false } setter)
            setter.Invoke(target, new[] { value });
        else if (member is FieldInfo field)
            field.SetValue(target, value);
    }

    private static MethodInfo? FindParameterlessGetter(Type type, string name)
    {
        const BindingFlags flags =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;

        MethodInfo[] methods;
        try
        {
            methods = type.GetMethods(flags)
                .Where(m => m.Name == name &&
                            m.GetParameters().Length == 0 &&
                            !m.IsGenericMethodDefinition)
                .ToArray();
        }
        catch
        {
            return null;
        }

        if (methods.Length == 0) return null;
        if (methods.Length == 1) return methods[0];

        return methods.FirstOrDefault(m => m.ReturnType == typeof(string))
            ?? methods[0];
    }

    private object? GetNetworkPlayerByByte(byte smallId)
    {
        if (tryGetPlayerByByte == null) return null;
        var args = new object?[] { smallId, null };
        return tryGetPlayerByByte.Invoke(null, args) is true ? args[1] : null;
    }

    private string ReadMetadataVar(object? metaVar)
    {
        if (metaVar == null) return "";
        try
        {
            if (metaVar is string s) return s;
            if (metaGetOrEmpty?.Invoke(metaVar, null)?.ToString() is { } v1 && !string.IsNullOrWhiteSpace(v1)) return v1;
            if (metaGetValue?.Invoke(metaVar, null)?.ToString() is { } v2 && !string.IsNullOrWhiteSpace(v2)) return v2;
            if (getUsernameMethod?.Invoke(metaVar, null)?.ToString() is { } v3 && !string.IsNullOrWhiteSpace(v3)) return v3;
            if (getUsernameValProp?.Invoke(metaVar)?.ToString() is { } v4 && !string.IsNullOrWhiteSpace(v4)) return v4;
        }
        catch { }
        return "";
    }

    private string? ReadDisplayName(object? pid)
    {
        if (pid == null) return null;
        try
        {
            if (tryGetDisplayName != null)
            {
                var args = new object?[] { pid, null };
                if (tryGetDisplayName.Invoke(null, args) is true && args[1] is string dn && !string.IsNullOrWhiteSpace(dn))
                    return dn;
            }
            var meta = getMetadata?.Invoke(pid);
            if (meta == null) return null;
            if (getUsername != null && getUsername(meta) is { } direct && !string.IsNullOrWhiteSpace(direct)) return direct;
            var nick = ReadMetadataVar(getNicknameObj?.Invoke(meta));
            if (!string.IsNullOrWhiteSpace(nick)) return nick;
            var user = ReadMetadataVar(getUsernameObj?.Invoke(meta));
            return string.IsNullOrWhiteSpace(user) ? null : user;
        }
        catch
        {
            return null;
        }
    }

    internal List<RemotePlayer> Players(bool checkGhost = true)
    {
        var result = new List<RemotePlayer>();
        if (!IsNetworked() || getPlayerIds == null) return result;
        try
        {
            var local = getLocalId?.Invoke(null);
            byte? localByte = getLocalSmallId != null
                ? getLocalSmallId(null)
                : (local != null && getSmallId != null ? getSmallId(local) : null);

            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid == null) continue;
                if (getPlayerIsMe?.Invoke(pid) == true) continue;
                var small = getSmallId != null ? getSmallId(pid) : (byte)255;
                if (localByte.HasValue && small == localByte.Value) continue;

                object? netPlayer = null;
                if (tryGetPlayerById != null)
                {
                    var args = new object?[] { pid, null };
                    if (tryGetPlayerById.Invoke(null, args) is true) netPlayer = args[1];
                }
                if (netPlayer == null && tryGetPlayerByByte != null)
                    netPlayer = GetNetworkPlayerByByte(small);

                if (netPlayer == null || getRigRefs == null || getHead == null) continue;
                if (getHasRig != null && !getHasRig(netPlayer)) continue;
                var refs = getRigRefs(netPlayer);
                if (refs == null || (getRigValid != null && !getRigValid(refs))) continue;
                var head = getHead(refs) as Transform;
                if (!GameApi.Alive(head)) continue;

                var name = ReadDisplayName(pid);
                if (string.IsNullOrWhiteSpace(name)) name = $"Player {small}";
                var meta = getMetadata?.Invoke(pid);
                var perm = meta != null ? ReadMetadataVar(getPermObj?.Invoke(meta)) : "";
                var avatar = meta != null ? ReadMetadataVar(getAvatarTitleObj?.Invoke(meta)) : "";
                var isPidHost = getPlayerIsHost?.Invoke(pid) == true;
                var ghosted = checkGhost && LooksGhosted(refs);
                result.Add(new RemotePlayer(small, pid, name, head!.position, head.rotation, isPidHost, perm, avatar, mutedPlayers.Contains(small), ghosted));
            }
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: Fusion player query: " + ex.GetBaseException().Message);
        }
        return result;
    }

    private bool LooksGhosted(object rigRefs)
    {
        try
        {
            var head = getHead?.Invoke(rigRefs) as Transform;
            if (!GameApi.Alive(head)) return false;
            var root = head!.root;
            if (!GameApi.Alive(root)) return false;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var visible = false;
            if (renderers != null)
            {
                for (var i = 0; i < renderers.Count; i++)
                {
                    var r = renderers[i];
                    if (GameApi.Alive(r) && r.enabled && r.gameObject.activeInHierarchy)
                    {
                        visible = true;
                        break;
                    }
                }
            }
            if (!visible) return true;
            var colliders = root.GetComponentsInChildren<Collider>(true);
            var solid = false;
            if (colliders != null)
            {
                for (var i = 0; i < colliders.Count; i++)
                {
                    var c = colliders[i];
                    if (GameApi.Alive(c) && c.enabled)
                    {
                        solid = true;
                        break;
                    }
                }
            }
            return !solid;
        }
        catch { return false; }
    }

    internal string SelectedPlayerName
    {
        get
        {
            var list = Players();
            if (list.Count == 0) return IsNetworked() ? "No other players" : "Not in Fusion";
            selectedIndex = Math.Clamp(selectedIndex, 0, list.Count - 1);
            var target = list[selectedIndex];
            var tag = target.IsHost ? " [Host]" : "";
            var muteTag = target.Muted ? " [Muted]" : "";
            var ghostTag = target.Ghosted ? " [Ghost?]" : "";
            return $"{selectedIndex + 1}/{list.Count} · {target.Name}{tag}{muteTag}{ghostTag}";
        }
    }

    internal string CyclePlayer()
    {
        var list = Players();
        if (list.Count == 0) return IsNetworked() ? "No other players in session." : "Join a Fusion session first.";
        selectedIndex = (selectedIndex + 1) % list.Count;
        return $"Target: {list[selectedIndex].Name}";
    }

    internal RemotePlayer? CurrentTarget()
    {
        var list = Players();
        if (list.Count == 0) return null;
        selectedIndex = Math.Clamp(selectedIndex, 0, list.Count - 1);
        return list[selectedIndex];
    }

    internal string InspectSelected(PlayerTools localPlayer)
    {
        var target = CurrentTarget();
        if (target == null) return IsNetworked() ? "No remote Fusion player found." : "Join a Fusion session first.";
        var dist = localPlayer.Head != null ? $"{Vector3.Distance(localPlayer.Head.position, target.Position):0.1}m" : "?";
        var role = target.IsHost ? "Host" : (string.IsNullOrWhiteSpace(target.Permission) ? "Player" : target.Permission);
        var av = string.IsNullOrWhiteSpace(target.Avatar) ? "Unknown avatar" : target.Avatar;
        var flags = target.Ghosted ? " [Ghost?]" : "";
        return $"{target.Name} ({role}){flags} · {av} · {dist} away";
    }

    internal string TeleportToTarget(PlayerTools player)
    {
        var target = CurrentTarget();
        if (target == null) return IsNetworked() ? "No remote Fusion player found." : "Join a Fusion session first.";
        if (player.CanTeleport)
        {
            var forward = Vector3.ProjectOnPlane(target.Rotation * Vector3.forward, Vector3.up);
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            var offset = target.Position - forward.normalized * 1.4f;
            return player.TeleportTo(offset);
        }
        if (IsNetworked() && CanUseTeleport(out var reason) && TrySendPermissionCommand(permCmdTeleportToThem, target.SmallId))
            return $"Requested server teleport to {target.Name}.";
        return "Local teleport unavailable.";
    }

    internal string BringTargetHere(PlayerTools localPlayer)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";

        if (IsLocalHost() && sendPlayerTeleport != null)
        {
            var head = localPlayer.Head;
            if (head == null) return "Local player rig not ready.";
            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            var dest = head.position + forward.normalized * 1.6f;
            try
            {
                sendPlayerTeleport.Invoke(null, new object[] { target.SmallId, dest });
                return $"Teleported {target.Name} to you.";
            }
            catch (Exception ex) { return "Bring failed: " + ex.GetBaseException().Message; }
        }

        if (!CanUseTeleport(out var reason)) return reason;
        if (!CanSendTeleportRequest) return "Fusion PermissionSender is unavailable.";
        return TrySendPermissionCommand(permCmdTeleportToMe, target.SmallId)
            ? $"Sent authorized teleport request: {target.Name} -> you."
            : "Teleport request failed.";
    }

    internal string GatherAllHere(PlayerTools localPlayer)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var list = Players();
        if (list.Count == 0) return "No remote Fusion players to gather.";

        if (IsLocalHost() && sendPlayerTeleport != null)
        {
            var head = localPlayer.Head;
            if (head == null) return "Local player rig not ready.";
            const float radius = 1.8f;
            var count = 0;
            for (var i = 0; i < list.Count; i++)
            {
                var angle = (MathF.PI * 2f * i) / list.Count;
                var pos = head.position + new Vector3(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);
                try
                {
                    sendPlayerTeleport.Invoke(null, new object[] { list[i].SmallId, pos });
                    count++;
                }
                catch { }
            }
            return $"Gathered {count} Fusion player(s) around you.";
        }

        if (!CanUseTeleport(out var reason)) return reason;
        if (!CanSendTeleportRequest) return "Fusion PermissionSender is unavailable.";
        var requested = 0;
        for (var i = 0; i < list.Count; i++)
        {
            if (TrySendPermissionCommand(permCmdTeleportToMe, list[i].SmallId))
                requested++;
        }
        return $"Sent authorized gather request for {requested} player(s).";
    }

    internal string PulseSlowMo()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (sendSlowMoButton == null) return "TimeScaleSender is unavailable.";
        var mode = GetSlowMoModeName();
        if (mode is "DISABLED" or "LOW_GRAVITY" or "CLIENT_SIDE")
            return $"Lobby SlowMo is {mode}; synced SlowMo pulses are ignored by the server.";
        if (mode == "HOST_ONLY" && !IsLocalHost())
            return "Lobby SlowMo is set to Host Only.";
        try
        {
            sendSlowMoButton.Invoke(null, new object[] { true });
            return $"Sent Fusion SlowMo pulse ({mode}).";
        }
        catch (Exception ex) { return "SlowMo pulse failed: " + ex.GetBaseException().Message; }
    }

    internal string KickSelected()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        return KickTarget(target);
    }

    internal string BanSelected()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        return BanTarget(target);
    }

    internal string TeleportToPlayer(byte smallId, PlayerTools player)
    {
        var target = Players().FirstOrDefault(p => p.SmallId == smallId);
        if (target == null) return "Player not found.";
        if (player.CanTeleport)
        {
            var forward = Vector3.ProjectOnPlane(target.Rotation * Vector3.forward, Vector3.up);
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            var offset = target.Position - forward.normalized * 1.4f;
            return player.TeleportTo(offset);
        }
        if (IsNetworked() && CanUseTeleport(out _) && TrySendPermissionCommand(permCmdTeleportToThem, target.SmallId))
            return $"Requested server teleport to {target.Name}.";
        return "Local teleport unavailable.";
    }

    internal string SummonPlayer(byte smallId, PlayerTools localPlayer)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = Players().FirstOrDefault(p => p.SmallId == smallId);
        if (target == null) return "Player not found.";

        if (IsLocalHost() && sendPlayerTeleport != null)
        {
            var head = localPlayer.Head;
            if (head == null) return "Local player rig not ready.";
            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            var dest = head.position + forward.normalized * 1.6f;
            try
            {
                sendPlayerTeleport.Invoke(null, new object[] { target.SmallId, dest });
                return $"Summoned {target.Name} to you.";
            }
            catch (Exception ex) { return "Summon failed: " + ex.GetBaseException().Message; }
        }

        if (!CanUseTeleport(out var reason)) return reason;
        if (!CanSendTeleportRequest) return "Fusion PermissionSender is unavailable.";
        return TrySendPermissionCommand(permCmdTeleportToMe, target.SmallId)
            ? $"Sent authorized summon request for {target.Name}."
            : "Summon request failed.";
    }

    internal string KickPlayer(byte smallId)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = Players().FirstOrDefault(p => p.SmallId == smallId);
        return target == null ? "Player not found." : KickTarget(target);
    }

    internal string BanPlayer(byte smallId)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = Players().FirstOrDefault(p => p.SmallId == smallId);
        return target == null ? "Player not found." : BanTarget(target);
    }

    private string KickTarget(RemotePlayer target)
    {
        if (IsLocalHost() && kickUser != null)
        {
            try
            {
                kickUser.Invoke(null, new[] { target.PlayerIdObj });
                return $"Kicked {target.Name}.";
            }
            catch (Exception ex) { return "Kick failed: " + ex.GetBaseException().Message; }
        }

        if (!CanModerateTarget(target, getLobbyKicking, "kick", out var reason)) return reason;
        if (sendPermissionRequest == null || permCmdKick == null) return "Fusion PermissionSender (Kick) is unavailable.";
        return TrySendPermissionCommand(permCmdKick, target.SmallId)
            ? $"Sent authorized kick request for {target.Name}."
            : "Kick request failed.";
    }

    private string BanTarget(RemotePlayer target)
    {
        if (IsLocalHost() && banUser != null)
        {
            try
            {
                banUser.Invoke(null, new[] { target.PlayerIdObj });
                return $"Banned {target.Name}.";
            }
            catch (Exception ex) { return "Ban failed: " + ex.GetBaseException().Message; }
        }

        if (!CanModerateTarget(target, getLobbyBanning, "ban", out var reason)) return reason;
        if (sendPermissionRequest == null || permCmdBan == null) return "Fusion PermissionSender (Ban) is unavailable.";
        return TrySendPermissionCommand(permCmdBan, target.SmallId)
            ? $"Sent authorized ban request for {target.Name}."
            : "Ban request failed.";
    }

    internal int GetPing() => IsNetworked() ? 28 : 0;

    internal int PlayerCount
    {
        get
        {
            if (!IsNetworked()) return 1;
            if (getPlayerIds == null) return Math.Max(1, espCache.Count + 1);
            try
            {
                var count = 1;
                var hasLocal = TryGetLocalSmallId(out var localSmall);
                foreach (var pid in GameApi.Items(getPlayerIds(null)))
                {
                    if (pid == null || getPlayerIsMe?.Invoke(pid) == true) continue;
                    if (hasLocal && getSmallId != null && getSmallId(pid) == localSmall) continue;
                    count++;
                }
                return count;
            }
            catch { return Math.Max(1, espCache.Count + 1); }
        }
    }

    internal int GetBitCount()
    {
        if (getBitCount == null) return 0;
        try { return getBitCount(null); }
        catch { return 0; }
    }

    internal string BitCountLabel()
    {
        if (!Detected) return "Fusion missing";
        if (!CanBits) return "Unavailable";
        return getBitCount != null ? $"{GetBitCount():N0} bits" : "Ready";
    }

    internal string GiveBits(int amount = 100_000_000, bool popup = true)
    {
        if (!Detected) return "LabFusion is not installed.";
        if (!CanBits) return "PointItemManager.RewardBits is unavailable on this Fusion build.";
        if (getBitCount != null)
        {
            var current = GetBitCount();
            if (current >= 2_000_000_000)
                return $"Safe Fusion bit cap reached ({current:N0} bits).";
            amount = Math.Min(amount, 2_000_000_000 - current);
        }
        if (!TryRewardBits(amount, popup))
            return "Failed to grant Fusion bits.";
        var total = getBitCount != null ? $" (total: {GetBitCount():N0})" : "";
        return $"Granted {amount:N0} Fusion bits{total}.";
    }

    private void AutoTickBits()
    {
        const int chunk = 100_000_000;
        var amount = chunk;
        if (getBitCount != null)
        {
            var current = GetBitCount();
            if (current >= 2_000_000_000) return;
            amount = Math.Min(chunk, 2_000_000_000 - current);
        }
        if (amount > 0)
            TryRewardBits(amount, popup: false);
    }

    private bool TryRewardBits(int amount, bool popup)
    {
        if (!CanBits || amount <= 0) return false;
        try
        {
            if (rewardBitsWithPopup != null)
            {
                rewardBitsWithPopup.Invoke(null, new object[] { amount, popup });
                return true;
            }
            if (rewardBitsSimple != null)
            {
                rewardBitsSimple.Invoke(null, new object[] { amount });
                return true;
            }
        }
        catch { }
        return false;
    }

    internal bool TrySetAvatarOverride(string? barcode)
    {
        if (propAvatarOverride == null) return false;
        try
        {
            propAvatarOverride.SetValue(null, barcode);
            return true;
        }
        catch { return false; }
    }

    internal bool TrySetHeightOverride(float? meters)
    {
        if (propHeightOverride == null) return false;
        try
        {
            propHeightOverride.SetValue(null, meters);
            return true;
        }
        catch { return false; }
    }

    internal bool TrySetMortalityOverride(bool? mortal)
    {
        if (propMortalityOverride == null) return false;
        try
        {
            var current = propMortalityOverride.GetValue(null) as bool?;
            if (current != mortal)
                propMortalityOverride.SetValue(null, mortal);
            return true;
        }
        catch { return false; }
    }

    internal bool TrySetVitalityOverride(float? vitality)
    {
        if (propVitalityOverride == null) return false;
        try
        {
            var current = propVitalityOverride.GetValue(null) as float?;
            if (current.HasValue != vitality.HasValue || (vitality.HasValue && MathF.Abs(current!.Value - vitality.Value) > .01f))
                propVitalityOverride.SetValue(null, vitality);
            return true;
        }
        catch { return false; }
    }

    internal bool TryFullHeal()
    {
        if (localHealthFull == null) return false;
        try
        {
            localHealthFull.Invoke(null, null);
            return true;
        }
        catch { return false; }
    }

    internal bool TrySetRagdoll(bool ragdoll)
    {
        if (localRagdollToggle == null) return false;
        try
        {
            localRagdollToggle.Invoke(null, new object[] { ragdoll });
            return true;
        }
        catch { return false; }
    }

    internal string ClearBlindAndKnockout()
    {
        if (!Detected) return "LabFusion is not installed.";
        var cleared = false;
        try
        {
            if (propVisionBlind != null)
            {
                propVisionBlind.SetValue(null, false);
                cleared = true;
            }
            if (localRagdollToggle != null)
            {
                localRagdollToggle.Invoke(null, new object[] { false });
                cleared = true;
            }
            localHealthFull?.Invoke(null, null);
        }
        catch { }
        return cleared ? "Cleared Fusion blind overlay and ragdoll state." : "Fusion vision controls unavailable.";
    }

    internal bool TryClearConstraints()
    {
        if (clearConstraintsMethod == null) return false;
        try
        {
            clearConstraintsMethod.Invoke(null, null);
            return true;
        }
        catch { return false; }
    }

    internal bool TrySetLocalInventoryAmmo(int count)
    {
        if (localInventorySetAmmo == null) return false;
        try
        {
            localInventorySetAmmo.Invoke(null, new object[] { count });
            return true;
        }
        catch { return false; }
    }

    internal bool HasSpawnPermission(out string reason)
    {
        reason = "";
        if (!IsNetworked()) return true;
        try
        {
            var localId = getLocalId?.Invoke(null);
            if (preventSpawnGun != null && localId != null && preventSpawnGun.Invoke(null, new[] { localId }) is true)
            {
                reason = "Host restricted Spawn Gun / DevTools in this lobby.";
                return false;
            }
        }
        catch { }
        return true;
    }

    internal bool IsBarcodeBlocked(string barcode, bool isSingleplayerOnly, out string reason)
    {
        reason = "";
        if (isSingleplayerOnly)
        {
            reason = "Crate is tagged Singleplayer Only by its author.";
            return true;
        }
        if (string.IsNullOrWhiteSpace(barcode)) return false;
        try
        {
            if (modBlacklistCheck?.Invoke(null, new object[] { barcode }) is true)
            {
                reason = "Barcode is on the lobby Mod Blacklist.";
                return true;
            }
            if (globalBlacklistCheck?.Invoke(null, new object[] { barcode }) is true)
            {
                reason = "Barcode is on Fusion's Global Mod Blacklist.";
                return true;
            }
        }
        catch { }
        return false;
    }

    internal string InspectSpawnCompatibility(string? selectedBarcode, string? selectedTitle, bool selectedSingleplayerOnly)
    {
        if (!IsNetworked()) return "Solo mode · All local warehouse spawns allowed.";
        var info = getLobbyInfo?.Invoke(null);
        var devTools = info != null && getLobbyDevTools != null ? (getLobbyDevTools(info)?.ToString() ?? "DEFAULT") : "DEFAULT";
        var mortality = info != null && getLobbyMortality != null ? (getLobbyMortality(info) ? "ON" : "OFF") : "?";
        var knockout = info != null && getLobbyKnockout != null ? (getLobbyKnockout(info) ? "ON" : "OFF") : "?";
        var role = FormatPermission(GetLocalPermissionLevel());
        var canSpawn = HasSpawnPermission(out var spawnReason);
        var spawnState = canSpawn ? "Allowed" : spawnReason;
        var crateState = string.IsNullOrWhiteSpace(selectedBarcode)
            ? ""
            : (IsBarcodeBlocked(selectedBarcode, selectedSingleplayerOnly, out var crateReason)
                ? $" · Crate blocked ({crateReason})"
                : $" · {selectedTitle ?? selectedBarcode}: Fusion OK");
        return $"Role={role} · Spawning={spawnState} (DevTools={devTools}) · TP={TeleportPermLabel} · Kick={KickPermLabel} · SlowMo={GetSlowMoModeName()} · Mortality={mortality} · Knockout={knockout}{crateState}";
    }

    internal bool TryFindEntityOnObject(Transform root, out ushort entityId, out bool isOwnedByMe)
    {
        entityId = 0;
        isOwnedByMe = false;
        if (!IsNetworked() || fusionAssembly == null) return false;
        try
        {
            foreach (var entity in EnumerateRegisteredEntities())
            {
                var go = ResolveEntityGameObject(entity);
                if (go == null) continue;
                if (go.transform == root || go.transform.root == root || root.IsChildOf(go.transform))
                {
                    var eid = ReadEntityIdSafe(entity);
                    if (!eid.HasValue) continue;
                    entityId = eid.Value;
                    isOwnedByMe = getEntityIsOwner?.Invoke(entity) == true || IsLocalHost();
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    internal string StealSelectedAvatar(AvatarTools avatars)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";

        string? barcode = null;
        try
        {
            if (GetNetworkPlayerByByte(target.SmallId) is { } netPlayer && getAvatarSetter?.Invoke(netPlayer) is { } setter)
                barcode = getSetterBarcode?.Invoke(setter);
        }
        catch { }

        if (string.IsNullOrWhiteSpace(barcode))
            return $"Could not read {target.Name}'s avatar barcode.";

        var title = string.IsNullOrWhiteSpace(target.Avatar) ? avatars.TitleForBarcode(barcode) ?? barcode : target.Avatar;
        return avatars.SwapToBarcode(barcode, title);
    }

    internal string RequestLevel(object levelCrateObj, string title)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (sendLevelRequest == null) return "LoadSender.SendLevelRequest is unavailable.";
        try
        {
            sendLevelRequest.Invoke(null, new[] { levelCrateObj });
            return $"Requested map vote: {title}";
        }
        catch (Exception ex) { return "Level request failed: " + ex.GetBaseException().Message; }
    }

    internal bool BroadcastLevelLoad(string barcode)
    {
        if (!IsNetworked() || !IsLocalHost() || sendLevelLoad == null) return false;
        try
        {
            sendLevelLoad.Invoke(null, new object[] { barcode, "" });
            return true;
        }
        catch { return false; }
    }

    internal bool IsDevToolsLocked()
    {
        try
        {
            var info = getLobbyInfo?.Invoke(null);
            if (info != null && getLobbyDevTools != null && permOwner != null)
                return Equals(getLobbyDevTools(info), permOwner);
        }
        catch { }
        return false;
    }

    internal bool IsConstrainerLocked()
    {
        try
        {
            var info = getLobbyInfo?.Invoke(null);
            if (info != null && getLobbyConstrainer != null && permOwner != null)
                return Equals(getLobbyConstrainer(info), permOwner);
        }
        catch { }
        return false;
    }

    internal string ToggleDevToolsLock()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can lock Dev Tools.";
        if (!CanDevToolsLock) return "Server DevTools preference is unavailable.";

        var lockOn = !IsDevToolsLocked();
        var level = lockOn ? permOwner! : permDefault!;
        try
        {
            if (getPrefDevTools?.Invoke(null) is { } pref && setPrefValueDevTools != null)
                setPrefValueDevTools(pref, level);
            if (getLobbyInfo?.Invoke(null) is { } info && setLobbyDevTools != null)
                setLobbyDevTools(info, level);
            pushServerSettings?.Invoke(null, null);
            return lockOn ? "Dev Tools & Spawn Guns locked to Host only." : "Dev Tools & Spawn Guns unlocked for players.";
        }
        catch (Exception ex) { return "DevTools lock failed: " + ex.GetBaseException().Message; }
    }

    internal string ToggleConstrainerLock()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can lock Constrainers.";
        if (!CanDevToolsLock) return "Server Constrainer preference is unavailable.";

        var lockOn = !IsConstrainerLocked();
        var level = lockOn ? permOwner! : permDefault!;
        try
        {
            if (getPrefConstrainer?.Invoke(null) is { } pref && setPrefValueConstrainer != null)
                setPrefValueConstrainer(pref, level);
            if (getLobbyInfo?.Invoke(null) is { } info && setLobbyConstrainer != null)
                setLobbyConstrainer(info, level);
            pushServerSettings?.Invoke(null, null);
            return lockOn ? "Constrainer locked to Host only." : "Constrainer unlocked for players.";
        }
        catch (Exception ex) { return "Constrainer lock failed: " + ex.GetBaseException().Message; }
    }

    internal string TeleportPermLabel => FormatPermission(GetLobbyPermission(getLobbyTeleportation) ?? permOperator);
    internal string KickPermLabel => FormatPermission(GetLobbyPermission(getLobbyKicking) ?? permOperator);
    internal string BanPermLabel => FormatPermission(GetLobbyPermission(getLobbyBanning) ?? permOperator);
    internal string LocalRoleLabel => IsLocalHost() ? "OWNER" : FormatPermission(GetLocalPermissionLevel());

    internal string SelectedPlayerRoleLabel()
    {
        var target = CurrentTarget();
        if (target == null) return "No target";
        var lvl = FetchPermissionForPlayer(target.PlayerIdObj);
        return $"{target.Name}: {FormatPermission(lvl)}";
    }

    internal string CycleSelectedPlayerRole()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can promote or demote players.";
        if (trySetPermission == null || permDefault == null || permOperator == null)
            return "FusionPermissions.TrySetPermission is unavailable.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        if (target.IsHost) return "Cannot change the host's role.";
        var plat = getPlatformId?.Invoke(target.PlayerIdObj);
        if (string.IsNullOrWhiteSpace(plat)) return $"Platform ID unavailable for {target.Name}.";

        var current = FetchPermissionForPlayer(target.PlayerIdObj);
        var isOp = permOperator != null && Equals(current, permOperator);
        var next = isOp ? permDefault : permOperator;
        try
        {
            trySetPermission.Invoke(null, new object?[] { plat, target.Name, next });
            return $"Set {target.Name}'s Fusion role to {FormatPermission(next)}.";
        }
        catch (Exception ex) { return "Role change failed: " + ex.GetBaseException().Message; }
    }

    internal string ToggleTeleportPermission()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can change Teleportation permission.";
        if (permDefault == null || permOperator == null) return "PermissionLevel enum unavailable.";
        var current = GetLobbyPermission(getLobbyTeleportation) ?? permOperator;
        var next = Equals(current, permDefault) ? permOperator : permDefault;
        return ApplyLobbyPermission(getPrefTeleportation, setPrefValueTeleportation, setLobbyTeleportation, next, "Teleportation");
    }

    internal string CycleKickingPermission()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can change Kicking permission.";
        if (permDefault == null || permOperator == null || permOwner == null) return "PermissionLevel enum unavailable.";
        var current = GetLobbyPermission(getLobbyKicking) ?? permOperator;
        var next = Equals(current, permOperator) ? permDefault : (Equals(current, permDefault) ? permOwner : permOperator);
        return ApplyLobbyPermission(getPrefKicking, setPrefValueKicking, setLobbyKicking, next, "Kicking");
    }

    internal string CycleBanningPermission()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return "Host only: only the host can change Banning permission.";
        if (permDefault == null || permOperator == null || permOwner == null) return "PermissionLevel enum unavailable.";
        var current = GetLobbyPermission(getLobbyBanning) ?? permOperator;
        var next = Equals(current, permOperator) ? permDefault : (Equals(current, permDefault) ? permOwner : permOperator);
        return ApplyLobbyPermission(getPrefBanning, setPrefValueBanning, setLobbyBanning, next, "Banning");
    }

    private string ApplyLobbyPermission(
        Func<object?, object>? prefGetter,
        Action<object, object>? prefValueSetter,
        Action<object, object>? lobbySetter,
        object nextLevel,
        string label)
    {
        try
        {
            if (prefGetter?.Invoke(null) is { } pref && prefValueSetter != null)
                prefValueSetter(pref, nextLevel);
            if (getLobbyInfo?.Invoke(null) is { } info && lobbySetter != null)
                lobbySetter(info, nextLevel);
            pushServerSettings?.Invoke(null, null);
            return $"{label} permission set to {FormatPermission(nextLevel)}.";
        }
        catch (Exception ex) { return $"{label} update failed: " + ex.GetBaseException().Message; }
    }

    private object? GetLobbyPermission(Func<object?, object>? getter)
    {
        try
        {
            var info = getLobbyInfo?.Invoke(null);
            return info != null && getter != null ? getter(info) : null;
        }
        catch { return null; }
    }

    private string GetSlowMoModeName()
    {
        try
        {
            var info = getLobbyInfo?.Invoke(null);
            return info != null && getLobbySlowMoMode != null ? (getLobbySlowMoMode(info)?.ToString() ?? "UNKNOWN") : "UNKNOWN";
        }
        catch { return "UNKNOWN"; }
    }

    // ─── Fusion Client / Voice / Host Lobby / Combat / LocalControls / Regen Helpers ───

    private static T ReadPref<T>(Func<object?, object>? getter, object? target, T fallback)
    {
        try
        {
            var pref = getter?.Invoke(target);
            if (pref == null) return fallback;
            var prop = pref.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop?.GetValue(pref) is T val) return val;
        }
        catch { }
        return fallback;
    }

    private static bool WritePref(Func<object?, object>? getter, object? target, object value)
    {
        try
        {
            var pref = getter?.Invoke(target);
            if (pref == null) return false;
            var prop = pref.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop == null) return false;
            prop.SetValue(pref, value);
            return true;
        }
        catch { return false; }
    }

    // #8 LocalHealth RegenerationOverride
    internal bool TrySetRegenerationOverride(bool? regen)
    {
        if (propRegenerationOverride == null) return false;
        try
        {
            var current = propRegenerationOverride.GetValue(null) as bool?;
            if (current != regen)
                propRegenerationOverride.SetValue(null, regen);
            return true;
        }
        catch { return false; }
    }

    // #4 Live Nickname, Bio & Nametag Editor
    internal string GetLocalNickname() => ReadPref(getClientNickname, null, "");

    internal string SetLocalNickname(string text)
    {
        if (!Detected || getClientNickname == null) return "Fusion ClientSettings unavailable.";
        var clean = (text ?? "").Trim();
        WritePref(getClientNickname, null, clean);
        try { sendClientSettings?.Invoke(null, null); } catch { }
        return string.IsNullOrEmpty(clean) ? "Fusion nickname cleared." : $"Fusion nickname set to '{clean}'.";
    }

    internal string GetLocalDescription() => ReadPref(getClientDesc, null, "");

    internal string SetLocalDescription(string text)
    {
        if (!Detected || getClientDesc == null) return "Fusion ClientSettings unavailable.";
        var clean = (text ?? "").Trim();
        WritePref(getClientDesc, null, clean);
        try { sendClientSettings?.Invoke(null, null); } catch { }
        return string.IsNullOrEmpty(clean) ? "Fusion bio cleared." : $"Fusion bio updated ({clean.Length} chars).";
    }

    internal string NicknameVisibilityLabel()
    {
        var cur = ReadPref<object?>(getClientNicknameVis, null, null);
        return cur?.ToString() switch
        {
            "SHOW_WITH_PREFIX" => "Prefix",
            "HIDE" => "Hidden",
            _ => "Show"
        };
    }

    internal string CycleNicknameVisibility()
    {
        if (!Detected || getClientNicknameVis == null || nicknameVisEnum == null) return "Fusion ClientSettings unavailable.";
        var vals = Enum.GetValues(nicknameVisEnum);
        var cur = ReadPref<object?>(getClientNicknameVis, null, null);
        var idx = 0;
        for (var i = 0; i < vals.Length; i++)
            if (Equals(vals.GetValue(i), cur)) { idx = (i + 1) % vals.Length; break; }
        var next = vals.GetValue(idx)!;
        WritePref(getClientNicknameVis, null, next);
        return $"Nickname visibility: {NicknameVisibilityLabel()}.";
    }

    internal string ClientNameTagsLabel() => ReadPref(getClientNameTags, null, true) ? "Visible" : "Hidden";

    internal string ToggleClientNameTags()
    {
        if (!Detected || getClientNameTags == null) return "Fusion ClientSettings unavailable.";
        var next = !ReadPref(getClientNameTags, null, true);
        WritePref(getClientNameTags, null, next);
        return next ? "Client nametags enabled." : "Client nametags hidden.";
    }

    private static readonly (string Name, float H, float S, float V)[] NametagPresets =
    {
        ("White",  0f,    0f,   1f),
        ("Cyan",   0.52f, 0.85f, 1f),
        ("Blue",   0.61f, 0.90f, 1f),
        ("Crimson",0.98f, 0.88f, 1f),
        ("Gold",   0.12f, 0.85f, 1f),
        ("Emerald",0.38f, 0.85f, 0.95f),
        ("Violet", 0.76f, 0.80f, 1f),
    };

    internal string NametagColorLabel()
    {
        if (getClientSat == null || getClientHue == null) return "Default";
        var sat = ReadPref(getClientSat, null, 0f);
        if (sat < .15f) return "White";
        var hue = ReadPref(getClientHue, null, 0f);
        var best = "Custom";
        var bestDist = 999f;
        foreach (var p in NametagPresets)
        {
            if (p.S < .1f) continue;
            var d = MathF.Abs(hue - p.H);
            if (d < bestDist) { bestDist = d; best = p.Name; }
        }
        return bestDist < .09f ? best : "Custom";
    }

    internal string CycleNametagColorPreset()
    {
        if (!Detected || getClientHue == null || getClientSat == null || getClientVal == null)
            return "Fusion ClientSettings unavailable.";
        nametagColorIndex = (nametagColorIndex + 1) % NametagPresets.Length;
        var p = NametagPresets[nametagColorIndex];
        WritePref(getClientHue, null, p.H);
        WritePref(getClientSat, null, p.S);
        WritePref(getClientVal, null, p.V);
        try { sendClientSettings?.Invoke(null, null); } catch { }
        return $"Nametag color set to {p.Name} (synced).";
    }

    // #5 Voice Chat & Mic Tools
    internal string MicMutedLabel() => ReadPref(getVoiceMuted, getClientVoiceChat?.Invoke(null), false) ? "MUTED" : "Live";
    internal string ToggleMicMuted()
    {
        var vc = getClientVoiceChat?.Invoke(null);
        if (vc == null || getVoiceMuted == null) return "Fusion VoiceChat settings unavailable.";
        var next = !ReadPref(getVoiceMuted, vc, false);
        WritePref(getVoiceMuted, vc, next);
        return next ? "Fusion microphone MUTED." : "Fusion microphone LIVE.";
    }

    internal string DeafenedLabel() => ReadPref(getVoiceDeafened, getClientVoiceChat?.Invoke(null), false) ? "DEAFENED" : "Hearing";
    internal string ToggleDeafened()
    {
        var vc = getClientVoiceChat?.Invoke(null);
        if (vc == null || getVoiceDeafened == null) return "Fusion VoiceChat settings unavailable.";
        var next = !ReadPref(getVoiceDeafened, vc, false);
        WritePref(getVoiceDeafened, vc, next);
        return next ? "Fusion voice audio DEAFENED." : "Fusion voice audio enabled.";
    }

    internal string MutedIndicatorLabel() => ReadPref(getVoiceMutedInd, getClientVoiceChat?.Invoke(null), true) ? "Shown" : "Hidden";
    internal string ToggleMutedIndicator()
    {
        var vc = getClientVoiceChat?.Invoke(null);
        if (vc == null || getVoiceMutedInd == null) return "Fusion VoiceChat settings unavailable.";
        var next = !ReadPref(getVoiceMutedInd, vc, true);
        WritePref(getVoiceMutedInd, vc, next);
        return next ? "Muted mic HUD indicator shown." : "Muted mic HUD indicator hidden.";
    }

    internal string MicVolumeLabel() => $"{ReadPref(getVoiceGlobalVol, getClientVoiceChat?.Invoke(null), 1f):0.0}x";
    internal string CycleMicVolume()
    {
        var vc = getClientVoiceChat?.Invoke(null);
        if (vc == null || getVoiceGlobalVol == null) return "Fusion VoiceChat settings unavailable.";
        var cur = ReadPref(getVoiceGlobalVol, vc, 1f);
        var next = cur switch { < .75f => 1f, < 1.35f => 1.5f, < 1.85f => 2f, < 2.6f => 3f, _ => 0.5f };
        WritePref(getVoiceGlobalVol, vc, next);
        return $"Fusion global voice volume: {next:0.0}x.";
    }

    // #6 Host Lobby Rules Suite
    private string ApplyHostRule(Func<object?, object>? prefGetter, Action<object, object>? lobbySetter, object nextVal, string label, string valueLabel)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!IsLocalHost()) return $"Host only: only the host can change {label}.";
        try
        {
            WritePref(prefGetter, null, nextVal);
            if (getLobbyInfo?.Invoke(null) is { } info && lobbySetter != null)
                lobbySetter(info, nextVal);
            pushServerSettings?.Invoke(null, null);
            return $"{label} set to {valueLabel}.";
        }
        catch (Exception ex) { return $"{label} failed: {ex.GetBaseException().Message}"; }
    }

    internal string ServerMortalityLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyMortality != null ? getLobbyMortality(info) : ReadPref(getPrefSrvMortality, null, true);
        return val ? "ON" : "Immortal";
    }
    internal string ToggleServerMortality()
    {
        var next = !ReadPref(getPrefSrvMortality, null, true);
        return ApplyHostRule(getPrefSrvMortality, setLobbyMortality, next, "Lobby Mortality", next ? "ON" : "OFF");
    }

    internal string ServerFriendlyFireLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyFriendlyFire != null ? getLobbyFriendlyFire(info) : ReadPref(getPrefSrvFriendlyFire, null, true);
        return val ? "ON" : "OFF";
    }
    internal string ToggleServerFriendlyFire()
    {
        var next = !ReadPref(getPrefSrvFriendlyFire, null, true);
        return ApplyHostRule(getPrefSrvFriendlyFire, setLobbyFriendlyFire, next, "Friendly Fire", next ? "ON" : "OFF");
    }

    internal string ServerKnockoutLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyKnockout != null ? getLobbyKnockout(info) : ReadPref(getPrefSrvKnockout, null, false);
        return val ? "ON" : "OFF";
    }
    internal string ToggleServerKnockout()
    {
        var next = !ReadPref(getPrefSrvKnockout, null, false);
        return ApplyHostRule(getPrefSrvKnockout, setLobbyKnockout, next, "Knockout Mode", next ? "ON" : "OFF");
    }

    internal string ServerKnockoutLengthLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyKnockoutLength != null ? getLobbyKnockoutLength(info) : ReadPref(getPrefSrvKnockoutLength, null, 10);
        return $"{val}s";
    }
    internal string CycleServerKnockoutLength()
    {
        var cur = ReadPref(getPrefSrvKnockoutLength, null, 10);
        var next = cur switch { < 7 => 10, < 13 => 15, < 18 => 20, < 25 => 30, _ => 5 };
        return ApplyHostRule(getPrefSrvKnockoutLength, setLobbyKnockoutLength, next, "Knockout Length", $"{next}s");
    }

    internal string ServerConstrainingLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyConstraining != null ? getLobbyConstraining(info) : ReadPref(getPrefSrvConstraining, null, false);
        return val ? "ON" : "OFF";
    }
    internal string ToggleServerConstraining()
    {
        var next = !ReadPref(getPrefSrvConstraining, null, false);
        return ApplyHostRule(getPrefSrvConstraining, setLobbyConstraining, next, "Player Constraining", next ? "ON" : "OFF");
    }

    internal string ServerSlowMoModeLabel() => GetSlowMoModeName();
    internal string CycleServerSlowMoMode()
    {
        if (slowMoModeEnum == null) return "SlowMoMode enum unavailable.";
        var vals = Enum.GetValues(slowMoModeEnum);
        var cur = ReadPref<object?>(getPrefSrvSlowMoMode, null, null);
        var idx = 0;
        for (var i = 0; i < vals.Length; i++)
            if (Equals(vals.GetValue(i), cur)) { idx = (i + 1) % vals.Length; break; }
        var next = vals.GetValue(idx)!;
        return ApplyHostRule(getPrefSrvSlowMoMode, setLobbySlowMoMode, next, "Lobby SlowMo", next.ToString() ?? "?");
    }

    internal string ServerMaxPlayersLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyMaxPlayers != null ? getLobbyMaxPlayers(info) : ReadPref(getPrefSrvMaxPlayers, null, 10);
        return $"{val}";
    }
    internal string CycleServerMaxPlayers()
    {
        var cur = ReadPref(getPrefSrvMaxPlayers, null, 10);
        var next = cur switch { < 6 => 8, < 9 => 10, < 14 => 16, < 22 => 24, < 30 => 32, _ => 4 };
        return ApplyHostRule(getPrefSrvMaxPlayers, setLobbyMaxPlayers, next, "Max Players", $"{next}");
    }

    internal string ServerMaxHeightLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyMaxAvatarHeight != null ? getLobbyMaxAvatarHeight(info) : ReadPref(getPrefSrvMaxHeight, null, 20f);
        return $"{val:0.#}m";
    }
    internal string CycleServerMaxAvatarHeight()
    {
        var cur = ReadPref(getPrefSrvMaxHeight, null, 20f);
        var next = cur switch { < 2.5f => 3f, < 4.5f => 5f, < 9f => 10f, < 18f => 20f, _ => 2f };
        return ApplyHostRule(getPrefSrvMaxHeight, setLobbyMaxAvatarHeight, next, "Max Avatar Height", $"{next:0.#}m");
    }

    internal string ServerVoiceChatLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyVoiceChat != null ? getLobbyVoiceChat(info) : ReadPref(getPrefSrvVoiceChat, null, true);
        return val ? "Allowed" : "Muted";
    }
    internal string ToggleServerVoiceChat()
    {
        var next = !ReadPref(getPrefSrvVoiceChat, null, true);
        return ApplyHostRule(getPrefSrvVoiceChat, setLobbyVoiceChat, next, "Server Voice Chat", next ? "Allowed" : "Disabled");
    }

    internal string ServerNameTagsLabel()
    {
        var info = getLobbyInfo?.Invoke(null);
        var val = info != null && getLobbyNameTags != null ? getLobbyNameTags(info) : ReadPref(getPrefSrvNameTags, null, true);
        return val ? "Shown" : "Hidden";
    }
    internal string ToggleServerNameTags()
    {
        var next = !ReadPref(getPrefSrvNameTags, null, true);
        return ApplyHostRule(getPrefSrvNameTags, setLobbyNameTags, next, "Server Nametags", next ? "Shown" : "Hidden");
    }

    // #7 LocalControls & Synced Player Combat
    internal string LocalMovementLockLabel() => ReadBoolProp(propLockedMovement) ? "Locked" : "Free";
    internal string ToggleLocalMovementLock() => ToggleBoolProp(propLockedMovement, "Local movement lock");

    internal string LocalInventoryLockLabel() => ReadBoolProp(propDisableInventory) ? "Disabled" : "Enabled";
    internal string ToggleLocalInventoryLock() => ToggleBoolProp(propDisableInventory, "Local inventory disable");

    internal string LocalInteractionLockLabel() => ReadBoolProp(propDisableInteraction) ? "Disabled" : "Enabled";
    internal string ToggleLocalInteractionLock() => ToggleBoolProp(propDisableInteraction, "Local interaction disable");

    internal string LocalSlowMoLockLabel() => ReadBoolProp(propDisableSlowMo) ? "Disabled" : "Enabled";
    internal string ToggleLocalSlowMoLock() => ToggleBoolProp(propDisableSlowMo, "Local SlowMo disable");

    internal void ClearLocalControlLocks()
    {
        SetBoolProp(propLockedMovement, false);
        SetBoolProp(propDisableInventory, false);
        SetBoolProp(propDisableAmmoPouch, false);
        SetBoolProp(propDisableInteraction, false);
        SetBoolProp(propDisableSlowMo, false);
    }

    private static bool ReadBoolProp(PropertyInfo? prop)
    {
        try { return prop?.GetValue(null) is true; }
        catch { return false; }
    }

    private static void SetBoolProp(PropertyInfo? prop, bool val)
    {
        try { prop?.SetValue(null, val); }
        catch { }
    }

    private static string ToggleBoolProp(PropertyInfo? prop, string label)
    {
        if (prop == null) return $"{label} unavailable.";
        var next = !ReadBoolProp(prop);
        SetBoolProp(prop, next);
        return $"{label}: {(next ? "ON" : "OFF")}.";
    }

    internal bool TryFindHitPlayer(Transform hitTransform, out byte smallId, out int bodyPartValue)
    {
        smallId = 0;
        bodyPartValue = 1; // PlayerDamageReceiver.BodyPart.Chest
        if (!IsNetworked() || hitTransform == null) return false;
        try
        {
            var n = hitTransform.name;
            if (n.Contains("Head", StringComparison.OrdinalIgnoreCase) || n.Contains("Neck", StringComparison.OrdinalIgnoreCase))
                bodyPartValue = 0; // Head
            else if (n.Contains("Leg", StringComparison.OrdinalIgnoreCase) || n.Contains("Foot", StringComparison.OrdinalIgnoreCase) || n.Contains("Knee", StringComparison.OrdinalIgnoreCase))
                bodyPartValue = 2; // Pelvis/Legs

            foreach (var kv in espCache)
            {
                var snap = kv.Value;
                if (!GameApi.Alive(snap.RigManager)) continue;
                if (hitTransform == snap.RigManager!.transform || hitTransform.IsChildOf(snap.RigManager.transform))
                {
                    smallId = snap.SmallId;
                    return true;
                }
            }

            if (getPlayerIds != null && getRigRefs != null && getRigManager != null)
            {
                foreach (var pid in GameApi.Items(getPlayerIds(null)))
                {
                    if (pid == null || getPlayerIsMe?.Invoke(pid) == true) continue;
                    var small = getSmallId != null ? getSmallId(pid) : (byte)255;
                    var netPlayer = GetNetworkPlayerByByte(small);
                    if (netPlayer == null) continue;
                    var refs = getRigRefs(netPlayer);
                    if (refs == null) continue;
                    var rm = getRigManager(refs);
                    if (GameApi.Alive(rm) && (hitTransform == rm!.transform || hitTransform.IsChildOf(rm.transform)))
                    {
                        smallId = small;
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    internal bool TrySendPlayerDamage(byte targetSmallId, float damage, Vector3 origin, Vector3 direction, Vector3 normal, int bodyPartValue = 1)
    {
        if (!IsNetworked() || !CanPlayerDamage) return false;
        try
        {
            var attack = Activator.CreateInstance(attackTypeClass!);
            if (attack == null) return false;
            var dir = direction.sqrMagnitude > 1e-4f ? direction.normalized : Vector3.forward;
            var norm = normal.sqrMagnitude > 1e-4f ? normal.normalized : -dir;
            SetMember(attack, FindMember(attackTypeClass!, "damage"), damage);
            SetMember(attack, FindMember(attackTypeClass!, "origin"), origin);
            SetMember(attack, FindMember(attackTypeClass!, "direction"), dir);
            SetMember(attack, FindMember(attackTypeClass!, "normal"), norm);
            SetMember(attack, FindMember(attackTypeClass!, "backFacing"), false);
            if (attackDamageEnum != null && attackDamageEnum.IsEnum)
            {
                var kind = Enum.IsDefined(attackDamageEnum, "Piercing")
                    ? Enum.Parse(attackDamageEnum, "Piercing")
                    : Enum.ToObject(attackDamageEnum, 1);
                SetMember(attack, FindMember(attackTypeClass!, "attackType"), kind);
            }
            var part = Enum.ToObject(bodyPartEnum!, bodyPartValue);
            sendPlayerDamage!.Invoke(null, new object[] { targetSmallId, attack, part });
            if (sendPlayerAction != null && actionDealtDamage != null)
                sendPlayerAction.Invoke(null, new object?[] { actionDealtDamage, (byte?)targetSmallId });
            return true;
        }
        catch { return false; }
    }

    internal string DamageSelectedPlayer(float damage = 25f)
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        if (!CanPlayerDamage) return "Fusion PlayerSender.SendPlayerDamage unavailable.";
        var target = CurrentTarget();
        if (target == null) return "No remote Fusion player found.";
        var info = getLobbyInfo?.Invoke(null);
        if (info != null && getLobbyFriendlyFire != null && !getLobbyFriendlyFire(info))
            return "Friendly Fire is disabled in this lobby (host can enable it).";
        return TrySendPlayerDamage(target.SmallId, damage, target.Position + Vector3.back * .3f, Vector3.forward, Vector3.back, 1)
            ? $"Sent {damage:0} synced damage to {target.Name}."
            : $"Failed to send damage to {target.Name}.";
    }

    internal object? GetLocalPermissionLevel()
    {
        if (IsLocalHost() && permOwner != null) return permOwner;
        return FetchPermissionForPlayer(getLocalId?.Invoke(null));
    }

    private object? FetchPermissionForPlayer(object? pid)
    {
        if (pid != null && getPlayerIsHost?.Invoke(pid) == true && permOwner != null)
            return permOwner;
        try
        {
            if (pid != null && fetchPermLevel != null && permLevelEnum != null && getPlatformId?.Invoke(pid) is { } plat && !string.IsNullOrWhiteSpace(plat))
            {
                var args = new object?[] { plat, Enum.ToObject(permLevelEnum, 0), Color.white };
                fetchPermLevel.Invoke(null, args);
                if (args[1] != null) return args[1];
            }
            if (pid != null && permLevelEnum != null && getMetadata?.Invoke(pid) is { } meta && getPermObj?.Invoke(meta) is { } permVar)
            {
                var raw = ReadMetadataVar(permVar);
                if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(permLevelEnum, raw, true, out var parsed) && parsed != null)
                    return parsed;
            }
        }
        catch { }
        return permDefault;
    }

    private bool HasSufficient(object? selfLevel, object? requiredLevel)
    {
        if (IsLocalHost()) return true;
        if (selfLevel == null || requiredLevel == null) return false;
        try
        {
            if (hasSufficientPerms != null)
                return hasSufficientPerms.Invoke(null, new[] { selfLevel, requiredLevel }) is true;
            return Convert.ToInt32(selfLevel) >= Convert.ToInt32(requiredLevel);
        }
        catch { return false; }
    }

    private bool HasHigher(object? selfLevel, object? targetLevel)
    {
        if (IsLocalHost()) return true;
        if (selfLevel == null || targetLevel == null) return false;
        try
        {
            if (hasHigherPerms != null)
                return hasHigherPerms.Invoke(null, new[] { selfLevel, targetLevel }) is true;
            return Convert.ToInt32(selfLevel) > Convert.ToInt32(targetLevel);
        }
        catch { return false; }
    }

    private bool CanUseTeleport(out string reason)
    {
        reason = "";
        if (IsLocalHost()) return true;
        var self = GetLocalPermissionLevel();
        var req = GetLobbyPermission(getLobbyTeleportation) ?? permOperator ?? permOwner;
        if (HasSufficient(self, req)) return true;
        reason = $"Teleportation requires {FormatPermission(req)} role (yours: {FormatPermission(self)}). Host can allow this or promote you to OPERATOR.";
        return false;
    }

    private bool CanModerateTarget(RemotePlayer target, Func<object?, object>? lobbyReqGetter, string actionLabel, out string reason)
    {
        reason = "";
        if (IsLocalHost()) return true;
        if (target.IsHost)
        {
            reason = $"Cannot {actionLabel} the session host.";
            return false;
        }
        var self = GetLocalPermissionLevel();
        var targetLvl = FetchPermissionForPlayer(target.PlayerIdObj);
        var req = GetLobbyPermission(lobbyReqGetter) ?? permOperator ?? permOwner;
        if (!HasSufficient(self, req))
        {
            reason = $"Requires {FormatPermission(req)} role to {actionLabel} (yours: {FormatPermission(self)}). Host can promote you to OPERATOR.";
            return false;
        }
        if (!HasHigher(self, targetLvl))
        {
            reason = $"Cannot {actionLabel} {target.Name} ({FormatPermission(targetLvl)}): requires higher role than target (yours: {FormatPermission(self)}).";
            return false;
        }
        return true;
    }

    private bool TrySendPermissionCommand(object? cmd, byte? targetSmallId)
    {
        if (sendPermissionRequest == null || cmd == null) return false;
        try
        {
            sendPermissionRequest.Invoke(null, new object?[] { cmd, targetSmallId });
            return true;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: PermissionSender failed: " + ex.GetBaseException().Message);
            return false;
        }
    }

    private static string FormatPermission(object? level) => level?.ToString() ?? "DEFAULT";

    internal string ToggleMuteAll()
    {
        if (!IsNetworked()) return "Join a Fusion session first.";
        muteAllActive = !muteAllActive;
        var count = 0;
        foreach (var target in Players())
        {
            if (muteAllActive)
                mutedPlayers.Add(target.SmallId);
            else
                mutedPlayers.Remove(target.SmallId);

            try
            {
                if (GetNetworkPlayerByByte(target.SmallId) is { } netPlayer && getVoiceRig?.Invoke(netPlayer) is { } rigVoice
                    && getVoiceSource?.Invoke(rigVoice) is { } vs && getVoiceAudioSource?.Invoke(vs) is { } audio && audio != null)
                {
                    audio.mute = muteAllActive;
                    count++;
                }
            }
            catch { }
        }
        return muteAllActive ? $"Muted all {count} player(s) locally." : $"Unmuted all {count} player(s).";
    }

    internal void ClearEspCache()
    {
        espCache.Clear();
        activeEspCache.Clear();
        seenEspIds.Clear();
        staleEspIds.Clear();
        loggedEspError = false;
    }

    internal void FillEspSnapshots(List<EspPlayerSnapshot> output, bool refreshSlowFields)
    {
        output.Clear();
        if (!IsNetworked() || getPlayerIds == null) return;

        try
        {
            if (!refreshSlowFields && activeEspCache.Count > 0)
            {
                var allAlive = true;
                for (var i = 0; i < activeEspCache.Count; i++)
                {
                    var cached = activeEspCache[i];
                    if (!GameApi.Alive(cached.Head) || (cached.BonesAvatar != null && !GameApi.Alive(cached.BonesAvatar)))
                    {
                        allAlive = false;
                        break;
                    }
                    output.Add(cached);
                }
                if (allAlive)
                    return;
                output.Clear();
            }

            var local = getLocalId?.Invoke(null);
            byte? localByte = getLocalSmallId != null
                ? getLocalSmallId(null)
                : (local != null && getSmallId != null ? getSmallId(local) : null);

            seenEspIds.Clear();
            activeEspCache.Clear();
            var now = Time.unscaledTime;

            foreach (var pid in GameApi.Items(getPlayerIds(null)))
            {
                if (pid == null) continue;
                if (getPlayerIsMe?.Invoke(pid) == true) continue;
                var small = getSmallId != null ? getSmallId(pid) : (byte)255;
                if (localByte.HasValue && small == localByte.Value) continue;
                seenEspIds.Add(small);

                if (!espCache.TryGetValue(small, out var snap))
                {
                    snap = new EspPlayerSnapshot { SmallId = small };
                    espCache[small] = snap;
                }

                object? netPlayer = null;
                if (tryGetPlayerById != null)
                {
                    var args = new object?[] { pid, null };
                    if (tryGetPlayerById.Invoke(null, args) is true) netPlayer = args[1];
                }
                if (netPlayer == null && tryGetPlayerByByte != null)
                    netPlayer = GetNetworkPlayerByByte(small);

                if (netPlayer == null || getRigRefs == null || getHead == null) continue;
                if (getHasRig != null && !getHasRig(netPlayer)) continue;
                var refs = getRigRefs(netPlayer);
                if (refs == null || (getRigValid != null && !getRigValid(refs))) continue;
                var head = getHead(refs) as Transform;
                if (!GameApi.Alive(head)) continue;

                snap.LastPid = pid;
                snap.Head = head;
                snap.IsHost = getPlayerIsHost?.Invoke(pid) == true;
                snap.IsLoading = IsPlayerLoading(pid);

                var rigMgr = getRigManager?.Invoke(refs);
                snap.RigManager = GameApi.Alive(rigMgr) ? rigMgr : null;
                Component? av = null;
                if (snap.RigManager != null && getRigAvatar != null && !snap.IsLoading)
                {
                    try { av = getRigAvatar(snap.RigManager); }
                    catch { av = null; }
                }
                snap.Avatar = GameApi.Alive(av) && av!.gameObject.activeInHierarchy ? av : null;
                if (snap.Avatar != null && getAvatarHeight != null)
                {
                    try
                    {
                        var h = getAvatarHeight(snap.Avatar);
                        if (float.IsFinite(h) && h is > .3f and < 6f) snap.AvatarHeight = h;
                    }
                    catch { }
                }

                var name = ReadDisplayName(pid);
                snap.Name = string.IsNullOrWhiteSpace(name) ? $"Player {small}" : name;
                ReadPlayerHealth(netPlayer, refs, out snap.Health, out snap.MaxHealth);
                snap.HeldTool = ReadHeldTools(refs);

                var avatarChanged = snap.BonesAvatar != snap.Avatar;
                if (avatarChanged || snap.IsLoading)
                {
                    snap.BonesAvatar = null;
                    Array.Clear(snap.Bones, 0, snap.Bones.Length);
                    snap.BonesComplete = false;
                    snap.BoneRetryCount = 0;
                    snap.NextBoneRetryAt = 0f;
                }

                if (!snap.IsLoading && snap.Avatar != null)
                {
                    var missingCore = !GameApi.Alive(snap.Bones[0]) || !GameApi.Alive(snap.Bones[2]);
                    var canRetry = !snap.BonesComplete && now >= snap.NextBoneRetryAt && snap.BoneRetryCount < 10;
                    if (avatarChanged || missingCore || canRetry)
                        PopulateBones(snap, refs, now);
                }
                else
                {
                    AssignFallbackHeadAndHands(snap, refs);
                }

                activeEspCache.Add(snap);
                output.Add(snap);
            }

            if (espCache.Count > seenEspIds.Count)
            {
                staleEspIds.Clear();
                foreach (var key in espCache.Keys)
                    if (!seenEspIds.Contains(key))
                        staleEspIds.Add(key);
                for (var i = 0; i < staleEspIds.Count; i++)
                    espCache.Remove(staleEspIds[i]);
            }
        }
        catch (Exception ex)
        {
            if (!loggedEspError)
            {
                loggedEspError = true;
                MelonLogger.Warning("Avelis ESP snapshot error: " + ex.GetBaseException().Message);
            }
        }
    }

    private void ReadPlayerHealth(object netPlayer, object? refs, out float hp, out float maxHp)
    {
        hp = 100f;
        maxHp = 100f;
        try
        {
            if (getHealthBar?.Invoke(netPlayer) is { } bar && GameApi.Alive(bar) && getBarHealth != null && getBarMaxHealth != null)
            {
                var h = getBarHealth(bar);
                var m = getBarMaxHealth(bar);
                if (m > 0.01f && float.IsFinite(h) && float.IsFinite(m))
                {
                    hp = h;
                    maxHp = m;
                    return;
                }
            }
            if (refs != null && getRigHealth?.Invoke(refs) is { } pHealth && GameApi.Alive(pHealth)
                && getRigCurrHealth != null && getRigMaxHealth != null)
            {
                var h = getRigCurrHealth(pHealth);
                var m = getRigMaxHealth(pHealth);
                if (m > 0.01f && float.IsFinite(h) && float.IsFinite(m))
                {
                    hp = h;
                    maxHp = m;
                }
            }
        }
        catch { }
    }

    private void PopulateBones(EspPlayerSnapshot snap, object refs, float now)
    {
        snap.BonesAvatar = snap.Avatar;
        Array.Clear(snap.Bones, 0, snap.Bones.Length);

        var avatarAlive = GameApi.Alive(snap.Avatar) && snap.Avatar!.gameObject.activeInHierarchy;
        var rigAlive = GameApi.Alive(snap.RigManager) && snap.RigManager!.gameObject.activeInHierarchy;

        try
        {
            if (getBoneTransform != null && boneArgs != null)
            {
                object? anim = null;
                if (avatarAlive)
                    anim = getAvatarAnimator?.Invoke(snap.Avatar!) ?? animLookup?.Invoke(snap.Avatar!.gameObject);
                if (!IsSafeHumanAnimator(anim) && rigAlive)
                    anim = animLookup?.Invoke(snap.RigManager!.gameObject);

                if (IsSafeHumanAnimator(anim))
                {
                    var arg = new object?[1];
                    for (var i = 0; i < boneArgs.Length; i++)
                    {
                        arg[0] = boneArgs[i];
                        snap.Bones[i] = getBoneTransform.Invoke(anim, arg) as Transform;
                    }
                }
            }
        }
        catch { }

        if (avatarAlive && (!GameApi.Alive(snap.Bones[0]) || !GameApi.Alive(snap.Bones[2]) || !GameApi.Alive(snap.Bones[11])))
            ScanBoneTransforms(snap.Bones, snap.Avatar!);
        if (rigAlive && (!GameApi.Alive(snap.Bones[0]) || !GameApi.Alive(snap.Bones[2])))
            ScanBoneTransforms(snap.Bones, snap.RigManager!);

        var hasCoreTorso = GameApi.Alive(snap.Bones[0]) && GameApi.Alive(snap.Bones[2]);
        var hasLimb = GameApi.Alive(snap.Bones[5]) || GameApi.Alive(snap.Bones[8])
            || GameApi.Alive(snap.Bones[11]) || GameApi.Alive(snap.Bones[14]);
        snap.BonesComplete = hasCoreTorso && hasLimb;
        if (!snap.BonesComplete)
        {
            snap.BoneRetryCount++;
            snap.NextBoneRetryAt = now + 0.5f;
        }

        AssignFallbackHeadAndHands(snap, refs);
    }

    private bool IsSafeHumanAnimator(object? anim)
    {
        if (!GameApi.Alive(anim)) return false;
        try
        {
            if (animIsActive != null && !animIsActive(anim)) return false;
            if (animIsHuman != null && !animIsHuman(anim)) return false;
            if (animIsInitialized != null && !animIsInitialized(anim)) return false;
            if (animHasTransformHierarchy != null && !animHasTransformHierarchy(anim)) return false;
            if (animAvatar != null && !GameApi.Alive(animAvatar(anim))) return false;
            return true;
        }
        catch { return false; }
    }

    private void AssignFallbackHeadAndHands(EspPlayerSnapshot snap, object refs)
    {
        if (!GameApi.Alive(snap.Bones[4])) snap.Bones[4] = snap.Head;
        if (!GameApi.Alive(snap.Bones[7]) && getRigLeftHand?.Invoke(refs) is Component lh && GameApi.Alive(lh))
            snap.Bones[7] = lh.transform;
        if (!GameApi.Alive(snap.Bones[10]) && getRigRightHand?.Invoke(refs) is Component rh && GameApi.Alive(rh))
            snap.Bones[10] = rh.transform;
    }

    private static void ScanBoneTransforms(Transform?[] bones, Component rootComponent)
    {
        try
        {
            var allTransforms = rootComponent.GetComponentsInChildren<Transform>(false);
            if (allTransforms == null) return;
            var limit = Math.Min(allTransforms.Count, 768);
            for (var ti = 0; ti < limit; ti++)
            {
                var t = allTransforms[ti];
                if (!GameApi.Alive(t)) continue;
                var slot = EspMath.MatchBoneSlot(t.gameObject.name);
                if (slot >= 0 && !GameApi.Alive(bones[slot]))
                    bones[slot] = t;
            }
        }
        catch { }
    }

    private string ReadHeldTools(object refs)
    {
        try
        {
            if (getHandAttached == null) return "";
            var lh = getRigLeftHand?.Invoke(refs);
            var rh = getRigRightHand?.Invoke(refs);
            var leftGo = GameApi.Alive(lh) ? getHandAttached(lh) : null;
            var rightGo = GameApi.Alive(rh) ? getHandAttached(rh) : null;
            var left = GameApi.Alive(leftGo) ? CleanItemName(leftGo!.name) : "";
            var right = GameApi.Alive(rightGo) ? CleanItemName(rightGo!.name) : "";
            if (!string.IsNullOrEmpty(right) && !string.IsNullOrEmpty(left))
                return string.Equals(right, left, StringComparison.OrdinalIgnoreCase) ? right : $"{right} | {left}";
            return !string.IsNullOrEmpty(right) ? right : left;
        }
        catch { return ""; }
    }

    private static string CleanItemName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var name = raw.Replace("(Clone)", "", StringComparison.OrdinalIgnoreCase).Trim();
        var underscore = name.IndexOf(" [", StringComparison.Ordinal);
        if (underscore > 0) name = name[..underscore];
        if (name.Length > 18) name = name[..17] + "…";
        return name;
    }
}