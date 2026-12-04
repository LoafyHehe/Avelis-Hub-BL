using System.Reflection;
using AvelisHubBL.Core;
using HarmonyLib;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvelisHubBL.Features;

internal sealed class WeaponTools(HubSettings initialSettings, PlayerTools player, FusionTools fusion, Func<bool> canModifyGameplay)
{
    private const int ReserveTarget = 2000;
    private readonly HubSettings settings = initialSettings;
    private readonly Func<bool> gameplayAllowed = canModifyGameplay;
    private static WeaponTools? active;
    [ThreadStatic] private static Transform? recoilScope;
    private Func<GameObject, object?>? gunChild, gunParent;
    private Func<object?, object>? inventoryInstance, magState, cartridge, projectile;
    private Func<object?, object>? lightGroup, mediumGroup, heavyGroup;
    private Func<object?, Transform>? firePoint;
    private MethodInfo? addCartridge, getCartridgeCount, fireMethod, getBoneTransform;
    private Func<object?, int>? ammo, gunAmmo;
    private Func<object?, float>? damage, roundsPerMinute, roundsPerSecond, fireDuration, startSpeed;
    private Action<object, float>? setDamage, setRoundsPerMinute, setRoundsPerSecond, setFireDuration, setStartSpeed;
    private Action<object>? refill;
    private Func<object?, bool>? puppetIsDead;
    private Func<object?, object>? puppetTargetAnimator;
    private Il2CppSystem.Type? puppetNativeType;
    private object? headBoneArg;
    private GameObject? leftObject, rightObject;
    private Component? leftGun, rightGun;
    private float nextAutoFire, nextTargetScan, nextSlowFusionScan;
    private readonly Dictionary<Component, (FireRate Original, FireRate Applied)> modifiedRates = new();
    private readonly List<Component> release = new(2);
    private readonly List<FusionTools.EspPlayerSnapshot> silentSnapshots = new(24);
    private readonly List<(Component Puppet, Transform? Head)> npcTargets = new(24);
    private readonly Dictionary<int, Transform?> npcHeadCache = new();
    private float nextRefill, nextReserveCheck;
    private readonly record struct FireRate(float Rpm, float RoundsPerSecond, float Duration);
    private readonly Dictionary<Rigidbody, float> originalMasses = new();
    private bool weightlessApplied;
    // Perf: rateDirty tracks whether fire-rate overrides are live so the
    // no-gun-features fast path above can still restore them; fireAction is
    // the Fire() method pre-compiled to a delegate (MethodInfo.Invoke
    // allocates an argument array on every shot).
    private bool rateDirty;
    private Action<object>? fireAction;
    // Lazy no-recoil patch state (see Bind note on AddForceAtPosition).
    private MethodInfo? recoilPatchTarget;
    private global::HarmonyLib.Harmony? recoilHarmony;
    private bool recoilPatchLive;
    private AudioClip? blastClip, hitmarkerClip;
    private Material? blastMat;
    private Func<GameObject, object?>? lookupDamageReceiver;
    private MethodInfo? receiveAttack;
    private Type? attackTypeClass, attackDamageEnum;

    internal bool CanReserve { get; private set; }
    internal bool CanFillReserves => (inventoryInstance != null && addCartridge != null && (lightGroup != null || mediumGroup != null || heavyGroup != null)) || fusion.Detected;
    internal bool CanMagazine { get; private set; }
    internal bool CanRecoil { get; private set; }
    internal bool CanDamage { get; private set; }
    internal bool CanSilentAim => fireMethod != null && firePoint != null;
    internal bool CanRapid => gunChild != null && roundsPerMinute != null && roundsPerSecond != null && fireDuration != null &&
        setRoundsPerMinute != null && setRoundsPerSecond != null && setFireDuration != null;
    internal bool CanReload => CanMagazine && ammo != null;
    internal bool CanInspect => gunChild != null || CanFillReserves;

    internal void Bind(global::HarmonyLib.Harmony harmony)
    {
        active = this;
        var gun = GameApi.Marrow("Gun");
        var inventory = GameApi.Marrow("AmmoInventory");
        var cartridgeType = GameApi.Marrow("Data.CartridgeData");
        var magazineType = GameApi.MemberType(gun, "_magState");
        var projectileType = GameApi.MemberType(cartridgeType, "projectile");
        gunChild = GameApi.ComponentLookup(gun);
        gunParent = GameApi.ComponentLookup(gun, parents: true);
        inventoryInstance = GameApi.Read<object>(inventory, "Instance");

        lightGroup = GameApi.Read<object>(inventory, "lightAmmoGroup");
        mediumGroup = GameApi.Read<object>(inventory, "mediumAmmoGroup");
        heavyGroup = GameApi.Read<object>(inventory, "heavyAmmoGroup");
        var groupType = GameApi.MemberType(inventory, "lightAmmoGroup")
            ?? GameApi.MemberType(inventory, "mediumAmmoGroup")
            ?? GameApi.MemberType(inventory, "heavyAmmoGroup");
        if (groupType != null)
        {
            addCartridge = GameApi.Method(inventory, "AddCartridge", groupType, typeof(int));
            getCartridgeCount = GameApi.Method(inventory, "GetCartridgeCount", groupType);
        }

        magState = GameApi.Read<object>(gun, "_magState");
        refill = GameApi.Action(GameApi.Method(magazineType, "Refill"));
        ammo = GameApi.Read<int>(magazineType, "AmmoCount");
        gunAmmo = GameApi.Call<int>(GameApi.Method(gun, "AmmoCount"));
        cartridge = GameApi.Read<object>(gun, "chamberedCartridge") ?? GameApi.Read<object>(gun, "defaultCartridge");
        projectile = GameApi.Read<object>(cartridgeType, "projectile");
        damage = GameApi.Read<float>(projectileType, "damageMultiplier");
        setDamage = GameApi.Write<float>(projectileType, "damageMultiplier");
        roundsPerMinute = GameApi.Read<float>(gun, "roundsPerMinute");
        roundsPerSecond = GameApi.Read<float>(gun, "roundsPerSecond");
        fireDuration = GameApi.Read<float>(gun, "fireDuration");
        setRoundsPerMinute = GameApi.Write<float>(gun, "roundsPerMinute");
        setRoundsPerSecond = GameApi.Write<float>(gun, "roundsPerSecond");
        setFireDuration = GameApi.Write<float>(gun, "fireDuration");
        startSpeed = GameApi.Read<float>(projectileType, "startSpeed") ?? GameApi.Read<float>(projectileType, "speed");
        setStartSpeed = GameApi.Write<float>(projectileType, "startSpeed") ?? GameApi.Write<float>(projectileType, "speed");
        firePoint = GameApi.Read<Transform>(gun, "firePointTransform") ?? GameApi.Read<Transform>(gun, "firePoint") ?? GameApi.Read<Transform>(gun, "muzzleTransform");
        fireMethod = GameApi.Method(gun, "Fire");

        var puppetType = GameApi.Marrow("PuppetMasta.PuppetMaster");
        if (puppetType != null)
        {
            puppetNativeType = Il2CppType.From(puppetType);
            puppetIsDead = GameApi.Read<bool>(puppetType, "isDead");
            puppetTargetAnimator = GameApi.Read<object>(puppetType, "targetAnimator");
            var animType = GameApi.Find("UnityEngine.Animator");
            var bonesEnum = GameApi.Find("UnityEngine.HumanBodyBones");
            if (animType != null && bonesEnum != null)
            {
                getBoneTransform = GameApi.Method(animType, "GetBoneTransform", bonesEnum);
                headBoneArg = Enum.ToObject(bonesEnum, 10); // HumanBodyBones.Head
            }
        }

        attackTypeClass = GameApi.Marrow("Combat.Attack");
        attackDamageEnum = GameApi.Marrow("Data.AttackType");
        var dmgRecvType = GameApi.Marrow("Combat.DamageReceiver") ?? GameApi.Marrow("DamageReceiver");
        if (dmgRecvType != null && attackTypeClass != null)
        {
            lookupDamageReceiver = GameApi.ComponentLookup(dmgRecvType, parents: true);
            receiveAttack = GameApi.Method(dmgRecvType, "ReceiveAttack", attackTypeClass);
        }

        if (cartridgeType != null && inventoryInstance != null)
            CanReserve = Hook(harmony, GameApi.Method(inventory, "RemoveCartridge", cartridgeType, typeof(int)), prefix: nameof(KeepReserve)) || CanFillReserves;

        if (gunChild == null)
            return;
        if (refill != null && magState != null)
            CanMagazine = Hook(harmony, GameApi.Unique(gun, "PullCartridge"), postfix: nameof(RefillAfterPull));

        if (Hook(harmony, fireMethod, prefix: nameof(BeginFire), finalizer: nameof(EndFire)))
        {
            CanDamage = cartridge != null && projectile != null && damage != null && setDamage != null;
            // Perf: the no-recoil filter is a Harmony prefix on
            // Rigidbody.AddForceAtPosition — one of the hottest physics calls
            // in the game (every impact, ragdoll and prop). Installing it
            // permanently made every physics interaction in the scene pay a
            // native→managed trampoline even with No Recoil OFF. The patch is
            // now lazy: applied only while NoRecoil is on (see Update), and
            // unpatched the moment it is turned off.
            recoilPatchTarget = GameApi.Method(typeof(Rigidbody), "AddForceAtPosition", typeof(Vector3), typeof(Vector3), typeof(ForceMode));
            CanRecoil = recoilPatchTarget != null;
        }
    }

    private static bool Hook(global::HarmonyLib.Harmony harmony, MethodInfo? target, string? prefix = null, string? postfix = null, string? finalizer = null)
    {
        if (target == null)
            return false;
        try
        {
            harmony.Patch(target, prefix: Patch(prefix), postfix: Patch(postfix), finalizer: Patch(finalizer));
            return true;
        }
        catch (Exception exception)
        {
            MelonLogger.Warning($"Avelis: hook {target.Name} unavailable: {exception.Message}");
            return false;
        }
    }

    private static HarmonyMethod? Patch(string? name) => name == null ? null : new HarmonyMethod(typeof(WeaponTools), name);

    internal void Update()
    {
        // Lazy no-recoil patch: live only while the toggle is on. With it off,
        // AddForceAtPosition runs at full native speed again. Uses a dedicated
        // Harmony instance so Unpatch can never touch another mod's patches.
        if (settings.Recoil.On)
        {
            if (!recoilPatchLive && recoilPatchTarget != null)
            {
                try
                {
                    recoilHarmony ??= new global::HarmonyLib.Harmony("AvelisHubBL.Recoil");
                    recoilHarmony.Patch(recoilPatchTarget, prefix: Patch(nameof(FilterRecoil)));
                    recoilPatchLive = true;
                }
                catch { recoilPatchTarget = null; }
            }
        }
        else if (recoilPatchLive && recoilHarmony != null)
        {
            try { recoilHarmony.Unpatch(recoilPatchTarget!, HarmonyPatchType.All, "AvelisHubBL.Recoil"); } catch { }
            recoilPatchLive = false;
        }

        if (settings.Reserve.On && Time.unscaledTime >= nextReserveCheck)
        {
            nextReserveCheck = Time.unscaledTime + .5f;
            MaintainReserveStock();
        }

        // Perf: HeldLeft/HeldRight are reflection-delegate interop calls that
        // used to run every frame even with every gun feature off. Only
        // refresh them when at least one held-gun feature is active.
        var needGuns = settings.WeightlessGuns.On
            || settings.FullAuto.On
            || settings.SilentAim.On
            || (CanRapid && settings.FireRate.Value != 1f)
            || (CanReload && settings.Reload.On && Time.unscaledTime >= nextRefill);
        if (!needGuns)
        {
            if (weightlessApplied) RestoreWeightlessGuns();
            if (rateDirty) RestoreRates();
            return;
        }

        if (gunChild == null)
            return;
        CacheHeld(player.HeldLeft, ref leftObject, ref leftGun);
        CacheHeld(player.HeldRight, ref rightObject, ref rightGun);

        if (settings.WeightlessGuns.On)
            ApplyWeightlessGuns();
        else if (weightlessApplied)
            RestoreWeightlessGuns();
        if (CanRapid)
        {
            if (settings.FireRate.Value == 1f)
                RestoreRates();
            else
            {
                release.Clear();
                foreach (var other in modifiedRates.Keys)
                    if (!other || (other != leftGun && other != rightGun)) release.Add(other);
                foreach (var other in release)
                    RestoreRate(other);
                ApplyRate(leftGun);
                if (rightGun != leftGun)
                    ApplyRate(rightGun);
            }
            rateDirty = modifiedRates.Count > 0;
        }
        if (CanReload && settings.Reload.On && Time.unscaledTime >= nextRefill)
        {
            nextRefill = Time.unscaledTime + .2f;
            TryRefill(leftGun, onlyEmpty: true);
            if (rightGun != leftGun)
                TryRefill(rightGun, onlyEmpty: true);
        }
        if (settings.SilentAim.On)
            RefreshSilentTargets();
        if (settings.FullAuto.On && fireMethod != null && Time.unscaledTime >= nextAutoFire)
        {
            var activeGun = rightGun ?? leftGun;
            if (activeGun != null && !player.Chord)
            {
                var rpm = roundsPerMinute != null ? roundsPerMinute(activeGun) : 600f;
                var tunedRpm = MathF.Max(60f, rpm * settings.FireRate.Value);
                nextAutoFire = Time.unscaledTime + (60f / tunedRpm);
                try { fireAction ??= GameApi.Action(fireMethod); fireAction?.Invoke(activeGun); } catch { }
            }
        }
    }

    private void RefreshSilentTargets()
    {
        var now = Time.unscaledTime;
        if (fusion.IsNetworked())
        {
            var doSlow = now >= nextSlowFusionScan;
            if (doSlow) nextSlowFusionScan = now + .25f;
            // Perf: same fix as the ESP — the cached snapshot list is already
            // re-validated where it is consumed; the player walk only needs
            // to run on the slow cadence, not every frame.
            if (doSlow || silentSnapshots.Count == 0)
                fusion.FillEspSnapshots(silentSnapshots, doSlow);
        }
        else if (silentSnapshots.Count > 0)
        {
            silentSnapshots.Clear();
        }

        if (puppetNativeType != null && now >= nextTargetScan)
        {
            nextTargetScan = now + .6f;
            npcTargets.Clear();
            try
            {
                var found = Object.FindObjectsOfType(puppetNativeType);
                if (found != null)
                {
                    foreach (var obj in found)
                    {
                        if (obj == null) continue;
                        var puppet = obj.TryCast<Component>();
                        if (puppet == null || !puppet.gameObject.activeInHierarchy) continue;
                        if (player.PartOfRig(puppet.transform)) continue;
                        if (puppetIsDead != null && puppetIsDead(puppet)) continue;
                        var headTr = ResolveNpcHead(puppet);
                        npcTargets.Add((puppet, headTr));
                    }
                }
            }
            catch { }
        }
    }

    private Transform? ResolveNpcHead(Component puppet)
    {
        var id = puppet.GetInstanceID();
        if (npcHeadCache.TryGetValue(id, out var cached) && GameApi.Alive(cached))
            return cached;

        Transform? headTr = null;
        try
        {
            if (getBoneTransform != null && headBoneArg != null && puppetTargetAnimator?.Invoke(puppet) is { } anim && GameApi.Alive(anim))
                headTr = getBoneTransform.Invoke(anim, new[] { headBoneArg }) as Transform;
            if (!GameApi.Alive(headTr))
            {
                foreach (var child in puppet.GetComponentsInChildren<Transform>(false))
                {
                    if (child == null) continue;
                    var n = child.name;
                    if (n.Equals("Head", StringComparison.OrdinalIgnoreCase)
                        || n.EndsWith("Head", StringComparison.OrdinalIgnoreCase))
                    {
                        headTr = child;
                        break;
                    }
                }
            }
        }
        catch { }

        if (npcHeadCache.Count > 128) npcHeadCache.Clear();
        npcHeadCache[id] = headTr;
        return headTr;
    }

    private bool TryFindSilentTarget(Vector3 origin, Vector3 aimForward, out Vector3 targetPosition)
    {
        targetPosition = Vector3.zero;
        var maxFov = Math.Clamp(settings.SilentAimFov.Value, 5f, 180f);
        var minDot = maxFov >= 179.5f ? -1.01f : MathF.Cos(maxFov * (MathF.PI / 180f));
        const float maxRangeSq = 100f * 100f;
        var forward = aimForward.sqrMagnitude > 1e-6f ? aimForward.normalized : Vector3.forward;
        var bestScore = float.MaxValue;
        var found = false;

        for (var i = 0; i < silentSnapshots.Count; i++)
        {
            var snap = silentSnapshots[i];
            if (snap.MaxHealth > .01f && snap.Health <= .01f) continue;
            var aimNode = GameApi.Alive(snap.Bones[4]) ? snap.Bones[4] : snap.Head;
            if (!GameApi.Alive(aimNode)) continue;
            ScoreCandidate(aimNode!.position, origin, forward, minDot, maxRangeSq, ref bestScore, ref targetPosition, ref found);
        }

        for (var i = 0; i < npcTargets.Count; i++)
        {
            var (puppet, headTr) = npcTargets[i];
            if (!GameApi.Alive(puppet) || !puppet.gameObject.activeInHierarchy) continue;
            if (puppetIsDead != null && puppetIsDead(puppet)) continue;
            var pos = GameApi.Alive(headTr) ? headTr!.position : puppet.transform.position + Vector3.up * 1.35f;
            ScoreCandidate(pos, origin, forward, minDot, maxRangeSq, ref bestScore, ref targetPosition, ref found);
        }

        return found;
    }

    private static void ScoreCandidate(
        Vector3 candidatePos,
        Vector3 origin,
        Vector3 forward,
        float minDot,
        float maxRangeSq,
        ref float bestScore,
        ref Vector3 bestPos,
        ref bool found)
    {
        var delta = candidatePos - origin;
        var distSq = delta.sqrMagnitude;
        if (!float.IsFinite(distSq) || distSq < .12f || distSq > maxRangeSq) return;
        var invDist = 1f / MathF.Sqrt(distSq);
        var dot = Vector3.Dot(delta * invDist, forward);
        if (dot < minDot) return;
        // Prefer targets closest to barrel line, with slight distance tie-breaker.
        var score = (1f - dot) * 40f + distSq * .0004f;
        if (score < bestScore)
        {
            bestScore = score;
            bestPos = candidatePos;
            found = true;
        }
    }

    internal string? GetHeldWeaponName(bool left)
    {
        var obj = left ? leftObject : rightObject;
        return obj != null ? obj.name : null;
    }

    internal string FillReserves(int targetCount = ReserveTarget)
    {
        if (TopUpAmmoGroups(targetCount, force: true))
            return $"Ammo reserves stocked to {targetCount} (Light / Med / Heavy).";
        if (fusion.TrySetLocalInventoryAmmo(targetCount))
            return $"Ammo reserves set to {targetCount} via Fusion inventory.";
        return "AmmoInventory is unavailable in this scene.";
    }

    private void MaintainReserveStock()
    {
        if (!TopUpAmmoGroups(ReserveTarget, force: false))
            return;
    }

    private bool TopUpAmmoGroups(int targetCount, bool force)
    {
        var inv = inventoryInstance?.Invoke(null);
        if (!GameApi.Alive(inv) || addCartridge == null) return false;
        var updated = false;
        updated |= TopUpGroup(inv!, lightGroup?.Invoke(inv), targetCount, force);
        updated |= TopUpGroup(inv!, mediumGroup?.Invoke(inv), targetCount, force);
        updated |= TopUpGroup(inv!, heavyGroup?.Invoke(inv), targetCount, force);
        return updated;
    }

    private bool TopUpGroup(object inv, object? group, int targetCount, bool force)
    {
        if (!GameApi.Alive(group) || addCartridge == null) return false;
        try
        {
            if (getCartridgeCount != null)
            {
                var current = (int)(getCartridgeCount.Invoke(inv, new[] { group! }) ?? 0);
                var threshold = force ? targetCount : Math.Min(targetCount, 1200);
                if (current >= threshold) return force;
                var delta = Math.Clamp(targetCount - current, 0, targetCount);
                if (delta > 0)
                    addCartridge.Invoke(inv, new[] { group!, (object)delta });
                return true;
            }
            if (force)
            {
                addCartridge.Invoke(inv, new[] { group!, (object)targetCount });
                return true;
            }
        }
        catch { }
        return false;
    }

    private void CacheHeld(GameObject? held, ref GameObject? saved, ref Component? gun)
    {
        if (held == saved && (held != null || gun == null))
            return;
        saved = held;
        gun = held != null ? (gunParent?.Invoke(held) ?? gunChild?.Invoke(held)) as Component : null;
    }

    private bool LocalGun(object instance) => instance is Component component && component != null && (component == leftGun || component == rightGun);

    private static bool KeepReserve(object __instance)
    {
        var tools = active;
        return tools == null || !tools.settings.Reserve.On || !tools.gameplayAllowed() ||
            !PlayerTools.SameObject(__instance, tools.inventoryInstance?.Invoke(null));
    }

    private static void RefillAfterPull(object __instance)
    {
        var tools = active;
        if (tools == null || !tools.gameplayAllowed() || !tools.LocalGun(__instance))
            return;
        if (tools.settings.Magazine.On)
            tools.TryRefill(__instance, onlyEmpty: false);
        else if (tools.CanReload && tools.settings.Reload.On)
            tools.TryRefill(__instance, onlyEmpty: true);
    }

    private void TryRefill(object? gun, bool onlyEmpty)
    {
        if (!GameApi.Alive(gun) || magState?.Invoke(gun) is not { } state)
            return;
        if (!onlyEmpty || ammo?.Invoke(state) == 0)
            refill?.Invoke(state);
    }

    private record struct ShotState(Transform? Previous, object? Projectile, float Damage, float Velocity, Transform? AimPoint, Quaternion SavedRotation);

    private static void BeginFire(object __instance, out ShotState __state)
    {
        __state = new ShotState(recoilScope, null, 0f, 0f, null, Quaternion.identity);
        recoilScope = null;
        var tools = active;
        if (tools == null || !tools.gameplayAllowed() || !tools.LocalGun(__instance))
            return;
        if (tools.CanRecoil && tools.settings.Recoil.On && __instance is Component gun)
        {
            var body = gun.GetComponentInParent<Rigidbody>();
            recoilScope = body != null ? body.transform : gun.transform;
        }
        if (tools.settings.SilentAim.On && tools.firePoint?.Invoke(__instance) is Transform fp && GameApi.Alive(fp))
        {
            if (tools.TryFindSilentTarget(fp.position, fp.forward, out var targetPos))
            {
                var dir = targetPos - fp.position;
                if (dir.sqrMagnitude > .01f)
                {
                    __state.AimPoint = fp;
                    __state.SavedRotation = fp.rotation;
                    fp.rotation = Quaternion.LookRotation(dir.normalized);
                }
            }
        }
        var round = tools.cartridge != null ? tools.cartridge(__instance) : null;
        var shot = GameApi.Alive(round) && tools.projectile != null ? tools.projectile(round) : null;
        if (!GameApi.Alive(shot))
            return;

        __state.Projectile = shot;
        if (tools.CanDamage && tools.settings.Damage.Value != 1f && tools.damage != null && tools.setDamage != null)
        {
            var original = tools.damage(shot!);
            __state.Damage = original;
            tools.setDamage(shot!, original * tools.settings.Damage.Value);
        }

        if (tools.startSpeed != null && tools.setStartSpeed != null && tools.settings.MuzzleVelocity.Value != 1f)
        {
            var origSpd = tools.startSpeed(shot!);
            if (origSpd > 0f)
            {
                __state.Velocity = origSpd;
                tools.setStartSpeed(shot!, origSpd * tools.settings.MuzzleVelocity.Value);
            }
        }

        if (tools.settings.ExplosiveBullets.On || tools.settings.Hitmarkers.On)
        {
            var firePt = tools.firePoint?.Invoke(__instance);
            if (firePt != null)
            {
                var dir = firePt.forward;
                if (Physics.Raycast(firePt.position, dir, out var hit, 120f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (tools.settings.ExplosiveBullets.On)
                        tools.TriggerExplosion(hit.point, hit.normal);
                    if (tools.settings.Hitmarkers.On && hit.collider != null && tools.IsTargetEntity(hit.collider.transform))
                        tools.TriggerHitmarker(hit.point);
                }
            }
        }
    }

    private static Exception? EndFire(Exception? __exception, ShotState __state)
    {
        recoilScope = __state.Previous;
        if (__state.AimPoint != null)
            __state.AimPoint.rotation = __state.SavedRotation;
        if (GameApi.Alive(__state.Projectile))
        {
            if (__state.Damage > 0f)
                active?.setDamage?.Invoke(__state.Projectile!, __state.Damage);
            if (__state.Velocity > 0f)
                active?.setStartSpeed?.Invoke(__state.Projectile!, __state.Velocity);
        }
        return __exception;
    }

    private static void FilterRecoil(Rigidbody __instance, ref Vector3 __0)
    {
        if (recoilScope != null && __instance != null && __instance.transform.IsChildOf(recoilScope))
            __0 = Vector3.zero;
    }

    private void ApplyRate(Component? gun)
    {
        if (gun == null)
            return;
        var current = ReadRate(gun);
        var original = modifiedRates.TryGetValue(gun, out var change) && change.Applied == current ? change.Original : current;
        if (!float.IsFinite(original.Rpm) || original.Rpm <= 0f) return;
        var rpm = original.Rpm * settings.FireRate.Value;
        var updated = new FireRate(rpm, rpm / 60f, 60f / rpm);
        if (current != updated)
        {
            modifiedRates[gun] = (original, updated);
            WriteRate(gun, updated);
        }
    }

    private FireRate ReadRate(Component gun) => new(roundsPerMinute!(gun), roundsPerSecond!(gun), fireDuration!(gun));

    private void WriteRate(Component gun, FireRate rate)
    {
        setRoundsPerMinute!(gun, rate.Rpm);
        setRoundsPerSecond!(gun, rate.RoundsPerSecond);
        setFireDuration!(gun, rate.Duration);
    }

    private void RestoreRate(Component gun)
    {
        if (modifiedRates.Remove(gun, out var values) && gun != null && ReadRate(gun) == values.Applied)
            WriteRate(gun, values.Original);
    }

    private void RestoreRates()
    {
        if (modifiedRates.Count == 0)
            return;
        foreach (var weapon in modifiedRates.Keys.ToArray())
            RestoreRate(weapon);
    }

    internal string Describe()
    {
        var reserveText = "";
        var inv = inventoryInstance?.Invoke(null);
        if (GameApi.Alive(inv) && getCartridgeCount != null)
        {
            try
            {
                var l = lightGroup?.Invoke(inv) is { } lg && GameApi.Alive(lg) ? (int)(getCartridgeCount.Invoke(inv, new[] { lg }) ?? 0) : 0;
                var m = mediumGroup?.Invoke(inv) is { } mg && GameApi.Alive(mg) ? (int)(getCartridgeCount.Invoke(inv, new[] { mg }) ?? 0) : 0;
                var h = heavyGroup?.Invoke(inv) is { } hg && GameApi.Alive(hg) ? (int)(getCartridgeCount.Invoke(inv, new[] { hg }) ?? 0) : 0;
                reserveText = $" · Pouch L:{l} M:{m} H:{h}";
            }
            catch { }
        }

        var gun = rightGun != null ? rightGun : leftGun;
        if (gun == null)
            return string.IsNullOrEmpty(reserveText) ? "Hold a weapon to inspect." : "No held weapon" + reserveText;
        var count = gunAmmo?.Invoke(gun);
        var rpm = roundsPerMinute?.Invoke(gun);
        return $"{gun.name}: {count?.ToString() ?? "?"} rds | {rpm?.ToString("0") ?? "?"} RPM{reserveText}";
    }

    private void ApplyWeightlessGuns()
    {
        weightlessApplied = true;
        player.ApplyArmInternalMult(3.5f);
        CheckWeightlessGun(leftObject);
        CheckWeightlessGun(rightObject);
    }

    private void CheckWeightlessGun(GameObject? obj)
    {
        if (obj == null) return;
        var rb = obj.GetComponent<Rigidbody>() ?? obj.GetComponentInParent<Rigidbody>();
        if (rb != null && !rb.isKinematic)
        {
            if (!originalMasses.ContainsKey(rb))
                originalMasses[rb] = rb.mass;
            rb.mass = 0.04f;
            rb.drag = 0f;
            rb.angularDrag = 0.05f;
        }
    }

    private void RestoreWeightlessGuns()
    {
        weightlessApplied = false;
        player.ApplyArmInternalMult(1f);
        foreach (var (rb, mass) in originalMasses)
        {
            if (rb != null)
                rb.mass = mass;
        }
        originalMasses.Clear();
    }

    internal void TriggerExplosion(Vector3 point, Vector3 normal)
    {
        try
        {
            var colliders = Physics.OverlapSphere(point, 4.5f);
            for (var i = 0; i < colliders.Length; i++)
            {
                var col = colliders[i];
                if (col == null || col.isTrigger) continue;
                if (player.PartOfRig(col.transform)) continue;
                if (col.attachedRigidbody is { } rb && !rb.isKinematic)
                    rb.AddExplosionForce(820f, point, 4.5f, 1.2f, ForceMode.Impulse);
                if (lookupDamageReceiver != null && receiveAttack != null && attackTypeClass != null)
                {
                    var receiver = lookupDamageReceiver(col.gameObject);
                    if (GameApi.Alive(receiver))
                    {
                        var attack = Activator.CreateInstance(attackTypeClass);
                        if (attack != null)
                        {
                            SetStructOrProp(attack, "damage", 45f * settings.Damage.Value);
                            SetStructOrProp(attack, "origin", point);
                            SetStructOrProp(attack, "direction", normal);
                            receiveAttack.Invoke(receiver!, new[] { attack });
                        }
                    }
                }
                if (fusion.IsNetworked() && fusion.TryFindHitPlayer(col.transform, out var smallId, out var part))
                    fusion.TrySendPlayerDamage(smallId, 50f * settings.Damage.Value, point, normal, normal, part);
            }

            SpawnExplosionFx(point);
            PlayExplosionSound(point);
        }
        catch { }
    }

    internal void TriggerHitmarker(Vector3 point)
    {
        PlayHitmarkerSound();
        player.PulseHaptic(.018f, .22f);
    }

    private void PlayHitmarkerSound()
    {
        if (hitmarkerClip == null)
            hitmarkerClip = CreateHitmarkerClip();
        if (hitmarkerClip != null && player.Head is { } head)
            AudioSource.PlayClipAtPoint(hitmarkerClip, head.position, .75f);
    }

    private static AudioClip CreateHitmarkerClip()
    {
        const int sampleRate = 44100;
        const float duration = 0.055f;
        var numSamples = (int)(sampleRate * duration);
        var samples = new float[numSamples];
        for (var i = 0; i < numSamples; i++)
        {
            var t = (float)i / sampleRate;
            var decay = MathF.Exp(-t * 90f);
            var wave = MathF.Sin(2f * MathF.PI * 1850f * t) * .65f
                     + MathF.Sin(2f * MathF.PI * 2600f * t) * .35f;
            samples[i] = wave * decay;
        }
        var clip = AudioClip.Create("Avelis_Hitmarker", numSamples, 1, sampleRate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private void PlayExplosionSound(Vector3 point)
    {
        if (blastClip == null)
            blastClip = CreateBlastClip();
        if (blastClip != null)
            AudioSource.PlayClipAtPoint(blastClip, point, .85f);
    }

    private static AudioClip CreateBlastClip()
    {
        const int sampleRate = 44100;
        const float duration = 0.28f;
        var numSamples = (int)(sampleRate * duration);
        var samples = new float[numSamples];
        var rand = new System.Random(42);
        for (var i = 0; i < numSamples; i++)
        {
            var t = (float)i / sampleRate;
            var decay = MathF.Exp(-t * 18f);
            var noise = (float)(rand.NextDouble() * 2.0 - 1.0) * .75f;
            var thud = MathF.Sin(2f * MathF.PI * 85f * t) * .85f;
            samples[i] = Math.Clamp((thud + noise) * decay, -1f, 1f);
        }
        var clip = AudioClip.Create("Avelis_Blast", numSamples, 1, sampleRate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private void SpawnExplosionFx(Vector3 point)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = "Avelis_BlastFx";
        go.transform.position = point;
        go.transform.localScale = Vector3.one * .65f;
        if (go.GetComponent<Collider>() is { } col) col.enabled = false;
        if (go.GetComponent<MeshRenderer>() is { } mr)
        {
            if (blastMat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                if (shader != null) blastMat = new Material(shader);
            }
            if (blastMat != null)
            {
                var mat = new Material(blastMat) { color = new Color(1f, .55f, .15f, .85f) };
                mr.material = mat;
            }
        }
        Object.Destroy(go, .20f);
    }

    internal bool IsTargetEntity(Transform tr)
    {
        if (player.PartOfRig(tr)) return false;
        if (fusion.IsNetworked() && fusion.TryFindHitPlayer(tr, out _, out _)) return true;
        if (lookupDamageReceiver != null && lookupDamageReceiver(tr.gameObject) != null) return true;
        return false;
    }

    private static void SetStructOrProp(object obj, string name, object? value)
    {
        var t = obj.GetType();
        const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        if (t.GetProperty(name, f) is { CanWrite: true } p) p.SetValue(obj, value);
        else t.GetField(name, f)?.SetValue(obj, value);
    }

    internal void Reset()
    {
        RestoreRates();
        RestoreWeightlessGuns();
        leftGun = rightGun = null;
        leftObject = rightObject = null;
        recoilScope = null;
        silentSnapshots.Clear();
        npcTargets.Clear();
        npcHeadCache.Clear();
    }
}
