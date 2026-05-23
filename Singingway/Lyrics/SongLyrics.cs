using System.Collections.Generic;

namespace Singingway.Lyrics;

/// <summary>
/// Hand-authored, time-synced lyrics for one BGM track, parsed from an .lrc file.
/// </summary>
public sealed class SongLyrics
{
    /// <summary>The BGM row id these lyrics map to.</summary>
    public uint BgmId { get; init; }

    public string Title { get; init; } = string.Empty;

    /// <summary>Length of the non-repeating intro section, in ms. 0 if unknown.</summary>
    public int IntroLenMs { get; init; }

    /// <summary>Length of the looping section, in ms. 0 means treat the track as non-looping.</summary>
    public int LoopLenMs { get; init; }

    /// <summary>Lines sorted ascending by <see cref="LyricLine.TimeMs"/>.</summary>
    public IReadOnlyList<LyricLine> Lines { get; init; } = [];
}
