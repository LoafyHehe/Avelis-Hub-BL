using System.Globalization;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Menu;

/// <summary>
/// Loads the embedded Liquid Glass theme (Menu/Glass.html) and exposes its CSS
/// custom properties as typed values. The HTML file is the single source of
/// truth for the look and layout of the VR panel; this class only reads it.
///
/// The markup carries two themes: the base light theme in the :root block and
/// a dark override block selected with [data-theme="dark"]. Values resolve
/// against the active theme first and fall back to the base values, so a dark
/// override only needs to list what actually changes.
/// </summary>
internal sealed class GlassUi
{
    private readonly Dictionary<string, string> baseVars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> darkVars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> lightVars = new(StringComparer.Ordinal);

    /// <summary>Currently active theme: "dark" or "light".</summary>
    internal string Theme { get; private set; } = "dark";

    internal int RowsPerPage { get; private set; } = 6;

    internal static GlassUi Load(MelonLogger.Instance log)
    {
        var ui = new GlassUi();
        try
        {
            using var stream = typeof(GlassUi).Assembly.GetManifestResourceStream("Avelis.Glass.html");
            if (stream == null)
            {
                log.Warning("Glass theme: the embedded Avelis.Glass.html resource is missing; built-in defaults are in use.");
                return ui;
            }
            using var reader = new StreamReader(stream);
            ui.Parse(reader.ReadToEnd());
            log.Msg($"Glass theme: loaded {ui.baseVars.Count} base + {ui.darkVars.Count} dark + {ui.lightVars.Count} light CSS variables (theme: {ui.Theme}).");
        }
        catch (Exception exception)
        {
            log.Warning("Glass theme could not be parsed, built-in defaults are in use: " + exception.GetBaseException().Message);
        }
        return ui;
    }

    /// <summary>Switches the active theme. Unknown names are ignored.</summary>
    internal void SetTheme(string theme)
    {
        if (theme == "dark" || theme == "light") Theme = theme;
    }

    private void Parse(string html)
    {
        // Default theme declared on the html tag, e.g. <html data-theme="dark">.
        var tagStart = html.IndexOf("<html", StringComparison.Ordinal);
        if (tagStart >= 0)
        {
            var tagEnd = html.IndexOf('>', tagStart);
            if (tagEnd > tagStart)
            {
                var tag = html.Substring(tagStart, tagEnd - tagStart + 1);
                const string themeMarker = "data-theme=\"";
                var at = tag.IndexOf(themeMarker, StringComparison.Ordinal);
                if (at >= 0)
                {
                    var valueStart = at + themeMarker.Length;
                    var valueEnd = tag.IndexOf('"', valueStart);
                    if (valueEnd > valueStart) SetTheme(tag[valueStart..valueEnd].Trim());
                }
            }
        }

        ParseBlock(html, ":root", baseVars);
        ParseBlock(html, "[data-theme=\"dark\"]", darkVars);
        ParseBlock(html, "[data-theme=\"light\"]", lightVars);

        var marker = "data-rows-per-page=\"";
        var rowsAt = html.IndexOf(marker, StringComparison.Ordinal);
        if (rowsAt >= 0)
        {
            var valueStart = rowsAt + marker.Length;
            var valueEnd = html.IndexOf('"', valueStart);
            if (valueEnd > valueStart && int.TryParse(html[valueStart..valueEnd], out var parsed))
                RowsPerPage = Mathf.Clamp(parsed, 1, 12);
        }
    }

    /// <summary>Extracts every CSS custom property from the block that follows the given selector.</summary>
    private static void ParseBlock(string html, string selector, Dictionary<string, string> target)
    {
        var start = html.IndexOf(selector, StringComparison.Ordinal);
        if (start < 0) return;
        var open = html.IndexOf('{', start);
        if (open < 0) return;
        var close = html.IndexOf('}', open);
        if (close < 0) return;

        // Remove /* ... */ comments first so the ';' split keeps whole
        // declarations intact (trailing comments would otherwise eat
        // the declaration that follows them).
        var block = html.Substring(open + 1, close - open - 1);
        while (true)
        {
            var commentStart = block.IndexOf("/*", StringComparison.Ordinal);
            if (commentStart < 0) break;
            var commentEnd = block.IndexOf("*/", commentStart + 2, StringComparison.Ordinal);
            block = commentEnd < 0 ? block[..commentStart] : block.Remove(commentStart, commentEnd + 2 - commentStart);
        }

        foreach (var rawDeclaration in block.Split(';'))
        {
            var declaration = rawDeclaration.Trim();
            if (declaration.Length == 0) continue;
            var colon = declaration.IndexOf(':');
            if (colon <= 0) continue;
            var name = declaration[..colon].Trim();
            if (name.StartsWith("--")) name = name[2..];
            var value = declaration[(colon + 1)..].Trim();
            if (name.Length > 0 && value.Length > 0) target[name] = value;
        }
    }

    internal string Raw(string name, string fallback)
    {
        if (Theme == "dark" && darkVars.TryGetValue(name, out var darkThemed)) return darkThemed;
        if (Theme == "light" && lightVars.TryGetValue(name, out var lightThemed)) return lightThemed;
        return baseVars.TryGetValue(name, out var value) ? value : fallback;
    }

    /// <summary>Parses a CSS length value in meters (e.g. "0.038").</summary>
    internal float Float(string name, float fallback)
    {
        var value = Raw(name, "");
        if (value.Length == 0) return fallback;
        var cut = 0;
        while (cut < value.Length && (char.IsDigit(value[cut]) || value[cut] is '.' or '-' or '+' || value[cut] == 'e' || value[cut] == 'E'))
            cut++;
        return float.TryParse(value[..cut], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
    }

    /// <summary>Parses "#rgb", "#rrggbb", "#rrggbbaa" or "rgba(r, g, b, a)".</summary>
    internal Color Color(string name, Color fallback)
    {
        var value = Raw(name, "").Replace(" ", "");
        if (value.Length == 0) return fallback;
        try
        {
            if (value[0] == '#')
            {
                var hex = value[1..];
                if (hex.Length is not (3 or 6 or 8)) return fallback;
                if (hex.Length == 3)
                    hex = string.Concat(hex[0].ToString() + hex[0], hex[1].ToString() + hex[1], hex[2].ToString() + hex[2]);
                var r = Convert.ToByte(hex[..2], 16);
                var g = hex.Length >= 6 ? Convert.ToByte(hex[2..4], 16) : r;
                var b = hex.Length >= 6 ? Convert.ToByte(hex[4..6], 16) : g;
                var a = hex.Length == 8 ? Convert.ToByte(hex[6..8], 16) : (byte)255;
                return new Color32(r, g, b, a);
            }
            if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(")"))
            {
                var parts = value[5..^1].Split(',');
                if (parts.Length is 3 or 4)
                {
                    var r = float.Parse(parts[0], CultureInfo.InvariantCulture) / 255f;
                    var g = float.Parse(parts[1], CultureInfo.InvariantCulture) / 255f;
                    var b = float.Parse(parts[2], CultureInfo.InvariantCulture) / 255f;
                    var a = parts.Length == 4 ? float.Parse(parts[3], CultureInfo.InvariantCulture) : 1f;
                    return new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), Mathf.Clamp01(a));
                }
            }
        }
        catch { }
        return fallback;
    }

    /// <summary>Color(name) with its alpha replaced by a separate CSS alpha value.</summary>
    internal Color ColorWith(string name, string alphaName, Color fallbackColor, float fallbackAlpha)
    {
        var color = Color(name, fallbackColor);
        color.a = Mathf.Clamp01(Float(alphaName, fallbackAlpha));
        return color;
    }
}