namespace Singingway.Sync;

/// <summary>
/// Abstraction over "where is the playhead within the current song, in milliseconds".
/// The renderer and data format depend only on this interface, so the underlying clock
/// can be swapped later — e.g. for a real sound-engine sample-position reader — without
/// touching anything downstream.
/// </summary>
public interface IPlayheadClock
{
    /// <summary>Notify the clock that a song has just started (the anchor point).</summary>
    /// <param name="songId">The BgmId now playing.</param>
    /// <param name="introLenMs">Length of the non-repeating intro section, in ms.</param>
    /// <param name="loopLenMs">Length of the looping section, in ms. Values &lt;= 0 mean non-looping.</param>
    void OnSongStarted(int songId, int introLenMs, int loopLenMs);

    /// <summary>Notify the clock that playback stopped / no song is active.</summary>
    void OnSongStopped();

    /// <summary>
    /// Current loop-folded playhead position within the active song, in ms,
    /// or <c>null</c> when no song is active.
    /// </summary>
    long? PositionMs { get; }
}
