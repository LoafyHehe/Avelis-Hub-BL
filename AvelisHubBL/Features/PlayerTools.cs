using BoneLib;
using AvelisHubBL.Core;
using HarmonyLib;
using System.Reflection;
using UnityEngine;

namespace AvelisHubBL.Features;

internal sealed class PlayerTools(HubSettings initialSettings, FusionTools initialFusion, Func<bool> canModifyGameplay)
{
    private readonly HubSettings settings = initialSettings;
    private readonly FusionTools fusion = initialFusion;
    private readonly Func<bool> gameplayAllowed = canModifyGameplay;
    private readonly Func<object?, Component>? getRig = GameApi.Read<Component>(typeof(Player), "RigManager");
    private readonly Func<object?, Component>? getPhysics = GameApi.Read<Component>(typeof(Player), "PhysicsRig");
    private readonly Func<object?, Component>? getRemap = GameApi.Read<Component>(typeof(Player), "RemapRig");
    private readonly Func<object?, object>? getLeft = GameApi.Read<object>(typeof(Player), "LeftController");
    private readonly Func<object?, object>? getRight = GameApi.Read<object>(typeof(Player), "RightController");
    private readonly Func<object?, object>? getLeftHand = GameApi.Read<object>(typeof(Player), "LeftHand");
    private readonly Func<object?, object>? getRightHand = GameApi.Read<object>(typeof(Player), "RightHand");
    private readonly List<Collider> disabledColliders = new();
    private readonly List<Rigidbody> frozenBodies = new();
    private readonly List<Rigidbody> gravityDisabledBodies = new();
    private readonly Dictionary<Rigidbody, (float Drag, float AngularDrag)> qsRigidbodies = new();

    private Func<object?, object>? getHealth, getAvatar, getAttached, getGrounder, getTorso, getPhysG;
    private Func<object?, Rigidbody>? getPelvis, getFeetRb, getKneeRb;
    private Func<object?, Component>? getFeet, getKnee;
    private Func<object?, Collider>? getGroundedCollider;
    private Func<object?, object>? getLegLf, getLegRt, getLeftPhysHand, getRightPhysHand, getHandPhysHand;
    private Func<object?, bool>? buttonA, buttonB, triggerDown, triggerHeld, grounded, alive, readTorsoShutdown, readBallLoco, readDeathImminent;
    private Func<object?, float>? indexCurl;
    private Func<object?, Vector2>? stick;
    private Func<object?, Vector3>? readLocalVelocity;
    private Func<object?, object>? readHealthMode;
    private Action<object, object>? writeHealthMode;
    private Action<object, bool>? writeDeathImminent, writeInstaDying;
    private object? invincible;
    private Func<object?, float>? currHealth, maxHealth, readSpeed, readStrengthUpper, readStrengthLower, readVitality;
    private Action<object, float>? writeSpeed, writeHealth, writeStrengthUpper, writeStrengthLower, writeVitality;
    private Func<object?, float>? readPelvisForceMult;
    private Action<object, float>? writePelvisForceMult, writeArmMult;
    private MethodInfo? teleport, createTransform, resetPose, resetHands, hapticAction;
    private MethodInfo? shutdownRig, ragdollRig, turnOnRig, unRagdollRig, tryDetachHand, rigSwapAvatar, healthSetAvatar;
    private MethodInfo? disableBallLoco, physicalLegs, kinematicLegs, shutdownLimb, receiveAttack;
    private Func<object?, object>? remapRigs, getSubRigManager;
    private Func<object?, object>? marrowEntity;
    private Func<object?, Transform>? pressure;
    private Func<GameObject, object?>? lookupDamageReceiver;
    private Type? attackTypeClass, attackDamageEnum;
    private Component? physicsRig;
    private Component? rig;
    private object? protectedHealth, previousMode, modifiedAvatar, collisionAvatar, bothHands;
    private float previousSpeed, appliedSpeed;
    private float previousStrengthUp, previousStrengthLow, previousVitality;
    private float appliedStrengthMult = 1f, appliedVitalityMult = 1f;
    private float nextStatsRefreshAt;
    private bool strengthDirty, jumped, flightApplied, noclipApplied, freezeApplied, triggerLatched, mortalityOverridden, regenOverridden;
    private Vector3 smoothedFlightVel;
    private float qsLastCheckedScale = 1f;
    private bool qsPreviousEnabled, qsHasHooks, qsHooksInstalled;
    private readonly List<MethodInfo> qsPatchedTargets = new();
    private global::HarmonyLib.Harmony? qsHarmony;
    private static bool qsReturnScaled, qsForceDefaultTime;
    private Rigidbody? teleBody;
    private bool teleSavedGravity, teleWasHeld;
    private float teleDistance = 3f;
    private LineRenderer? teleLine, laserLineLeft, laserLineRight;
    private Material? fxLineMat;
    private float nextLaserDamageAt;
    private Vector3? savedPosition;
    private float savedHeight = 1.65f;
    private Vector3? leftClimbAnchor, rightClimbAnchor;
    private Vector3 lastLeftHandPos, lastRightHandPos, climbVelocity;
    private readonly Dictionary<int, (Vector3 Position, float Height, GameObject? Beacon)> savedCheckpoints = new();
    private static PlayerTools? active;

    private Func<object?, bool>? buttonADown, buttonBDown, thumbClickDown, gripButton;
    private MethodInfo? timeManagerResetMethod, timeManagerStaticReset;
    private Light? headLight;
    private bool airJumpTriggered, stickJumpLatched, menuOpenActive;
    private float lastChordTime = -10f, nextQuickBindAt, nextQuickBindPoll;

    internal event Action<string>? OnToast;
    internal bool IsFlying => settings.Flight.On;
    internal bool IsNoclip => settings.Noclip.On;

    internal bool CanJump { get; private set; }
    internal bool CanInput => buttonA != null && buttonB != null && (triggerDown != null || triggerHeld != null || indexCurl != null);
    internal bool CanFly => stick != null && getPelvis != null;
    internal bool CanTeleport => teleport != null && createTransform != null && remapRigs != null && pressure != null;
    internal bool CanGod => (invincible != null && writeHealthMode != null) || HasDamageGuard || CanHeal || fusion.CanMortalityOverride;
    internal bool HasDamageGuard { get; private set; }
    internal bool CanHeal => getHealth != null && maxHealth != null && writeHealth != null;
    internal bool CanSpeed => readSpeed != null && writeSpeed != null && getAvatar != null;
    internal bool CanStrength => readStrengthUpper != null && writeStrengthUpper != null && getAvatar != null;
    internal bool CanVitality => (readVitality != null && writeVitality != null && getAvatar != null) || fusion.CanVitalityOverride;
    internal bool CanRagdoll => shutdownRig != null && ragdollRig != null && turnOnRig != null && unRagdollRig != null;
    internal bool CanQuicksilver => getPelvis != null && writePelvisForceMult != null;
    internal bool HasSavedPosition => savedPosition.HasValue;
    internal string FlightModeLabel => ((int)MathF.Round(settings.FlightMode.Value)) switch
    {
        1 => "Hand-Aimed",
        2 => "Flat XZ",
        3 => "Flap / Thruster",
        _ => "3D Look"
    };
    internal string HealthRegenLabel => ((int)MathF.Round(settings.HealthRegenOverride.Value)) switch
    {
        1 => "Force ON",
        2 => "Force OFF",
        _ => "Server Default"
    };
    internal bool IsRagdolled
    {
        get
        {
            if (physicsRig == null) return false;
            try
            {
                var torso = getTorso?.Invoke(physicsRig);
                var shutdown = GameApi.Alive(torso) && readTorsoShutdown?.Invoke(torso) == true;
                var noLoco = readBallLoco != null && !readBallLoco(physicsRig);
                return shutdown || noLoco;
            }
            catch { return false; }
        }
    }
    internal string SavedPositionLabel => savedPosition.HasValue
        ? $"Saved ({savedPosition.Value.x:0.0}, {savedPosition.Value.y:0.0}, {savedPosition.Value.z:0.0})"
        : "No position saved";
    internal Transform? Head => Player.Head;
    internal bool IsRightWrist => settings.WristAnchor.Value switch
    {
        1f => false,
        2f => true,
        _ => settings.LeftHanded.On
    };
    internal Transform? LeftWrist => TransformOf(getLeft, getLeftHand);
    internal Transform? RightWrist => TransformOf(getRight, getRightHand);
    internal Transform? MenuWrist => IsRightWrist ? RightWrist : LeftWrist;
    internal Transform? Aim => settings.LeftHanded.On ? LeftWrist : RightWrist;
    internal GameObject? HeldLeft => Held(getLeftHand?.Invoke(null));
    internal GameObject? HeldRight => Held(getRightHand?.Invoke(null));

    private static Transform? TransformOf(Func<object?, object>? primary, Func<object?, object>? fallback)
    {
        if (primary?.Invoke(null) is Component p && p != null) return p.transform;
        if (fallback?.Invoke(null) is Component f && f != null) return f.transform;
        return null;
    }

    private GameObject? Held(object? hand)
    {
        if (!GameApi.Alive(hand) || getAttached == null) return null;
        return getAttached.Invoke(hand) as GameObject;
    }

    internal void Bind(global::HarmonyLib.Harmony harmony)
    {
        active = this;
        var rigType = GameApi.Marrow("RigManager");
        var physicsType = GameApi.Marrow("PhysicsRig");
        var controller = GameApi.MemberType(typeof(Player), "LeftController");
        var hand = GameApi.MemberType(typeof(Player), "LeftHand");
        var healthType = GameApi.MemberType(rigType, "health");
        var avatar = GameApi.MemberType(rigType, "avatar");
        var locomotion = GameApi.Marrow("Rig");
        var pose = GameApi.Marrow("Utilities.SimpleTransform");
        var torso = GameApi.MemberType(physicsType, "torso");
        var grounder = GameApi.MemberType(physicsType, "physG");

        getHealth = GameApi.Read<object>(rigType, "health");
        getAvatar = GameApi.Read<object>(rigType, "avatar");
        getAttached = GameApi.Read<object>(hand, "m_CurrentAttachedGO");
        getGrounder = GameApi.Read<object>(physicsType, "physG");
        getPhysG = getGrounder;
        grounded = GameApi.Read<bool>(grounder, "isGrounded");
        getGroundedCollider = GameApi.Read<Collider>(grounder, "_groundedCollider");
        getTorso = GameApi.Read<object>(physicsType, "torso");
        getPelvis = GameApi.Read<Rigidbody>(torso, "rbPelvis");
        getFeetRb = GameApi.Read<Rigidbody>(physicsType, "_feetRb");
        getKneeRb = GameApi.Read<Rigidbody>(physicsType, "_kneeRb");
        readTorsoShutdown = GameApi.Read<bool>(torso, "shutdown");
        readBallLoco = GameApi.Read<bool>(physicsType, "ballLocoEnabled");
        getFeet = GameApi.Read<Component>(physicsType, "feet");
        getKnee = GameApi.Read<Component>(physicsType, "knee");

        readPelvisForceMult = GameApi.Read<float>(physicsType, "_pelvisForceInternalMult");
        writePelvisForceMult = GameApi.Write<float>(physicsType, "_pelvisForceInternalMult");
        getLeftPhysHand = GameApi.Read<object>(physicsType, "leftHand");
        getRightPhysHand = GameApi.Read<object>(physicsType, "rightHand");
        getHandPhysHand = GameApi.Read<object>(hand, "physHand");
        var physHandType = GameApi.MemberType(hand, "physHand");
        writeArmMult = GameApi.Write<float>(physHandType, "armInternalMult");

        getLegLf = GameApi.Read<object>(physicsType, "legLf");
        getLegRt = GameApi.Read<object>(physicsType, "legRt");
        var legType = GameApi.MemberType(physicsType, "legLf");
        shutdownLimb = GameApi.Method(legType, "ShutdownLimb");
        disableBallLoco = GameApi.Method(physicsType, "DisableBallLoco");
        physicalLegs = GameApi.Method(physicsType, "PhysicalLegs");
        kinematicLegs = GameApi.Method(physicsType, "KinematicLegs");

        buttonA = GameApi.Call<bool>(GameApi.Method(controller, "GetAButton"));
        buttonB = GameApi.Call<bool>(GameApi.Method(controller, "GetBButton"));
        buttonADown = GameApi.Call<bool>(GameApi.Method(controller, "GetAButtonDown"));
        buttonBDown = GameApi.Call<bool>(GameApi.Method(controller, "GetBButtonDown"));
        thumbClickDown = GameApi.Call<bool>(GameApi.Method(controller, "GetThumbStickDown") ?? GameApi.Method(controller, "GetThumbStickButtonDown"));
        gripButton = GameApi.Call<bool>(GameApi.Method(controller, "GetSecondaryInteractionButton") ?? GameApi.Method(controller, "GetGripButton"));
        triggerDown = GameApi.Call<bool>(GameApi.Method(controller, "GetPrimaryInteractionButtonDown"));
        triggerHeld = GameApi.Call<bool>(GameApi.Method(controller, "GetPrimaryInteractionButton"));
        indexCurl = GameApi.Call<float>(GameApi.Method(controller, "GetIndexCurl"));
        readLocalVelocity = GameApi.Read<Vector3>(controller, "_localVelocity");
        stick = GameApi.Call<Vector2>(GameApi.Method(controller, "GetThumbStickAxis"))
            ?? GameApi.Call<Vector2>(GameApi.Method(controller, "GetThumbStick"))
            ?? GameApi.Read<Vector2>(controller, "ThumbStickAxis")
            ?? GameApi.Read<Vector2>(controller, "thumbstick");
        hapticAction = GameApi.Method(controller, "HapticAction", typeof(float), typeof(float), typeof(float), typeof(float));

        alive = GameApi.Read<bool>(healthType, "alive");
        readHealthMode = GameApi.Read<object>(healthType, "healthMode");
        writeHealthMode = GameApi.WriteBoxed(healthType, "healthMode");
        readDeathImminent = GameApi.Read<bool>(healthType, "deathIsImminent");
        writeDeathImminent = GameApi.Write<bool>(healthType, "deathIsImminent");
        writeInstaDying = GameApi.Write<bool>(healthType, "isInstaDying");
        var mode = GameApi.MemberType(healthType, "healthMode");
        if (mode?.IsEnum == true && Enum.IsDefined(mode, "Invincible"))
            invincible = Enum.Parse(mode, "Invincible");
        currHealth = GameApi.Read<float>(healthType, "curr_Health");
        maxHealth = GameApi.Read<float>(healthType, "max_Health");
        writeHealth = GameApi.Write<float>(healthType, "curr_Health");

        readSpeed = GameApi.Read<float>(avatar, "_speed");
        writeSpeed = GameApi.Write<float>(avatar, "_speed");
        readStrengthUpper = GameApi.Read<float>(avatar, "_strengthUpper");
        writeStrengthUpper = GameApi.Write<float>(avatar, "_strengthUpper");
        readStrengthLower = GameApi.Read<float>(avatar, "_strengthLower");
        writeStrengthLower = GameApi.Write<float>(avatar, "_strengthLower");
        readVitality = GameApi.Read<float>(avatar, "_vitality");
        writeVitality = GameApi.Write<float>(avatar, "_vitality");
        if (avatar != null)
        {
            rigSwapAvatar = GameApi.Method(rigType, "SwapAvatar", avatar);
            healthSetAvatar = GameApi.Method(healthType, "SetAvatar", avatar);
        }

        remapRigs = GameApi.Read<object>(rigType, "remapRigs");
        getSubRigManager = GameApi.Read<object>(locomotion, "manager");
        pressure = GameApi.Read<Transform>(locomotion, "centerOfPressure");
        marrowEntity = GameApi.Read<object>(physicsType, "marrowEntity");
        resetPose = GameApi.Method(GameApi.MemberType(physicsType, "marrowEntity"), "ResetPose", typeof(bool));
        shutdownRig = GameApi.Method(physicsType, "ShutdownRig");
        ragdollRig = GameApi.Method(physicsType, "RagdollRig");
        turnOnRig = GameApi.Method(physicsType, "TurnOnRig");
        unRagdollRig = GameApi.Method(physicsType, "UnRagdollRig");
        tryDetachHand = GameApi.Method(hand, "TryDetach");

        attackTypeClass = GameApi.Marrow("Combat.Attack");
        attackDamageEnum = GameApi.Marrow("Data.AttackType");
        var dmgRecvType = GameApi.Marrow("Combat.DamageReceiver") ?? GameApi.Marrow("DamageReceiver");
        if (dmgRecvType != null && attackTypeClass != null)
        {
            lookupDamageReceiver = GameApi.ComponentLookup(dmgRecvType, parents: true);
            receiveAttack = GameApi.Method(dmgRecvType, "ReceiveAttack", attackTypeClass);
        }

        var handedness = GameApi.Marrow("Interaction.Handedness");
        if (handedness?.IsEnum == true && Enum.IsDefined(handedness, "BOTH"))
        {
            resetHands = GameApi.Method(physicsType, "ResetHands", handedness);
            bothHands = Enum.Parse(handedness, "BOTH");
        }
        if (pose != null)
        {
            teleport = GameApi.Method(locomotion, "Teleport", pose, typeof(bool));
            createTransform = GameApi.Method(pose, "Create", typeof(Vector3), typeof(Quaternion));
        }

        var jump = GameApi.Unique(GameApi.Marrow("RemapRig"), "Jump");
        if (jump != null && grounded != null && getPelvis != null)
        {
            try
            {
                harmony.Patch(jump, prefix: new HarmonyMethod(typeof(PlayerTools), nameof(OnJump)));
                CanJump = true;
            }
            catch (Exception exception)
            {
                MelonLoader.MelonLogger.Warning("Avelis: jump hook unavailable: " + exception.Message);
            }
        }

        PatchHealthGuards(harmony, healthType);
        // Quicksilver hooks are lazy now — installed on first enable via
        // PatchQuicksilverHooks() from UpdateQuicksilver(), which creates a
        // dedicated Harmony instance for a surgical unpatch.

        var timeMgrType = GameApi.Marrow("TimeManager")
            ?? GameApi.Marrow("Utilities.TimeManager")
            ?? GameApi.Marrow("SceneStreaming.TimeManager");
        if (timeMgrType != null)
        {
            timeManagerResetMethod = GameApi.Method(timeMgrType, "SET_TIMESCALE", typeof(float))
                ?? GameApi.Method(timeMgrType, "SetTimeScale", typeof(float))
                ?? GameApi.Method(timeMgrType, "ResetTimeScale")
                ?? GameApi.Method(timeMgrType, "Reset");
            timeManagerStaticReset = timeManagerResetMethod;
        }

        var getADownMethod = GameApi.Method(controller, "GetAButtonDown");
        if (getADownMethod != null)
        {
            try { harmony.Patch(getADownMethod, prefix: new HarmonyMethod(typeof(PlayerTools), nameof(SuppressSlowMoAButton))); }
            catch (Exception ex) { MelonLoader.MelonLogger.Warning("Avelis: slowmo suppression hook skipped: " + ex.Message); }
        }
    }

    private void PatchHealthGuards(global::HarmonyLib.Harmony harmony, Type? healthType)
    {
        if (healthType == null) return;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var guardMethod = new HarmonyMethod(typeof(PlayerTools), nameof(GuardLocalHealth));
        var patched = 0;

        for (var type = healthType; type != null && type != typeof(object); type = type.BaseType)
        {
            foreach (var method in type.GetMethods(flags | BindingFlags.DeclaredOnly))
            {
                if (method.IsGenericMethodDefinition || method.IsSpecialName) continue;
                if (method.Name is not ("OnReceivedDamage" or "TAKEDAMAGE" or "ApplyKillDamage" or "Dying"))
                    continue;
                try
                {
                    harmony.Patch(method, prefix: guardMethod);
                    patched++;
                }
                catch (Exception ex)
                {
                    MelonLoader.MelonLogger.Warning($"Avelis: health guard {type.Name}.{method.Name} skipped: {ex.GetBaseException().Message}");
                }
            }
        }

        HasDamageGuard = patched > 0;
    }

    private object? CurrentHealth() => rig != null ? getHealth?.Invoke(rig) : null;

    private static bool GuardLocalHealth(object __instance)
    {
        var tools = active;
        if (tools == null || !tools.settings.God.On || !tools.gameplayAllowed())
            return true;
        var localHealth = tools.protectedHealth ?? tools.CurrentHealth();
        if (!GameApi.Alive(localHealth) || !SameObject(__instance, localHealth))
            return true;
        return false;
    }

    private static bool SuppressSlowMoAButton(object __instance, ref bool __result)
    {
        var tools = active;
        if (tools == null) return true;
        if (tools.IsChordOrMenuOpen())
        {
            __result = false;
            return false;
        }
        return true;
    }

    internal bool IsChordOrMenuOpen()
    {
        if (menuOpenActive) return true;
        if (Time.unscaledTime - lastChordTime < .50f) return true;
        if (ReadButton(getLeft, buttonB) || (settings.LeftHanded.On && ReadButton(getRight, buttonB))) return true;
        return false;
    }

    internal void CancelSlowMotion()
    {
        try
        {
            if (Time.timeScale < .995f)
            {
                Time.timeScale = 1f;
                Time.fixedDeltaTime = 0.01111111f;
            }
            if (timeManagerStaticReset != null)
            {
                if (timeManagerStaticReset.GetParameters().Length == 1)
                    timeManagerStaticReset.Invoke(null, new object[] { 1f });
                else
                    timeManagerStaticReset.Invoke(null, null);
            }
        }
        catch { }
    }

    internal void TriggerToast(string message) => OnToast?.Invoke(message);

    internal bool Chord
    {
        get
        {
            var isChord = (ReadButton(getLeft, buttonA) && ReadButton(getLeft, buttonB))
                || (settings.LeftHanded.On && ReadButton(getRight, buttonA) && ReadButton(getRight, buttonB));
            if (isChord)
            {
                lastChordTime = Time.unscaledTime;
                CancelSlowMotion();
            }
            return isChord;
        }
    }
    internal bool ConsumeSelect()
    {
        var pointer = (settings.LeftHanded.On ? getLeft : getRight)?.Invoke(null);
        if (!GameApi.Alive(pointer))
        {
            triggerLatched = false;
            return false;
        }
        if (indexCurl != null)
        {
            var curl = indexCurl(pointer);
            var held = triggerHeld?.Invoke(pointer) == true;
            if (triggerLatched)
            {
                if (curl < .35f && !held)
                    triggerLatched = false;
                return false;
            }
            if (curl >= .72f || triggerDown?.Invoke(pointer) == true)
            {
                triggerLatched = true;
                return true;
            }
            return false;
        }
        if (triggerHeld != null)
        {
            var held = triggerHeld(pointer);
            var edge = held && !triggerLatched;
            triggerLatched = held;
            return edge;
        }
        return triggerDown?.Invoke(pointer) == true;
    }

    internal bool IsSelectHeld()
    {
        var pointer = (settings.LeftHanded.On ? getLeft : getRight)?.Invoke(null);
        if (!GameApi.Alive(pointer)) return false;
        if (triggerHeld?.Invoke(pointer) == true) return true;
        return indexCurl != null && indexCurl(pointer) >= .62f;
    }

    internal void ResetSelect() => triggerLatched = false;

    internal string CycleFlightMode()
    {
        settings.FlightMode.Value = ((int)MathF.Round(settings.FlightMode.Value) + 1) % 4;
        settings.Save();
        return $"Flight mode: {FlightModeLabel}";
    }

    internal string CycleHealthRegenOverride()
    {
        settings.HealthRegenOverride.Value = ((int)MathF.Round(settings.HealthRegenOverride.Value) + 1) % 3;
        settings.Save();
        return $"Health regen: {HealthRegenLabel}";
    }

    internal void PulseHaptic(float duration = .025f, float amplitude = .22f)
    {
        if (hapticAction == null) return;
        try
        {
            var pointer = (settings.LeftHanded.On ? getLeft : getRight)?.Invoke(null);
            if (GameApi.Alive(pointer))
                hapticAction.Invoke(pointer, new object[] { 0f, duration, 160f, amplitude });
        }
        catch { }
    }

    private static bool ReadButton(Func<object?, object>? getter, Func<object?, bool>? read)
    {
        var controller = getter?.Invoke(null);
        return GameApi.Alive(controller) && read?.Invoke(controller) == true;
    }

    private Vector2 ReadStick(Func<object?, object>? getter)
    {
        var controller = getter?.Invoke(null);
        return GameApi.Alive(controller) ? stick?.Invoke(controller) ?? Vector2.zero : Vector2.zero;
    }

    private Rigidbody? Pelvis()
    {
        var torso = physicsRig != null ? getTorso?.Invoke(physicsRig) : null;
        return GameApi.Alive(torso) ? getPelvis?.Invoke(torso) : null;
    }

    internal void FixedUpdate(bool menuOpen)
    {
        menuOpenActive = menuOpen;
        if (menuOpen && Time.timeScale < .995f)
            CancelSlowMotion();

        var current = getRig?.Invoke(null);
        var currentPhysics = getPhysics?.Invoke(null);
        if (current != rig || currentPhysics != physicsRig)
        {
            Restore();
            rig = current;
            physicsRig = currentPhysics;
        }
        if (rig == null || physicsRig == null)
            return;

        UpdateHealth();
        UpdateAvatarStats();
        UpdatePhysicsModes();
        UpdateQuicksilver();
        UpdateHeadFlashlight();
        UpdateFollowPlayer();
        if (!menuOpen) UpdateQuickBinds();

        var jump = jumped;
        jumped = false;

        // Infinite air jump stick flick check. Perf: the grounder lookup is
        // an interop call chain; only pay it when air-jump is actually on.
        if (settings.InfiniteAirJump.On)
        {
            var grounder = getGrounder?.Invoke(physicsRig);
            var isGrounded = GameApi.Alive(grounder) && grounded?.Invoke(grounder) == true;
            if (!isGrounded)
            {
                var stickY = ReadStick(getRight).y;
                if (stickY > .68f)
                {
                    if (!stickJumpLatched)
                    {
                        stickJumpLatched = true;
                        airJumpTriggered = true;
                    }
                }
                else if (stickY < .25f)
                {
                    stickJumpLatched = false;
                }
            }
            else
            {
                stickJumpLatched = false;
            }
        }
        else
        {
            stickJumpLatched = false;
        }

        if (frozenBodies.Count != 0)
            return;
        if (settings.Flight.On || settings.Noclip.On)
        {
            UpdateFlight();
        }
        else
        {
            smoothedFlightVel = Vector3.zero;
            if (airJumpTriggered)
            {
                airJumpTriggered = false;
                var pelvis = Pelvis();
                if (pelvis != null && !pelvis.isKinematic)
                {
                    pelvis.velocity = new Vector3(pelvis.velocity.x, MathF.Max(pelvis.velocity.y, 0f) + 5.5f * settings.Jump.Value, pelvis.velocity.z);
                    PulseHaptic(.025f, .28f);
                }
            }
            else if (jump && settings.Jump.Value > 1f)
            {
                var pelvis = Pelvis();
                if (pelvis != null && !pelvis.isKinematic)
                    pelvis.AddForce(Vector3.up * (settings.Jump.Value - 1f) * 2.5f, ForceMode.VelocityChange);
            }
        }

        if (settings.ClimbAnySurface.On && !settings.Flight.On && !settings.Noclip.On)
            UpdateClimbAnySurface();

        UpdateTelekinesis(menuOpen);
        UpdateLaserEyes(menuOpen);
    }

    private void UpdateFlight()
    {
        var head = Head;
        var pelvis = Pelvis();
        if (head == null || pelvis == null || pelvis.isKinematic)
            return;

        // Boost via non-pointer hand trigger/index curl so clicking the VR menu never boosts accidentally
        var boostController = (settings.LeftHanded.On ? getRight : getLeft)?.Invoke(null);
        var boosting = GameApi.Alive(boostController)
            && (triggerHeld?.Invoke(boostController) == true || (indexCurl != null && indexCurl(boostController) >= .70f));
        var boostMult = boosting ? MathF.Max(1f, settings.FlightBoostMult.Value) : 1f;
        var mode = (int)MathF.Round(settings.FlightMode.Value);

        if (mode == 3)
        {
            // Flap / Thruster mode (FlappyLab-inspired arm velocity + gentle stick steering)
            pelvis.WakeUp();
            var strength = settings.FlySpeed.Value * boostMult * 11f;
            ApplyFlapForce(getLeft, LeftWrist, pelvis, strength);
            ApplyFlapForce(getRight, RightWrist, pelvis, strength);

            var steer = ReadStick(getLeft);
            if (steer.sqrMagnitude >= .04f)
            {
                var fwdXZ = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (fwdXZ.sqrMagnitude < .001f) fwdXZ = Vector3.forward;
                fwdXZ.Normalize();
                var sideXZ = Vector3.Cross(Vector3.up, fwdXZ).normalized;
                pelvis.AddForce((fwdXZ * steer.y + sideXZ * steer.x) * (settings.FlySpeed.Value * boostMult * 1.4f), ForceMode.Acceleration);
            }
            return;
        }

        var horizontal = ReadStick(getLeft);
        var vertical = ReadStick(getRight).y;
        if (Mathf.Abs(vertical) < .15f) vertical = 0f;
        if (horizontal.sqrMagnitude < .03f) horizontal = Vector2.zero;

        Vector3 forward;
        Vector3 side;
        if (mode == 1 && Aim != null)
        {
            // Hand-Aimed 3D steering
            forward = Aim.forward.sqrMagnitude > .001f ? Aim.forward.normalized : head.forward.normalized;
            side = Vector3.Cross(Vector3.up, forward);
            if (side.sqrMagnitude < .001f) side = Aim.right;
            side.Normalize();
        }
        else if (mode == 2)
        {
            // Flat XZ
            forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < .001f) forward = Vector3.ProjectOnPlane(head.up, Vector3.up);
            if (forward.sqrMagnitude < .001f) forward = Vector3.forward;
            forward.Normalize();
            side = Vector3.Cross(Vector3.up, forward).normalized;
        }
        else
        {
            // 0: 3D Look (default upgraded smooth flight)
            forward = head.forward.sqrMagnitude > .001f ? head.forward.normalized : Vector3.forward;
            side = head.right.sqrMagnitude > .001f ? head.right.normalized : Vector3.right;
        }

        var desiredInput = forward * horizontal.y + side * horizontal.x + Vector3.up * vertical;
        var hasInput = desiredInput.sqrMagnitude > .002f;
        var desired = Vector3.ClampMagnitude(desiredInput, 1f) * (settings.FlySpeed.Value * boostMult);

        var response = hasInput ? 12f : 9f;
        var blend = 1f - Mathf.Exp(-response * Time.fixedDeltaTime);
        smoothedFlightVel = Vector3.Lerp(smoothedFlightVel, desired, blend);
        if (!hasInput && smoothedFlightVel.sqrMagnitude < .001f)
            smoothedFlightVel = Vector3.zero;

        pelvis.WakeUp();
        pelvis.velocity = smoothedFlightVel;
        pelvis.angularVelocity = Vector3.zero;

        for (var i = 0; i < gravityDisabledBodies.Count; i++)
        {
            var rb = gravityDisabledBodies[i];
            if (rb == null || rb.isKinematic || ReferenceEquals(rb, pelvis)) continue;
            rb.velocity = smoothedFlightVel;
            rb.angularVelocity = Vector3.zero;
        }
    }

    private void ApplyFlapForce(Func<object?, object>? controllerGetter, Transform? handTr, Rigidbody pelvis, float strength)
    {
        var controller = controllerGetter?.Invoke(null);
        if (!GameApi.Alive(controller) || handTr == null || readLocalVelocity == null) return;
        try
        {
            var vel = readLocalVelocity(controller);
            if (vel.y >= -.35f) return;
            var flap = new Vector3(vel.x, Mathf.Min(vel.y, 0f), vel.z) * (pelvis.mass * strength);
            var upward = Vector3.up * MathF.Abs(flap.y);
            var thrust = Vector3.Project(-flap, handTr.forward) * .35f;
            pelvis.AddForce(upward + thrust, ForceMode.Force);
        }
        catch { }
    }

    private static void OnJump(object __instance)
    {
        var tools = active;
        if (tools == null || !tools.gameplayAllowed() ||
            (__instance as Component) != tools.getRemap?.Invoke(null) || tools.physicsRig == null)
            return;
        var grounder = tools.getGrounder?.Invoke(tools.physicsRig);
        var isGrounded = GameApi.Alive(grounder) && tools.grounded?.Invoke(grounder) == true;
        if (isGrounded)
        {
            tools.jumped = tools.settings.Jump.Value > 1f;
        }
        else if (tools.settings.InfiniteAirJump.On)
        {
            tools.airJumpTriggered = true;
        }
    }

    private void UpdateHealth()
    {
        // Perf: with no health feature engaged this method is a no-op, but it
        // still cost several reflection/interop calls per physics tick
        // (IsNetworked, getHealth, mode reads). All of the restore paths
        // guarded below early-out on the same flags, so skipping when
        // everything is clean is behaviour-identical.
        var regenMode = (int)MathF.Round(settings.HealthRegenOverride.Value);
        if (regenMode == 0
            && !regenOverridden
            && !mortalityOverridden
            && !settings.God.On
            && protectedHealth == null)
        {
            return;
        }
        if (fusion.CanRegenerationOverride && (fusion.IsNetworked() || fusion.Detected))
        {
            if (regenMode == 0 && regenOverridden)
            {
                fusion.TrySetRegenerationOverride(null);
                regenOverridden = false;
            }
            else if (regenMode != 0)
            {
                if (fusion.TrySetRegenerationOverride(regenMode == 1))
                    regenOverridden = true;
            }
        }

        if (!settings.God.On || !CanGod)
        {
            RestoreHealth();
            return;
        }

        var health = getHealth?.Invoke(rig);
        if (!GameApi.Alive(health))
        {
            RestoreHealth();
            return;
        }

        if (!SameObject(health, protectedHealth))
        {
            RestoreHealth();
            protectedHealth = health;
            previousMode = readHealthMode?.Invoke(health);
        }

        // LabFusion LocalHealth.MortalityOverride = false prevents OnOverrideHealth from reverting
        // healthMode to Mortal AND prevents PlayerHealthPatches.Dying from triggering Knockout blackouts.
        if (fusion.CanMortalityOverride && (fusion.IsNetworked() || fusion.Detected))
        {
            if (fusion.TrySetMortalityOverride(false))
                mortalityOverridden = true;
        }

        if (invincible != null && writeHealthMode != null && readHealthMode != null && !Equals(readHealthMode(health!), invincible))
            writeHealthMode(health!, invincible);

        if (maxHealth != null && writeHealth != null && currHealth != null)
        {
            var max = maxHealth(health);
            if (max > 0f && currHealth(health) < max)
                writeHealth(health!, max);
        }

        if (readDeathImminent?.Invoke(health) == true)
        {
            writeDeathImminent?.Invoke(health!, false);
            writeInstaDying?.Invoke(health!, false);
        }
    }

    internal string Heal()
    {
        var health = rig != null ? getHealth?.Invoke(rig) : null;
        if (!CanHeal || !GameApi.Alive(health))
            return "No local player rig to heal.";

        if (fusion.IsNetworked() && fusion.TryFullHeal())
        {
            fusion.ClearBlindAndKnockout();
            return "Health restored (Fusion).";
        }

        if (alive?.Invoke(health) == false)
        {
            writeDeathImminent?.Invoke(health!, false);
            writeInstaDying?.Invoke(health!, false);
        }
        writeHealth!(health!, maxHealth!(health));
        return "Health restored.";
    }

    internal string ToggleRagdoll()
    {
        if (!CanRagdoll || physicsRig == null)
            return "Ragdoll controls unavailable on this rig.";

        var targetState = !IsRagdolled;
        try
        {
            if (targetState)
            {
                if (settings.ArmControlRagdoll.On)
                {
                    ragdollRig!.Invoke(physicsRig, null);
                    disableBallLoco?.Invoke(physicsRig, null);
                    physicalLegs?.Invoke(physicsRig, null);
                    if (getLegLf?.Invoke(physicsRig) is { } ll && GameApi.Alive(ll)) shutdownLimb?.Invoke(ll, null);
                    if (getLegRt?.Invoke(physicsRig) is { } lr && GameApi.Alive(lr)) shutdownLimb?.Invoke(lr, null);
                    return "Arm-Control Ragdoll ON (legs limp, arms free).";
                }

                if (fusion.IsNetworked() && fusion.TrySetRagdoll(true))
                    return "Ragdolled (Fusion).";
                shutdownRig!.Invoke(physicsRig, null);
                ragdollRig!.Invoke(physicsRig, null);
                return "Ragdolled local player.";
            }

            if (fusion.IsNetworked())
                fusion.TrySetRagdoll(false);
            turnOnRig!.Invoke(physicsRig, null);
            unRagdollRig!.Invoke(physicsRig, null);
            kinematicLegs?.Invoke(physicsRig, null);

            // Anti-launch fix: sync feet/knee transforms to pelvis and damp residual impulse spikes
            var pelvis = Pelvis();
            if (pelvis != null)
            {
                var pos = pelvis.transform.position;
                var rot = pelvis.transform.rotation;
                if (getKnee?.Invoke(physicsRig) is Component knee && knee != null)
                    knee.transform.SetPositionAndRotation(pos, rot);
                if (getFeet?.Invoke(physicsRig) is Component feet && feet != null)
                    feet.transform.SetPositionAndRotation(pos, rot);
                pelvis.velocity = Vector3.ClampMagnitude(pelvis.velocity, 1.5f);
                if (getFeetRb?.Invoke(physicsRig) is { } frb && frb != null) frb.velocity = Vector3.zero;
                if (getKneeRb?.Invoke(physicsRig) is { } krb && krb != null) krb.velocity = Vector3.zero;
            }
            return "Unragdolled cleanly.";
        }
        catch (Exception ex)
        {
            return "Ragdoll toggle failed: " + ex.GetBaseException().Message;
        }
    }

    internal string UnstuckHands()
    {
        if (physicsRig == null)
            return "Local rig not ready.";

        var actions = 0;
        try
        {
            if (tryDetachHand != null)
            {
                if (getLeftHand?.Invoke(null) is { } lh && GameApi.Alive(lh))
                {
                    tryDetachHand.Invoke(lh, null);
                    actions++;
                }
                if (getRightHand?.Invoke(null) is { } rh && GameApi.Alive(rh))
                {
                    tryDetachHand.Invoke(rh, null);
                    actions++;
                }
            }
            if (bothHands != null && resetHands != null)
            {
                resetHands.Invoke(physicsRig, new[] { bothHands });
                actions++;
            }
            if (fusion.TryClearConstraints())
                actions++;
            if (resetPose != null && marrowEntity?.Invoke(physicsRig) is { } entity && GameApi.Alive(entity))
            {
                resetPose.Invoke(entity, new object[] { true });
                actions++;
            }
            if (IsRagdolled && CanRagdoll)
            {
                turnOnRig!.Invoke(physicsRig, null);
                unRagdollRig!.Invoke(physicsRig, null);
                actions++;
            }
        }
        catch (Exception ex)
        {
            return "Unstuck error: " + ex.GetBaseException().Message;
        }

        return actions > 0 ? "Hands detached and rig posture reset." : "No hand reset action available.";
    }

    internal string SaveCheckpoint(int slot = 1, bool dropBeacon = true)
    {
        var head = Head;
        if (physicsRig == null || head == null || pressure == null)
            return "Local rig not ready.";
        var cop = pressure(physicsRig);
        if (cop == null)
            return "Center of pressure unavailable.";
        var pos = cop.position + Vector3.up * .04f;
        var height = Mathf.Clamp(head.position.y - cop.position.y, .95f, 2.2f);
        savedPosition = pos;
        savedHeight = height;

        GameObject? beacon = null;
        if (dropBeacon)
        {
            if (savedCheckpoints.TryGetValue(slot, out var existing) && existing.Beacon != null)
                UnityEngine.Object.Destroy(existing.Beacon);

            beacon = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            beacon.name = $"Avelis_Checkpoint_{slot}";
            beacon.transform.position = pos;
            beacon.transform.localScale = new Vector3(.30f, .035f, .30f);
            if (beacon.GetComponent<Collider>() is { } col) col.enabled = false;
            if (beacon.GetComponent<MeshRenderer>() is { } mr)
            {
                var mat = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default"));
                mat.color = new Color(.22f, .85f, 1f, .92f);
                mr.material = mat;
            }
        }

        savedCheckpoints[slot] = (pos, height, beacon);
        return $"Saved checkpoint #{slot} ({pos.x:0.0}, {pos.y:0.0}, {pos.z:0.0}){(dropBeacon ? " [marker dropped]" : "")}.";
    }

    internal string ReturnToSavedPosition() => ReturnToCheckpoint(1);

    internal string ReturnToCheckpoint(int slot = 1)
    {
        if (savedCheckpoints.TryGetValue(slot, out var cp))
            return TeleportTo(cp.Position, cp.Height);
        if (savedPosition.HasValue)
            return TeleportTo(savedPosition.Value, savedHeight);
        return $"No checkpoint saved in slot #{slot}.";
    }

    internal string ClearCheckpointMarkers()
    {
        var count = 0;
        foreach (var cp in savedCheckpoints.Values)
        {
            if (cp.Beacon != null)
            {
                UnityEngine.Object.Destroy(cp.Beacon);
                count++;
            }
        }
        savedCheckpoints.Clear();
        savedPosition = null;
        return $"Cleared {count} checkpoint marker(s).";
    }

    private float ReadCurl(Func<object?, object>? getter)
    {
        var controller = getter?.Invoke(null);
        return GameApi.Alive(controller) && indexCurl != null ? indexCurl(controller) : 0f;
    }

    private void UpdateClimbAnySurface()
    {
        var pelvis = Pelvis();
        if (pelvis == null || pelvis.isKinematic) return;

        var leftWrist = LeftWrist;
        var rightWrist = RightWrist;
        var lCurl = ReadCurl(getLeft);
        var rCurl = ReadCurl(getRight);

        var lGrip = lCurl >= .50f || ReadButton(getLeft, triggerHeld);
        var rGrip = rCurl >= .50f || ReadButton(getRight, triggerHeld);

        var climbed = false;
        var handDeltaTotal = Vector3.zero;

        if (leftWrist != null)
        {
            var touching = Physics.CheckSphere(leftWrist.position, .25f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (lGrip && touching)
            {
                if (!leftClimbAnchor.HasValue)
                    leftClimbAnchor = leftWrist.position;
                var delta = leftClimbAnchor.Value - leftWrist.position;
                handDeltaTotal += delta;
                leftClimbAnchor = leftWrist.position;
                climbed = true;
            }
            else
            {
                leftClimbAnchor = null;
            }
            lastLeftHandPos = leftWrist.position;
        }

        if (rightWrist != null)
        {
            var touching = Physics.CheckSphere(rightWrist.position, .25f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (rGrip && touching)
            {
                if (!rightClimbAnchor.HasValue)
                    rightClimbAnchor = rightWrist.position;
                var delta = rightClimbAnchor.Value - rightWrist.position;
                handDeltaTotal += delta;
                rightClimbAnchor = rightWrist.position;
                climbed = true;
            }
            else
            {
                rightClimbAnchor = null;
            }
            lastRightHandPos = rightWrist.position;
        }

        if (climbed && handDeltaTotal.sqrMagnitude > 0.00001f)
        {
            pelvis.position += handDeltaTotal;
            pelvis.velocity = Vector3.zero;
            climbVelocity = handDeltaTotal / Time.fixedDeltaTime;
        }
        else if (!climbed && climbVelocity.sqrMagnitude > 0.4f)
        {
            pelvis.AddForce(Vector3.ClampMagnitude(climbVelocity, 8f), ForceMode.VelocityChange);
            climbVelocity = Vector3.zero;
        }
    }

    private void UpdateAvatarStats()
    {
        var speedMult = settings.Speed.Value;
        var strengthMult = settings.Strength.Value;
        var vitalityMult = settings.Vitality.Value;

        if (speedMult == 1f && strengthMult == 1f && vitalityMult == 1f)
        {
            RestoreAvatarStats();
            return;
        }

        if (getAvatar == null) return;
        var avatar = getAvatar(rig);
        if (!GameApi.Alive(avatar))
        {
            RestoreAvatarStats();
            return;
        }

        if (!SameObject(avatar, modifiedAvatar))
        {
            RestoreAvatarStats();
            modifiedAvatar = avatar;
            previousSpeed = readSpeed != null ? readSpeed(avatar) : 1f;
            appliedSpeed = previousSpeed;
            previousStrengthUp = readStrengthUpper != null ? readStrengthUpper(avatar) : 1f;
            previousStrengthLow = readStrengthLower != null ? readStrengthLower(avatar) : 1f;
            previousVitality = readVitality != null ? readVitality(avatar) : 1f;
            appliedStrengthMult = 1f;
            appliedVitalityMult = 1f;
            strengthDirty = false;
        }

        if (CanSpeed && writeSpeed != null)
        {
            var desiredSpeed = previousSpeed * speedMult;
            if (!Mathf.Approximately(desiredSpeed, appliedSpeed))
            {
                writeSpeed(avatar!, desiredSpeed);
                appliedSpeed = desiredSpeed;
            }
        }

        if (CanStrength && writeStrengthUpper != null && !Mathf.Approximately(strengthMult, appliedStrengthMult))
        {
            writeStrengthUpper(avatar!, previousStrengthUp * strengthMult);
            writeStrengthLower?.Invoke(avatar!, previousStrengthLow * strengthMult);
            appliedStrengthMult = strengthMult;
            strengthDirty = true;
            nextStatsRefreshAt = Time.unscaledTime + .22f;
        }

        if (!Mathf.Approximately(vitalityMult, appliedVitalityMult))
        {
            var targetVit = previousVitality * vitalityMult;
            if (fusion.IsNetworked() && fusion.CanVitalityOverride)
                fusion.TrySetVitalityOverride(Mathf.Approximately(vitalityMult, 1f) ? null : targetVit);
            else if (writeVitality != null)
            {
                writeVitality(avatar!, targetVit);
                var health = getHealth?.Invoke(rig);
                if (GameApi.Alive(health))
                    healthSetAvatar?.Invoke(health!, new[] { avatar! });
            }
            appliedVitalityMult = vitalityMult;
        }

        if (strengthDirty && Time.unscaledTime >= nextStatsRefreshAt)
        {
            strengthDirty = false;
            try
            {
                if (rig != null && rigSwapAvatar != null)
                    rigSwapAvatar.Invoke(rig, new[] { avatar! });
            }
            catch { }
        }
    }

    private void UpdatePhysicsModes()
    {
        var wantFlight = settings.Flight.On || settings.Noclip.On;
        if (wantFlight || settings.Freeze.On)
        {
            var avatar = getAvatar?.Invoke(rig);
            if (!SameObject(collisionAvatar, avatar))
            {
                RestoreGravity();
                RestoreColliders();
                RestoreBodies();
                collisionAvatar = avatar;
            }
        }
        else
            collisionAvatar = null;

        if (wantFlight != flightApplied)
        {
            RestoreGravity();
            flightApplied = wantFlight;
            if (flightApplied && physicsRig != null)
            {
                foreach (var body in physicsRig.GetComponentsInChildren<Rigidbody>(true))
                {
                    if (body != null && body.useGravity)
                    {
                        gravityDisabledBodies.Add(body);
                        body.useGravity = false;
                    }
                }
            }
        }
        if (settings.Noclip.On != noclipApplied)
        {
            RestoreColliders();
            noclipApplied = settings.Noclip.On;
            if (noclipApplied && physicsRig != null)
                foreach (var collider in physicsRig.GetComponentsInChildren<Collider>(true))
                    if (collider != null && collider.enabled && !collider.isTrigger)
                    {
                        disabledColliders.Add(collider);
                        collider.enabled = false;
                    }
        }
        if (settings.Freeze.On != freezeApplied)
        {
            RestoreBodies();
            freezeApplied = settings.Freeze.On;
            if (freezeApplied && physicsRig != null)
                foreach (var body in physicsRig.GetComponentsInChildren<Rigidbody>(true))
                    if (body != null && !body.isKinematic)
                    {
                        frozenBodies.Add(body);
                        body.velocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                        body.isKinematic = true;
                    }
        }
    }

    internal string Teleport()
    {
        var head = Head;
        if (!CanTeleport || rig == null || physicsRig == null || head == null || freezeApplied)
            return "Teleport unavailable for this rig.";
        var distance = settings.Teleport.Value;
        if (TryRay(head.position, head.forward, distance, out var obstruction))
            distance = obstruction.distance - .55f;
        if (distance < .65f)
            return "Teleport blocked by nearby geometry.";
        var face = head.position + head.forward * distance;
        if (!TryRay(face + Vector3.up * .35f, Vector3.down, 4f, out var floor) || floor.normal.y < .65f)
            return "No walkable landing in range.";

        return TeleportTo(floor.point + Vector3.up * .05f, head.position.y - (pressure!(physicsRig)?.position.y ?? head.position.y));
    }

    internal string TeleportTo(Vector3 target, float bodyHeight = 1.65f)
    {
        if (!CanTeleport || rig == null || physicsRig == null || freezeApplied)
            return "Teleport unavailable for this rig.";
        var centerOfPressure = pressure!(physicsRig);
        if (centerOfPressure == null) return "The local rig has no pressure center yet.";
        const float radius = .24f;
        var height = Mathf.Clamp(bodyHeight, .95f, 2f);
        foreach (var collider in Physics.OverlapCapsule(target + Vector3.up * (radius + .06f), target + Vector3.up * (height - radius + .08f), radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (collider != null && !PartOfRig(collider.transform))
                return "Teleport blocked: not enough clearance.";
        var others = GameApi.Items(remapRigs!(rig)).OfType<Component>().Where(component => component != null && component != physicsRig).ToArray();
        if (resetPose != null && marrowEntity?.Invoke(physicsRig) is { } entity && GameApi.Alive(entity))
        {
            resetPose.Invoke(entity, new object[] { true });
            centerOfPressure.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }
        MoveRig(physicsRig, target);
        if (bothHands != null) resetHands?.Invoke(physicsRig, new[] { bothHands });
        foreach (var other in others)
            MoveRig(other, target);
        return "Teleported.";
    }

    private void MoveRig(Component component, Vector3 location)
    {
        var center = pressure!(component);
        if (center == null)
            return;
        var offset = createTransform!.Invoke(null, new object[] { location - center.position, Quaternion.identity });
        teleport!.Invoke(component, new[] { offset, (object)true });
    }

    internal bool TryRay(Vector3 origin, Vector3 direction, float distance, out RaycastHit closest)
    {
        closest = default;
        var nearest = distance;
        var found = false;
        foreach (var hit in Physics.RaycastAll(origin, direction, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= nearest || hit.collider == null || PartOfRig(hit.collider.transform))
                continue;
            closest = hit;
            nearest = hit.distance;
            found = true;
        }
        return found;
    }

    internal bool PartOfRig(Transform target) => rig != null && target.IsChildOf(rig.transform);

    internal static bool SameObject(object? left, object? right) => left is UnityEngine.Object unity && right is UnityEngine.Object other
        ? unity == other : ReferenceEquals(left, right);

    private void RestoreHealth()
    {
        if (mortalityOverridden)
        {
            fusion.TrySetMortalityOverride(null);
            mortalityOverridden = false;
        }
        if (regenOverridden)
        {
            fusion.TrySetRegenerationOverride(null);
            regenOverridden = false;
        }
        if (GameApi.Alive(protectedHealth) && previousMode != null && Equals(readHealthMode?.Invoke(protectedHealth), invincible))
            writeHealthMode?.Invoke(protectedHealth!, previousMode);
        protectedHealth = null;
        previousMode = null;
    }

    private void RestoreAvatarStats()
    {
        if (GameApi.Alive(modifiedAvatar))
        {
            if (readSpeed != null && Mathf.Approximately(readSpeed(modifiedAvatar), appliedSpeed))
                writeSpeed?.Invoke(modifiedAvatar!, previousSpeed);
            if (!Mathf.Approximately(appliedStrengthMult, 1f) && writeStrengthUpper != null)
            {
                writeStrengthUpper(modifiedAvatar!, previousStrengthUp);
                writeStrengthLower?.Invoke(modifiedAvatar!, previousStrengthLow);
                try
                {
                    if (rig != null && rigSwapAvatar != null)
                        rigSwapAvatar.Invoke(rig, new[] { modifiedAvatar! });
                }
                catch { }
            }
            if (!Mathf.Approximately(appliedVitalityMult, 1f) && writeVitality != null)
            {
                writeVitality(modifiedAvatar!, previousVitality);
                var health = rig != null ? getHealth?.Invoke(rig) : null;
                if (GameApi.Alive(health))
                    healthSetAvatar?.Invoke(health!, new[] { modifiedAvatar! });
            }
        }
        if (!Mathf.Approximately(appliedVitalityMult, 1f) && fusion.CanVitalityOverride)
            fusion.TrySetVitalityOverride(null);

        modifiedAvatar = null;
        appliedStrengthMult = 1f;
        appliedVitalityMult = 1f;
        strengthDirty = false;
    }

    private void RestoreGravity()
    {
        foreach (var body in gravityDisabledBodies)
            if (body != null)
                body.useGravity = true;
        gravityDisabledBodies.Clear();
        flightApplied = false;
    }

    private void RestoreColliders()
    {
        foreach (var collider in disabledColliders)
            if (collider != null)
                collider.enabled = true;
        disabledColliders.Clear();
        noclipApplied = false;
    }

    private void RestoreBodies()
    {
        foreach (var body in frozenBodies)
            if (body != null)
                body.isKinematic = false;
        frozenBodies.Clear();
        freezeApplied = false;
    }

    // ─── Quicksilver Bullet-Time (Lakatrazz/Quicksilver) ───

    // Perf: Harmony detours on Time.deltaTime / fixedDeltaTime / timeScale
    // getters used to be installed permanently at startup — even with
    // Quicksilver OFF. Those getters are among the most-called APIs in the
    // engine (every game script reading time pays a native→managed trampoline
    // through our postfix). That constant overhead is the prime suspect for
    // the "constant ~19 fps" report. Now the hooks are lazy: installed on the
    // first Quicksilver enable, fully unpatched when it is turned off. A
    // dedicated Harmony instance ("AvelisHubBL.Quicksilver") makes the
    // unpatch surgical — it can never touch another mod's patches.
    private void PatchQuicksilverHooks()
    {
        if (qsHooksInstalled) return;
        qsHarmony ??= new global::HarmonyLib.Harmony("AvelisHubBL.Quicksilver");
        var harmonyForPatch = qsHarmony;
        var patched = 0;
        void TryPatch(MethodInfo? target, string? prefixName = null, string? postfixName = null)
        {
            if (target == null) return;
            try
            {
                var pre = prefixName != null ? new HarmonyMethod(typeof(PlayerTools), prefixName) : null;
                var post = postfixName != null ? new HarmonyMethod(typeof(PlayerTools), postfixName) : null;
                harmonyForPatch.Patch(target, prefix: pre, postfix: post);
                patched++;
                qsPatchedTargets.Add(target);
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Warning($"Avelis: Quicksilver hook {target.DeclaringType?.Name}.{target.Name} skipped: {ex.GetBaseException().Message}");
            }
        }

        var openCtrl = GameApi.Marrow("OpenControllerRig");
        var remapType = GameApi.Marrow("RemapRig");
        var hgSolve = GameApi.Marrow("HandgunVirtualController");
        var rfSolve = GameApi.Marrow("RifleVirtualController");

        if (openCtrl != null)
        {
            TryPatch(GameApi.Method(openCtrl, "UpdateHeptaBody", typeof(float)), nameof(QsUpdateHeptaPrefix));
            TryPatch(GameApi.Method(openCtrl, "OnEarlyUpdate"), nameof(QsOpenEarlyPrefix), nameof(QsClearTimeFlagsPostfix));
        }
        if (remapType != null)
            TryPatch(GameApi.Method(remapType, "OnEarlyUpdate"), nameof(QsRemapEarlyPrefix), nameof(QsClearTimeFlagsPostfix));

        if (hgSolve != null)
        {
            foreach (var m in hgSolve.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.Name == "OnVirtualControllerSolve")
                    TryPatch(m, nameof(QsScaledTimePrefix), nameof(QsClearTimeFlagsPostfix));
        }
        if (rfSolve != null)
        {
            foreach (var m in rfSolve.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.Name == "OnVirtualControllerSolve")
                    TryPatch(m, nameof(QsScaledTimePrefix), nameof(QsClearTimeFlagsPostfix));
        }

        TryPatch(typeof(Time).GetProperty("deltaTime", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod(), postfixName: nameof(QsGetDeltaTimePostfix));
        TryPatch(typeof(Time).GetProperty("fixedDeltaTime", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod(), postfixName: nameof(QsGetFixedDeltaTimePostfix));
        TryPatch(typeof(Time).GetProperty("timeScale", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod(), postfixName: nameof(QsGetTimeScalePostfix));
        qsHasHooks = patched > 0;
        qsHooksInstalled = patched > 0;
    }

    private void UnpatchQuicksilverHooks()
    {
        if (!qsHooksInstalled) return;
        foreach (var target in qsPatchedTargets)
        {
            if (target == null) continue;
            try { qsHarmony?.Unpatch(target, HarmonyPatchType.All, "AvelisHubBL.Quicksilver"); }
            catch { }
        }
        qsPatchedTargets.Clear();
        qsHooksInstalled = false;
        qsHasHooks = false;
    }

    private static bool IsQuicksilverRunning => active != null && active.settings.Quicksilver.On && active.gameplayAllowed() && active.rig != null;

    private bool IsMainSubRig(object instance)
    {
        if (rig == null || getSubRigManager == null || !GameApi.Alive(instance)) return false;
        try { return SameObject(getSubRigManager(instance), rig); }
        catch { return false; }
    }

    private static void QsUpdateHeptaPrefix(object __instance, ref float __0)
    {
        if (!IsQuicksilverRunning || !active!.IsMainSubRig(__instance)) return;
        var ts = ReadRealTimeScale();
        if (ts > .01f && ts < .999f)
            __0 /= ts;
    }

    private static void QsOpenEarlyPrefix(object __instance)
    {
        if (!IsQuicksilverRunning || !active!.IsMainSubRig(__instance)) return;
        qsReturnScaled = true;
        qsForceDefaultTime = true;
    }

    private static void QsRemapEarlyPrefix(object __instance)
    {
        if (!IsQuicksilverRunning || !active!.IsMainSubRig(__instance)) return;
        qsReturnScaled = true;
    }

    private static void QsScaledTimePrefix()
    {
        if (!IsQuicksilverRunning) return;
        qsReturnScaled = true;
    }

    private static void QsClearTimeFlagsPostfix()
    {
        qsReturnScaled = false;
        qsForceDefaultTime = false;
    }

    private static float ReadRealTimeScale()
    {
        var saved = qsForceDefaultTime;
        qsForceDefaultTime = false;
        var ts = Time.timeScale;
        qsForceDefaultTime = saved;
        return ts;
    }

    private static void QsGetDeltaTimePostfix(ref float __result)
    {
        if (!qsReturnScaled || !IsQuicksilverRunning) return;
        var ts = ReadRealTimeScale();
        if (ts > .01f && ts < .999f) __result /= ts;
    }

    private static void QsGetFixedDeltaTimePostfix(ref float __result)
    {
        if (!qsReturnScaled || !IsQuicksilverRunning) return;
        var ts = ReadRealTimeScale();
        if (ts > .01f && ts < .999f) __result /= ts;
    }

    private static void QsGetTimeScalePostfix(ref float __result)
    {
        if (qsForceDefaultTime && IsQuicksilverRunning)
            __result = 1f;
    }

    private void UpdateQuicksilver()
    {
        var enabled = settings.Quicksilver.On && physicsRig != null;
        if (!enabled)
        {
            if (qsPreviousEnabled) RestoreQuicksilver();
            // Perf: fully remove the Time-getter detours while Quicksilver is
            // off so no other script pays our trampoline cost.
            if (qsHooksInstalled) UnpatchQuicksilverHooks();
            qsPreviousEnabled = false;
            return;
        }

        // Lazy-install: hooks (including the Time getter detours) only exist
        // while Quicksilver is actually running.
        if (!qsHooksInstalled)
            PatchQuicksilverHooks();

        if (readBallLoco != null && !readBallLoco(physicsRig))
            return;

        var timeScale = ReadRealTimeScale();
        if (timeScale <= .01f) return;

        if (!qsPreviousEnabled || qsRigidbodies.Count == 0)
        {
            qsRigidbodies.Clear();
            foreach (var rb in physicsRig!.GetComponentsInChildren<Rigidbody>(true))
                if (rb != null) qsRigidbodies[rb] = (rb.drag, rb.angularDrag);
            qsLastCheckedScale = timeScale;
        }

        if (Mathf.Round(timeScale * 1000f) != Mathf.Round(qsLastCheckedScale * 1000f))
        {
            if (qsLastCheckedScale > .01f)
            {
                var mlp = qsLastCheckedScale / timeScale;
                foreach (var kv in qsRigidbodies)
                {
                    var rb = kv.Key;
                    if (rb == null) continue;
                    rb.velocity *= mlp;
                    rb.angularVelocity *= mlp;
                    rb.drag = kv.Value.Drag * timeScale;
                    rb.angularDrag = kv.Value.AngularDrag * timeScale;
                }
            }
            qsLastCheckedScale = timeScale;
        }
        else if (!qsPreviousEnabled)
        {
            foreach (var kv in qsRigidbodies)
            {
                var rb = kv.Key;
                if (rb == null) continue;
                rb.drag = kv.Value.Drag * timeScale;
                rb.angularDrag = kv.Value.AngularDrag * timeScale;
            }
        }

        // Extra gravity & force mult compensation so player jumps & arms stay normal in slow-mo
        if (timeScale < .995f)
        {
            var gravMult = 1f / (timeScale * timeScale);
            var extraGrav = Physics.gravity * gravMult - Physics.gravity;
            var feetRb = getFeetRb?.Invoke(physicsRig);
            var kneeRb = getKneeRb?.Invoke(physicsRig);
            var totalMass = 0f;
            if (feetRb != null && feetRb.useGravity)
            {
                feetRb.AddForce(extraGrav, ForceMode.Acceleration);
                totalMass += feetRb.mass;
            }
            if (kneeRb != null && kneeRb.useGravity)
            {
                kneeRb.AddForce(extraGrav, ForceMode.Acceleration);
                totalMass += kneeRb.mass;
            }
            var physG = getPhysG?.Invoke(physicsRig);
            var groundedCol = GameApi.Alive(physG) ? getGroundedCollider?.Invoke(physG) : null;
            if (groundedCol != null && groundedCol.attachedRigidbody != null && feetRb != null)
                groundedCol.attachedRigidbody.AddForceAtPosition(-extraGrav * Mathf.Min(groundedCol.attachedRigidbody.mass, totalMass), feetRb.worldCenterOfMass, ForceMode.Force);
        }

        if (writePelvisForceMult != null)
            writePelvisForceMult(physicsRig!, timeScale < .995f ? 1f / MathF.Pow(timeScale, 3f) : 1f);
        ApplyArmInternalMult(timeScale < .995f ? 1f / timeScale : 1f);
        qsPreviousEnabled = true;
    }

    internal void ApplyArmInternalMult(float value)
    {
        if (physicsRig == null || getHandPhysHand == null || writeArmMult == null) return;
        try
        {
            if (getLeftPhysHand?.Invoke(physicsRig) is { } lh && GameApi.Alive(lh) && getHandPhysHand(lh) is { } lph && GameApi.Alive(lph))
                writeArmMult(lph, value);
            if (getRightPhysHand?.Invoke(physicsRig) is { } rh && GameApi.Alive(rh) && getHandPhysHand(rh) is { } rph && GameApi.Alive(rph))
                writeArmMult(rph, value);
        }
        catch { }
    }

    private void RestoreQuicksilver()
    {
        qsReturnScaled = false;
        qsForceDefaultTime = false;
        if (physicsRig != null && writePelvisForceMult != null)
            writePelvisForceMult(physicsRig, 1f);
        ApplyArmInternalMult(1f);
        foreach (var kv in qsRigidbodies)
        {
            var rb = kv.Key;
            if (rb == null) continue;
            rb.drag = kv.Value.Drag;
            rb.angularDrag = kv.Value.AngularDrag;
        }
        qsRigidbodies.Clear();
        qsPreviousEnabled = false;
        qsLastCheckedScale = 1f;
    }

    // ─── Telekinesis (Force Grab / Hold / Throw) ───

    private void UpdateTelekinesis(bool menuOpen)
    {
        if (!settings.Telekinesis.On || menuOpen || Aim == null)
        {
            ReleaseTelekinesis(fling: false);
            return;
        }

        var pointerController = (settings.LeftHanded.On ? getLeft : getRight)?.Invoke(null);
        var heldInAimHand = settings.LeftHanded.On ? HeldLeft : HeldRight;
        var wantHold = GameApi.Alive(pointerController)
            && !GameApi.Alive(heldInAimHand)
            && (triggerHeld?.Invoke(pointerController) == true || (indexCurl != null && indexCurl(pointerController) >= .72f));

        if (!wantHold)
        {
            if (teleWasHeld) ReleaseTelekinesis(fling: true, controller: pointerController);
            teleWasHeld = false;
            return;
        }

        var aim = Aim!;
        if (teleBody == null)
        {
            if (!teleWasHeld && TryRay(aim.position, aim.forward, settings.TelekinesisRange.Value, out var hit))
            {
                var rb = hit.collider != null ? hit.collider.attachedRigidbody : null;
                if (rb != null && !rb.isKinematic && !PartOfRig(rb.transform))
                {
                    teleBody = rb;
                    teleSavedGravity = rb.useGravity;
                    rb.useGravity = false;
                    teleDistance = Mathf.Clamp(hit.distance, 1.1f, settings.TelekinesisRange.Value);
                    PulseHaptic(.025f, .28f);
                }
            }
            teleWasHeld = true;
            if (teleBody == null)
            {
                if (teleLine != null) teleLine.enabled = false;
                return;
            }
        }

        if (teleBody == null || teleBody.isKinematic)
        {
            ReleaseTelekinesis(fling: false);
            return;
        }

        // Pressing B button blasts held object forward
        if (ReadButton(settings.LeftHanded.On ? getLeft : getRight, buttonB))
        {
            var body = teleBody;
            ReleaseTelekinesis(fling: false);
            body.WakeUp();
            body.AddForce(aim.forward * 28f, ForceMode.VelocityChange);
            PulseHaptic(.05f, .5f);
            teleWasHeld = true;
            return;
        }

        var stickY = stick != null ? stick(pointerController!).y : 0f;
        if (MathF.Abs(stickY) > .18f)
            teleDistance = Mathf.Clamp(teleDistance + stickY * 7f * Time.fixedDeltaTime, 1.0f, settings.TelekinesisRange.Value);

        var targetPos = aim.position + aim.forward * teleDistance;
        teleBody.WakeUp();
        teleBody.velocity = Vector3.ClampMagnitude((targetPos - teleBody.worldCenterOfMass) * 14f, 26f);
        teleBody.angularVelocity *= .85f;
        UpdateLine(ref teleLine, "Avelis_TelekinesisBeam", aim.position, teleBody.worldCenterOfMass, .009f, new Color(.22f, .78f, 1f, .92f));
        teleWasHeld = true;
    }

    private void ReleaseTelekinesis(bool fling, object? controller = null)
    {
        if (teleLine != null) teleLine.enabled = false;
        if (teleBody != null)
        {
            teleBody.useGravity = teleSavedGravity;
            if (fling && GameApi.Alive(controller) && readLocalVelocity != null && Aim != null)
            {
                try
                {
                    var vel = Aim.parent != null ? Aim.parent.TransformDirection(readLocalVelocity(controller)) : readLocalVelocity(controller);
                    if (vel.sqrMagnitude > 2.25f)
                        teleBody.AddForce(Vector3.ClampMagnitude(vel * 2.2f, 24f), ForceMode.VelocityChange);
                }
                catch { }
            }
            teleBody = null;
        }
    }

    // ─── Laser Eyes ───

    private void UpdateLaserEyes(bool menuOpen)
    {
        var head = Head;
        if (!settings.LaserEyes.On || menuOpen || head == null)
        {
            if (laserLineLeft != null) laserLineLeft.enabled = false;
            if (laserLineRight != null) laserLineRight.enabled = false;
            return;
        }

        var dir = head.forward;
        var hasHit = TryRay(head.position, dir, 65f, out var hit);
        var targetPoint = hasHit ? hit.point : head.position + dir * 65f;
        var width = settings.LaserEyesWidth.Value;
        var eyeUp = head.up * .014f;
        var eyeSide = head.right * .031f;
        var beamColor = new Color(.22f, .62f, 1f, .96f);

        UpdateLine(ref laserLineLeft, "Avelis_LaserEyeL", head.position - eyeSide + eyeUp, targetPoint, width, beamColor);
        UpdateLine(ref laserLineRight, "Avelis_LaserEyeR", head.position + eyeSide + eyeUp, targetPoint, width, beamColor);

        if (!hasHit || hit.collider == null || PartOfRig(hit.collider.transform))
            return;

        var dmg = settings.LaserEyesDamage.Value;
        if (hit.collider.attachedRigidbody is { } rb && !rb.isKinematic)
            rb.AddForceAtPosition(dir * (dmg * 16f), hit.point, ForceMode.Force);

        if (Time.unscaledTime < nextLaserDamageAt) return;
        nextLaserDamageAt = Time.unscaledTime + .14f;

        if (fusion.IsNetworked() && fusion.TryFindHitPlayer(hit.collider.transform, out var smallId, out var bodyPart))
        {
            fusion.TrySendPlayerDamage(smallId, dmg, head.position, dir, hit.normal, bodyPart);
            return;
        }

        if (lookupDamageReceiver != null && receiveAttack != null && attackTypeClass != null)
        {
            var receiver = lookupDamageReceiver(hit.collider.gameObject);
            if (GameApi.Alive(receiver))
            {
                try
                {
                    var attack = Activator.CreateInstance(attackTypeClass);
                    if (attack != null)
                    {
                        SetStructOrProp(attack, "damage", dmg);
                        SetStructOrProp(attack, "origin", head.position);
                        SetStructOrProp(attack, "direction", dir);
                        SetStructOrProp(attack, "normal", hit.normal);
                        SetStructOrProp(attack, "backFacing", false);
                        SetStructOrProp(attack, "collider", hit.collider);
                        if (attackDamageEnum?.IsEnum == true)
                        {
                            var kind = Enum.IsDefined(attackDamageEnum, "Fire")
                                ? Enum.Parse(attackDamageEnum, "Fire")
                                : Enum.ToObject(attackDamageEnum, 1);
                            SetStructOrProp(attack, "attackType", kind);
                        }
                        receiveAttack.Invoke(receiver!, new[] { attack });
                    }
                }
                catch { }
            }
        }
    }

    private static void SetStructOrProp(object obj, string name, object? value)
    {
        var t = obj.GetType();
        const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        if (t.GetProperty(name, f) is { CanWrite: true } p) p.SetValue(obj, value);
        else t.GetField(name, f)?.SetValue(obj, value);
    }

    private void UpdateLine(ref LineRenderer? line, string objName, Vector3 start, Vector3 end, float width, Color color)
    {
        if (line == null)
        {
            var go = new GameObject(objName);
            UnityEngine.Object.DontDestroyOnLoad(go);
            line = go.AddComponent<LineRenderer>();
            if (fxLineMat == null)
            {
                var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                if (shader != null) fxLineMat = new Material(shader);
            }
            if (fxLineMat != null) line.sharedMaterial = fxLineMat;
            line.useWorldSpace = true;
            line.positionCount = 2;
        }
        line.startWidth = width;
        line.endWidth = width * .65f;
        line.startColor = color;
        line.endColor = new Color(.72f, .94f, 1f, color.a);
        line.SetPosition(0, start);
        line.SetPosition(1, end);
        line.enabled = true;
    }

    private void UpdateHeadFlashlight()
    {
        var head = Head;
        if (!settings.HeadFlashlight.On || head == null)
        {
            if (headLight != null) headLight.enabled = false;
            return;
        }
        if (headLight == null)
        {
            var go = new GameObject("Avelis_HeadFlashlight");
            go.transform.SetParent(head, false);
            go.transform.localPosition = new Vector3(0f, .06f, .12f);
            go.transform.localRotation = Quaternion.identity;
            headLight = go.AddComponent<Light>();
            headLight.type = LightType.Spot;
            headLight.spotAngle = 68f;
            headLight.innerSpotAngle = 48f;
            headLight.range = 42f;
            headLight.color = new Color(.96f, .98f, 1f);
        }
        headLight.enabled = true;
        headLight.intensity = settings.FlashlightIntensity.Value;
    }

    private void UpdateFollowPlayer()
    {
        if (!settings.FollowPlayer.On || !fusion.IsNetworked()) return;
        var target = fusion.CurrentTarget();
        if (target == null) return;
        var pelvis = Pelvis();
        if (pelvis == null || pelvis.isKinematic) return;

        Vector3 desiredPos;
        var dist = settings.FollowDistance.Value;
        if (settings.FollowOrbit.On)
        {
            var angle = Time.time * 1.6f;
            var offset = new Vector3(MathF.Cos(angle) * dist, .25f, MathF.Sin(angle) * dist);
            desiredPos = target.Position + offset;
        }
        else
        {
            var fwd = target.Rotation * Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < .01f) fwd = Vector3.forward;
            fwd.Normalize();
            desiredPos = target.Position - fwd * dist + Vector3.up * .15f;
        }

        var blend = 1f - Mathf.Exp(-7f * Time.fixedDeltaTime);
        pelvis.position = Vector3.Lerp(pelvis.position, desiredPos, blend);
        pelvis.velocity = Vector3.ClampMagnitude(pelvis.velocity, 2f);
    }

    private void UpdateQuickBinds()
    {
        if (!settings.QuickBinds.On || Time.unscaledTime < nextQuickBindAt) return;
        // Perf: four reflection button reads per physics tick (~72/s) was
        // pure interop overhead; 90ms polling keeps chords snappy while
        // cutting the reads ~7x.
        if (Time.unscaledTime < nextQuickBindPoll) return;
        nextQuickBindPoll = Time.unscaledTime + .09f;

        var leftThumb = ReadButton(getLeft, thumbClickDown);
        var rightThumb = ReadButton(getRight, thumbClickDown);
        var rightGrip = ReadButton(getRight, gripButton);
        var rightB = ReadButton(getRight, buttonBDown);

        if (leftThumb && rightThumb)
        {
            nextQuickBindAt = Time.unscaledTime + .35f;
            settings.God.Value = settings.God.On ? 0f : 1f;
            settings.Save();
            PulseHaptic(.03f, .35f);
            TriggerToast(settings.God.On ? "God Mode: ON" : "God Mode: OFF");
            return;
        }
        if (leftThumb)
        {
            nextQuickBindAt = Time.unscaledTime + .30f;
            settings.Flight.Value = settings.Flight.On ? 0f : 1f;
            settings.Save();
            PulseHaptic(.025f, .30f);
            TriggerToast(settings.Flight.On ? "Flight: ON" : "Flight: OFF");
            return;
        }
        if (rightThumb)
        {
            nextQuickBindAt = Time.unscaledTime + .30f;
            settings.Noclip.Value = settings.Noclip.On ? 0f : 1f;
            settings.Save();
            PulseHaptic(.025f, .30f);
            TriggerToast(settings.Noclip.On ? "Noclip: ON" : "Noclip: OFF");
            return;
        }
        if (rightGrip && rightB)
        {
            nextQuickBindAt = Time.unscaledTime + .45f;
            var res = Heal();
            PulseHaptic(.03f, .35f);
            TriggerToast(res);
            return;
        }
    }

    private void DestroyFxVisuals()
    {
        ReleaseTelekinesis(fling: false);
        if (teleLine != null) { UnityEngine.Object.Destroy(teleLine.gameObject); teleLine = null; }
        if (laserLineLeft != null) { UnityEngine.Object.Destroy(laserLineLeft.gameObject); laserLineLeft = null; }
        if (laserLineRight != null) { UnityEngine.Object.Destroy(laserLineRight.gameObject); laserLineRight = null; }
        if (fxLineMat != null) { UnityEngine.Object.Destroy(fxLineMat); fxLineMat = null; }
        if (headLight != null) { UnityEngine.Object.Destroy(headLight.gameObject); headLight = null; }
    }

    internal void Restore()
    {
        RestoreHealth();
        RestoreAvatarStats();
        RestoreGravity();
        RestoreColliders();
        RestoreBodies();
        RestoreQuicksilver();
        DestroyFxVisuals();
        smoothedFlightVel = Vector3.zero;
        collisionAvatar = null;
        jumped = false;
    }
}
