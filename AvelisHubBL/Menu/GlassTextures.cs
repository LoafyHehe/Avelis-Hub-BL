using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AvelisHubBL.Menu;

/// <summary>
/// Builds the frosted "liquid glass" surface textures procedurally (no image
/// assets). Every texture carries the full look of its material — tint color,
/// base translucency, diagonal specular sheen and the bright rim edge — baked
/// straight into the pixels, because BoneLab's Sprites/Default shader ignores
/// material._Color.
///
/// Two rendering facts drove the pixel math (both were the cause of the old
/// "everything renders white" bug):
///
/// 1. BoneLab renders in LINEAR colour space. Texture bytes flagged linear
///    were therefore gamma-boosted on output, so a dark sRGB tint such as
///    #0b0e14 showed up as washed-out light grey. All textures are now flagged
///    sRGB and every blend value is computed in linear space, then converted
///    back to sRGB for storage.
///
/// 2. Sprites/Default blends PREMULTIPLIED (Blend One OneMinusSrcAlpha): the
///    RGB in the texture is added on top of the world as-is, and only the
///    alpha channel controls how much background shows through. Storing a raw
///    bright tint with a tiny alpha (the old card recipe: #dfe6f2 at 0.06)
///    therefore painted a near-opaque white sheet. RGB is now premultiplied
///    (tint × alpha, in linear space) so low alpha really means subtle tint.
///
/// Textures are cached per recipe+tint key so panels stay one draw each.
/// </summary>
internal static class GlassTextures
{
    private static readonly Dictionary<string, Texture2D> Cache = new(StringComparer.Ordinal);

    /// <summary>The two procedural glass families: the big shells and the small control cards.</summary>
    internal enum Kind { Shell, Card }

    /// <summary>Sheen/rim recipe (from the embedded HTML theme) for each family.</summary>
    internal static (float AngleDegrees, float Sheen, float SheenWidth, float Secondary, float Rim, float RimWidth) Recipe(Kind kind, GlassUi ui) =>
        kind == Kind.Shell
            ? (ui.Float("specular-angle", 26f),
               ui.Float("specular-strength", .16f),
               ui.Float("specular-width", .36f),
               ui.Float("specular-secondary", .10f),
               ui.Float("rim-strength", .42f),
               ui.Float("rim-width", .045f))
            : (ui.Float("specular-angle", 26f),
               ui.Float("specular-card-strength", .09f),
               ui.Float("specular-card-width", .30f),
               ui.Float("specular-secondary", .10f) * .5f,
               ui.Float("rim-strength", .42f) * .7f,
               ui.Float("rim-width", .045f) * 1.6f);

    /// <summary>
    /// Returns (creating if needed) a 256×256 RGBA texture for one glass family
    /// tinted with the given color. The alpha channel is the base glass alpha
    /// plus the sheen and rim bands; the RGB channel is the premultiplied tint
    /// (linear tint × alpha), lifted by the sheen/rim highlights so they glow.
    /// </summary>
    internal static Texture2D Glass(Kind kind, GlassUi ui, Color tint)
    {
        var (angleDegrees, sheenStrength, sheenWidth, secondarySheen, rimStrength, rimWidth) = Recipe(kind, ui);
        var size = 256;
        var key = $"{kind}|{angleDegrees:0.#}|{sheenStrength:0.###}|{sheenWidth:0.###}|{secondarySheen:0.###}|{rimStrength:0.###}|{rimWidth:0.####}|{tint.r:0.####},{tint.g:0.####},{tint.b:0.####},{tint.a:0.####}";
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

        // linear: false => the texture is flagged sRGB, matching the HTML theme
        // values, so Unity converts the bytes to linear on sample exactly once.
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
        var pixels = new byte[size * size * 4];
        var radians = Mathf.Clamp(angleDegrees, -89f, 89f) * Mathf.Deg2Rad;
        var dirX = MathF.Cos(radians);
        var dirY = MathF.Sin(radians);
        var maxDistance = MathF.Abs(dirX) * .5f + MathF.Abs(dirY) * .5f;
        var sheenW = Mathf.Clamp(sheenWidth, .04f, 1.2f) * maxDistance;
        var rimW = Mathf.Clamp(rimWidth, .004f, .25f);
        var mainCenter = -.08f * maxDistance;

        // Work in linear space: premultiply the tint by its alpha and keep the
        // sheen/rim as additive white light, then store back as sRGB bytes.
        var baseAlpha = Mathf.Clamp01(tint.a);
        var linR = Mathf.GammaToLinearSpace(Mathf.Clamp01(tint.r));
        var linG = Mathf.GammaToLinearSpace(Mathf.Clamp01(tint.g));
        var linB = Mathf.GammaToLinearSpace(Mathf.Clamp01(tint.b));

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

                var highlight = Mathf.Clamp01(sheen + secondary + rim);
                var alpha = Mathf.Clamp01(baseAlpha + highlight);
                var index = (y * size + x) * 4;
                pixels[index] = Channel(Mathf.LinearToGammaSpace(Mathf.Clamp01(linR * baseAlpha + highlight)));
                pixels[index + 1] = Channel(Mathf.LinearToGammaSpace(Mathf.Clamp01(linG * baseAlpha + highlight)));
                pixels[index + 2] = Channel(Mathf.LinearToGammaSpace(Mathf.Clamp01(linB * baseAlpha + highlight)));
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

    /// <summary>
    /// Returns (creating if needed) a small solid texture with the given color
    /// and alpha, premultiplied in linear space. Used for every untextured
    /// surface (dividers, toggles, slider tracks, accents) so they tint
    /// correctly on shaders that ignore _Color.
    /// </summary>
    internal static Texture2D Solid(Color color)
    {
        var key = $"solid|{color.r:0.####},{color.g:0.####},{color.b:0.####},{color.a:0.####}";
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

        var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false, false);
        var pixels = new byte[4 * 4 * 4];
        var alpha = Mathf.Clamp01(color.a);
        var r = Channel(Mathf.LinearToGammaSpace(Mathf.GammaToLinearSpace(Mathf.Clamp01(color.r)) * alpha));
        var g = Channel(Mathf.LinearToGammaSpace(Mathf.GammaToLinearSpace(Mathf.Clamp01(color.g)) * alpha));
        var b = Channel(Mathf.LinearToGammaSpace(Mathf.GammaToLinearSpace(Mathf.Clamp01(color.b)) * alpha));
        var a = (byte)Mathf.RoundToInt(alpha * 255f);
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = r;
            pixels[index + 1] = g;
            pixels[index + 2] = b;
            pixels[index + 3] = a;
        }
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
        texture.Apply(false, true);
        Cache[key] = texture;
        return texture;
    }

    private static byte Channel(float value) => (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f);

    private static float SmoothStep(float from, float to, float value)
    {
        var t = Mathf.Clamp01((value - from) / (to - from));
        return t * t * (3f - 2f * t);
    }
}