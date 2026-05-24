using System;
using Dalamud.Configuration;

namespace Singingway;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Master enable for the lyrics overlay.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// When true the overlay is "locked": no title bar/background, fixed position, and
    /// click-through (mouse passes to the game). Unlock to reposition or reach controls.
    /// </summary>
    public bool Locked { get; set; } = false;

    /// <summary>
    /// When true the lyrics are drawn straight onto the game viewport (foreground draw list):
    /// no window or box, outlined glyphs for readability, and a left-to-right karaoke wipe on
    /// the active line. When false the classic in-window scrolling list is used.
    /// </summary>
    public bool FloatingOverlay { get; set; } = false;

    /// <summary>Font scale applied to lyric text in the overlay.</summary>
    public float FontScale { get; set; } = 1.5f;

    /// <summary>
    /// Manual sync nudge in milliseconds, added to the computed playhead position.
    /// The settings UI (step 6) clamps user input to +/-2000ms.
    /// </summary>
    public int SyncOffsetMs { get; set; } = 0;

    /// <summary>
    /// Directory the plugin loads user-authored .lrc lyric files from.
    /// Null means use the plugin's config directory (resolved in step 4).
    /// </summary>
    public string? LyricsDirectory { get; set; } = null;

    /// <summary>Whether the config window can be dragged.</summary>
    public bool IsConfigWindowMovable { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
