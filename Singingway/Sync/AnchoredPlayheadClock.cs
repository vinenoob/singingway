using System;
using System.Diagnostics;

namespace Singingway.Sync;

/// <summary>
/// Primary clock for Singingway. The game exposes no readable playback position, so we
/// anchor a monotonic timer when the song changes and assume the track started from the
/// beginning — true for FFXIV vocal tracks, which restart on boss phases, cutscenes, and
/// zone-ins.
///
/// FFXIV BGM loops at a point that is NOT the end of the file: an intro section plays once,
/// then a loop section repeats. Raw elapsed time is therefore folded back into the loop
/// region so the position stays correct after the track wraps.
/// </summary>
public sealed class AnchoredPlayheadClock : IPlayheadClock
{
    private static readonly long ProcessStartTimestamp = Stopwatch.GetTimestamp();

    private readonly Func<long> nowMs;

    private long? anchorMs;
    private int introLenMs;
    private int loopLenMs;

    /// <param name="nowMs">
    /// Monotonic millisecond source. Defaults to a high-resolution Stopwatch — NOT wall-clock,
    /// so it is immune to system time changes. Injectable for testing, or to later drive the
    /// clock off Dalamud's framework time.
    /// </param>
    public AnchoredPlayheadClock(Func<long>? nowMs = null)
        => this.nowMs = nowMs ?? DefaultNowMs;

    private static long DefaultNowMs() => (long)Stopwatch.GetElapsedTime(ProcessStartTimestamp).TotalMilliseconds;

    public void OnSongStarted(int songId, int introLenMs, int loopLenMs)
    {
        anchorMs = nowMs();
        this.introLenMs = Math.Max(0, introLenMs);
        this.loopLenMs = Math.Max(0, loopLenMs);
    }

    public void OnSongStopped()
    {
        anchorMs = null;
        introLenMs = 0;
        loopLenMs = 0;
    }

    public long? PositionMs
    {
        get
        {
            if (anchorMs is not { } anchor) return null;
            var elapsed = nowMs() - anchor;
            if (elapsed < 0) elapsed = 0; // monotonic source; defensive only
            return FoldLoop(elapsed, introLenMs, loopLenMs);
        }
    }

    /// <summary>
    /// Maps linear elapsed time onto the song's [intro][loop][loop]... structure: the intro
    /// plays once, then the loop region repeats forever. Static and pure for easy testing.
    /// </summary>
    public static long FoldLoop(long elapsedMs, int introLenMs, int loopLenMs)
    {
        if (loopLenMs <= 0) return elapsedMs;                       // unknown / non-looping -> linear
        if (elapsedMs <= introLenMs + loopLenMs) return elapsedMs;  // still in intro or first loop pass
        return introLenMs + ((elapsedMs - introLenMs) % loopLenMs);
    }
}
