using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Core;

internal sealed class FusionDefense
{
    internal enum ThreatTier
    {
        None = 0,
        Behavioral = 1,
        Likely = 2,
        Verified = 3
    }

    internal sealed record ThreatEvidence(
        float Timestamp,
        ThreatTier Tier,
        string Category,
        string Detail,
        int Points);

    internal sealed class PlayerThreatState
    {
        internal byte SmallId;
        internal string PlatformId = "";
        internal string PlayerName = "";
        internal int SusScore;
        internal ThreatTier HighestTier = ThreatTier.None;
        internal string PrimaryCategory = "";
        internal readonly List<ThreatEvidence> Evidence = new();
        internal readonly Queue<float> SpawnRequestTimes = new();
        internal readonly Queue<float> ClientSpawnTimes = new();
        internal readonly Queue<float> DamageTimes = new();
        internal bool Ignored;
        internal int IgnoredAtScore;
        internal ThreatTier IgnoredAtTier;
        internal bool LocallyIsolated;
        internal int GhostStreak;
        internal float LastSoftDecayAt;
        internal float LastBurstScoreAt;
        internal float LastDamageBurstScoreAt;
    }

    internal sealed record SharedWaypoint(
        byte OwnerSmallId,
        string OwnerName,
        Vector3 Position,
        string Label,
        long Revision,
        float UpdatedAt);

    internal const string WaypointMetadataKey = "avelis.waypoint.v1";
    private const float WorldCoordLimit = 50000f;
    private const float WindowSeconds = 5f;
    private const float WaypointCooldownSeconds = 1.5f;

    private readonly HubSettings settings;
    private readonly FusionTools fusion;
    private readonly ConcurrentQueue<Action> mainThreadQueue = new();
    private readonly Dictionary<byte, PlayerThreatState> threats = new();
    private readonly Dictionary<byte, SharedWaypoint> remoteWaypoints = new();
    private readonly Dictionary<int, List<Renderer>> isolatedPlayerBehaviours = new();
    private readonly Dictionary<int, List<Collider>> isolatedPlayerColliders = new();
    private readonly object syncLock = new();

    private static readonly long ClockStartTicks = Stopwatch.GetTimestamp();
    private static float NowSeconds => (float)(Stopwatch.GetTimestamp() - ClockStartTicks) / Stopwatch.Frequency;

    private static FusionDefense? active;

    private volatile int mainThreadId;
    private Assembly? patchedAssembly;
    private bool hooksAttempted;
    private int hooksInstalled;
    private float nextDecayAt;
    private float nextWaypointPollAt;
    private float lastWaypointSentAt = -10f;
    private long waypointSequence;
    private string activeLocalWaypoint = "";
    private Vector3? activeLocalWaypointPos;

    // Reflection bindings for LabFusion serialization & packet types (no compile-time LabFusion ref)
    private MethodInfo? netReaderCreate;
    private MethodInfo? sendPlayerMetadataRequest;
    private MethodInfo? metadataTryGet;
    private MethodInfo? metadataGet;
    private PropertyInfo? propReceivedSender;
    private PropertyInfo? propReceivedBytes;
    private PropertyInfo? propPlayerIdSmallId;
    private PropertyInfo? propEntityOwnerId;
    private PropertyInfo? propPlayerNetworkPlayerId;
    private PropertyInfo? propPropNetworkEntity;

    private Type? typeSerializedSpawnData;
    private FieldInfo? fldSpawnBarcode;
    private FieldInfo? fldSpawnTransform;
    private FieldInfo? fldTransformPos;
    private FieldInfo? fldTransformRot;

    private Type? typeSpawnResponseData;
    private FieldInfo? fldRespOwnerId;
    private FieldInfo? fldRespEntityId;
    private FieldInfo? fldRespSpawnData;

    private Type? typePlayerMetadataData;
    private FieldInfo? fldMetaPlayer;
    private FieldInfo? fldMetaKey;
    private FieldInfo? fldRefId;

    private Type? typePermCmdData;
    private FieldInfo? fldCmdType;

    private Type? typeRepDamageData;
    private FieldInfo? fldDmgAttack;
    private FieldInfo? fldAttackDamage;
    private FieldInfo? fldAttackOrigin;
    private FieldInfo? fldAttackDir;
    private FieldInfo? fldAttackNormal;

    private Type? typeRepTeleportData;
    private FieldInfo? fldTpPos;

    private Func<object?, object>? readRigPelvisPose, readRigTrackedPoints, readEntityBodies;
    private Func<object?, float>? readRigCrouch, readRigFeetOffset, readRigHealth, readRigMaxHealth;
    private Func<object?, Vector3>? readTrackedPos, readBodyPos, readBodyVel, readBodyAngVel;
    private Func<object?, Quaternion>? readTrackedRot, readBodyRot;
    private Func<object?, object>? readNetPlayerId, readPropNetEntity, readEntityOwnerId;
    private Func<object?, byte>? readPlayerIdSmallId;

    internal int HooksInstalledCount => hooksInstalled;
    internal int BlockedVectorsCount { get; private set; }
    internal int BlockedQuotasCount { get; private set; }
    internal int BlockedShieldEffectsCount { get; private set; }
    internal string? ActiveAlertText { get; private set; }
    internal bool HasLocalWaypoint => activeLocalWaypointPos.HasValue;
    internal bool HasAnyWaypoint { get { lock (syncLock) return remoteWaypoints.Count > 0 || activeLocalWaypointPos.HasValue; } }

    internal FusionDefense(HubSettings settings, FusionTools fusion)
    {
        this.settings = settings;
        this.fusion = fusion;
        mainThreadId = Environment.CurrentManagedThreadId;
        active = this;
    }

    internal void Bind(Assembly assembly, HarmonyLib.Harmony? harmony)
    {
        if (ReferenceEquals(assembly, patchedAssembly) && hooksAttempted)
            return;

        active = this;
        BindReflection(assembly);

        if (harmony == null || (ReferenceEquals(assembly, patchedAssembly) && hooksAttempted))
            return;

        patchedAssembly = assembly;
        hooksAttempted = true;
        hooksInstalled = 0;

        // 1. NetworkPlayer.ReceivePose(RigPose pose) — managed reference type
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Entities.NetworkPlayer"),
            "ReceivePose",
            new[] { FindType(assembly, "LabFusion.Entities.RigPose") },
            prefix: nameof(OnReceivePlayerPosePrefix));

        // 2. NetworkProp.ReceivePose(EntityPose pose) — managed reference type
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Entities.NetworkProp"),
            "ReceivePose",
            new[] { FindType(assembly, "LabFusion.Entities.EntityPose") },
            prefix: nameof(OnReceivePropPosePrefix));

        // 3. SpawnRequestMessage.OnHandleMessage(ReceivedMessage) — ServerOnly pre-allocation & pre-broadcast
        var receivedType = FindType(assembly, "LabFusion.Network.ReceivedMessage");
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Network.SpawnRequestMessage"),
            "OnHandleMessage",
            new[] { receivedType },
            prefix: nameof(OnSpawnRequestPrefix));

        // 4. SpawnResponseMessage.OnSpawnFinished(SpawnResponseData, Poolee) — static ref-type post-registration
        TryPatchByName(harmony,
            FindType(assembly, "LabFusion.Network.SpawnResponseMessage"),
            "OnSpawnFinished",
            postfix: nameof(OnSpawnFinishedPostfix));

        // 5. PlayerMetadataRequestMessage.OnHandleMessage(ReceivedMessage) — ServerOnly tamper detection
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Network.PlayerMetadataRequestMessage"),
            "OnHandleMessage",
            new[] { receivedType },
            prefix: nameof(OnMetadataRequestPrefix));

        // 6. PermissionCommandRequestMessage.OnHandleMessage(ReceivedMessage) — ServerOnly unauthorized RPC detection
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Network.PermissionCommandRequestMessage"),
            "OnHandleMessage",
            new[] { receivedType },
            prefix: nameof(OnPermissionCommandPrefix));

        // 7. PlayerRepDamageMessage.OnHandleMessage(ReceivedMessage) — corrupt damage block & burst tracking
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Network.PlayerRepDamageMessage"),
            "OnHandleMessage",
            new[] { receivedType },
            prefix: nameof(OnPlayerRepDamagePrefix));

        // 8. PlayerRepTeleportMessage.OnHandleMessage(ReceivedMessage) — opt-in Anti-Teleport shield
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Network.PlayerRepTeleportMessage"),
            "OnHandleMessage",
            new[] { receivedType },
            prefix: nameof(OnPlayerRepTeleportPrefix));

        // 9. LocalVision.set_Blind(bool) — Anti-Blind shield
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Player.LocalVision"),
            "set_Blind",
            new[] { typeof(bool) },
            prefix: nameof(OnSetVisionBlindPrefix));

        // 10. LocalRagdoll.Knockout(float, bool) — Anti-Forced-Ragdoll shield
        TryPatch(harmony,
            FindType(assembly, "LabFusion.Player.LocalRagdoll"),
            "Knockout",
            new[] { typeof(float), typeof(bool) },
            prefix: nameof(OnLocalKnockoutPrefix));

        MelonLogger.Msg($"Avelis Defense: active Fusion hooks={hooksInstalled}/10 (preset={ProtectionLabel}).");
    }

    private void BindReflection(Assembly assembly)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        var netReaderType = FindType(assembly, "LabFusion.Network.Serialization.NetReader");
        netReaderCreate = netReaderType?.GetMethod("Create", flags, null, new[] { typeof(byte[]) }, null);

        var playerSenderType = FindType(assembly, "LabFusion.Senders.PlayerSender");
        sendPlayerMetadataRequest = playerSenderType?.GetMethod("SendPlayerMetadataRequest", flags, null,
            new[] { typeof(byte), typeof(string), typeof(string) }, null);

        var netMetaType = FindType(assembly, "LabFusion.SDK.Metadata.NetworkMetadata");
        if (netMetaType != null)
        {
            metadataTryGet = netMetaType.GetMethod("TryGetMetadata", flags, null,
                new[] { typeof(string), typeof(string).MakeByRefType() }, null);
            metadataGet = netMetaType.GetMethod("GetMetadata", flags, null, new[] { typeof(string) }, null);
        }

        var receivedType = FindType(assembly, "LabFusion.Network.ReceivedMessage");
        propReceivedSender = receivedType?.GetProperty("Sender", flags);
        propReceivedBytes = receivedType?.GetProperty("Bytes", flags);

        var playerIdType = FindType(assembly, "LabFusion.Player.PlayerID");
        propPlayerIdSmallId = playerIdType?.GetProperty("SmallID", flags);
        readPlayerIdSmallId = GameApi.Read<byte>(playerIdType, "SmallID");

        var entityType = FindType(assembly, "LabFusion.Entities.NetworkEntity");
        propEntityOwnerId = entityType?.GetProperty("OwnerID", flags);
        readEntityOwnerId = GameApi.Read<object>(entityType, "OwnerID");

        var netPlayerType = FindType(assembly, "LabFusion.Entities.NetworkPlayer");
        propPlayerNetworkPlayerId = netPlayerType?.GetProperty("PlayerID", flags);
        readNetPlayerId = GameApi.Read<object>(netPlayerType, "PlayerID");

        var netPropType = FindType(assembly, "LabFusion.Entities.NetworkProp");
        propPropNetworkEntity = netPropType?.GetProperty("NetworkEntity", flags);
        readPropNetEntity = GameApi.Read<object>(netPropType, "NetworkEntity");

        typeSerializedSpawnData = FindType(assembly, "LabFusion.Marrow.Serialization.SerializedSpawnData");
        fldSpawnBarcode = typeSerializedSpawnData?.GetField("Barcode", flags);
        fldSpawnTransform = typeSerializedSpawnData?.GetField("SerializedTransform", flags);

        var serTransType = FindType(assembly, "LabFusion.Data.SerializedTransform");
        fldTransformPos = serTransType?.GetField("position", flags);
        fldTransformRot = serTransType?.GetField("rotation", flags);

        typeSpawnResponseData = FindType(assembly, "LabFusion.Network.SpawnResponseData");
        fldRespOwnerId = typeSpawnResponseData?.GetField("OwnerID", flags);
        fldRespEntityId = typeSpawnResponseData?.GetField("EntityID", flags);
        fldRespSpawnData = typeSpawnResponseData?.GetField("SpawnData", flags);

        typePlayerMetadataData = FindType(assembly, "LabFusion.Network.PlayerMetadataData");
        fldMetaPlayer = typePlayerMetadataData?.GetField("Player", flags);
        fldMetaKey = typePlayerMetadataData?.GetField("Key", flags);
        var playerRefType = FindType(assembly, "LabFusion.Player.PlayerReference");
        fldRefId = playerRefType?.GetField("ID", flags);

        typePermCmdData = FindType(assembly, "LabFusion.Network.PermissionCommandRequestData");
        fldCmdType = typePermCmdData?.GetField("Type", flags);

        typeRepDamageData = FindType(assembly, "LabFusion.Network.PlayerRepDamageData");
        fldDmgAttack = typeRepDamageData?.GetField("Attack", flags);
        var serAttackType = FindType(assembly, "LabFusion.Marrow.Serialization.SerializedAttack");
        if (serAttackType != null)
        {
            var innerAttackField = serAttackType.GetField("Attack", flags);
            if (innerAttackField != null)
            {
                var atkType = innerAttackField.FieldType;
                fldAttackDamage = atkType.GetField("damage", flags);
                fldAttackOrigin = atkType.GetField("origin", flags);
                fldAttackDir = atkType.GetField("direction", flags);
                fldAttackNormal = atkType.GetField("normal", flags);
            }
        }

        typeRepTeleportData = FindType(assembly, "LabFusion.Network.PlayerRepTeleportData");
        fldTpPos = typeRepTeleportData?.GetField("Position", flags);

        var rigPoseType = FindType(assembly, "LabFusion.Entities.RigPose");
        if (rigPoseType != null)
        {
            readRigPelvisPose = GameApi.Read<object>(rigPoseType, "PelvisPose");
            readRigTrackedPoints = GameApi.Read<object>(rigPoseType, "TrackedPoints");
            readRigCrouch = GameApi.Read<float>(rigPoseType, "CrouchTarget");
            readRigFeetOffset = GameApi.Read<float>(rigPoseType, "FeetOffset");
            readRigHealth = GameApi.Read<float>(rigPoseType, "Health");
            readRigMaxHealth = GameApi.Read<float>(rigPoseType, "MaxHealth");
        }

        var localTransType = FindType(assembly, "LabFusion.Data.SerializedLocalTransform");
        readTrackedPos = GameApi.Read<Vector3>(localTransType, "position");
        readTrackedRot = GameApi.Read<Quaternion>(localTransType, "rotation");

        var entityPoseType = FindType(assembly, "LabFusion.Entities.EntityPose");
        readEntityBodies = GameApi.Read<object>(entityPoseType, "Bodies");

        var bodyPoseType = FindType(assembly, "LabFusion.Entities.BodyPose");
        readBodyPos = GameApi.Read<Vector3>(bodyPoseType, "Position");
        readBodyRot = GameApi.Read<Quaternion>(bodyPoseType, "Rotation");
        readBodyVel = GameApi.Read<Vector3>(bodyPoseType, "Velocity");
        readBodyAngVel = GameApi.Read<Vector3>(bodyPoseType, "AngularVelocity");
    }

    private void TryPatch(HarmonyLib.Harmony harmony, Type? targetType, string methodName, Type?[]? argTypes,
        string? prefix = null, string? postfix = null)
    {
        if (targetType == null) return;
        if (argTypes != null && argTypes.Any(t => t == null)) return;
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var method = argTypes != null
                ? targetType.GetMethod(methodName, flags, null, Array.ConvertAll(argTypes, t => t!), null)
                : targetType.GetMethod(methodName, flags);
            if (method == null)
            {
                MelonLogger.Warning($"Avelis Defense: method {targetType.Name}.{methodName} not found on this Fusion build.");
                return;
            }
            var pre = prefix != null ? new HarmonyMethod(typeof(FusionDefense), prefix) : null;
            var post = postfix != null ? new HarmonyMethod(typeof(FusionDefense), postfix) : null;
            harmony.Patch(method, prefix: pre, postfix: post);
            hooksInstalled++;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"Avelis Defense: hook {targetType.Name}.{methodName} skipped: {ex.GetBaseException().Message}");
        }
    }

    private void TryPatchByName(HarmonyLib.Harmony harmony, Type? targetType, string methodName,
        string? prefix = null, string? postfix = null)
    {
        if (targetType == null) return;
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var method = targetType.GetMethods(flags).FirstOrDefault(m => m.Name == methodName && !m.IsGenericMethodDefinition);
            if (method == null) return;
            var pre = prefix != null ? new HarmonyMethod(typeof(FusionDefense), prefix) : null;
            var post = postfix != null ? new HarmonyMethod(typeof(FusionDefense), postfix) : null;
            harmony.Patch(method, prefix: pre, postfix: post);
            hooksInstalled++;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"Avelis Defense: hook {targetType.Name}.{methodName} skipped: {ex.GetBaseException().Message}");
        }
    }

    private static Type? FindType(Assembly assembly, string fullName) =>
        assembly.GetType(fullName, false) ?? GameApi.Find(fullName);

    // ==================== Harmony Intercepts ====================

    private static bool OnReceivePlayerPosePrefix(object __instance, object pose)
    {
        var def = active;
        if (def == null || pose == null) return true;
        try
        {
            if (def.IsRigPoseCorrupt(pose, out var detail))
            {
                var smallId = def.ReadSmallIdFromNetworkPlayer(__instance);
                def.BlockedVectorsCount++;
                if (smallId.HasValue)
                    def.RecordEvidence(smallId.Value, ThreatTier.Verified, "Invalid Rig Pose", detail, 95);
                return def.settings.ProtectionMode.Value < 1f;
            }
        }
        catch { }
        return true;
    }

    private static bool OnReceivePropPosePrefix(object __instance, object pose)
    {
        var def = active;
        if (def == null || pose == null) return true;
        try
        {
            if (def.IsEntityPoseCorrupt(pose, out var detail))
            {
                var smallId = def.ReadOwnerIdFromNetworkProp(__instance);
                def.BlockedVectorsCount++;
                if (smallId.HasValue)
                    def.RecordEvidence(smallId.Value, ThreatTier.Verified, "Invalid Prop Pose", detail, 95);
                return def.settings.ProtectionMode.Value < 1f;
            }
        }
        catch { }
        return true;
    }

    private static bool OnSpawnRequestPrefix(object __0)
    {
        var def = active;
        if (def == null || !def.fusion.IsLocalHost()) return true;
        try
        {
            if (!def.TryReadReceived(__0, out var sender, out var bytes) || !sender.HasValue)
                return true;

            // Never rate-limit host's own spawns, though we still avoid issues
            if (def.fusion.TryGetLocalSmallId(out var localId) && sender.Value == localId)
                return true;

            var spawnData = def.DeserializeNonGeneric(def.typeSerializedSpawnData, bytes);
            var barcode = def.fldSpawnBarcode?.GetValue(spawnData) as string ?? "";
            var tr = def.fldSpawnTransform?.GetValue(spawnData);
            if (tr != null)
            {
                var posObj = def.fldTransformPos?.GetValue(tr);
                var rotObj = def.fldTransformRot?.GetValue(tr);
                if (posObj is Vector3 pos && !IsFiniteBounded(pos))
                {
                    def.BlockedVectorsCount++;
                    def.RecordEvidence(sender.Value, ThreatTier.Verified, "Crash Transform / NaN",
                        $"SpawnRequest pos={pos} for {barcode}", 95);
                    return false; // Block BEFORE AllocateNewID & SpawnResponse broadcast
                }
                if (rotObj is Quaternion rot && !IsFiniteQuaternion(rot))
                {
                    def.BlockedVectorsCount++;
                    def.RecordEvidence(sender.Value, ThreatTier.Verified, "Crash Transform / NaN",
                        $"SpawnRequest invalid rotation for {barcode}", 95);
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(barcode) && def.fusion.IsBarcodeBlocked(barcode, false, out var blockReason))
            {
                def.BlockedQuotasCount++;
                def.RecordEvidence(sender.Value, ThreatTier.Verified, "Blacklisted Spawn Request",
                    $"{barcode} ({blockReason})", 75);
                return false;
            }

            var quota = (int)MathF.Round(def.settings.HostSpawnQuota.Value);
            if (quota > 0 && def.settings.ProtectionMode.Value >= 1f)
            {
                if (def.CheckAndRecordWindow(sender.Value, isHostRequest: true, quota, out var countInWindow))
                {
                    def.BlockedQuotasCount++;
                    def.RecordEvidence(sender.Value, ThreatTier.Likely, "Host Spawn Quota Exceeded",
                        $"{countInWindow}/{quota} spawns in {WindowSeconds:0}s (blocked pre-spawn)", 35);
                    return false; // Genuinely stops AllocateNewID() and SpawnResponse broadcast!
                }
            }
        }
        catch { }
        return true;
    }

    private static void OnSpawnFinishedPostfix(object data, object poolee)
    {
        var def = active;
        if (def == null || data == null || poolee == null) return;
        try
        {
            var ownerObj = def.fldRespOwnerId?.GetValue(data);
            var eidObj = def.fldRespEntityId?.GetValue(data);
            var spawnDataObj = def.fldRespSpawnData?.GetValue(data);
            var barcode = def.fldSpawnBarcode?.GetValue(spawnDataObj) as string ?? "";
            var go = (poolee as Component)?.gameObject;
            if (ownerObj is not byte ownerId || eidObj is not ushort entityId)
                return;

            def.mainThreadQueue.Enqueue(() => def.HandleClientSpawnFinished(ownerId, entityId, barcode, go));
        }
        catch { }
    }

    private static void OnMetadataRequestPrefix(object __0)
    {
        var def = active;
        if (def == null || !def.fusion.IsLocalHost()) return;
        try
        {
            if (!def.TryReadReceived(__0, out var sender, out var bytes) || !sender.HasValue)
                return;
            if (def.fusion.TryGetLocalSmallId(out var localId) && sender.Value == localId)
                return;

            var metaData = def.DeserializeNonGeneric(def.typePlayerMetadataData, bytes);
            if (metaData == null) return;
            var key = def.fldMetaKey?.GetValue(metaData) as string ?? "";
            var playerRef = def.fldMetaPlayer?.GetValue(metaData);
            var targetId = def.fldRefId?.GetValue(playerRef) is byte b ? b : sender.Value;

            if (targetId != sender.Value || string.Equals(key, "PermissionLevel", StringComparison.Ordinal))
            {
                def.RecordEvidence(sender.Value, ThreatTier.Verified, "Metadata Authority Tamper",
                    $"Attempted key='{key}' targetSmallId={targetId}", 90);
            }
        }
        catch { }
    }

    private static void OnPermissionCommandPrefix(object __0)
    {
        var def = active;
        if (def == null || !def.fusion.IsLocalHost()) return;
        try
        {
            if (!def.TryReadReceived(__0, out var sender, out var bytes) || !sender.HasValue)
                return;
            if (def.fusion.TryGetLocalSmallId(out var localId) && sender.Value == localId)
                return;

            var cmdData = def.DeserializeNonGeneric(def.typePermCmdData, bytes);
            var cmdTypeName = def.fldCmdType?.GetValue(cmdData)?.ToString() ?? "UNKNOWN";
            if (!def.fusion.IsPlayerAuthorizedForCommand(sender.Value, cmdTypeName))
            {
                def.RecordEvidence(sender.Value, ThreatTier.Verified, "Unauthorized Mod RPC",
                    $"Sent PermissionCommand={cmdTypeName} without lobby authorization", 85);
            }
        }
        catch { }
    }

    private static bool OnPlayerRepDamagePrefix(object __0)
    {
        var def = active;
        if (def == null) return true;
        try
        {
            if (!def.TryReadReceived(__0, out var sender, out var bytes) || !sender.HasValue)
                return true;

            var dmgData = def.DeserializeNonGeneric(def.typeRepDamageData, bytes);
            var atk = def.fldDmgAttack?.GetValue(dmgData);
            if (atk != null)
            {
                var dmgVal = def.fldAttackDamage?.GetValue(atk) is float f ? f : 0f;
                var origin = def.fldAttackOrigin?.GetValue(atk) is Vector3 o ? o : Vector3.zero;
                var dir = def.fldAttackDir?.GetValue(atk) is Vector3 d ? d : Vector3.forward;
                var normal = def.fldAttackNormal?.GetValue(atk) is Vector3 n ? n : Vector3.up;

                if (!float.IsFinite(dmgVal) || MathF.Abs(dmgVal) > 1e6f || !IsFiniteBounded(origin) || !IsFiniteVec(dir) || !IsFiniteVec(normal))
                {
                    def.BlockedVectorsCount++;
                    def.RecordEvidence(sender.Value, ThreatTier.Verified, "Corrupt Combat Damage",
                        $"Non-finite/extreme Attack payload (dmg={dmgVal})", 90);
                    return def.settings.ProtectionMode.Value < 1f;
                }
            }

            // Soft burst observation only — never block normal Fusion combat packets
            def.RecordRemoteDamageHit(sender.Value);
        }
        catch { }
        return true;
    }

    private static bool OnPlayerRepTeleportPrefix(object __0)
    {
        var def = active;
        if (def == null) return true;
        try
        {
            def.TryReadReceived(__0, out var sender, out var bytes);
            if (bytes != null)
            {
                var tpData = def.DeserializeNonGeneric(def.typeRepTeleportData, bytes);
                if (def.fldTpPos?.GetValue(tpData) is Vector3 pos && !IsFiniteBounded(pos))
                {
                    def.BlockedVectorsCount++;
                    if (sender.HasValue)
                        def.RecordEvidence(sender.Value, ThreatTier.Verified, "Crash Transform / NaN", $"Teleport pos={pos}", 95);
                    return false;
                }
            }

            var shieldMode = (int)MathF.Round(def.settings.AntiTeleportShield.Value);
            if (shieldMode >= 2)
            {
                def.BlockedShieldEffectsCount++;
                return false;
            }
            if (shieldMode == 1 && sender.HasValue && !def.fusion.IsPlayerHost(sender.Value))
            {
                def.BlockedShieldEffectsCount++;
                def.RecordEvidence(sender.Value, ThreatTier.Verified, "Unauthorized Teleport RPC",
                    "Non-host sender attempted PlayerRepTeleport", 85);
                return false;
            }
        }
        catch { }
        return true;
    }

    private static bool OnSetVisionBlindPrefix(bool value)
    {
        var def = active;
        if (def == null || !value || !def.settings.AntiBlindShield.On)
            return true;
        def.BlockedShieldEffectsCount++;
        return false;
    }

    private static bool OnLocalKnockoutPrefix(float length, bool blind)
    {
        var def = active;
        if (def == null || !def.settings.AntiForcedRagdollShield.On)
            return true;
        def.BlockedShieldEffectsCount++;
        return false;
    }

    // ==================== Main-Thread Defense Loop ====================

    internal void Update()
    {
        mainThreadId = Environment.CurrentManagedThreadId;
        while (mainThreadQueue.TryDequeue(out var action))
        {
            try { action(); }
            catch { }
        }

        if (!fusion.IsNetworked())
        {
            if (threats.Count > 0 || remoteWaypoints.Count > 0 || ActiveAlertText != null)
                ResetLobbyState();
            return;
        }

        var now = NowSeconds;
        if (now >= nextDecayAt)
        {
            nextDecayAt = now + 10f;
            DecayAndEvaluate(now);
        }

        if (now >= nextWaypointPollAt)
        {
            nextWaypointPollAt = now + 0.5f;
            PollRemoteWaypoints(now);
        }
    }

    internal void ResetLobbyState()
    {
        RestoreAllIsolatedVisuals();
        lock (syncLock)
        {
            threats.Clear();
            remoteWaypoints.Clear();
        }
        activeLocalWaypoint = "";
        activeLocalWaypointPos = null;
        ActiveAlertText = null;
    }

    private void HandleClientSpawnFinished(byte ownerId, ushort entityId, string barcode, GameObject? go)
    {
        var aliveGo = GameApi.Alive(go);
        fusion.RecordHookedSpawn(ownerId, entityId, barcode, aliveGo ? go!.name : null);

        if (fusion.TryGetLocalSmallId(out var localId) && ownerId == localId)
            return;
        if (fusion.IsPlayerHost(ownerId))
            return;

        var mode = (int)MathF.Round(settings.ProtectionMode.Value);
        if (mode <= 0) return;

        var limit = (int)MathF.Round(settings.ClientSpawnLimit.Value);
        var burstExceeded = CheckAndRecordWindow(ownerId, isHostRequest: false, limit, out var countInWindow);
        if (burstExceeded)
        {
            RecordEvidence(ownerId, ThreatTier.Likely, "Spawn Flood Burst",
                $"{countInWindow} spawns in {WindowSeconds:0}s (local limit {limit})", 35);
        }

        var isolated = IsPlayerLocallyIsolated(ownerId);
        if (aliveGo && (isolated || burstExceeded))
        {
            // Hide locally only — NetworkEntity remains registered so Fusion IDs never desync
            HideSpawnedObjectLocally(go!);
        }

        if (burstExceeded && fusion.IsLocalHost() && settings.HostAutoCleanSpam.On)
        {
            fusion.TryNetworkDespawn(entityId);
        }
    }

    private static void HideSpawnedObjectLocally(GameObject go)
    {
        if (!GameApi.Alive(go)) return;
        try
        {
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (GameApi.Alive(r)) r.enabled = false;
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
                if (GameApi.Alive(c)) c.enabled = false;
        }
        catch { }
    }

    private bool CheckAndRecordWindow(byte smallId, bool isHostRequest, int limit, out int countInWindow)
    {
        var now = NowSeconds;
        lock (syncLock)
        {
            var st = GetOrCreateStateLocked(smallId);
            var q = isHostRequest ? st.SpawnRequestTimes : st.ClientSpawnTimes;
            q.Enqueue(now);
            while (q.Count > 0 && now - q.Peek() > WindowSeconds)
                q.Dequeue();
            countInWindow = q.Count;
            return countInWindow > limit;
        }
    }

    private void RecordRemoteDamageHit(byte senderId)
    {
        var now = NowSeconds;
        bool triggerBurst;
        lock (syncLock)
        {
            var st = GetOrCreateStateLocked(senderId);
            st.DamageTimes.Enqueue(now);
            while (st.DamageTimes.Count > 0 && now - st.DamageTimes.Peek() > 2f)
                st.DamageTimes.Dequeue();
            triggerBurst = st.DamageTimes.Count > 18 && now - st.LastDamageBurstScoreAt > 4f;
            if (triggerBurst)
                st.LastDamageBurstScoreAt = now;
        }
        if (triggerBurst)
            RecordEvidence(senderId, ThreatTier.Likely, "Combat Damage Burst", ">18 remote damage hits within 2s", 35);
    }

    internal void ObservePlayerScan(byte smallId, string name, string platformId, bool isHost, bool loading, bool ghosted, bool spoofed, float avatarHeight)
    {
        if (isHost) return;
        var now = NowSeconds;

        lock (syncLock)
        {
            var st = GetOrCreateStateLocked(smallId);
            st.PlayerName = name;
            if (!string.IsNullOrWhiteSpace(platformId))
                st.PlatformId = platformId;
        }

        if (spoofed)
        {
            RecordEvidence(smallId, ThreatTier.Verified, "Platform ID Mismatch",
                $"PlayerID '{name}' platform identity verification failed", 90);
        }

        if (!loading && ghosted)
        {
            int streak;
            lock (syncLock)
            {
                var st = GetOrCreateStateLocked(smallId);
                st.GhostStreak++;
                streak = st.GhostStreak;
            }
            if (streak == 3 || (streak > 3 && streak % 6 == 0))
            {
                RecordEvidence(smallId, ThreatTier.Behavioral, "Persistent Ghosted Rig",
                    $"No active renderers/colliders across {streak} consecutive scans (not loading)", 20);
            }
        }
        else
        {
            lock (syncLock)
            {
                if (threats.TryGetValue(smallId, out var st))
                    st.GhostStreak = 0;
            }
        }

        if (!loading && (!float.IsFinite(avatarHeight) || avatarHeight < 0.12f || avatarHeight > 12f))
        {
            RecordEvidence(smallId, ThreatTier.Behavioral, "Extreme Avatar Scale",
                $"Height={avatarHeight:0.2}m outside normal bounds", 20);
        }
    }

    internal void RecordEvidence(byte smallId, ThreatTier tier, string category, string detail, int points)
    {
        var now = NowSeconds;
        PlayerThreatState? alertCandidate = null;
        var autoIsolate = false;
        var autoKick = false;
        var autoLeave = false;

        lock (syncLock)
        {
            var st = GetOrCreateStateLocked(smallId);
            if (tier == ThreatTier.Likely && category.Contains("Spawn", StringComparison.Ordinal))
            {
                if (now - st.LastBurstScoreAt < 2f && st.Evidence.Count > 0 && st.Evidence[^1].Category == category)
                    return;
                st.LastBurstScoreAt = now;
            }
            else if (tier == ThreatTier.Verified && st.Evidence.Count > 0)
            {
                var last = st.Evidence[^1];
                if (last.Category == category && now - last.Timestamp < 2.5f)
                    return;
            }

            st.SusScore = Math.Min(100, st.SusScore + points);
            if (tier > st.HighestTier)
            {
                st.HighestTier = tier;
                st.PrimaryCategory = category;
            }
            else if (string.IsNullOrEmpty(st.PrimaryCategory))
            {
                st.PrimaryCategory = category;
            }

            st.Evidence.Add(new ThreatEvidence(now, tier, category, detail, points));
            if (st.Evidence.Count > 24)
                st.Evidence.RemoveAt(0);

            if (st.Ignored && (st.SusScore - st.IgnoredAtScore >= 40 || tier > st.IgnoredAtTier))
                st.Ignored = false;

            var mode = (int)MathF.Round(settings.ProtectionMode.Value);
            if (mode >= 1 && tier == ThreatTier.Verified && st.SusScore >= 75 && !st.LocallyIsolated && !st.Ignored)
            {
                st.LocallyIsolated = true;
                autoIsolate = true;
            }

            if (mode >= 2 && settings.AutoLeaveOnCrash.On && tier == ThreatTier.Verified && st.SusScore >= 90)
                autoLeave = true;

            if (settings.HostAutoKickOffenders.On && fusion.IsLocalHost() && tier == ThreatTier.Verified && st.SusScore >= 95)
                autoKick = true;

            if (!st.Ignored && st.SusScore >= 40)
                alertCandidate = st;
        }

        if (autoIsolate)
            mainThreadQueue.Enqueue(() => ApplyLocalPlayerIsolation(smallId, true));
        if (autoKick)
            mainThreadQueue.Enqueue(() => fusion.KickPlayer(smallId));
        if (autoLeave)
            mainThreadQueue.Enqueue(() => LeaveLobby("Auto-left: Tier 1 crash exploit detected."));
        if (alertCandidate != null)
            RefreshActiveAlertText();
    }

    private PlayerThreatState GetOrCreateStateLocked(byte smallId)
    {
        if (!threats.TryGetValue(smallId, out var st))
        {
            var fallbackName = $"Player {smallId}";
            var name = Environment.CurrentManagedThreadId == mainThreadId
                ? (fusion.ResolvePlayerName(smallId) ?? fallbackName)
                : fallbackName;
            st = new PlayerThreatState { SmallId = smallId, PlayerName = name, LastSoftDecayAt = NowSeconds };
            threats[smallId] = st;
        }
        return st;
    }

    private void DecayAndEvaluate(float now)
    {
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.SusScore > 0 && st.HighestTier < ThreatTier.Verified && now - st.LastSoftDecayAt >= 10f)
                {
                    st.LastSoftDecayAt = now;
                    st.SusScore = Math.Max(0, st.SusScore - 5);
                    if (st.SusScore == 0)
                    {
                        st.HighestTier = ThreatTier.None;
                        st.PrimaryCategory = "";
                    }
                }
            }
        }
        RefreshActiveAlertText();
    }

    private void RefreshActiveAlertText()
    {
        if (!settings.HudThreatAlerts.On)
        {
            ActiveAlertText = null;
            return;
        }

        PlayerThreatState? top = null;
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.Ignored || st.SusScore < 40) continue;
                if (top == null || st.HighestTier > top.HighestTier || (st.HighestTier == top.HighestTier && st.SusScore > top.SusScore))
                    top = st;
            }
        }

        if (top == null)
        {
            ActiveAlertText = null;
            return;
        }

        var tierLabel = top.HighestTier switch
        {
            ThreatTier.Verified => "VERIFIED",
            ThreatTier.Likely => "LIKELY",
            _ => "BEHAVIORAL"
        };
        var isoTag = top.LocallyIsolated ? " · Isolated" : "";
        ActiveAlertText = $"[SHIELD] {top.PlayerName} · {tierLabel}: {top.PrimaryCategory} ({top.SusScore}/100){isoTag}\nFusion Ops: Leave Lobby · Ignore · View Details";
    }

    internal bool IsPlayerLocallyIsolated(byte smallId)
    {
        lock (syncLock)
            return threats.TryGetValue(smallId, out var st) && st.LocallyIsolated;
    }

    private void ApplyLocalPlayerIsolation(byte smallId, bool isolate)
    {
        try
        {
            if (isolate)
            {
                fusion.SetLocalPlayerMuted(smallId, true);
                var root = fusion.GetRemotePlayerRoot(smallId);
                if (GameApi.Alive(root))
                {
                    var key = (int)smallId;
                    var disabledRenderers = new List<Renderer>();
                    foreach (var r in root!.GetComponentsInChildren<Renderer>(true))
                    {
                        if (GameApi.Alive(r) && r.enabled)
                        {
                            r.enabled = false;
                            disabledRenderers.Add(r);
                        }
                    }
                    isolatedPlayerBehaviours[key] = disabledRenderers;

                    var disabledColliders = new List<Collider>();
                    foreach (var c in root.GetComponentsInChildren<Collider>(true))
                    {
                        if (GameApi.Alive(c) && c.enabled)
                        {
                            c.enabled = false;
                            disabledColliders.Add(c);
                        }
                    }
                    isolatedPlayerColliders[key] = disabledColliders;
                }
            }
            else
            {
                fusion.SetLocalPlayerMuted(smallId, false);
                var key = (int)smallId;
                if (isolatedPlayerBehaviours.TryGetValue(key, out var renderers))
                {
                    foreach (var r in renderers)
                        if (GameApi.Alive(r)) r.enabled = true;
                    isolatedPlayerBehaviours.Remove(key);
                }
                if (isolatedPlayerColliders.TryGetValue(key, out var cols))
                {
                    foreach (var c in cols)
                        if (GameApi.Alive(c)) c.enabled = true;
                    isolatedPlayerColliders.Remove(key);
                }
            }
        }
        catch { }
    }

    private void RestoreAllIsolatedVisuals()
    {
        foreach (var key in isolatedPlayerBehaviours.Keys.ToArray())
            ApplyLocalPlayerIsolation((byte)key, false);
        isolatedPlayerBehaviours.Clear();
        isolatedPlayerColliders.Clear();
    }

    // ==================== UI Status & Actions ====================

    internal string ProtectionLabel => (int)MathF.Round(settings.ProtectionMode.Value) switch
    {
        0 => "Alert Only",
        2 => "Strict Mode",
        _ => "Balanced Shield"
    };

    internal string AntiTeleportLabel => (int)MathF.Round(settings.AntiTeleportShield.Value) switch
    {
        1 => "Non-Host Only",
        2 => "Block All Remote",
        _ => "Off"
    };

    internal string ActiveAlertSummary()
    {
        if (!fusion.IsNetworked()) return "Solo / idle";
        PlayerThreatState? top = null;
        var isoCount = 0;
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.LocallyIsolated) isoCount++;
                if (st.Ignored || st.SusScore < 40) continue;
                if (top == null || st.SusScore > top.SusScore) top = st;
            }
        }
        if (top != null) return $"{top.PlayerName} ({top.SusScore})";
        return isoCount > 0 ? $"Clean ({isoCount} isolated)" : $"Protected · {ProtectionLabel}";
    }

    internal string CycleProtectionMode()
    {
        settings.ProtectionMode.Value = ((int)MathF.Round(settings.ProtectionMode.Value) + 1) % 3;
        settings.Save();
        return $"Lobby protection set to: {ProtectionLabel}.";
    }

    internal string CycleAntiTeleportShield()
    {
        settings.AntiTeleportShield.Value = ((int)MathF.Round(settings.AntiTeleportShield.Value) + 1) % 3;
        settings.Save();
        return $"Anti-Teleport shield: {AntiTeleportLabel}.";
    }

    internal string LeaveLobby(string reason = "Left lobby via Avelis protection controls.")
    {
        if (!fusion.IsNetworked()) return "Not currently in a Fusion lobby.";
        var ok = fusion.Disconnect(reason);
        ResetLobbyState();
        return ok ? "Disconnected from Fusion lobby." : "Could not invoke NetworkHelper.Disconnect.";
    }

    internal string IgnoreActiveWarning()
    {
        PlayerThreatState? top = null;
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.Ignored || st.SusScore < 40) continue;
                if (top == null || st.SusScore > top.SusScore) top = st;
            }
            if (top != null)
            {
                top.Ignored = true;
                top.IgnoredAtScore = top.SusScore;
                top.IgnoredAtTier = top.HighestTier;
                top.LocallyIsolated = false;
            }
        }
        if (top == null) return "No active un-ignored threat alerts.";
        ApplyLocalPlayerIsolation(top.SmallId, false);
        RefreshActiveAlertText();
        return $"Ignored warning for {top.PlayerName} (restored visibility).";
    }

    internal string ViewActiveThreatDetails()
    {
        PlayerThreatState? top = null;
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.SusScore <= 0) continue;
                if (top == null || (!st.Ignored && top.Ignored) || (st.Ignored == top.Ignored && st.SusScore > top.SusScore))
                    top = st;
            }
            if (top == null)
                return $"No suspicious activity recorded ({hooksInstalled}/10 hooks, blocked={BlockedVectorsCount} crash / {BlockedQuotasCount} quota / {BlockedShieldEffectsCount} shield).";

            var recent = top.Evidence.TakeLast(3).Select(e => $"[{e.Tier}] {e.Category}: {e.Detail}");
            return $"{top.PlayerName} · {top.HighestTier} ({top.SusScore}/100) · {(top.LocallyIsolated ? "Isolated" : "Active")} | {string.Join(" ; ", recent)}";
        }
    }

    internal string ClearAllIsolations()
    {
        var count = 0;
        lock (syncLock)
        {
            foreach (var st in threats.Values)
            {
                if (st.LocallyIsolated)
                {
                    st.LocallyIsolated = false;
                    count++;
                }
            }
        }
        RestoreAllIsolatedVisuals();
        RefreshActiveAlertText();
        return count > 0 ? $"Restored local visibility/audio for {count} player(s)." : "No locally isolated players.";
    }

    // ==================== Verified Opt-In Metadata Waypoint Sync ====================

    internal string ShareWaypointAt(Vector3 worldPos, string label)
    {
        if (!fusion.IsNetworked()) return "Join a Fusion session first.";
        if (!settings.WaypointSyncEnabled.On)
            return "Enable 'Share My Waypoints (Opt-In)' first.";
        if (!IsFiniteBounded(worldPos))
            return "Cannot share out-of-bounds waypoint coordinates.";

        var now = NowSeconds;
        if (now - lastWaypointSentAt < WaypointCooldownSeconds)
            return $"Waypoint cooldown ({WaypointCooldownSeconds - (now - lastWaypointSentAt):0.1}s).";

        if (!fusion.TryGetLocalSmallId(out var localId) || sendPlayerMetadataRequest == null)
            return "PlayerSender.SendPlayerMetadataRequest unavailable.";

        var cleanLabel = SanitizeLabel(label);
        waypointSequence++;
        var payload = string.Format(CultureInfo.InvariantCulture, "{0:0.00},{1:0.00},{2:0.00}|{3}|{4}",
            worldPos.x, worldPos.y, worldPos.z, cleanLabel, waypointSequence);

        try
        {
            sendPlayerMetadataRequest.Invoke(null, new object[] { localId, WaypointMetadataKey, payload });
            lastWaypointSentAt = now;
            activeLocalWaypoint = cleanLabel;
            activeLocalWaypointPos = worldPos;
            return $"Shared squad waypoint '{cleanLabel}' ({worldPos.x:0.1}, {worldPos.y:0.1}, {worldPos.z:0.1}).";
        }
        catch (Exception ex)
        {
            return "Waypoint broadcast failed: " + ex.GetBaseException().Message;
        }
    }

    internal string ClearMyWaypoint()
    {
        activeLocalWaypoint = "";
        activeLocalWaypointPos = null;
        if (!fusion.IsNetworked() || !fusion.TryGetLocalSmallId(out var localId) || sendPlayerMetadataRequest == null)
            return "Cleared local waypoint.";
        try
        {
            sendPlayerMetadataRequest.Invoke(null, new object[] { localId, WaypointMetadataKey, "" });
            return "Cleared shared squad waypoint.";
        }
        catch { return "Cleared local waypoint."; }
    }

    internal string WaypointSummary()
    {
        var remoteCount = RemoteWaypointCount;
        if (!settings.WaypointSyncEnabled.On) return remoteCount > 0 ? $"RX {remoteCount} (TX Off)" : "Opt-in Off";
        return activeLocalWaypointPos.HasValue ? $"TX '{activeLocalWaypoint}' · RX {remoteCount}" : $"Ready · RX {remoteCount}";
    }

    internal int RemoteWaypointCount
    {
        get { lock (syncLock) return remoteWaypoints.Count; }
    }

    internal void CopyWaypoints(List<SharedWaypoint> output)
    {
        output.Clear();
        if (!settings.ShowSquadWaypoints.On) return;
        lock (syncLock)
        {
            foreach (var wp in remoteWaypoints.Values)
                output.Add(wp);
        }
        if (activeLocalWaypointPos.HasValue)
            output.Add(new SharedWaypoint(255, "You", activeLocalWaypointPos.Value, activeLocalWaypoint, waypointSequence, NowSeconds));
    }

    internal SharedWaypoint? NearestOrLatestWaypoint()
    {
        lock (syncLock)
        {
            return remoteWaypoints.Values.OrderByDescending(w => w.UpdatedAt).FirstOrDefault();
        }
    }

    private void PollRemoteWaypoints(float now)
    {
        if (!settings.ShowSquadWaypoints.On)
        {
            lock (syncLock) remoteWaypoints.Clear();
            return;
        }

        var activeIds = new HashSet<byte>();
        foreach (var p in fusion.Players(checkGhost: false))
        {
            activeIds.Add(p.SmallId);
            var raw = ReadPlayerMetadataValue(p.PlayerIdObj, WaypointMetadataKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                lock (syncLock) remoteWaypoints.Remove(p.SmallId);
                continue;
            }

            if (TryParseWaypoint(raw, out var pos, out var label, out var rev))
            {
                lock (syncLock)
                {
                    if (!remoteWaypoints.TryGetValue(p.SmallId, out var prev) || prev.Revision != rev || Vector3.SqrMagnitude(prev.Position - pos) > 0.01f)
                        remoteWaypoints[p.SmallId] = new SharedWaypoint(p.SmallId, p.Name, pos, label, rev, now);
                }
            }
        }

        lock (syncLock)
        {
            foreach (var id in remoteWaypoints.Keys.ToArray())
            {
                if (!activeIds.Contains(id))
                    remoteWaypoints.Remove(id);
            }
        }
    }

    private string? ReadPlayerMetadataValue(object? pid, string key)
    {
        if (pid == null) return null;
        try
        {
            var pMeta = fusion.GetPlayerMetadataRoot(pid);
            if (pMeta == null) return null;
            if (metadataTryGet != null)
            {
                var args = new object?[] { key, null };
                if (metadataTryGet.Invoke(pMeta, args) is true)
                    return args[1] as string;
            }
            if (metadataGet != null)
                return metadataGet.Invoke(pMeta, new object[] { key }) as string;
        }
        catch { }
        return null;
    }

    private static bool TryParseWaypoint(string raw, out Vector3 pos, out string label, out long rev)
    {
        pos = Vector3.zero;
        label = "Rally";
        rev = 0;
        if (raw.Length > 120) return false;
        var parts = raw.Split('|');
        if (parts.Length < 2) return false;
        var coords = parts[0].Split(',');
        if (coords.Length != 3) return false;

        if (!float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            || !float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            || !float.TryParse(coords[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            return false;

        pos = new Vector3(x, y, z);
        if (!IsFiniteBounded(pos)) return false;

        label = SanitizeLabel(parts[1]);
        if (parts.Length >= 3)
            long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out rev);
        return true;
    }

    private static string SanitizeLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Rally";
        var filtered = new string(raw.Where(c => c >= ' ' && c <= '~' && c != '|').Take(20).ToArray()).Trim();
        return string.IsNullOrEmpty(filtered) ? "Rally" : filtered;
    }

    // ==================== Reflection / Deserialization Helpers ====================

    private bool TryReadReceived(object? boxedReceived, out byte? sender, out byte[]? bytes)
    {
        sender = null;
        bytes = null;
        if (boxedReceived == null) return false;
        try
        {
            sender = propReceivedSender?.GetValue(boxedReceived) as byte?;
            bytes = propReceivedBytes?.GetValue(boxedReceived) as byte[];
            return bytes != null;
        }
        catch { return false; }
    }

    private object? DeserializeNonGeneric(Type? dataType, byte[]? bytes)
    {
        if (dataType == null || bytes == null || netReaderCreate == null) return null;
        object? reader = null;
        try
        {
            reader = netReaderCreate.Invoke(null, new object[] { bytes });
            if (reader == null) return null;
            var obj = Activator.CreateInstance(dataType);
            if (obj == null) return null;
            // Call explicit INetSerializable.Serialize(INetSerializer) cleanly
            var serMethod = dataType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "Serialize" && m.GetParameters().Length == 1
                    && m.GetParameters()[0].ParameterType.IsInstanceOfType(reader));
            serMethod?.Invoke(obj, new[] { reader });
            return obj;
        }
        catch { return null; }
        finally
        {
            (reader as IDisposable)?.Dispose();
        }
    }

    private byte? ReadSmallIdFromNetworkPlayer(object? netPlayer)
    {
        if (netPlayer == null) return null;
        try
        {
            if (readNetPlayerId != null && readPlayerIdSmallId != null)
            {
                var pid = readNetPlayerId(netPlayer);
                return pid != null ? readPlayerIdSmallId(pid) : null;
            }
            if (propPlayerNetworkPlayerId != null && propPlayerIdSmallId != null)
            {
                var pid = propPlayerNetworkPlayerId.GetValue(netPlayer);
                return pid != null ? propPlayerIdSmallId.GetValue(pid) as byte? : null;
            }
        }
        catch { }
        return null;
    }

    private byte? ReadOwnerIdFromNetworkProp(object? netProp)
    {
        if (netProp == null) return null;
        try
        {
            if (readPropNetEntity != null && readEntityOwnerId != null && readPlayerIdSmallId != null)
            {
                var ent = readPropNetEntity(netProp);
                var pid = ent != null ? readEntityOwnerId(ent) : null;
                return pid != null ? readPlayerIdSmallId(pid) : null;
            }
            if (propPropNetworkEntity != null && propEntityOwnerId != null && propPlayerIdSmallId != null)
            {
                var ent = propPropNetworkEntity.GetValue(netProp);
                var pid = ent != null ? propEntityOwnerId.GetValue(ent) : null;
                return pid != null ? propPlayerIdSmallId.GetValue(pid) as byte? : null;
            }
        }
        catch { }
        return null;
    }

    private bool IsRigPoseCorrupt(object rigPose, out string detail)
    {
        detail = "";
        var pelvis = readRigPelvisPose?.Invoke(rigPose);
        if (pelvis != null && IsBodyPoseCorrupt(pelvis, "Pelvis", out detail))
            return true;

        if (readRigCrouch != null && !float.IsFinite(readRigCrouch(rigPose)))
        {
            detail = "RigPose.CrouchTarget non-finite";
            return true;
        }
        if (readRigFeetOffset != null && !float.IsFinite(readRigFeetOffset(rigPose)))
        {
            detail = "RigPose.FeetOffset non-finite";
            return true;
        }
        if (readRigHealth != null && !float.IsFinite(readRigHealth(rigPose)))
        {
            detail = "RigPose.Health non-finite";
            return true;
        }
        if (readRigMaxHealth != null && !float.IsFinite(readRigMaxHealth(rigPose)))
        {
            detail = "RigPose.MaxHealth non-finite";
            return true;
        }

        if (readRigTrackedPoints?.Invoke(rigPose) is Array points)
        {
            for (var i = 0; i < points.Length; i++)
            {
                var pt = points.GetValue(i);
                if (pt == null) continue;
                if (readTrackedPos != null)
                {
                    var lp = readTrackedPos(pt);
                    if (!IsFiniteVec(lp) || lp.sqrMagnitude > 2500f)
                    {
                        detail = $"TrackedPoint[{i}] invalid local pos {lp}";
                        return true;
                    }
                }
                if (readTrackedRot != null && !IsFiniteQuaternion(readTrackedRot(pt)))
                {
                    detail = $"TrackedPoint[{i}] invalid rotation";
                    return true;
                }
            }
        }
        return false;
    }

    private bool IsEntityPoseCorrupt(object entityPose, out string detail)
    {
        detail = "";
        if (readEntityBodies?.Invoke(entityPose) is Array bodies)
        {
            for (var i = 0; i < bodies.Length; i++)
            {
                var body = bodies.GetValue(i);
                if (body != null && IsBodyPoseCorrupt(body, $"Body[{i}]", out detail))
                    return true;
            }
        }
        return false;
    }

    private bool IsBodyPoseCorrupt(object bodyPose, string tag, out string detail)
    {
        detail = "";
        if (readBodyPos != null)
        {
            var pos = readBodyPos(bodyPose);
            if (!IsFiniteBounded(pos))
            {
                detail = $"{tag}.Position out-of-bounds/NaN ({pos})";
                return true;
            }
        }
        if (readBodyRot != null && !IsFiniteQuaternion(readBodyRot(bodyPose)))
        {
            detail = $"{tag}.Rotation invalid";
            return true;
        }
        if (readBodyVel != null && !IsFiniteVec(readBodyVel(bodyPose)))
        {
            detail = $"{tag}.Velocity non-finite";
            return true;
        }
        if (readBodyAngVel != null && !IsFiniteVec(readBodyAngVel(bodyPose)))
        {
            detail = $"{tag}.AngularVelocity non-finite";
            return true;
        }
        return false;
    }

    private static bool IsFiniteVec(Vector3 v) =>
        float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    private static bool IsFiniteBounded(Vector3 v) =>
        IsFiniteVec(v)
        && MathF.Abs(v.x) < WorldCoordLimit
        && MathF.Abs(v.y) < WorldCoordLimit
        && MathF.Abs(v.z) < WorldCoordLimit;

    private static bool IsFiniteQuaternion(Quaternion q)
    {
        if (!float.IsFinite(q.x) || !float.IsFinite(q.y) || !float.IsFinite(q.z) || !float.IsFinite(q.w))
            return false;
        var sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
        return sq > 1e-6f;
    }
}
