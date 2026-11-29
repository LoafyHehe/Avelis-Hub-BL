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

    private Func<object?, object>? getHealth, getAvatar, getAttached, getGrounder, getTorso;
    private Func<object?, Rigidbody>? getPelvis;
    private Func<object?, Component>? getFeet, getKnee;
    private Func<object?, bool>? buttonA, buttonB, triggerDown, triggerHeld, grounded, alive, readTorsoShutdown, readBallLoco, readDeathImminent;
    private Func<object?, float>? indexCurl;
    private Func<object?, Vector2>? stick;
    private Func<object?, object>? readHealthMode;
    private Action<object, object>? writeHealthMode;
    private Action<object, bool>? writeDeathImminent, writeInstaDying;
    private object? invincible;
    private Func<object?, float>? currHealth, maxHealth, readSpeed, readStrengthUpper, readStrengthLower, readVitality;
    private Action<object, float>? writeHealth, writeSpeed, writeStrengthUpper, writeStrengthLower, writeVitality;
    private MethodInfo? teleport, createTransform, resetPose, resetHands, hapticAction;
    private MethodInfo? shutdownRig, ragdollRig, turnOnRig, unRagdollRig, tryDetachHand, rigSwapAvatar, healthSetAvatar;
    private Func<object?, object>? remapRigs;
    private Func<object?, object>? marrowEntity;
    private Func<object?, Transform>? pressure;
    private Component? physicsRig;
    private Component? rig;
    private object? protectedHealth, previousMode, modifiedAvatar, collisionAvatar, bothHands;
    private float previousSpeed, appliedSpeed;
    private float previousStrengthUp, previousStrengthLow, previousVitality;
    private float appliedStrengthMult = 1f, appliedVitalityMult = 1f;
    private float nextStatsRefreshAt;
    private bool strengthDirty, jumped, flightApplied, noclipApplied, freezeApplied, triggerLatched, mortalityOverridden;
    private Vector3? savedPosition;
    private float savedHeight = 1.65f;
    private Vector3? leftClimbAnchor, rightClimbAnchor;
    private Vector3 lastLeftHandPos, lastRightHandPos, climbVelocity;
    private readonly Dictionary<int, (Vector3 Position, float Height, GameObject? Beacon)> savedCheckpoints = new();
    private static PlayerTools? active;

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
    internal bool HasSavedPosition => savedPosition.HasValue;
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
        grounded = GameApi.Read<bool>(grounder, "isGrounded");
        getTorso = GameApi.Read<object>(physicsType, "torso");
        getPelvis = GameApi.Read<Rigidbody>(torso, "rbPelvis");
        readTorsoShutdown = GameApi.Read<bool>(torso, "shutdown");
        readBallLoco = GameApi.Read<bool>(physicsType, "ballLocoEnabled");
        getFeet = GameApi.Read<Component>(physicsType, "feet");
        getKnee = GameApi.Read<Component>(physicsType, "knee");

        buttonA = GameApi.Call<bool>(GameApi.Method(controller, "GetAButton"));
        buttonB = GameApi.Call<bool>(GameApi.Method(controller, "GetBButton"));
        triggerDown = GameApi.Call<bool>(GameApi.Method(controller, "GetPrimaryInteractionButtonDown"));
        triggerHeld = GameApi.Call<bool>(GameApi.Method(controller, "GetPrimaryInteractionButton"));
        indexCurl = GameApi.Call<float>(GameApi.Method(controller, "GetIndexCurl"));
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
        pressure = GameApi.Read<Transform>(locomotion, "centerOfPressure");
        marrowEntity = GameApi.Read<object>(physicsType, "marrowEntity");
        resetPose = GameApi.Method(GameApi.MemberType(physicsType, "marrowEntity"), "ResetPose", typeof(bool));
        shutdownRig = GameApi.Method(physicsType, "ShutdownRig");
        ragdollRig = GameApi.Method(physicsType, "RagdollRig");
        turnOnRig = GameApi.Method(physicsType, "TurnOnRig");
        unRagdollRig = GameApi.Method(physicsType, "UnRagdollRig");
        tryDetachHand = GameApi.Method(hand, "TryDetach");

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

    private GameObject? Held(object? hand) => GameApi.Alive(hand) ? getAttached?.Invoke(hand) as GameObject : null;
    internal bool Chord => (ReadButton(getLeft, buttonA) && ReadButton(getLeft, buttonB))
        || (settings.LeftHanded.On && ReadButton(getRight, buttonA) && ReadButton(getRight, buttonB));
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
    internal void ResetSelect() => triggerLatched = false;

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
        var jump = jumped;
        jumped = false;

        if (frozenBodies.Count != 0)
            return;
        if (settings.Flight.On || settings.Noclip.On)
        {
            var head = Head;
            var pelvis = Pelvis();
            if (head == null || pelvis == null || pelvis.isKinematic)
                return;
            var horizontal = ReadStick(getLeft);
            var vertical = ReadStick(getRight).y;
            if (Mathf.Abs(vertical) < .15f) vertical = 0f;
            if (horizontal.sqrMagnitude < .03f) horizontal = Vector2.zero;

            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < .001f)
                forward = Vector3.ProjectOnPlane(head.up, Vector3.up);
            if (forward.sqrMagnitude < .001f)
                forward = Vector3.forward;
            forward.Normalize();

            var side = Vector3.Cross(Vector3.up, forward).normalized;
            var desired = Vector3.ClampMagnitude(forward * horizontal.y + side * horizontal.x + Vector3.up * vertical, 1f) * settings.FlySpeed.Value;
            var delta = desired - pelvis.velocity;

            pelvis.WakeUp();
            pelvis.velocity = desired;
            pelvis.angularVelocity = Vector3.zero;

            for (var i = 0; i < gravityDisabledBodies.Count; i++)
            {
                var rb = gravityDisabledBodies[i];
                if (rb == null || rb.isKinematic || ReferenceEquals(rb, pelvis)) continue;
                rb.velocity = desired;
                rb.angularVelocity = Vector3.zero;
            }
        }
        else if (jump && settings.Jump.Value > 1f)
        {
            var pelvis = Pelvis();
            if (pelvis != null && !pelvis.isKinematic)
                pelvis.AddForce(Vector3.up * (settings.Jump.Value - 1f) * 2.5f, ForceMode.VelocityChange);
        }

        if (settings.ClimbAnySurface.On && !settings.Flight.On && !settings.Noclip.On)
        {
            UpdateClimbAnySurface();
        }
    }

    private static void OnJump(object __instance)
    {
        var tools = active;
        if (tools == null || tools.settings.Jump.Value <= 1f || !tools.gameplayAllowed() ||
            (__instance as Component) != tools.getRemap?.Invoke(null) || tools.physicsRig == null)
            return;
        var grounder = tools.getGrounder?.Invoke(tools.physicsRig);
        tools.jumped = GameApi.Alive(grounder) && tools.grounded?.Invoke(grounder) == true;
    }

    private void UpdateHealth()
    {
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
        if (fusion.IsNetworked() && fusion.TrySetRagdoll(targetState))
            return targetState ? "Ragdolled (Fusion)." : "Unragdolled (Fusion).";

        try
        {
            if (targetState)
            {
                shutdownRig!.Invoke(physicsRig, null);
                ragdollRig!.Invoke(physicsRig, null);
                return "Ragdolled local player.";
            }

            turnOnRig!.Invoke(physicsRig, null);
            unRagdollRig!.Invoke(physicsRig, null);
            var pelvis = Pelvis();
            if (pelvis != null)
            {
                var pos = pelvis.transform.position;
                var rot = pelvis.transform.rotation;
                if (getKnee?.Invoke(physicsRig) is Component knee && knee != null)
                    knee.transform.SetPositionAndRotation(pos, rot);
                if (getFeet?.Invoke(physicsRig) is Component feet && feet != null)
                    feet.transform.SetPositionAndRotation(pos, rot);
            }
            return "Unragdolled local player.";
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

    internal void Restore()
    {
        RestoreHealth();
        RestoreAvatarStats();
        RestoreGravity();
        RestoreColliders();
        RestoreBodies();
        collisionAvatar = null;
        jumped = false;
    }
}
