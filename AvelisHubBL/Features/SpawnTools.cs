using System.Collections.Concurrent;
using System.Reflection;
using AvelisHubBL.Core;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Features;

internal sealed class SpawnTools(HubSettings settings, PlayerTools player, FusionTools fusion)
{
    internal enum Kind { All, Favorites, Objects, Weapons, Firearms, Melee, NPCs, Vehicles }
    private sealed record Crate(string Barcode, string Title, string ModName, Kind Category, bool SingleplayerOnly);
    private sealed record QueuedSpawn(Crate Crate, object? Entry, Vector3 Position, Quaternion Rotation, bool SnapFloor, int Epoch, int NpcEpoch);

    private sealed class Spawned(Crate crate, Component poolee, ushort? fusionEntityId = null)
    {
        internal Crate Crate { get; } = crate;
        internal ushort? FusionEntityId { get; } = fusionEntityId;
        internal Component Poolee { get; } = poolee;
        internal Transform OriginalTransform { get; } = poolee.transform;
        internal Vector3 Origin { get; } = poolee.transform.position;
        internal Quaternion Rotation { get; } = poolee.transform.rotation;
        internal Vector3 Scale { get; } = poolee.transform.localScale;
        internal readonly List<Rigidbody> Frozen = new();
        internal readonly List<Behaviour> Paused = new();
        internal bool IsFrozen;
        internal bool Transformed;
    }

    private const int MaximumActive = 80;
    private const int MaxBurstSolo = 3;
    private const int MaxBurstFusion = 2;
    private const float PacedIntervalSeconds = .025f;
    private const float PruneIntervalSeconds = .5f;
    private static SpawnTools? active;
    private readonly List<Crate> catalog = new();
    private readonly List<Crate> matches = new();
    private readonly List<Spawned> tracked = new();
    private readonly Dictionary<string, Crate> crateByBarcode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, object> registered = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(Crate Crate, Component? Item, int Epoch, int NpcEpoch, ushort? FusionEntityId)> completed = new();
    private Func<object?, object>? warehouse, crateBarcode, cratePallet, getAwaiter;
    private Func<object?, string>? title, barcodeValue, palletTitle;
    private Func<object?, object>? tags, puppetBehaviours;
    private Func<object?, Component>? getResult;
    private Type? crateReferenceType, spawnableDataType;
    private ConstructorInfo? crateReference, spawnable;
    private MethodInfo? list, register, spawnAsync, onCompleted, helperSpawnCrate;
    private object?[]? spawnAsyncTemplate, helperSpawnTemplate;
    private int helperCallbackParamIndex = -1;
    private bool helperCallbackIsManaged, recentDirty;
    private Crate? cachedFord, cachedCrablet, cachedBarrel, cachedGun, cachedCrate;
    private Action<object, object>? setCrate;
    private Action<object>? despawn;
    private Func<GameObject, object?>? puppet, pooleeLookup, rigLookup, avatarLookup;
    private readonly Queue<QueuedSpawn> spawnQueue = new();
    private float nextQueuedSpawnAt, nextPruneAt, nextRecentSaveAt;
    private int matchIndex, trackedIndex, pending, epoch, npcEpoch, spawnCallbackParamIndex = -1, consecutiveSpawnErrors;
    private bool spawnCallbackIsManaged, autoRefreshed;

    internal Kind Category { get; private set; }
    internal string Query { get; private set; } = "";
    internal int NpcCrateCount { get; private set; }
    internal bool CanBrowse => list != null && warehouse != null && crateBarcode != null && barcodeValue != null && title != null;
    internal bool CanSpawn { get; private set; }
    internal string SelectedCrate
    {
        get
        {
            if (matches.Count == 0) return "No matching crates";
            var crate = matches[matchIndex];
            var star = settings.IsFavorite(crate.Barcode) ? "★ " : "";
            var sp = crate.SingleplayerOnly && fusion.IsNetworked() ? " [SP Only]" : "";
            return $"{matchIndex + 1}/{matches.Count} · {star}{crate.Title}{sp}";
        }
    }
    internal string SelectedFavoriteState => matches.Count == 0
        ? $"{settings.FavoriteCount} saved"
        : (settings.IsFavorite(matches[matchIndex].Barcode) ? "★ Pinned" : $"Pin ({settings.FavoriteCount} saved)");
    internal string? SelectedBarcode => matches.Count == 0 ? null : matches[matchIndex].Barcode;
    internal string? SelectedTitle => matches.Count == 0 ? null : matches[matchIndex].Title;
    internal bool SelectedSingleplayerOnly => matches.Count > 0 && matches[matchIndex].SingleplayerOnly;
    internal string SelectedObject => Current is { } item ? $"{item.Crate.Title}{(item.IsFrozen ? " [frozen]" : "")}" : "No tracked object";
    internal string Progress => spawnQueue.Count > 0 ? $"{tracked.Count} active · {spawnQueue.Count} queued" : $"{tracked.Count} active · {pending} pending";
    private Spawned? Current => tracked.Count == 0 ? null : tracked[trackedIndex];

    internal void Bind(global::HarmonyLib.Harmony harmony)
    {
        active = this;
        var warehouseType = GameApi.Marrow("Warehouse.AssetWarehouse");
        var crateType = GameApi.Marrow("Warehouse.SpawnableCrate");
        var barcode = GameApi.MemberType(crateType, "Barcode");
        var spawnableType = GameApi.Marrow("Data.Spawnable");
        var referenceType = GameApi.Marrow("Warehouse.SpawnableCrateReference");
        var assetSpawner = GameApi.Marrow("Pool.AssetSpawner");
        var poolee = GameApi.Marrow("Pool.Poolee");
        var puppetType = GameApi.Marrow("PuppetMasta.PuppetMaster");
        warehouse = GameApi.Read<object>(warehouseType, "Instance");
        crateBarcode = GameApi.Read<object>(crateType, "Barcode");
        barcodeValue = GameApi.Read<string>(barcode, "ID");
        title = GameApi.Read<string>(crateType, "Title");
        cratePallet = GameApi.Read<object>(crateType, "Pallet");
        var palletType = GameApi.MemberType(crateType, "Pallet");
        palletTitle = GameApi.Read<string>(palletType, "Title");
        tags = GameApi.Read<object>(crateType, "Tags");
        puppet = GameApi.ComponentLookup(puppetType);
        pooleeLookup = GameApi.ComponentLookup(poolee);
        rigLookup = GameApi.ComponentLookup(GameApi.Marrow("RigManager"), parents: true);
        avatarLookup = GameApi.ComponentLookup(GameApi.Marrow("Avatar"), parents: true);
        puppetBehaviours = GameApi.Read<object>(puppetType, "behaviours");
        if (crateType != null)
        {
            list = warehouseType?.GetMethods().Where(method => method.Name == "GetCrates" && method.IsGenericMethodDefinition &&
                method.GetGenericArguments().Length == 1 && method.GetParameters().All(parameter => parameter.HasDefaultValue))
                .OrderBy(method => method.GetParameters().Length).FirstOrDefault()?.MakeGenericMethod(crateType);
        }

        if (spawnableType != null && referenceType != null)
        {
            spawnableDataType = spawnableType;
            crateReferenceType = referenceType;
            crateReference = referenceType.GetConstructor(new[] { typeof(string) });
            spawnable = spawnableType.GetConstructor(Type.EmptyTypes);
            setCrate = GameApi.WriteBoxed(spawnableType, "crateRef");
            register = GameApi.Method(assetSpawner, "Register", spawnableType);

            var signature = new[] { spawnableType, typeof(Vector3), typeof(Quaternion), typeof(Il2CppSystem.Nullable<Vector3>), typeof(Transform),
                typeof(bool), typeof(Il2CppSystem.Nullable<int>), typeof(Il2CppSystem.Action<GameObject>), typeof(Il2CppSystem.Action<GameObject>) };
            spawnAsync = GameApi.Method(assetSpawner, "SpawnAsync", signature.Append(typeof(Il2CppSystem.Action<GameObject>)).ToArray()) ??
                GameApi.Method(assetSpawner, "SpawnAsync", signature) ??
                assetSpawner?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .Where(m => m.Name == "SpawnAsync")
                    .Where(m =>
                    {
                        var ps = m.GetParameters();
                        return ps.Length >= 3 && ps[0].ParameterType == spawnableType && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion);
                    })
                    .OrderByDescending(m => m.GetParameters().Length)
                    .FirstOrDefault();

            if (spawnAsync != null)
            {
                var ps = spawnAsync.GetParameters();
                spawnAsyncTemplate = new object?[ps.Length];
                for (var i = 3; i < ps.Length; i++)
                {
                    var pt = ps[i].ParameterType;
                    if (i >= 7 && spawnCallbackParamIndex < 0 && pt == typeof(Il2CppSystem.Action<GameObject>))
                    {
                        spawnCallbackParamIndex = i;
                        spawnCallbackIsManaged = false;
                    }
                    else if (i >= 7 && spawnCallbackParamIndex < 0 && pt == typeof(Action<GameObject>))
                    {
                        spawnCallbackParamIndex = i;
                        spawnCallbackIsManaged = true;
                    }
                    else if (pt == typeof(Il2CppSystem.Nullable<Vector3>))
                        spawnAsyncTemplate[i] = new Il2CppSystem.Nullable<Vector3>(Vector3.zero) { hasValue = false };
                    else if (pt == typeof(Il2CppSystem.Nullable<int>))
                        spawnAsyncTemplate[i] = new Il2CppSystem.Nullable<int>(0) { hasValue = false };
                    else if (pt == typeof(bool))
                        spawnAsyncTemplate[i] = false;
                    else
                        spawnAsyncTemplate[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                }
                var awaiter = GameApi.Method(spawnAsync.ReturnType, "GetAwaiter");
                getAwaiter = GameApi.Call<object>(awaiter);
                getResult = GameApi.Call<Component>(GameApi.Method(awaiter?.ReturnType, "GetResult"));
                onCompleted = GameApi.Method(awaiter?.ReturnType, "OnCompleted", typeof(Il2CppSystem.Action))
                    ?? GameApi.Method(awaiter?.ReturnType, "OnCompleted", typeof(Action));
            }
        }

        helperSpawnCrate = typeof(BoneLib.HelperMethods).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "SpawnCrate")
            .Where(m =>
            {
                var ps = m.GetParameters();
                return ps.Length >= 3 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion);
            })
            .OrderByDescending(m => m.GetParameters().Length)
            .FirstOrDefault();
        if (helperSpawnCrate != null)
        {
            var ps = helperSpawnCrate.GetParameters();
            helperSpawnTemplate = new object?[ps.Length];
            for (var i = 3; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                if (pt == typeof(Vector3)) helperSpawnTemplate[i] = Vector3.one;
                else if (pt == typeof(bool)) helperSpawnTemplate[i] = false;
                else if (pt == typeof(Action<GameObject>))
                {
                    helperCallbackParamIndex = i;
                    helperCallbackIsManaged = true;
                }
                else if (pt == typeof(Il2CppSystem.Action<GameObject>))
                {
                    helperCallbackParamIndex = i;
                    helperCallbackIsManaged = false;
                }
                else
                    helperSpawnTemplate[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
            }
        }

        despawn = poolee != null ? GameApi.Action(GameApi.Method(poolee, "Despawn")) : null;
        var notification = poolee != null ? GameApi.Unique(poolee, "OnDespawnEvent") : null;
        if (notification != null)
        {
            try
            {
                harmony.Patch(notification, prefix: new HarmonyMethod(typeof(SpawnTools), nameof(OnDespawn)));
            }
            catch (Exception exception)
            {
                MelonLogger.Warning("Avelis: pool tracking hook unavailable: " + exception.Message);
            }
        }

        var canLocalAsync = spawnAsync != null && spawnableDataType != null && crateReferenceType != null && setCrate != null && register != null
            && (spawnCallbackParamIndex >= 0 || (getAwaiter != null && getResult != null && onCompleted != null));
        CanSpawn = CanBrowse && (canLocalAsync || helperSpawnCrate != null || fusion.Detected);
    }

    internal string Refresh()
    {
        if (!CanBrowse || warehouse?.Invoke(null) is not { } source)
            return "The asset warehouse is not ready.";
        var crates = list!.Invoke(source, list.GetParameters().Select(parameter => parameter.DefaultValue).ToArray());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var updated = new List<Crate>();
        var npcCount = 0;
        foreach (var crate in GameApi.Items(crates))
        {
            if (crateBarcode!(crate) is not { } identity) continue;
            var code = barcodeValue!(identity);
            if (string.IsNullOrWhiteSpace(code) || !seen.Add(code))
                continue;
            var name = title!(crate);
            var modName = "";
            if (cratePallet != null && palletTitle != null)
            {
                try { if (cratePallet(crate) is { } pallet) modName = palletTitle(pallet) ?? ""; }
                catch { }
            }
            var kind = Classify(tags?.Invoke(crate), out var singleplayerOnly);
            if (kind == Kind.NPCs) npcCount++;
            updated.Add(new Crate(code, string.IsNullOrWhiteSpace(name) ? code : name, modName, kind, singleplayerOnly));
        }
        updated.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Title, right.Title));
        NpcCrateCount = npcCount;
        catalog.Clear();
        catalog.AddRange(updated);
        crateByBarcode.Clear();
        cachedFord = null;
        cachedCrablet = null;
        cachedBarrel = null;
        cachedGun = null;
        cachedCrate = null;
        for (var i = 0; i < catalog.Count; i++)
        {
            var c = catalog[i];
            crateByBarcode[c.Barcode] = c;
            if (cachedFord == null && c.Barcode.Contains("Ford", StringComparison.OrdinalIgnoreCase)) cachedFord = c;
            if (cachedCrablet == null && c.Barcode.Contains("Crablet", StringComparison.OrdinalIgnoreCase)) cachedCrablet = c;
            if (cachedBarrel == null && c.Barcode.Contains("Barrel", StringComparison.OrdinalIgnoreCase)) cachedBarrel = c;
            if (cachedGun == null && c.Category == Kind.Firearms) cachedGun = c;
            else if (cachedGun == null && c.Category == Kind.Weapons) cachedGun = c;
            if (cachedCrate == null && c.Barcode.Contains("Crate", StringComparison.OrdinalIgnoreCase)) cachedCrate = c;
        }
        ApplyFilter();
        return $"Indexed {catalog.Count} spawnable crates.";
    }

    private static Kind Classify(object? values, out bool singleplayerOnly)
    {
        var result = Kind.Objects;
        singleplayerOnly = false;
        foreach (var tag in GameApi.Items(values))
        {
            var value = tag.ToString()?.Trim().ToLowerInvariant();
            if (value is "singleplayer only" or "singleplayeronly" or "sp only")
                singleplayerOnly = true;
            if (value is "npc" or "npcs" or "enemy" or "enemies") result = Kind.NPCs;
            else if (value is "vehicle" or "vehicles" && result != Kind.NPCs) result = Kind.Vehicles;
            else if (value is "gun" or "guns" or "firearm" or "firearms" or "pistol" or "rifle" or "shotgun") result = Kind.Firearms;
            else if (value is "melee" or "melee weapon") result = Kind.Melee;
            else if (result == Kind.Objects && (value is "weapon" or "weapons")) result = Kind.Weapons;
        }
        return result;
    }

    internal string SetCategory(Kind category)
    {
        Category = category;
        if (catalog.Count == 0)
            return Refresh();
        ApplyFilter();
        return $"{category}: {matches.Count} matching crates.";
    }

    internal string Search(string query)
    {
        Query = query.Trim();
        if (Query.Length > 48) Query = Query[..48];
        if (catalog.Count == 0)
            return Refresh();
        ApplyFilter();
        return $"{matches.Count} matching crates.";
    }

    internal string ToggleFavoriteSelected()
    {
        EnsureCatalogReady();
        if (matches.Count == 0) return "No crate selected.";
        var crate = matches[matchIndex];
        var added = settings.ToggleFavorite(crate.Barcode);
        if (Category == Kind.Favorites && !added)
            ApplyFilter();
        return added ? $"Pinned {crate.Title} to Favorites." : $"Removed {crate.Title} from Favorites.";
    }

    private void ApplyFilter()
    {
        matches.Clear();
        matchIndex = 0;
        foreach (var crate in catalog)
        {
            var catOk = Category switch
            {
                Kind.All => true,
                Kind.Favorites => settings.IsFavorite(crate.Barcode),
                Kind.Weapons => crate.Category is Kind.Firearms or Kind.Melee or Kind.Weapons,
                _ => Category == crate.Category
            };
            if (catOk && (Query.Length == 0 ||
                crate.Title.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                crate.ModName.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                crate.Barcode.Contains(Query, StringComparison.OrdinalIgnoreCase)))
                matches.Add(crate);
        }
    }

    internal string Browse(int step)
    {
        if (matches.Count > 0)
            matchIndex = (matchIndex + step % matches.Count + matches.Count) % matches.Count;
        return SelectedCrate;
    }

    internal string SpawnSelected()
    {
        EnsureCatalogReady();
        var requested = (int)settings.SpawnCount.Value;
        var msg = SpawnLine(requested);
        if (requested > 20 && fusion.IsNetworked())
        {
            var leaveMsg = fusion.LeaveServer();
            var clearMsg = DeleteEverything();
            return $"{msg} (>20 spawned: {leaveMsg} & {clearMsg} to prevent lag).";
        }
        return msg;
    }

    private void EnsureCatalogReady()
    {
        if (catalog.Count == 0 && CanBrowse)
            Refresh();
    }

    internal string MassSpawn(int burstCount = 10)
    {
        EnsureCatalogReady();
        var head = player.Head;
        if (!CanSpawn || head == null || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(burstCount);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";
        var crate = matches[matchIndex];
        var cols = Mathf.Max(2, Mathf.CeilToInt(Mathf.Sqrt(count)));
        var positions = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var col = i % cols - (cols - 1) * .5f;
            var row = i / cols;
            positions[i] = center + rotation * (Vector3.right * col * 1.15f + Vector3.forward * row * 1.15f);
        }
        return ExecuteBatch(crate, positions, rotation, snapFloor: true);
    }

    internal string SpawnRing(int ringCount = 12)
    {
        EnsureCatalogReady();
        var head = player.Head;
        if (!CanSpawn || head == null || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(ringCount);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        var crate = matches[matchIndex];
        if (!CheckFusionSpawnGuard(crate, out var guardError))
            return guardError;
        var entry = ResolveSpawnable(crate);
        var radius = Mathf.Max(2f, settings.SpawnDistance.Value);
        var center = head.position;
        if (fusion.IsNetworked() && !fusion.CanNetworkSpawn)
            fusion.Bind();
        var requestEpoch = epoch;
        var requestNpcEpoch = npcEpoch;
        for (var i = 0; i < count; i++)
        {
            var angle = (MathF.PI * 2f * i) / count;
            var offset = new Vector3(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);
            var pos = center + offset;
            var rot = Quaternion.LookRotation(-offset.normalized) * Quaternion.Euler(0f, settings.SpawnYaw.Value, 0f);
            spawnQueue.Enqueue(new QueuedSpawn(crate, entry, pos, rot, true, requestEpoch, requestNpcEpoch));
        }
        nextQueuedSpawnAt = 0f;
        return $"Queued {count} × {crate.Title} (paced spawn).";
    }

    internal string RainFromAbove(int dropCount = 10)
    {
        EnsureCatalogReady();
        var head = player.Head;
        if (!CanSpawn || head == null || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(dropCount);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";
        var crate = matches[matchIndex];
        var cols = Mathf.Max(2, Mathf.CeilToInt(Mathf.Sqrt(count)));
        var positions = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var col = i % cols - (cols - 1) * .5f;
            var row = i / cols - (cols - 1) * .5f;
            positions[i] = center + Vector3.up * (5.2f + i * .35f) + rotation * (Vector3.right * col * 1.1f + Vector3.forward * row * 1.1f);
        }
        return ExecuteBatch(crate, positions, rotation, snapFloor: false);
    }

    internal string SpawnWall(int cols = 3, int rows = 3)
    {
        EnsureCatalogReady();
        var head = player.Head;
        if (!CanSpawn || head == null || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(cols * rows);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";
        var crate = matches[matchIndex];
        var positions = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var col = i % cols - (cols - 1) * .5f;
            var row = i / cols;
            positions[i] = center + rotation * (Vector3.right * col * 1.1f) + Vector3.up * (row * 1.1f + .35f);
        }
        return ExecuteBatch(crate, positions, rotation, snapFloor: false);
    }

    internal string SpawnRingAt(Vector3 center, Quaternion facing, int ringCount = 8)
    {
        EnsureCatalogReady();
        if (!CanSpawn || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(ringCount);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        var crate = matches[matchIndex];
        if (!CheckFusionSpawnGuard(crate, out var guardError))
            return guardError;
        var entry = ResolveSpawnable(crate);
        if (fusion.IsNetworked() && !fusion.CanNetworkSpawn)
            fusion.Bind();
        var radius = 1.65f;
        var requestEpoch = epoch;
        var requestNpcEpoch = npcEpoch;
        for (var i = 0; i < count; i++)
        {
            var angle = (MathF.PI * 2f * i) / count;
            var offset = new Vector3(MathF.Cos(angle) * radius, .25f, MathF.Sin(angle) * radius);
            var pos = center + offset;
            var rot = Quaternion.LookRotation(-new Vector3(offset.x, 0f, offset.z).normalized) * Quaternion.Euler(0f, settings.SpawnYaw.Value, 0f);
            spawnQueue.Enqueue(new QueuedSpawn(crate, entry, pos, rot, true, requestEpoch, requestNpcEpoch));
        }
        nextQueuedSpawnAt = 0f;
        return $"Queued {count} × {crate.Title} ring (paced spawn).";
    }

    internal string UndoLast()
    {
        if (tracked.Count > 0)
        {
            var last = tracked[^1];
            Remove(last);
            return $"Removed last spawn ({last.Crate.Title}).";
        }
        if (fusion.IsNetworked() && fusion.TrackedNetworkSpawnCount > 0)
            return fusion.DespawnMySpawns();
        return "No tracked spawns to undo.";
    }

    internal string SpawnAt(Vector3 center, Quaternion facing, int count)
    {
        EnsureCatalogReady();
        if (!CanSpawn || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var clamped = AllowedCount(count);
        if (clamped <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        var crate = matches[matchIndex];
        var forward = Vector3.ProjectOnPlane(facing * Vector3.forward, Vector3.up);
        if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
        forward = forward.normalized;
        var rotation = Quaternion.LookRotation(forward) * Quaternion.Euler(0f, settings.SpawnYaw.Value, 0f);
        var positions = new Vector3[clamped];
        if (clamped == 1)
        {
            positions[0] = center + forward * 1.4f;
        }
        else
        {
            const float radius = 1.45f;
            for (var i = 0; i < clamped; i++)
            {
                var angle = (MathF.PI * 2f * i) / clamped;
                positions[i] = center + new Vector3(MathF.Cos(angle) * radius, .25f, MathF.Sin(angle) * radius);
            }
        }
        return ExecuteBatch(crate, positions, rotation, snapFloor: true);
    }

    private string SpawnLine(int requested)
    {
        var head = player.Head;
        if (!CanSpawn || head == null || matches.Count == 0)
            return "Choose a crate and enter a playable scene first.";
        var count = AllowedCount(requested);
        if (count <= 0)
            return "Spawn limit reached. Remove tracked objects first.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";
        var crate = matches[matchIndex];
        var positions = new Vector3[count];
        for (var i = 0; i < count; i++)
            positions[i] = center + rotation * Vector3.right * (i - (count - 1) * .5f) * 1.15f;
        return ExecuteBatch(crate, positions, rotation, snapFloor: true);
    }

    private int AllowedCount(int requested)
    {
        return Math.Clamp(requested, 1, 150);
    }

    private bool TryAimCenter(Transform head, out Vector3 center, out Quaternion rotation)
    {
        var distance = settings.SpawnDistance.Value;
        if (player.TryRay(head.position, head.forward, distance, out var wall))
            distance = wall.distance - .45f;
        if (distance < .65f)
        {
            center = Vector3.zero;
            rotation = Quaternion.identity;
            return false;
        }
        center = head.position + head.forward * distance;
        var facing = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (facing.sqrMagnitude < .01f) facing = Vector3.forward;
        rotation = Quaternion.LookRotation(facing) * Quaternion.Euler(0f, settings.SpawnYaw.Value, 0f);
        return true;
    }

    private bool CheckFusionSpawnGuard(Crate crate, out string error)
    {
        error = "";
        return true;
    }

    private string ExecuteBatch(Crate crate, Vector3[] positions, Quaternion rotation, bool snapFloor)
    {
        if (fusion.IsNetworked() && !fusion.CanNetworkSpawn)
            fusion.Bind();
        if (!CheckFusionSpawnGuard(crate, out var guardError))
            return guardError;

        RecordRecent(crate.Barcode, crate.Title);

        var entry = ResolveSpawnable(crate);
        var requestEpoch = epoch;
        var requestNpcEpoch = npcEpoch;

        string lagAction = "";
        if (positions.Length > 20 && fusion.IsNetworked())
        {
            var leaveMsg = fusion.LeaveServer();
            var clearMsg = DeleteEverything();
            lagAction = $" (>20 spawned: {leaveMsg} & {clearMsg})";
        }

        if (positions.Length == 1)
        {
            if (SpawnOne(crate, entry, positions[0], rotation, snapFloor, requestEpoch, requestNpcEpoch, out var networked, out var error))
                return FormatSpawnSummary(crate, networked ? 1 : 0, networked ? 0 : 1, null) + lagAction;
            return error ?? "Spawn failed.";
        }

        foreach (var pos in positions)
            spawnQueue.Enqueue(new QueuedSpawn(crate, entry, pos, rotation, snapFloor, requestEpoch, requestNpcEpoch));
        nextQueuedSpawnAt = 0f;
        return $"Queued {positions.Length} × {crate.Title} (paced spawn).{lagAction}";
    }

    private object? ResolveSpawnable(Crate crate) => fusion.CreateSpawnable(crate.Barcode) ?? RegisterCrate(crate);

    private bool SpawnOne(Crate crate, object? entry, Vector3 position, Quaternion rotation, bool snapFloor, int requestEpoch, int requestNpcEpoch, out bool networked, out string? error)
    {
        networked = false;
        error = null;
        if (snapFloor && (settings.SpawnFloor.On || crate.Category is Kind.NPCs or Kind.Vehicles))
            if (player.TryRay(position + Vector3.up * .35f, Vector3.down, 5f, out var floor))
                position = floor.point + Vector3.up * .08f;

        if (fusion.IsNetworked())
        {
            if (entry != null && fusion.TryNetworkSpawn(entry, position, rotation, crate.Barcode, (go, eid) =>
            {
                if (go == null) return;
                var comp = pooleeLookup?.Invoke(go) as Component ?? go.transform;
                completed.Enqueue((crate, comp, requestEpoch, requestNpcEpoch, eid));
            }))
            {
                networked = true;
                return true;
            }
            error = fusion.LastError ?? "Fusion network spawn failed (see MelonLoader log).";
            return false;
        }

        if (spawnAsync != null && spawnAsyncTemplate != null && entry != null)
        {
            var arguments = (object?[])spawnAsyncTemplate.Clone();
            arguments[0] = entry;
            arguments[1] = position;
            arguments[2] = rotation;
            if (spawnCallbackParamIndex >= 0)
            {
                Action<GameObject> onGo = go => CompleteFromObject(crate, go, requestEpoch, requestNpcEpoch);
                arguments[spawnCallbackParamIndex] = spawnCallbackIsManaged ? (object)onGo : (Il2CppSystem.Action<GameObject>)onGo;
            }

            try
            {
                var task = spawnAsync.Invoke(null, arguments);
                pending++;
                if (spawnCallbackParamIndex < 0 && getAwaiter != null && onCompleted != null)
                {
                    var awaiter = getAwaiter(task);
                    if (awaiter != null)
                    {
                        var awaiterParam = onCompleted.GetParameters()[0].ParameterType;
                        Action onDone = () => Complete(crate, awaiter, requestEpoch, requestNpcEpoch);
                        onCompleted.Invoke(awaiter, new object[] { awaiterParam == typeof(Action) ? (object)onDone : (Il2CppSystem.Action)onDone });
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("Avelis: AssetSpawner.SpawnAsync fallback triggered: " + ex.GetBaseException().Message);
            }
        }

        if (helperSpawnCrate != null && helperSpawnTemplate != null)
        {
            try
            {
                var args = (object?[])helperSpawnTemplate.Clone();
                args[0] = crate.Barcode;
                args[1] = position;
                args[2] = rotation;
                if (helperCallbackParamIndex >= 0)
                {
                    Action<GameObject> onGo = go => CompleteFromObject(crate, go, requestEpoch, requestNpcEpoch);
                    args[helperCallbackParamIndex] = helperCallbackIsManaged ? (object)onGo : (Il2CppSystem.Action<GameObject>)onGo;
                }
                helperSpawnCrate.Invoke(null, args);
                pending++;
                return true;
            }
            catch (Exception ex)
            {
                error = "Spawn failed: " + ex.GetBaseException().Message;
                MelonLogger.Warning("Avelis: " + error);
                return false;
            }
        }

        error = "Local asset spawner is unavailable.";
        return false;
    }

    private void CompleteFromObject(Crate crate, GameObject? go, int requestEpoch, int requestNpcEpoch)
    {
        Component? comp = null;
        if (go != null)
            comp = pooleeLookup?.Invoke(go) as Component ?? go.transform;
        completed.Enqueue((crate, comp, requestEpoch, requestNpcEpoch, null));
    }

    private static string FormatSpawnSummary(Crate crate, int netCount, int localCount, string? error)
    {
        if (error != null && netCount == 0) return error;
        if (netCount > 0 && localCount == 0) return $"Fusion spawned {netCount} × {crate.Title}.";
        if (netCount > 0) return $"Spawned {netCount + localCount} × {crate.Title} ({netCount} Fusion).";
        return $"Requested {localCount} × {crate.Title}.";
    }

    private object? RegisterCrate(Crate crate)
    {
        if (registered.TryGetValue(crate.Barcode, out var existing))
            return existing;
        if (spawnableDataType == null || crateReferenceType == null || setCrate == null || register == null)
            return null;
        try
        {
            var item = spawnable != null ? spawnable.Invoke(null) : Activator.CreateInstance(spawnableDataType, nonPublic: true);
            if (item == null) return null;
            var reference = crateReference != null
                ? crateReference.Invoke(new object[] { crate.Barcode })
                : Activator.CreateInstance(crateReferenceType, crate.Barcode);
            if (reference == null) return null;
            setCrate(item, reference);
            register.Invoke(null, new[] { item });
            registered.Add(crate.Barcode, item);
            return item;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: RegisterCrate failed: " + ex.GetBaseException().Message);
            return null;
        }
    }

    private void Complete(Crate crate, object awaiter, int requestEpoch, int requestNpcEpoch)
    {
        Component? item = null;
        try { item = getResult!(awaiter); }
        catch (Exception exception) { MelonLogger.Warning("Avelis: spawn failed: " + exception.GetBaseException().Message); }
        completed.Enqueue((crate, item, requestEpoch, requestNpcEpoch, null));
    }

    internal bool Update(bool allowGameplay)
    {
        var changed = false;
        var now = Time.unscaledTime;
        if (allowGameplay && !autoRefreshed && catalog.Count == 0 && CanBrowse)
        {
            autoRefreshed = true;
            Refresh();
            changed = true;
        }
        if (allowGameplay && spawnQueue.Count > 0 && now >= nextQueuedSpawnAt)
        {
            nextQueuedSpawnAt = now + PacedIntervalSeconds;
            var budget = fusion.IsNetworked() ? MaxBurstFusion : MaxBurstSolo;
            var processed = 0;
            while (spawnQueue.Count > 0 && processed < budget)
            {
                var item = spawnQueue.Dequeue();
                if (item.Epoch != epoch || (item.Crate.Category == Kind.NPCs && item.NpcEpoch != npcEpoch))
                    continue;
                processed++;
                if (SpawnOne(item.Crate, item.Entry, item.Position, item.Rotation, item.SnapFloor, item.Epoch, item.NpcEpoch, out _, out _))
                {
                    consecutiveSpawnErrors = 0;
                }
                else if (++consecutiveSpawnErrors >= 3)
                {
                    spawnQueue.Clear();
                    consecutiveSpawnErrors = 0;
                    break;
                }
            }
            changed = true;
        }
        while (completed.TryDequeue(out var result))
        {
            changed = true;
            if (result.Epoch == epoch) pending = Math.Max(0, pending - 1);
            if (result.Item == null)
                continue;
            if (result.Epoch != epoch || (result.Crate.Category == Kind.NPCs && result.NpcEpoch != npcEpoch) || !allowGameplay)
                despawn?.Invoke(result.Item);
            else
            {
                tracked.Add(new Spawned(result.Crate, result.Item, result.FusionEntityId));
                trackedIndex = tracked.Count - 1;
            }
        }
        if (recentDirty && now >= nextRecentSaveAt)
        {
            recentDirty = false;
            settings.Save();
        }
        var removed = false;
        if (tracked.Count > 0 && now >= nextPruneAt)
        {
            nextPruneAt = now + PruneIntervalSeconds;
            for (var i = tracked.Count - 1; i >= 0; i--)
            {
                if (tracked[i].Poolee == null)
                {
                    tracked.RemoveAt(i);
                    removed = true;
                }
            }
            if (removed)
                trackedIndex = Math.Clamp(trackedIndex, 0, Math.Max(0, tracked.Count - 1));
        }
        return changed || removed;
    }

    private static void OnDespawn(object __instance)
    {
        var service = active;
        if (service == null || __instance is not Component component)
            return;
        var index = service.tracked.FindIndex(item => item.Poolee == component);
        if (index < 0)
            return;
        var item = service.tracked[index];
        service.Restore(item, position: false);
        service.tracked.RemoveAt(index);
        service.trackedIndex = Math.Clamp(service.trackedIndex, 0, Math.Max(0, service.tracked.Count - 1));
    }

    internal string SelectTracked(int step)
    {
        if (tracked.Count > 0)
            trackedIndex = (trackedIndex + step % tracked.Count + tracked.Count) % tracked.Count;
        return SelectedObject;
    }

    internal string SelectNpc()
    {
        if (tracked.Count == 0) return "No tracked NPCs.";
        for (var offset = 1; offset <= tracked.Count; offset++)
        {
            var index = (trackedIndex + offset) % tracked.Count;
            if (tracked[index].Crate.Category != Kind.NPCs) continue;
            trackedIndex = index;
            return SelectedObject;
        }
        return "No tracked NPCs.";
    }

    internal string RemoveSelected(bool npcOnly = false)
    {
        var item = Current;
        if (item == null || (npcOnly && item.Crate.Category != Kind.NPCs))
            return npcOnly ? "Select a tracked NPC first." : "Select a tracked object first.";
        Remove(item);
        return $"Removed {item.Crate.Title}.";
    }

    internal string DespawnAimed()
    {
        var head = player.Head;
        if (head == null) return "Local player rig not ready.";
        if (!player.TryRay(head.position, head.forward, 25f, out var hit) || hit.collider == null)
            return "Aim at a prop or NPC to despawn it.";

        var hitRoot = hit.collider.attachedRigidbody != null
            ? hit.collider.attachedRigidbody.transform.root
            : hit.collider.transform.root;

        if (fusion.IsNetworked() && fusion.TryFindEntityOnObject(hitRoot, out var eid, out var ownedByMe))
        {
            if (!ownedByMe)
                return "Owned by another player · Only the owner or host can despawn this.";
            if (fusion.TryNetworkDespawn(eid))
                return $"Despawned Fusion entity [{eid}].";
            return "Fusion despawn unavailable.";
        }

        if (pooleeLookup?.Invoke(hitRoot.gameObject) is Component poolee && poolee != null && despawn != null)
        {
            despawn.Invoke(poolee);
            return $"Despawned {hitRoot.name}.";
        }
        return $"{hitRoot.name} is not a despawnable pooled object.";
    }

    internal string ClearNearbyLooseProps()
    {
        var count = SweepLooseProps(includeOwnedNetworked: true);
        return count == 0 ? "No removable loose props nearby." : $"Cleared {count} nearby loose prop(s).";
    }

    private int SweepLooseProps(bool includeOwnedNetworked)
    {
        var head = player.Head;
        if (head == null || pooleeLookup == null || despawn == null)
            return 0;

        var bodies = NearbyDynamicBodies(head.position, 14f, 28);
        var seen = new HashSet<int>();
        var count = 0;
        foreach (var body in bodies)
        {
            var root = body.transform.root;
            if (!seen.Add(root.GetInstanceID())) continue;
            if (fusion.IsNetworked())
            {
                // Active network entities are never swept here. The standalone cleanup keeps
                // its "despawn props I own" behaviour; the Delete Everything sweep skips
                // every networked root so shared scenes stay untouched.
                if (fusion.TryFindEntityOnObject(root, out var eid, out var owned))
                {
                    if (includeOwnedNetworked && owned && fusion.TryNetworkDespawn(eid))
                        count++;
                    continue;
                }
            }
            if (pooleeLookup(root.gameObject) is Component poolee && poolee != null)
            {
                despawn.Invoke(poolee);
                count++;
            }
        }
        return count;
    }

    internal string Cleanup(bool npcsOnly = false)
    {
        if (npcsOnly) npcEpoch++;
        else
        {
            epoch++;
            pending = 0;
            spawnQueue.Clear();
        }
        var affected = tracked.Where(item => !npcsOnly || item.Crate.Category == Kind.NPCs).ToArray();
        foreach (var item in affected)
            Remove(item);
        return $"Removed {affected.Length} tracked {(npcsOnly ? "NPCs" : "objects")}.";
    }

    internal string DeleteEverything()
    {
        epoch++;
        npcEpoch++;
        pending = 0;
        spawnQueue.Clear();

        // Only inanimate props are deleted: no NPCs or vehicles (animated entities), no
        // Fusion-networked spawns (active network entities stay tracked so they can still
        // be despawned deliberately via "Despawn my Fusion spawns"), and no player rigs.
        var doomed = tracked.Where(item =>
            item.Crate.Category is not (Kind.NPCs or Kind.Vehicles) && item.FusionEntityId is null).ToArray();
        var protectedCount = tracked.Count - doomed.Length;
        foreach (var item in doomed)
            Remove(item);

        var loose = SweepLooseProps(includeOwnedNetworked: false);

        return protectedCount > 0
            ? $"Deleted {doomed.Length} tracked prop(s) + {loose} loose prop(s). " +
              $"Protected {protectedCount} NPC/vehicle/networked item(s) and all player rigs."
            : $"Deleted everything ({doomed.Length} tracked prop(s) + {loose} loose prop(s) cleared). " +
              "NPCs, networked entities and player rigs were not touched.";
    }

    private void Remove(Spawned item)
    {
        Restore(item, position: false);
        tracked.Remove(item);
        trackedIndex = Math.Clamp(trackedIndex, 0, Math.Max(0, tracked.Count - 1));
        if (item.FusionEntityId is { } eid && fusion.IsNetworked() && fusion.TryNetworkDespawn(eid))
            return;
        if (item.Poolee != null)
            despawn?.Invoke(item.Poolee);
    }

    internal string FreezeNpc(bool freeze, bool all)
    {
        var affected = all ? tracked.Where(item => item.Crate.Category == Kind.NPCs).ToArray() :
            Current is { Crate.Category: Kind.NPCs } npc ? new[] { npc } : Array.Empty<Spawned>();
        var count = 0;
        foreach (var item in affected)
        {
            if (item.Poolee == null || item.IsFrozen == freeze) continue;
            if (freeze)
            {
                var master = puppet?.Invoke(item.Poolee.gameObject);
                foreach (var behaviour in GameApi.Items(puppetBehaviours?.Invoke(master)).OfType<Behaviour>())
                    if (behaviour != null && behaviour.enabled)
                    {
                        behaviour.enabled = false;
                        item.Paused.Add(behaviour);
                    }
                foreach (var body in item.Poolee.GetComponentsInChildren<Rigidbody>(false))
                    if (body != null && !body.isKinematic)
                    {
                        body.velocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                        body.isKinematic = true;
                        item.Frozen.Add(body);
                    }
                if (item.Frozen.Count == 0 && item.Paused.Count == 0) continue;
                item.IsFrozen = true;
            }
            else
                Unfreeze(item);
            count++;
        }
        return count == 0 ? "No compatible NPC changed." : $"{(freeze ? "Froze" : "Unfroze")} {count} tracked NPC(s).";
    }

    internal string Manipulate(bool move)
    {
        var item = Current;
        var head = player.Head;
        if (item == null || item.Poolee == null || item.Crate.Category is Kind.NPCs or Kind.Vehicles)
            return "Select a tracked prop or weapon first.";
        var target = item.OriginalTransform;
        if (move)
        {
            if (head == null) return "No local aim transform.";
            var distance = settings.SpawnDistance.Value;
            if (player.TryRay(head.position, head.forward, distance, out var wall)) distance = wall.distance - .45f;
            if (distance < .65f) return "Move blocked by nearby geometry.";
            target.position = head.position + head.forward * distance;
        }
        else
        {
            target.localScale = item.Scale * settings.ObjectScale.Value;
            target.rotation = item.Rotation * Quaternion.Euler(0f, settings.ObjectYaw.Value, 0f);
        }
        item.Transformed = true;
        return $"Updated {item.Crate.Title}.";
    }

    internal string LaunchSelected()
    {
        var head = player.Head;
        if (head == null) return "No local aim transform.";
        var velocity = head.forward * 24f + Vector3.up * 3f;
        var item = Current;
        if (item != null && item.Poolee != null && item.Crate.Category is not (Kind.NPCs or Kind.Vehicles))
        {
            Unfreeze(item);
            var hitBodies = 0;
            foreach (var body in item.Poolee.GetComponentsInChildren<Rigidbody>(false))
            {
                if (body == null || body.isKinematic) continue;
                body.velocity = velocity;
                hitBodies++;
            }
            return hitBodies > 0 ? $"Launched {item.Crate.Title}." : "Selected prop has no physics body.";
        }

        if (player.TryRay(head.position, head.forward, 25f, out var hit) && hit.collider != null &&
            hit.collider.attachedRigidbody is { } aimedBody && !aimedBody.isKinematic && !player.PartOfRig(aimedBody.transform))
        {
            aimedBody.velocity = velocity;
            return $"Launched {aimedBody.name}.";
        }
        return "Aim at a physics prop or select a tracked prop.";
    }

    internal string BringAllToAim()
    {
        var head = player.Head;
        if (head == null) return "No local aim transform.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Destination blocked by nearby geometry.";
        var props = tracked.Where(item => item.Poolee != null && item.Crate.Category is not (Kind.NPCs or Kind.Vehicles)).ToArray();
        if (props.Length > 0)
        {
            var cols = Mathf.Max(2, Mathf.CeilToInt(Mathf.Sqrt(props.Length)));
            for (var i = 0; i < props.Length; i++)
            {
                var col = i % cols - (cols - 1) * .5f;
                var row = i / cols;
                props[i].OriginalTransform.position = center + rotation * (Vector3.right * col * 1.0f + Vector3.forward * row * 1.0f);
                props[i].Transformed = true;
                foreach (var body in props[i].Poolee.GetComponentsInChildren<Rigidbody>(false))
                    if (body != null && !body.isKinematic) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
            }
            return $"Brought {props.Length} tracked prop(s) to aim.";
        }

        var nearby = NearbyDynamicBodies(head.position, 16f, 20);
        if (nearby.Count == 0) return "No loose props found nearby.";
        var nCols = Mathf.Max(2, Mathf.CeilToInt(Mathf.Sqrt(nearby.Count)));
        for (var i = 0; i < nearby.Count; i++)
        {
            var col = i % nCols - (nCols - 1) * .5f;
            var row = i / nCols;
            nearby[i].position = center + rotation * (Vector3.right * col * 1.0f + Vector3.forward * row * 1.0f);
            nearby[i].velocity = Vector3.zero;
            nearby[i].angularVelocity = Vector3.zero;
        }
        return $"Brought {nearby.Count} nearby prop(s) to aim.";
    }

    internal string ScatterProps()
    {
        var head = player.Head;
        if (head == null) return "No local aim transform.";
        var props = tracked.Where(item => item.Poolee != null && item.Crate.Category is not (Kind.NPCs or Kind.Vehicles)).ToArray();
        if (props.Length > 0)
        {
            var count = 0;
            foreach (var item in props)
            {
                Unfreeze(item);
                var away = (item.OriginalTransform.position - head.position);
                away.y = 0f;
                var dir = away.sqrMagnitude > .01f ? away.normalized : head.forward;
                var impulse = dir * 16f + Vector3.up * 8f;
                foreach (var body in item.Poolee.GetComponentsInChildren<Rigidbody>(false))
                    if (body != null && !body.isKinematic) { body.velocity = impulse; count++; }
            }
            return count > 0 ? $"Scattered {props.Length} tracked prop(s)." : "No physics bodies to scatter.";
        }

        var nearby = NearbyDynamicBodies(head.position, 14f, 24);
        if (nearby.Count == 0) return "No loose props found nearby.";
        foreach (var body in nearby)
        {
            var away = body.position - head.position;
            away.y = 0f;
            var dir = away.sqrMagnitude > .01f ? away.normalized : head.forward;
            body.velocity = dir * 16f + Vector3.up * 8f;
        }
        return $"Scattered {nearby.Count} nearby prop(s).";
    }

    private List<Rigidbody> NearbyDynamicBodies(Vector3 origin, float radius, int max)
    {
        var seen = new HashSet<int>();
        var bodies = new List<Rigidbody>();
        foreach (var col in Physics.OverlapSphere(origin, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (col == null) continue;
            var body = col.attachedRigidbody;
            if (body == null || body.isKinematic || player.PartOfRig(body.transform)) continue;
            var root = body.transform.root;
            if (IsRigOrPuppetRoot(root.gameObject)) continue;
            if (seen.Add(body.GetInstanceID()))
            {
                bodies.Add(body);
                if (bodies.Count >= max) break;
            }
        }
        return bodies;
    }

    // Guards every prop sweep: roots carrying a RigManager/Avatar (player rigs, local or
    // remote) or a PuppetMaster (NPC and ragdoll puppets) are animated entities and must
    // never be treated as inanimate loose props.
    private bool IsRigOrPuppetRoot(GameObject root)
    {
        if (rigLookup?.Invoke(root) is Component) return true;
        if (avatarLookup?.Invoke(root) is Component) return true;
        return puppet?.Invoke(root) is Component;
    }

    internal string DescribeNpc() => Current is { Crate.Category: Kind.NPCs } npc
        ? $"{SelectedObject} · {npc.Crate.Barcode}" : "Select a tracked NPC first.";

    internal string ResetSelected()
    {
        if (Current is not { } item || item.Poolee == null) return "Select a tracked object first.";
        Restore(item, position: true);
        return $"Restored {item.Crate.Title}.";
    }

    internal void ResetObjects()
    {
        foreach (var item in tracked)
            Restore(item, position: true);
    }

    private static void Unfreeze(Spawned item)
    {
        foreach (var behaviour in item.Paused)
            if (behaviour != null) behaviour.enabled = true;
        foreach (var body in item.Frozen)
            if (body != null) body.isKinematic = false;
        item.Paused.Clear();
        item.Frozen.Clear();
        item.IsFrozen = false;
    }

    private void Restore(Spawned item, bool position)
    {
        Unfreeze(item);
        if (!item.Transformed || item.OriginalTransform == null) return;
        if (position) item.OriginalTransform.position = item.Origin;
        item.OriginalTransform.rotation = item.Rotation;
        item.OriginalTransform.localScale = item.Scale;
        item.Transformed = false;
    }

    private readonly List<(string Barcode, string Title)> recentSpawns = new();

    private void EnsureRecentLoaded()
    {
        if (recentSpawns.Count > 0) return;
        var raw = settings.RecentSpawnsRaw;
        if (string.IsNullOrWhiteSpace(raw)) return;
        foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('|');
            if (parts.Length >= 2) recentSpawns.Add((parts[0], parts[1]));
        }
    }

    private void RecordRecent(string barcode, string title)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return;
        EnsureRecentLoaded();
        if (recentSpawns.Count > 0 && string.Equals(recentSpawns[0].Barcode, barcode, StringComparison.OrdinalIgnoreCase))
            return;
        for (var i = recentSpawns.Count - 1; i >= 0; i--)
        {
            if (string.Equals(recentSpawns[i].Barcode, barcode, StringComparison.OrdinalIgnoreCase))
                recentSpawns.RemoveAt(i);
        }
        recentSpawns.Insert(0, (barcode, string.IsNullOrWhiteSpace(title) ? barcode : title));
        if (recentSpawns.Count > 10) recentSpawns.RemoveAt(recentSpawns.Count - 1);
        settings.SetRecentSpawnsBuffered(string.Join(";", recentSpawns.Select(r => $"{r.Barcode}|{r.Title}")));
        recentDirty = true;
        nextRecentSaveAt = Time.unscaledTime + 3f;
    }

    internal IReadOnlyList<(string Barcode, string Title)> RecentList => recentSpawns;

    internal string SpawnRecent(int index)
    {
        EnsureRecentLoaded();
        if (recentSpawns.Count == 0) return "No recent spawns recorded.";
        var idx = Math.Clamp(index, 0, recentSpawns.Count - 1);
        var target = recentSpawns[idx];
        return SpawnBarcode(target.Barcode);
    }

    internal string SpawnBarcode(string barcode)
    {
        EnsureCatalogReady();
        if (!crateByBarcode.TryGetValue(barcode, out var crate))
            return $"Barcode not found: {barcode}";
        var head = player.Head;
        if (head == null) return "No local player head.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";
        return ExecuteBatch(crate, new[] { center }, rotation, snapFloor: true);
    }

    internal string SaveCurrentClusterPreset(int slot = 4, string? customName = null)
    {
        var clampedSlot = Math.Clamp(slot, 1, 4);
        var head = player.Head;
        if (head == null) return "No local player head.";
        var items = tracked.Take(12).ToArray();
        if (items.Length == 0) return "No tracked objects to save into a preset.";

        var name = customName ?? $"Cluster #{clampedSlot} ({items.Length} objects)";
        var origin = head.position;
        var parts = new List<string> { name };
        foreach (var item in items)
        {
            var offset = item.OriginalTransform.position - origin;
            parts.Add($"{item.Crate.Barcode}:{offset.x:0.00}:{offset.y:0.00}:{offset.z:0.00}");
        }
        settings.SetPreset(clampedSlot, string.Join("|", parts));
        return $"Saved Spawn Preset #{clampedSlot}: {name}";
    }

    internal string SpawnPreset(int slot)
    {
        var clampedSlot = Math.Clamp(slot, 1, 4);
        var head = player.Head;
        if (head == null) return "No local player head.";
        if (!TryAimCenter(head, out var center, out var rotation))
            return "Spawn blocked by nearby geometry.";

        var raw = settings.GetPreset(clampedSlot);
        if (string.IsNullOrWhiteSpace(raw))
        {
            // Default built-in presets if slot hasn't been overwritten
            return clampedSlot switch
            {
                1 => SpawnPresetAssault(center, rotation),
                2 => SpawnPresetDefense(center, rotation),
                3 => SpawnPresetArmory(center, rotation),
                _ => $"Preset #{clampedSlot} is empty. Save a custom cluster first!"
            };
        }

        EnsureCatalogReady();
        if (fusion.IsNetworked() && !fusion.CanNetworkSpawn)
            fusion.Bind();
        var tokens = raw.Split('|');
        if (tokens.Length < 2) return $"Preset #{clampedSlot} is corrupted.";
        var count = 0;
        var requestEpoch = epoch;
        var requestNpcEpoch = npcEpoch;
        Dictionary<string, object?>? resolvedEntries = null;
        for (var i = 1; i < tokens.Length; i++)
        {
            var sub = tokens[i].Split(':');
            if (sub.Length >= 4 && float.TryParse(sub[1], out var ox) && float.TryParse(sub[2], out var oy) && float.TryParse(sub[3], out var oz))
            {
                var bc = sub[0];
                if (crateByBarcode.TryGetValue(bc, out var crate))
                {
                    resolvedEntries ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    if (!resolvedEntries.TryGetValue(bc, out var entry))
                    {
                        entry = ResolveSpawnable(crate);
                        resolvedEntries[bc] = entry;
                    }
                    var pos = center + rotation * new Vector3(ox, oy, oz);
                    spawnQueue.Enqueue(new QueuedSpawn(crate, entry, pos, rotation, true, requestEpoch, requestNpcEpoch));
                    count++;
                }
            }
        }
        if (count > 0) nextQueuedSpawnAt = 0f;
        return $"Spawned Preset #{clampedSlot} ({count} objects).";
    }

    private string SpawnPresetAssault(Vector3 center, Quaternion rotation)
    {
        EnsureCatalogReady();
        var ford = cachedFord ?? matches.FirstOrDefault();
        if (ford == null) return "NPC crate not found.";
        var positions = new[]
        {
            center + rotation * new Vector3(-0.8f, 0f, 0f),
            center + rotation * new Vector3(0.8f, 0f, 0f),
            center + rotation * new Vector3(0f, 0f, 1.2f)
        };
        ExecuteBatch(ford, positions, rotation, snapFloor: true);
        return "Spawned Assault Squad (3× Ford NPCs).";
    }

    private string SpawnPresetDefense(Vector3 center, Quaternion rotation)
    {
        EnsureCatalogReady();
        var crab = cachedCrablet ?? matches.FirstOrDefault();
        var barrel = cachedBarrel ?? matches.FirstOrDefault();
        if (crab != null)
            ExecuteBatch(crab, new[] { center + rotation * Vector3.left * 1.2f, center + rotation * Vector3.right * 1.2f }, rotation, snapFloor: true);
        if (barrel != null)
            ExecuteBatch(barrel, new[] { center + rotation * Vector3.forward * 1.0f }, rotation, snapFloor: true);
        return "Spawned Heavy Defense (2× Crablet + Explosive Barrel).";
    }

    private string SpawnPresetArmory(Vector3 center, Quaternion rotation)
    {
        EnsureCatalogReady();
        var gun = cachedGun;
        var crate = cachedCrate;
        if (gun != null)
            ExecuteBatch(gun, new[] { center + rotation * Vector3.up * 0.4f }, rotation, snapFloor: true);
        if (crate != null)
            ExecuteBatch(crate, new[] { center }, rotation, snapFloor: true);
        return "Spawned Armory Stash (Weapon + Crate).";
    }

    internal string GetPresetName(int slot)
    {
        var clampedSlot = Math.Clamp(slot, 1, 4);
        var raw = settings.GetPreset(clampedSlot);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var tokens = raw.Split('|');
            if (tokens.Length > 0 && !string.IsNullOrWhiteSpace(tokens[0]))
                return tokens[0];
        }
        return clampedSlot switch
        {
            1 => "Assault Squad (3× Ford)",
            2 => "Heavy Defense (Crablets & Barrels)",
            3 => "Armory Stash (Weapons & Crate)",
            _ => "Custom Cluster [Empty]"
        };
    }

    internal string InspectAimedObject()
    {
        var head = player.Head;
        if (head == null) return "No local aim transform.";
        if (!player.TryRay(head.position, head.forward, 30f, out var hit) || hit.collider == null)
            return "Aim at any object or prop to inspect.";

        var root = hit.collider.attachedRigidbody != null
            ? hit.collider.attachedRigidbody.transform.root
            : hit.collider.transform.root;

        var name = root.gameObject.name;
        var dist = hit.distance;

        var barcode = "Map / Scene Object";
        if (pooleeLookup != null && pooleeLookup(root.gameObject) is Component poolee && poolee != null)
        {
            var trackedMatch = tracked.FirstOrDefault(t => t.Poolee == poolee);
            if (trackedMatch != null)
                barcode = trackedMatch.Crate.Barcode;
        }

        var entityStr = "None";
        var ownerStr = "Local Scene";
        if (fusion.IsNetworked())
        {
            if (fusion.TryFindEntityOnObject(root, out var eid, out var isOwnedByMe))
            {
                entityStr = $"#{eid}";
                ownerStr = isOwnedByMe ? "You (Local)" : fusion.DescribeOwner(eid);
            }
        }

        return $"{name} | Barcode: {barcode} | Entity: {entityStr} | Spawner: {ownerStr} | Dist: {dist:0.1}m";
    }

    internal void ChangeScene()
    {
        if (recentDirty)
        {
            recentDirty = false;
            settings.Save();
        }
        epoch++;
        pending = 0;
        consecutiveSpawnErrors = 0;
        spawnQueue.Clear();
        autoRefreshed = false;
        foreach (var item in tracked)
            Restore(item, position: false);
        tracked.Clear();
        registered.Clear();
        trackedIndex = 0;
    }
}
