using System.Diagnostics;
using MelonLoader;

namespace AvelisHubBL.Core;

/// <summary>
/// Avelis Hub BL · zero-allocation frame profiler.
///
/// Why this exists: "my game runs at a constant 19 fps" cannot be diagnosed
/// blind. This probe measures the managed self-time of every subsystem the
/// runtime drives each frame (ESP, fusion, panel, weapons, dashboard, menu)
/// and prints a one-line breakdown every 5 seconds:
///
///   Avelis perf: self 41.2ms / 5.0s across 360 frames (~0.11ms/frame) | esp 38.1 | fusion 1.9 ...
///
/// Reading it is simple: whatever subsystem shows the biggest number is the
/// one stealing your frame rate. If the total is small (well under 1ms per
/// frame) but the game still runs slow, the cost is NOT this mod's managed
/// code — it is GPU overdraw (ESP quads), thermal throttling, or another mod.
///
/// Cost when idle: one Stopwatch timestamp per probe (sub-microsecond) and
/// one log line every 5 seconds. No allocations: Step() returns a struct,
/// labels are pre-registered indices, and the report reuses one StringBuilder.
/// </summary>
internal static class PerfProbe
{
    private const double ReportIntervalMs = 5_000d;

    // Pre-registered subsystem labels. Index into the arrays below.
    // Add a label here when instrumenting a new call site.
    internal const int Esp = 0;
    internal const int Fusion = 1;
    internal const int Defense = 2;
    internal const int Panel = 3;
    internal const int Menu = 4;
    internal const int Dashboard = 5;
    internal const int Weapons = 6;
    internal const int World = 7;
    internal const int Spawn = 8;
    internal const int Avatars = 9;
    internal const int Chord = 10;
    private const int Count = 11;

    private static readonly string[] Labels =
    {
        "esp", "fusion", "defense", "panel", "menu", "dashboard",
        "weapons", "world", "spawn", "avatars", "chord",
    };

    private static readonly double[] selfMs = new double[Count];
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static readonly System.Text.StringBuilder report = new(256);

    private static double reportAccumMs;
    private static double windowAccumMs;
    private static long frames;
    private static bool loggedHeader;

    /// <summary>Wall-clock timestamp in milliseconds.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static double Mark() => clock.Elapsed.TotalMilliseconds;

    /// <summary>
    /// Start measuring a subsystem. Use with `using`:
    /// <code>using (PerfProbe.Step(PerfProbe.Esp)) { esp.Update(allowed); }</code>
    /// The returned struct is disposed inline with zero heap allocation.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static Scope Step(int id) => new(id);

    internal readonly struct Scope : System.IDisposable
    {
        private readonly int id;
        private readonly double start;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal Scope(int id)
        {
            this.id = id;
            start = clock.Elapsed.TotalMilliseconds;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            if (id < 0) return;
            var delta = clock.Elapsed.TotalMilliseconds - start;
            if (delta < 0d) return;
            selfMs[id] += delta;
        }
    }

    /// <summary>
    /// Call once per Melon OnUpdate, after all subsystem scopes ran, with the
    /// wall-clock delta (ms) since the previous frame. Emits the report when
    /// the 5s window closes.
    /// </summary>
    internal static void Frame(double deltaMs, MelonLogger.Instance? log)
    {
        if (deltaMs <= 0d || deltaMs > 10_000d) return;
        windowAccumMs += deltaMs;
        frames++;
        reportAccumMs += deltaMs;
        if (reportAccumMs < ReportIntervalMs)
            return;
        reportAccumMs = 0d;

        var totalSelf = 0d;
        for (var i = 0; i < Count; i++) totalSelf += selfMs[i];

        if (log != null)
        {
            if (!loggedHeader)
            {
                loggedHeader = true;
                log.Msg("Avelis perf: watching subsystem self-time (ms per 5s window). Big number = frame-rate thief. Small total but low FPS = GPU/thermal, not managed code.");
            }
            report.Clear();
            report.Append("Avelis perf: self ").Append(totalSelf.ToString("0.0"))
                .Append("ms / ").Append((windowAccumMs / 1000d).ToString("0.0"))
                .Append("s across ").Append(frames).Append(" frames");
            if (frames > 0)
                report.Append(" (~").Append((totalSelf / frames).ToString("0.00")).Append("ms/frame)");
            for (var i = 0; i < Count; i++)
            {
                if (selfMs[i] <= 0.01d) continue;
                report.Append(" | ").Append(Labels[i]).Append(' ').Append(selfMs[i].ToString("0.0"));
            }
            log.Msg(report.ToString());
        }

        windowAccumMs = 0d;
        frames = 0;
        System.Array.Clear(selfMs);
    }
}
