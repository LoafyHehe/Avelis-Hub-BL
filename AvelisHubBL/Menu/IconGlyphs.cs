namespace AvelisHubBL.Menu;

/// <summary>
/// Procedurally draws crisp 32×32 alpha masks at 4× supersampling for category
/// icons, UI controls (gear, search, chevrons, ⋮ dots, close), and emblems.
/// Ensures zero missing-glyph boxes in Quest Unity TextMesh rendering.
/// </summary>
internal static class IconGlyphs
{
    private const int Size = 32;
    private const int Supersample = 4;

    private delegate float Shape(float x, float y);

    internal static byte[]? Get(string name) => name switch
    {
        "user-round" => Draw(
            Ring(16f, 8.6f, 4.6f, 2.2f),
            EllipseRing(16f, 22.6f, 8.8f, 4.8f, 2.2f)),
        "crosshair" => Draw(
            Ring(16f, 16f, 9.0f, 2.2f),
            Line(16f, 2.8f, 16f, 8.8f, 2.2f),
            Line(16f, 23.2f, 16f, 29.2f, 2.2f),
            Line(2.8f, 16f, 8.8f, 16f, 2.2f),
            Line(23.2f, 16f, 29.2f, 16f, 2.2f),
            FilledCircle(16f, 16f, 1.8f)),
        "package" => Draw(
            Line(16f, 4.2f, 26.2f, 10.1f, 2.1f),
            Line(26.2f, 10.1f, 26.2f, 21.9f, 2.1f),
            Line(26.2f, 21.9f, 16f, 27.8f, 2.1f),
            Line(16f, 27.8f, 5.8f, 21.9f, 2.1f),
            Line(5.8f, 21.9f, 5.8f, 10.1f, 2.1f),
            Line(5.8f, 10.1f, 16f, 4.2f, 2.1f),
            Line(5.8f, 10.1f, 16f, 16f, 2.0f),
            Line(16f, 16f, 26.2f, 10.1f, 2.0f),
            Line(16f, 16f, 16f, 27.8f, 2.0f),
            Line(10.9f, 7.15f, 21.1f, 13.05f, 1.9f)),
        "move" => Draw(
            Line(16f, 3.5f, 16f, 28.5f, 2.1f),
            Line(3.5f, 16f, 28.5f, 16f, 2.1f),
            Line(16f, 3.5f, 11.6f, 7.9f, 2.1f),
            Line(16f, 3.5f, 20.4f, 7.9f, 2.1f),
            Line(16f, 28.5f, 11.6f, 24.1f, 2.1f),
            Line(16f, 28.5f, 20.4f, 24.1f, 2.1f),
            Line(3.5f, 16f, 7.9f, 11.6f, 2.1f),
            Line(3.5f, 16f, 7.9f, 20.4f, 2.1f),
            Line(28.5f, 16f, 24.1f, 11.6f, 2.1f),
            Line(28.5f, 16f, 24.1f, 20.4f, 2.1f)),
        "globe" => Draw(
            Ring(16f, 16f, 10.6f, 2.2f),
            EllipseRing(16f, 16f, 4.8f, 10.6f, 2.0f),
            Line(5.6f, 16f, 26.4f, 16f, 2.0f)),
        "users-round" => Draw(
            Ring(11.8f, 9.2f, 4.0f, 2.1f),
            EllipseRing(11.8f, 22.6f, 7.2f, 4.4f, 2.1f),
            RingArc(21.2f, 10.4f, 3.4f, 2.0f, 270f, 90f),
            RingArc(20.6f, 22.2f, 6.2f, 2.0f, 290f, 60f)),
        "eye" => Draw(
            RingArc(16f, 22.8f, 13.6f, 2.2f, 210f, 330f),
            RingArc(16f, 9.2f, 13.6f, 2.2f, 30f, 150f),
            Ring(16f, 16f, 4.0f, 2.1f),
            FilledCircle(16f, 16f, 1.4f)),
        "wrench" => Draw(
            RingArc(21.2f, 10.8f, 5.0f, 2.5f, 350f, 275f),
            Line(21.2f, 5.8f, 18.8f, 8.6f, 2.2f),
            Line(26.2f, 10.8f, 23.4f, 13.2f, 2.2f),
            Line(6.6f, 25.4f, 17.6f, 14.4f, 3.2f),
            FilledCircle(6.8f, 25.2f, 1.8f)),
        "sliders-horizontal" => Draw(
            Line(4f, 8.5f, 28f, 8.5f, 2.0f),
            Line(4f, 16f, 28f, 16f, 2.0f),
            Line(4f, 23.5f, 28f, 23.5f, 2.0f),
            FilledCircle(11f, 8.5f, 2.8f),
            FilledCircle(21f, 16f, 2.8f),
            FilledCircle(10f, 23.5f, 2.8f)),
        "search" => Draw(
            Ring(13.8f, 13.8f, 7.0f, 2.2f),
            Line(19.0f, 19.0f, 26.8f, 26.8f, 2.5f)),
        "gear" => Draw(
            Ring(16f, 16f, 5.8f, 2.6f),
            Line(16f, 4.2f, 16f, 8.8f, 3.0f),
            Line(16f, 23.2f, 16f, 27.8f, 3.0f),
            Line(4.2f, 16f, 8.8f, 16f, 3.0f),
            Line(23.2f, 16f, 27.8f, 16f, 3.0f),
            Line(7.6f, 7.6f, 10.9f, 10.9f, 3.0f),
            Line(21.1f, 21.1f, 24.4f, 24.4f, 3.0f),
            Line(24.4f, 7.6f, 21.1f, 10.9f, 3.0f),
            Line(10.9f, 21.1f, 7.6f, 24.4f, 3.0f)),
        "dots-vertical" => Draw(
            FilledCircle(16f, 8.5f, 2.1f),
            FilledCircle(16f, 16f, 2.1f),
            FilledCircle(16f, 23.5f, 2.1f)),
        "chevron-right" => Draw(
            Line(12f, 8.5f, 20f, 16f, 2.4f),
            Line(20f, 16f, 12f, 23.5f, 2.4f)),
        "chevron-left" => Draw(
            Line(20f, 8.5f, 12f, 16f, 2.4f),
            Line(12f, 16f, 20f, 23.5f, 2.4f)),
        "chevron-up" => Draw(
            Line(8.5f, 19.5f, 16f, 12f, 2.4f),
            Line(16f, 12f, 23.5f, 19.5f, 2.4f)),
        "close" => Draw(
            Line(9f, 9f, 23f, 23f, 2.5f),
            Line(23f, 9f, 9f, 23f, 2.5f)),
        "avelis-bars" => Draw(
            Line(8.5f, 7.5f, 8.5f, 24.5f, 3.6f),
            Line(16f, 7.5f, 16f, 20.5f, 3.6f),
            Line(23.5f, 7.5f, 23.5f, 16.5f, 3.6f)),
        "pin" => Draw(
            Line(9.5f, 5.5f, 22.5f, 5.5f, 3.2f),
            Line(12.0f, 6.2f, 11.2f, 15.8f, 2.8f),
            Line(20.0f, 6.2f, 20.8f, 15.8f, 2.8f),
            Line(7.0f, 16.5f, 25.0f, 16.5f, 3.4f),
            Line(16.0f, 17.5f, 16.0f, 27.5f, 3.0f)),
        _ => null,
    };

    private static byte[] Draw(params Shape[] shapes)
    {
        var data = new byte[Size * Size];
        for (var pixelY = 0; pixelY < Size; pixelY++)
        {
            var svgYBase = Size - 1 - pixelY;
            for (var pixelX = 0; pixelX < Size; pixelX++)
            {
                float sum = 0f;
                for (var subY = 0; subY < Supersample; subY++)
                {
                    for (var subX = 0; subX < Supersample; subX++)
                    {
                        var x = pixelX + (subX + .5f) / Supersample;
                        var y = svgYBase + (subY + .5f) / Supersample;
                        float coverage = 0f;
                        foreach (var shape in shapes)
                            coverage = MathF.Max(coverage, shape(x, y));
                        sum += coverage;
                    }
                }
                var samples = Supersample * Supersample;
                data[pixelY * Size + pixelX] = (byte)Math.Clamp(MathF.Round(sum / samples * 255f), 0f, 255f);
            }
        }
        return data;
    }

    private static float Dist(float x, float y, float cx, float cy) =>
        MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));

    private static Shape FilledCircle(float cx, float cy, float radius) =>
        (x, y) => Math.Clamp(radius - Dist(x, y, cx, cy) + .5f, 0f, 1f);

    private static Shape Ring(float cx, float cy, float radius, float thickness) =>
        (x, y) => Math.Clamp(thickness * .5f + .5f - MathF.Abs(Dist(x, y, cx, cy) - radius), 0f, 1f);

    /// <summary>Ring segment between the two angles (degrees, y-down screen space; supports wrap-around).</summary>
    private static Shape RingArc(float cx, float cy, float radius, float thickness, float startDeg, float endDeg)
    {
        var ring = Ring(cx, cy, radius, thickness);
        return (x, y) =>
        {
            var inside = ring(x, y);
            if (inside <= 0f) return 0f;
            var angle = (MathF.Atan2(y - cy, x - cx) * 180f / MathF.PI + 360f) % 360f;
            var inArc = startDeg <= endDeg
                ? angle >= startDeg && angle <= endDeg
                : angle >= startDeg || angle <= endDeg;
            return inArc ? inside : 0f;
        };
    }

    private static Shape Line(float x1, float y1, float x2, float y2, float width) =>
        (x, y) => Math.Clamp(width * .5f + .5f - SegmentDistance(x, y, x1, y1, x2, y2), 0f, 1f);

    private static Shape RectOutline(float x0, float y0, float w, float h, float thickness) =>
        (x, y) =>
        {
            var dx = MathF.Max(MathF.Abs(x - (x0 + w * .5f)) - w * .5f, 0f);
            var dy = MathF.Max(MathF.Abs(y - (y0 + h * .5f)) - h * .5f, 0f);
            var outside = MathF.Sqrt(dx * dx + dy * dy);
            var innerX = Math.Max(Math.Abs(x - (x0 + w * .5f)) - (w * .5f - thickness), 0f);
            var innerY = Math.Max(Math.Abs(y - (y0 + h * .5f)) - (h * .5f - thickness), 0f);
            var inside = MathF.Sqrt(innerX * innerX + innerY * innerY);
            return Math.Clamp(thickness * .5f + .5f - MathF.Min(outside, inside), 0f, 1f);
        };

    private static Shape EllipseRing(float cx, float cy, float rx, float ry, float thickness)
    {
        var scale = MathF.Min(rx, ry);
        return (x, y) =>
        {
            var dx = (x - cx) / rx;
            var dy = (y - cy) / ry;
            var normalized = MathF.Sqrt(dx * dx + dy * dy);
            return Math.Clamp(thickness * .5f + .5f - MathF.Abs(normalized - 1f) * scale, 0f, 1f);
        };
    }

    private static float SegmentDistance(float px, float py, float x1, float y1, float x2, float y2)
    {
        var vx = x2 - x1;
        var vy = y2 - y1;
        var lengthSq = vx * vx + vy * vy;
        if (lengthSq < .0001f) return Dist(px, py, x1, y1);
        var t = Math.Clamp(((px - x1) * vx + (py - y1) * vy) / lengthSq, 0f, 1f);
        return Dist(px, py, x1 + t * vx, y1 + t * vy);
    }
}
