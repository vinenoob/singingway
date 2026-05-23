namespace Singingway.Lyrics;

/// <summary>
/// A single timed lyric line. <see cref="TimeMs"/> is the position within the song
/// (after loop-folding) at which this line becomes the active line.
/// </summary>
public readonly record struct LyricLine(int TimeMs, string Text);
