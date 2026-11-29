using System.Reflection;
using AvelisHubBL.Core;
using MelonLoader;

namespace AvelisHubBL.Features;

internal sealed class LevelTools(FusionTools fusion)
{
    private sealed record LevelEntry(string Barcode, string Title, string ModName, object CrateObj);

    private readonly List<LevelEntry> catalog = new();
    private readonly List<LevelEntry> matches = new();
    private Func<object?, object>? warehouse, crateBarcode, cratePallet;
    private Func<object?, string>? title, barcodeValue, palletTitle;
    private MethodInfo? getCrates, streamLoad;
    private ConstructorInfo? barcodeCtor;
    private Type? loadParamType;
    private int loadParamCount;
    private int matchIndex;

    internal string Query { get; private set; } = "";
    internal bool CanBrowse => getCrates != null && warehouse != null && crateBarcode != null && barcodeValue != null && title != null;
    internal bool CanLoad => CanBrowse && (streamLoad != null || fusion.CanLevelControl);
    internal string SelectedLevel => matches.Count == 0
        ? (catalog.Count == 0 ? "Open to load levels" : "No matching levels")
        : $"{matchIndex + 1}/{matches.Count} · {matches[matchIndex].Title}";

    internal void Bind()
    {
        var warehouseType = GameApi.Marrow("Warehouse.AssetWarehouse");
        var crateType = GameApi.Marrow("Warehouse.LevelCrate");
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

        barcodeCtor = bcType?.GetConstructor(new[] { typeof(string) });
        var streamer = GameApi.Marrow("SceneStreaming.SceneStreamer");
        if (streamer != null)
        {
            var loads = streamer.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(m => m.Name == "Load")
                .OrderBy(m => m.GetParameters().Length)
                .ToArray();

            foreach (var method in loads)
            {
                var ps = method.GetParameters();
                if (ps.Length is < 1 or > 2) continue;
                var p0 = ps[0].ParameterType;
                if (p0 == bcType || p0 == typeof(string))
                {
                    if (ps.Length == 2 && ps[1].ParameterType != p0) continue;
                    streamLoad = method;
                    loadParamType = p0;
                    loadParamCount = ps.Length;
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
        var updated = new List<LevelEntry>();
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
            updated.Add(new LevelEntry(code, string.IsNullOrWhiteSpace(name) ? code : name, modName, crate));
        }
        updated.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title));
        catalog.Clear();
        catalog.AddRange(updated);
        ApplyFilter();
        return $"Indexed {catalog.Count} levels.";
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
        return $"{matches.Count} matching levels.";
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
        return SelectedLevel;
    }

    internal string LoadSelected(bool fusionRequestOnly = false)
    {
        EnsureReady();
        if (matches.Count == 0) return "No matching levels found.";
        var entry = matches[matchIndex];

        if (fusion.IsNetworked())
        {
            if (!fusion.IsLocalHost() || fusionRequestOnly)
            {
                return fusion.RequestLevel(entry.CrateObj, entry.Title);
            }
            if (LoadLocal(entry.Barcode))
            {
                fusion.BroadcastLevelLoad(entry.Barcode);
                return $"Loading lobby level: {entry.Title}";
            }
            return fusion.BroadcastLevelLoad(entry.Barcode)
                ? $"Sent lobby level switch: {entry.Title}"
                : "Could not switch Fusion level.";
        }

        return LoadLocal(entry.Barcode) ? $"Loading level: {entry.Title}" : "SceneStreamer.Load unavailable.";
    }

    private bool LoadLocal(string barcode)
    {
        if (streamLoad == null) return false;
        try
        {
            if (loadParamType == typeof(string))
            {
                var args = loadParamCount == 1 ? new object?[] { barcode } : new object?[] { barcode, null };
                streamLoad.Invoke(null, args);
                return true;
            }
            var bc = barcodeCtor?.Invoke(new object[] { barcode });
            if (bc == null) return false;
            var bArgs = loadParamCount == 1 ? new object?[] { bc } : new object?[] { bc, null };
            streamLoad.Invoke(null, bArgs);
            return true;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Avelis: SceneStreamer.Load failed: " + ex.GetBaseException().Message);
            return false;
        }
    }
}
