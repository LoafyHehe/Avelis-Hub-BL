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
    private const int GlassSize = 128;
    private const int LinearLutSize = 4096;
    private static readonly Dictionary<string, Texture2D> Cache = new(StringComparer.Ordinal);
    private static readonly byte[] LinearToSrgbLut = BuildLinearToSrgbLut();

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
    /// Returns (creating if needed) a 128×128 RGBA texture for one glass family
    /// tinted with the given color. Uses pure managed C# math + LUTs so Quest
    /// IL2CPP startup and live theme swaps complete in a few milliseconds.
    /// </summary>
    internal static Texture2D Glass(Kind kind, GlassUi ui, Color tint)
    {
        var (angleDegrees, sheenStrength, sheenWidth, secondarySheen, rimStrength, rimWidth) = Recipe(kind, ui);
        const int size = GlassSize;
        var key = $"{kind}|{size}|{angleDegrees:0.#}|{sheenStrength:0.###}|{sheenWidth:0.###}|{secondarySheen:0.###}|{rimStrength:0.###}|{rimWidth:0.####}|{tint.r:0.####},{tint.g:0.####},{tint.b:0.####},{tint.a:0.####}";
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

        // linear: false => the texture is flagged sRGB, matching the HTML theme
        // values, so Unity converts the bytes to linear on sample exactly once.
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
        var pixels = new byte[size * size * 4];

        var clampedAngle = Math.Clamp(angleDegrees, -89f, 89f) * (MathF.PI / 180f);
        var dirX = MathF.Cos(clampedAngle);
        var dirY = MathF.Sin(clampedAngle);
        var maxDistance = MathF.Abs(dirX) * .5f + MathF.Abs(dirY) * .5f;
        var sheenW = Math.Clamp(sheenWidth, .04f, 1.2f) * maxDistance;
        var invSheenW = 1f / sheenW;
        var invSecondaryW = 1f / (sheenW * .5f);
        var secondaryCenter = maxDistance * .55f;
        var rimW = Math.Clamp(rimWidth, .004f, .25f);
        var invRimW = 1f / rimW;
        var mainCenter = -.08f * maxDistance;
        const float invSize = 1f / size;

        // Work in linear space: premultiply the tint by its alpha and keep the
        // sheen/rim as additive white light, then map back to sRGB via LUT.
        var baseAlpha = Clamp01(tint.a);
        var baseLinR = SrgbToLinear(Clamp01(tint.r)) * baseAlpha;
        var baseLinG = SrgbToLinear(Clamp01(tint.g)) * baseAlpha;
        var baseLinB = SrgbToLinear(Clamp01(tint.b)) * baseAlpha;

        var index = 0;
        for (var y = 0; y < size; y++)
        {
            var v = (y + .5f) * invSize;
            var edgeY = v < 1f - v ? v : 1f - v;
            var vTerm = (v - .5f) * dirY;
            for (var x = 0; x < size; x++)
            {
                var u = (x + .5f) * invSize;
                var distance = (u - .5f) * dirX + vTerm;

                var sheenT = 1f - MathF.Abs(distance - mainCenter) * invSheenW;
                var sheen = sheenT > 0f ? (sheenT > 1f ? 1f : sheenT) * sheenStrength : 0f;

                var secT = 1f - MathF.Abs(distance - secondaryCenter) * invSecondaryW;
                var secondary = secT > 0f ? (secT > 1f ? 1f : secT) * secondarySheen : 0f;

                var edgeX = u < 1f - u ? u : 1f - u;
                var edge = edgeX < edgeY ? edgeX : edgeY;
                var rim = 0f;
                if (edge < rimW)
                {
                    var rt = edge * invRimW;
                    rim = (1f - rt * rt * (3f - 2f * rt)) * rimStrength;
                }

                var highlight = sheen + secondary + rim;
                if (highlight > 1f) highlight = 1f;
                var alpha = baseAlpha + highlight;
                if (alpha > 1f) alpha = 1f;

                pixels[index] = LinearToSrgbByte(baseLinR + highlight);
                pixels[index + 1] = LinearToSrgbByte(baseLinG + highlight);
                pixels[index + 2] = LinearToSrgbByte(baseLinB + highlight);
                pixels[index + 3] = (byte)(alpha * 255f + .5f);
                index += 4;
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
        var alpha = Clamp01(color.a);
        var r = LinearToSrgbByte(SrgbToLinear(Clamp01(color.r)) * alpha);
        var g = LinearToSrgbByte(SrgbToLinear(Clamp01(color.g)) * alpha);
        var b = LinearToSrgbByte(SrgbToLinear(Clamp01(color.b)) * alpha);
        var a = (byte)(alpha * 255f + .5f);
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

    private static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);

    private static float SrgbToLinear(float srgb) =>
        srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((srgb + 0.055f) / 1.055f, 2.4f);

    private static byte LinearToSrgbByte(float linear)
    {
        if (linear <= 0f) return 0;
        if (linear >= 1f) return 255;
        return LinearToSrgbLut[(int)(linear * (LinearLutSize - 1) + .5f)];
    }

    private static byte[] BuildLinearToSrgbLut()
    {
        var lut = new byte[LinearLutSize];
        const float inv = 1f / (LinearLutSize - 1);
        for (var i = 0; i < LinearLutSize; i++)
        {
            var linear = i * inv;
            var srgb = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
            lut[i] = (byte)(Clamp01(srgb) * 255f + .5f);
        }
        return lut;
    }
}