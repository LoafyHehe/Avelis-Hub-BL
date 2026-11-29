using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AvelisHubBL.Menu;

/// <summary>
/// Builds the frosted "liquid glass" surface textures procedurally (no image
/// assets): a grayscale luminance map multiplied by each material's tint, plus
/// an alpha map carrying the base translucency, the diagonal specular sheen and
/// the bright rim edge from the Apple-style reference shots. Textures are
/// cached per recipe key so panels stay one draw each.
/// </summary>
internal static class GlassTextures
{
    private static readonly Dictionary<string, Texture2D> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns (creating if needed) a 256×256 RGBA texture whose red/green/blue
    /// channels are white (so the material tint colors the surface) and whose
    /// alpha channel encodes: base glass alpha + diagonal specular bands + rim.
    /// </summary>
    /// <param name="key">Cache key; reuse it to share one texture across materials.</param>
    /// <param name="angleDegrees">Diagonal angle of the specular sweep, 0 = horizontal.</param>
    /// <param name="sheenStrength">Peak alpha of the main specular band (0-1).</param>
    /// <param name="sheenWidth">Band softness as a fraction of the panel diagonal.</param>
    /// <param name="secondarySheen">Peak alpha of the faint secondary band (0-1).</param>
    /// <param name="rimStrength">Peak alpha of the bright inner rim (0-1).</param>
    /// <param name="rimWidth">Rim thickness as a fraction of the panel size.</param>
    internal static Texture2D Glass(string key, int size, float angleDegrees, float sheenStrength,
        float sheenWidth, float secondarySheen, float rimStrength, float rimWidth)
    {
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
        var pixels = new byte[size * size * 4];
        var radians = Mathf.Clamp(angleDegrees, -89f, 89f) * Mathf.Deg2Rad;
        var dirX = MathF.Cos(radians);
        var dirY = MathF.Sin(radians);
        var maxDistance = MathF.Abs(dirX) * .5f + MathF.Abs(dirY) * .5f;
        var sheenW = Mathf.Clamp(sheenWidth, .04f, 1.2f) * maxDistance;
        var rimW = Mathf.Clamp(rimWidth, .004f, .25f);
        var mainCenter = -.08f * maxDistance;

        for (var y = 0; y < size; y++)
        {
            var v = (y + .5f) / size;
            for (var x = 0; x < size; x++)
            {
                var u = (x + .5f) / size;
                var distance = (u - .5f) * dirX + (v - .5f) * dirY;

                var sheen = Mathf.Clamp01(1f - MathF.Abs(distance - mainCenter) / sheenW) * sheenStrength;
                var secondary = Mathf.Clamp01(1f - MathF.Abs(distance - maxDistance * .55f) / (sheenW * .5f)) * secondarySheen;

                var edge = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                var rimMask = edge >= rimW ? 0f : 1f - SmoothStep(0f, rimW, edge);
                var rim = rimMask * rimStrength;

                var alpha = Mathf.Clamp01(sheen + secondary + rim);
                var index = (y * size + x) * 4;
                pixels[index] = 255;
                pixels[index + 1] = 255;
                pixels[index + 2] = 255;
                pixels[index + 3] = (byte)Mathf.RoundToInt(alpha * 255f);
            }
        }

        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
        texture.Apply(false, true);
        Cache[key] = texture;
        return texture;
    }

    /// <summary>Cache key for the outer shell / rail / keyboard surfaces.</summary>
    internal static string ShellKey(GlassUi ui) =>
        $"shell|{ui.Float("specular-angle", 26f):0.#}|{ui.Float("specular-strength", .16f):0.###}|{ui.Float("specular-width", .36f):0.###}|{ui.Float("specular-secondary", .10f):0.###}|{ui.Float("rim-strength", .42f):0.###}|{ui.Float("rim-width", .045f):0.####}";

    /// <summary>Cache key for the smaller control cards (subtler sheen + rim).</summary>
    internal static string CardKey(GlassUi ui) =>
        $"card|{ui.Float("specular-angle", 26f):0.#}|{ui.Float("specular-card-strength", .09f):0.###}|{ui.Float("specular-card-width", .30f):0.###}|{ui.Float("rim-strength", .42f) * .7f:0.###}|{ui.Float("rim-width", .045f) * 1.6f:0.####}";

    private static float SmoothStep(float from, float to, float value)
    {
        var t = Mathf.Clamp01((value - from) / (to - from));
        return t * t * (3f - 2f * t);
    }
}
