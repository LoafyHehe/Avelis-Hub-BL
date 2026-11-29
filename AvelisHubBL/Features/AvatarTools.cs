using System.Reflection;
using AvelisHubBL.Core;
using BoneLib;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Features;

internal sealed class AvatarTools(HubSettings settings, FusionTools fusion)
{
    private sealed record AvatarEntry(string Barcode, string Title, string ModName, object CrateObj);

    private readonly List<AvatarEntry> catalog = new();
    private readonly List<AvatarEntry> matches = new();
    private Func<object?, object>? warehouse, crateBarcode, cratePallet, getRig;
    private Func<object?, string>? title, barcodeValue, palletTitle;
    private MethodInfo? getCrates, swapAvatarCrate;
    private ConstructorInfo? barcodeCtor, crateRefCtor;
    private Type? barcodeType, crateRefType;
    private int swapParamCount;
    private bool swapUsesCrateRef, swapCallbackIsIl2Cpp;
    private int matchIndex;
    private string? soloOriginalBarcode;
    private bool lastHeightOn;
    private float lastHeightVal = 1.7f, nextHeightApplyAt;
    private bool heightDirty;

    internal string Query { get; private set; } = "";
    internal bool CanBrowse => getCrates != null && warehouse != null && crateBarcode != null && barcodeValue != null && title != null;
    internal bool CanSwap => CanBrowse && (fusion.CanAvatarOverride || swapAvatarCrate != null);
    internal string SelectedAvatar => matches.Count == 0
        ? (catalog.Count == 0 ? "Open to load avatars" : "No matching avatars")
        : $"{matchIndex + 1}/{matches.Count} · {matches[matchIndex].Title}";

    internal void Bind()
    {
        getRig = GameApi.Read<Component>(typeof(Player), "RigManager");
        var warehouseType = GameApi.Marrow("Warehouse.AssetWarehouse");
        var crateType = GameApi.Marrow("Warehouse.AvatarCrate");
        var crateRef = GameApi.Marrow("Warehouse.AvatarCrateReference");
        var bcType = GameApi.MemberType(crateType, "Barcode") ?? GameApi.Marrow("Warehouse.Barcode");
        warehouse = GameApi.Read<object>(warehouseType, "Instance");
        crateBarcode = GameApi.Read<object>(crateType, "Barcode");
        barcodeValue = GameApi.Read<string>(bcType, "ID");
        title = GameApi.Read<string>(crateType, "Title");
        cratePallet = GameApi.Read<object>(crateType, "Pallet");
        palletTitle = GameApi.Read<string>(GameApi.MemberType(crateType, "Pallet"), "Title");

        if (crateType != null)
        {
            getCrates = warehouseType?.GetMethods().Where(m => m.Name == "GetCrates" && m.IsGenericMethodDefinition &&
                m.GetGenericArguments().Length == 1 && m.GetParameters().All(p => p.HasDefaultValue))
                .OrderBy(m => m.GetParameters().Length).FirstOrDefault()?.MakeGenericMethod(crateType);
        }

        barcodeType = bcType;
        crateRefType = crateRef;
        barcodeCtor = bcType?.GetConstructor(new[] { typeof(string) });
        crateRefCtor = crateRef?.GetConstructor(new[] { typeof(string) });

        var rigType = GameApi.Marrow("RigManager");
        if (rigType != null)
        {
            var candidates = rigType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(m => m.Name == "SwapAvatarCrate")
                .OrderBy(m => m.GetParameters().Length)
                .ToArray();

            foreach (var method in candidates)
            {
                var ps = method.GetParameters();
                if (ps.Length is < 1 or > 3) continue;
                var p0 = ps[0].ParameterType;
                if (p0 == bcType || p0 == crateRef)
                {
                    swapAvatarCrate = method;
                    swapUsesCrateRef = p0 == crateRef;
                    swapParamCount = ps.Length;
                    swapCallbackIsIl2Cpp = ps.Length >= 3 && ps[2].ParameterType == typeof(Il2CppSystem.Action<bool>);
                    break;
                }
            }
        }
    }

    internal string Refresh()
    {
        if (!CanBrowse || warehouse?.Invoke(null) is not { } source)
            return "Asset warehouse is not ready.";
        var crates = getCrates!.Invoke(source, getCrates.GetParameters().Select(p => p.DefaultValue).ToArray());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var updated = new List<AvatarEntry>();
        foreach (var crate in GameApi.Items(crates))
        {
            if (crateBarcode!(crate) is not { } id) continue;
            var code = barcodeValue!(id);
            if (string.IsNullOrWhiteSpace(code) || !seen.Add(code)) continue;
            var name = title!(crate);
            var modName = "";
            if (cratePallet != null && palletTitle != null)
            {
                try { if (cratePallet(crate) is { } pallet) modName = palletTitle(pallet) ?? ""; }
                catch { }
            }
            updated.Add(new AvatarEntry(code, string.IsNullOrWhiteSpace(name) ? code : name, modName, crate));
        }
        updated.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title));
        catalog.Clear();
        catalog.AddRange(updated);
        ApplyFilter();
        return $"Indexed {catalog.Count} avatars.";
    }

    private void EnsureReady()
    {
        if (catalog.Count == 0 && CanBrowse)
            Refresh();
    }

    internal string Search(string text)
    {
        Query = text.Trim();
        if (Query.Length > 48) Query = Query[..48];
        EnsureReady();
        ApplyFilter();
        return $"{matches.Count} matching avatars.";
    }

    private void ApplyFilter()
    {
        matches.Clear();
        matchIndex = 0;
        foreach (var entry in catalog)
        {
            if (Query.Length == 0 ||
                entry.Title.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                entry.ModName.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                entry.Barcode.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(entry);
            }
        }
    }

    internal string Browse(int step)
    {
        EnsureReady();
        if (matches.Count > 0)
            matchIndex = (matchIndex + step % matches.Count + matches.Count) % matches.Count;
        return SelectedAvatar;
    }

    internal string SwapSelected()
    {
        EnsureReady();
        if (matches.Count == 0) return "No matching avatars found.";
        var entry = matches[matchIndex];
        return SwapToBarcode(entry.Barcode, entry.Title);
    }

    internal string SwapToBarcode(string barcode, string? label = null)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return "Avatar barcode is empty.";

        var display = string.IsNullOrWhiteSpace(label) ? TitleForBarcode(barcode) ?? barcode : label;

        if (fusion.IsNetworked() && fusion.TrySetAvatarOverride(barcode))
            return $"Swapped avatar (Fusion synced): {display}";

        if (TrySwapRigBarcode(barcode))
        {
            if (fusion.CanAvatarOverride)
                fusion.TrySetAvatarOverride(barcode);
            return $"Swapped avatar: {display}";
        }

        if (fusion.TrySetAvatarOverride(barcode))
            return $"Swapped avatar: {display}";

        return "Could not swap avatar on this rig.";
    }

    internal string ResetAvatar()
    {
        var cleared = fusion.TrySetAvatarOverride(null);
        if (!string.IsNullOrWhiteSpace(soloOriginalBarcode))
        {
            var prev = soloOriginalBarcode;
            soloOriginalBarcode = null;
            if (!fusion.IsNetworked() && TrySwapRigBarcode(prev))
                return "Restored previous avatar.";
        }
        return cleared ? "Avatar override cleared." : "Cleared avatar override.";
    }

    internal string? TitleForBarcode(string barcode)
    {
        EnsureReady();
        return catalog.FirstOrDefault(e => string.Equals(e.Barcode, barcode, StringComparison.OrdinalIgnoreCase))?.Title;
    }

    private bool TrySwapRigBarcode(string barcode)
    {
        if (swapAvatarCrate == null || getRig == null) return false;
        var rig = getRig(null);
        if (!GameApi.Alive(rig)) return false;

        try
        {
            if (string.IsNullOrWhiteSpace(soloOriginalBarcode))
            {
                var curCrate = GameApi.Read<object>(rig!.GetType(), "AvatarCrate")?.Invoke(rig);
                var curBc = curCrate != null ? crateBarcode?.Invoke(curCrate) : null;
                if (curBc != null) soloOriginalBarcode = barcodeValue?.Invoke(curBc);
            }
        }
        catch { }

        try
        {
            var arg0 = swapUsesCrateRef ? crateRefCtor?.Invoke(new object[] { barcode }) : barcodeCtor?.Invoke(new object[] { barcode });
            if (arg0 == null) return false;

            var args = new object?[swapParamCount];
            args[0] = arg0;
            if (swapParamCount >= 2) args[1] = true;
            if (swapParamCount >= 3)
            {
                Action<bool> noop = _ => { };
                args[2] = swapCallbackIsIl2Cpp ? (Il2CppSystem.Action<bool>)noop : (object)noop;
            }
            swapAvatarCrate.Invoke(rig, args);
            return true;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: SwapAvatarCrate failed: " + ex.GetBaseException().Message);
            return false;
        }
    }

    internal void Update(bool allowed)
    {
        if (!allowed) return;
        var on = settings.CustomHeight.On;
        var val = settings.AvatarHeight.Value;
        if (on != lastHeightOn || MathF.Abs(val - lastHeightVal) > .01f)
        {
            lastHeightOn = on;
            lastHeightVal = val;
            heightDirty = true;
            nextHeightApplyAt = Time.unscaledTime + .25f;
        }

        if (heightDirty && Time.unscaledTime >= nextHeightApplyAt)
        {
            heightDirty = false;
            ApplyHeightNow();
        }
    }

    internal string ApplyHeightNow()
    {
        float? target = settings.CustomHeight.On ? settings.AvatarHeight.Value : null;
        if (fusion.TrySetHeightOverride(target))
            return target.HasValue ? $"Avatar height set to {target.Value:0.0}m." : "Avatar height override cleared.";

        var rig = getRig?.Invoke(null) as Component;
        if (rig == null) return "Local rig unavailable.";
        var avatar = GameApi.Read<Component>(rig.GetType(), "avatar")?.Invoke(rig);
        if (avatar == null) return "Local avatar unavailable.";
        var readHeight = GameApi.Read<float>(avatar.GetType(), "height");
        if (readHeight == null) return "Height property unavailable.";
        var currentH = readHeight(avatar);
        if (currentH <= .05f) currentH = 1.7f;
        if (target.HasValue)
        {
            var ratio = Mathf.Clamp(target.Value / currentH, .2f, 3f);
            avatar.transform.localScale *= ratio;
            return $"Scaled avatar height to ~{target.Value:0.0}m.";
        }
        avatar.transform.localScale = Vector3.one;
        return "Restored avatar scale.";
    }

    internal string SaveLoadout(int slot, string? customName = null, string? weapon1 = null, string? weapon2 = null)
    {
        var clampedSlot = Math.Clamp(slot, 1, 5);
        var curAvatar = CurrentAvatarBarcode();
        if (string.IsNullOrWhiteSpace(curAvatar))
            curAvatar = "SLZ.BONELAB.Avatar.Ford";
        var name = customName ?? $"Loadout {clampedSlot}: {TitleForBarcode(curAvatar) ?? "Avatar"}";
        var w1 = weapon1 ?? "SLZ.BONELAB.Spawnable.Eder22";
        var w2 = weapon2 ?? "";
        var serialized = $"{clampedSlot}|{name}|{curAvatar}|{w1}|{w2}";
        settings.SetLoadout(clampedSlot, serialized);
        return $"Saved Loadout #{clampedSlot}: {name}";
    }

    internal string EquipLoadout(int slot, Action<string>? spawnWeapon = null)
    {
        var clampedSlot = Math.Clamp(slot, 1, 5);
        var raw = settings.GetLoadout(clampedSlot);
        if (string.IsNullOrWhiteSpace(raw))
            return $"Loadout #{clampedSlot} is empty. Save one first!";
        var parts = raw.Split('|');
        if (parts.Length < 4)
            return $"Loadout #{clampedSlot} format invalid.";
        var name = parts[1];
        var avBarcode = parts[2];
        var w1 = parts[3];
        var w2 = parts.Length > 4 ? parts[4] : "";

        SwapToBarcode(avBarcode);
        if (spawnWeapon != null)
        {
            if (!string.IsNullOrWhiteSpace(w1)) spawnWeapon(w1);
            if (!string.IsNullOrWhiteSpace(w2)) spawnWeapon(w2);
        }
        return $"Equipped Loadout #{clampedSlot}: {name}";
    }

    internal string GetLoadoutSummary(int slot)
    {
        var clampedSlot = Math.Clamp(slot, 1, 5);
        var raw = settings.GetLoadout(clampedSlot);
        if (string.IsNullOrWhiteSpace(raw)) return $"Slot {clampedSlot}: [Empty]";
        var parts = raw.Split('|');
        return parts.Length >= 2 ? $"Slot {clampedSlot}: {parts[1]}" : $"Slot {clampedSlot}: Saved";
    }

    internal string CurrentAvatarBarcode()
    {
        if (matches.Count > 0 && matchIndex >= 0 && matchIndex < matches.Count)
            return matches[matchIndex].Barcode;
        return soloOriginalBarcode ?? "SLZ.BONELAB.Avatar.Ford";
    }

    internal void Restore()
    {
        if (settings.CustomHeight.On)
            fusion.TrySetHeightOverride(null);
        fusion.TrySetAvatarOverride(null);
        heightDirty = false;
    }
}
