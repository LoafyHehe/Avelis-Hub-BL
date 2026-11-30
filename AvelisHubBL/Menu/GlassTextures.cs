using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AvelisHubBL.Menu;

/// <summary>
/// Builds crisp matte Avelis V2 surface textures procedurally in sRGB/linear space
/// with premultiplied alpha for Unity's Sprites/Default shader on Meta Quest.
/// </summary>
internal static class GlassTextures
{
    private const int GlassSize = 128;
    private const int LinearLutSize = 4096;
    private static readonly Dictionary<string, Texture2D> Cache = new(StringComparer.Ordinal);
    private static readonly byte[] LinearToSrgbLut = BuildLinearToSrgbLut();

    internal enum Kind { Shell, Card }

    internal static (float AngleDegrees, float Sheen, float SheenWidth, float Secondary, float Rim, float RimWidth) Recipe(Kind kind, GlassUi ui) =>
        kind == Kind.Shell
            ? (ui.Float("specular-angle", 0f),
               ui.Float("specular-strength", 0f),
               ui.Float("specular-width", .36f),
               ui.Float("specular-secondary", 0f),
               ui.Float("rim-strength", .05f),
               ui.Float("rim-width", .010f))
            : (ui.Float("specular-angle", 0f),
               ui.Float("specular-card-strength", 0f),
               ui.Float("specular-card-width", .30f),
               ui.Float("specular-secondary", 0f),
               ui.Float("rim-strength", 0f),
               ui.Float("rim-width", .010f));

    internal static Texture2D Glass(Kind kind, GlassUi ui, Color tint)
    {
        var (angleDegrees, sheenStrength, sheenWidth, secondarySheen, rimStrength, rimWidth) = Recipe(kind, ui);
        const int size = GlassSize;
        var key = $"{kind}|{size}|{angleDegrees:0.#}|{sheenStrength:0.###}|{sheenWidth:0.###}|{secondarySheen:0.###}|{rimStrength:0.###}|{rimWidth:0.####}|{tint.r:0.####},{tint.g:0.####},{tint.b:0.####},{tint.a:0.####}";
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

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
                var sheen = sheenT > 0f && sheenStrength > 0f ? (sheenT > 1f ? 1f : sheenT) * sheenStrength : 0f;

                var secT = 1f - MathF.Abs(distance - secondaryCenter) * invSecondaryW;
                var secondary = secT > 0f && secondarySheen > 0f ? (secT > 1f ? 1f : secT) * secondarySheen : 0f;

                var edgeX = u < 1f - u ? u : 1f - u;
                var edge = edgeX < edgeY ? edgeX : edgeY;
                var rim = 0f;
                if (rimStrength > 0f && edge < rimW)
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
    /// Returns a 4×4 solid texture premultiplied in linear space so Unity's
    /// Sprites/Default shader preserves exact dark charcoal and teal shades.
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

    /// <summary>
    /// Builds a white radial ring mask (non-premultiplied RGB=255, smooth alpha ring)
    /// so Sprites/Default material.color tints and fades ripple waves smoothly.
    /// </summary>
    internal static Texture2D Ring()
    {
        const string key = "ripple-ring-64";
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
        var pixels = new byte[size * size * 4];
        const float half = (size - 1) * .5f;
        const float outerRadius = .92f;
        const float innerRadius = .54f;

        var offset = 0;
        for (var y = 0; y < size; y++)
        {
            var dy = (y - half) / half;
            for (var x = 0; x < size; x++)
            {
                var dx = (x - half) / half;
                var r = MathF.Sqrt(dx * dx + dy * dy);
                float alpha = 0f;
                if (r >= innerRadius && r <= outerRadius)
                {
                    var mid = (innerRadius + outerRadius) * .5f;
                    var span = (outerRadius - innerRadius) * .5f;
                    var dist = MathF.Abs(r - mid) / span;
                    var edge = 1f - dist * dist;
                    alpha = edge * edge;
                }
                pixels[offset] = 255;
                pixels[offset + 1] = 255;
                pixels[offset + 2] = 255;
                pixels[offset + 3] = (byte)Math.Clamp(MathF.Round(alpha * 255f), 0f, 255f);
                offset += 4;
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
    /// Rasterizes an alpha glyph mask into a premultiplied linear-space RGBA
    /// texture so icons match theme colors accurately under Sprites/Default.
    /// </summary>
    internal static void PaintGlyph(Texture2D texture, byte[] glyph, Color tint)
    {
        var pixels = new byte[glyph.Length * 4];
        var linR = SrgbToLinear(Clamp01(tint.r));
        var linG = SrgbToLinear(Clamp01(tint.g));
        var linB = SrgbToLinear(Clamp01(tint.b));
        var tintAlpha = Clamp01(tint.a);
        for (var index = 0; index < glyph.Length; index++)
        {
            var mask = glyph[index];
            var offset = index * 4;
            if (mask == 0)
            {
                pixels[offset] = 0;
                pixels[offset + 1] = 0;
                pixels[offset + 2] = 0;
                pixels[offset + 3] = 0;
                continue;
            }
            var a = (mask / 255f) * tintAlpha;
            pixels[offset] = LinearToSrgbByte(linR * a);
            pixels[offset + 1] = LinearToSrgbByte(linG * a);
            pixels[offset + 2] = LinearToSrgbByte(linB * a);
            pixels[offset + 3] = (byte)(a * 255f + .5f);
        }
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));
        texture.Apply(false, false);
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