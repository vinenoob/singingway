using System;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Singingway.Bgm;
using Singingway.Lyrics;
using Singingway.Sync;
using Singingway.Windows;

namespace Singingway;

public sealed class Plugin : IDalamudPlugin
{
    // Dalamud injects these on construction. Static so the rest of the plugin can reach
    // them without threading the interface through every constructor.
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;

    private const string CommandName = "/lyrics";

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("Singingway");
    private ConfigWindow ConfigWindow { get; init; }
    private LyricsWindow LyricsWindow { get; init; }
    private SyncEditorWindow SyncEditorWindow { get; init; }

    /// <summary>Detects the currently playing BGM. (Step 2)</summary>
    public BgmWatcher BgmWatcher { get; init; }

    /// <summary>Computes the playhead position within the current song. (Step 3)</summary>
    public IPlayheadClock Clock { get; } = new AnchoredPlayheadClock();

    /// <summary>User-authored lyrics, indexed by BgmId. (Step 4)</summary>
    public LyricsRepository Lyrics { get; init; }

    /// <summary>Per-track song names and durations from bundled tables + game data.</summary>
    private BgmDatabase BgmDb { get; init; }

    /// <summary>Human-readable summary of the current song, shown in the overlay for now.</summary>
    public string CurrentSongDisplay { get; private set; } = "No song detected.";

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        ConfigWindow = new ConfigWindow(this);
        LyricsWindow = new LyricsWindow(this);
        SyncEditorWindow = new SyncEditorWindow(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(LyricsWindow);
        WindowSystem.AddWindow(SyncEditorWindow);

        // Keep the overlay's open state in lockstep with the Enabled setting from the start.
        LyricsWindow.IsOpen = Configuration.Enabled;

        // Resolve the lyrics directory (user override, else a "lyrics" folder in the plugin
        // config dir), seed the bundled example on first run, then load.
        var lyricsDir = Configuration.LyricsDirectory;
        if (string.IsNullOrWhiteSpace(lyricsDir))
            lyricsDir = Path.Combine(PluginInterface.GetPluginConfigDirectory(), "lyrics");

        Lyrics = new LyricsRepository(lyricsDir);
        var examplePath = Path.Combine(PluginInterface.AssemblyLocation.Directory?.FullName!, "example.lrc");
        Lyrics.SeedExampleIfEmpty(examplePath);
        Lyrics.Reload();

        var dataDir = PluginInterface.AssemblyLocation.Directory?.FullName!;
        BgmDb = new BgmDatabase(
            DataManager,
            Path.Combine(dataDir, "xiv_bgm_en.csv"),
            Path.Combine(dataDir, "xiv_bgm_metadata.csv"));

        BgmWatcher = new BgmWatcher(Framework, SigScanner);
        BgmWatcher.SongChanged += OnSongChanged;

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle the lyrics overlay. Subcommands: config, reload, sync, lock.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleLyricsUi;

        Log.Information("[Singingway] loaded.");
    }

    public void Dispose()
    {
        // Leaked hooks/handlers crash the game on plugin reload, so tear everything down.
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleLyricsUi;

        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        LyricsWindow.Dispose();
        SyncEditorWindow.Dispose();

        BgmWatcher.SongChanged -= OnSongChanged;
        BgmWatcher.Dispose();

        CommandManager.RemoveHandler(CommandName);
    }

    private void OnSongChanged(int songId)
    {
        if (songId == 0)
        {
            Clock.OnSongStopped();
            CurrentSongDisplay = "No song detected.";
            Log.Information("[Singingway] BGM stopped (silence).");
            return;
        }

        if (Lyrics.TryGet(songId, out var song))
        {
            var (introMs, loopMs, loopSrc) = ResolveLoop(songId, song);
            Clock.OnSongStarted(songId, introMs, loopMs);
            CurrentSongDisplay = $"id {songId}  —  {DisplayTitle(song)} ({song.Lines.Count} lines)";
            Log.Information($"[Singingway] Song changed -> id {songId}: lyrics '{song.Title}' " +
                           $"({song.Lines.Count} lines, intro {introMs}ms, loop {loopMs}ms, src {loopSrc})");
        }
        else
        {
            Clock.OnSongStarted(songId, 0, 0); // no lyrics: linear elapsed
            var name = ResolveBgmName(songId);
            CurrentSongDisplay = $"id {songId}  —  {name} (no lyrics)";
            Log.Information($"[Singingway] Song changed -> id {songId} ({name}) — no lyrics file");
        }
    }

    // Updates the overlay's summary line for the current song without touching the clock anchor.
    private void RefreshCurrentDisplay()
    {
        var id = BgmWatcher.CurrentSongId;
        if (id == 0)
        {
            CurrentSongDisplay = "No song detected.";
            return;
        }

        CurrentSongDisplay = Lyrics.TryGet(id, out var song)
            ? $"id {id}  —  {DisplayTitle(song)} ({song.Lines.Count} lines)"
            : $"id {id}  —  {ResolveBgmName(id)} (no lyrics)";
    }

    public void ReloadLyrics()
    {
        Lyrics.Reload();
        RefreshCurrentDisplay();
    }

    // The BGM Excel sheet has no human title — only the .scd file path, which we use as an
    // identifier when no authored lyrics exist for the track.
    private static string ResolveBgmFile(int songId)
    {
        if (DataManager.GetExcelSheet<BGM>().TryGetRow((uint)songId, out var row))
        {
            var file = row.File.ToString();
            return string.IsNullOrEmpty(file) ? "<no file>" : file;
        }

        return "<unknown bgm row>";
    }

    /// <summary>The known song name for a track, or null if it isn't named in any source.</summary>
    public string? ResolveBgmTitle(uint songId) => BgmDb.Resolve(songId);

    /// <summary>
    /// Best display title for a track that has lyrics: an explicit [ti:] the author set wins;
    /// otherwise the known song name; otherwise the bare id. The lyrics file name is never shown.
    /// </summary>
    public string DisplayTitle(Lyrics.SongLyrics song)
        => song.Title.Length > 0 ? song.Title : ResolveBgmTitle(song.BgmId) ?? $"BGM {song.BgmId}";

    // Best display name for a track with no authored lyrics: the known song name if there is
    // one, otherwise the raw .scd file path.
    private string ResolveBgmName(int songId) => BgmDb.Resolve((uint)songId) ?? ResolveBgmFile(songId);

    // Resolves the loop window the playhead folds against, best source first:
    //   1. authored  — the .lrc's explicit [intro]/[loop]
    //   2. scd       — the track's real .scd loop markers (exact)
    //   3. duration  — heuristic: lead-in to the first lyric is the intro, the rest loops
    // src is returned only for logging.
    private (int introMs, int loopMs, string src) ResolveLoop(int songId, Lyrics.SongLyrics song)
    {
        if (song.LoopLenMs > 0)
            return (song.IntroLenMs, song.LoopLenMs, "authored");

        // lines are sorted ascending
        var firstLineMs = song.Lines.Count > 0 ? song.Lines[0].TimeMs : 0;
        var lastLineMs = song.Lines.Count > 0 ? song.Lines[^1].TimeMs : 0;

        if (BgmDb.TryGetScdLoop((uint)songId, out var scdIntro, out var scdLoop))
        {
            // The .scd gives the loop LENGTH reliably, but its absolute start can read late
            // (bgm 683 "What Angel Wakes Me": start resolves to ~40s when the vocal loop really
            // begins ~27.5s). When the first sung line sits before the reported loop start yet
            // the whole lyric block still fits inside one loop iteration, the window is merely
            // shifted late — pull it back to the first line (keeping the length) so the opening
            // verse replays in sync each loop instead of being skipped, and the playhead wraps
            // when the music actually does rather than grinding through a phantom outro.
            if (firstLineMs > 0 && scdIntro > firstLineMs && lastLineMs < firstLineMs + scdLoop)
                return (firstLineMs, scdLoop, "scd+shift");

            return (scdIntro, scdLoop, "scd");
        }

        var introMs = song.IntroLenMs > 0 ? song.IntroLenMs : firstLineMs;
        var durationMs = BgmDb.DurationMs((uint)songId);
        var loopMs = durationMs > introMs ? durationMs - introMs : 0; // unknown duration -> linear, no fold
        return (introMs, loopMs, "duration");
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim();
        if (arg.Equals("config", StringComparison.OrdinalIgnoreCase))
        {
            ToggleConfigUi();
            return;
        }

        if (arg.Equals("reload", StringComparison.OrdinalIgnoreCase))
        {
            ReloadLyrics();
            return;
        }

        if (arg.Equals("sync", StringComparison.OrdinalIgnoreCase))
        {
            ToggleSyncUi();
            return;
        }

        if (arg.Equals("lock", StringComparison.OrdinalIgnoreCase))
        {
            ToggleLock();
            return;
        }

        ToggleLyricsUi();
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();
    public void ToggleSyncUi() => SyncEditorWindow.Toggle();

    /// <summary>
    /// Single source of truth for the overlay's on/off state. The checkbox, the
    /// <c>/lyrics</c> command, and the window's close button all funnel through here so
    /// they can never drift apart: <see cref="Configuration.Enabled"/> drives visibility
    /// and the window's open state mirrors it.
    /// </summary>
    public void SetOverlayEnabled(bool enabled)
    {
        Configuration.Enabled = enabled;
        Configuration.Save();
        LyricsWindow.IsOpen = enabled;
    }

    // /lyrics is a plain on/off toggle of that single state.
    public void ToggleLyricsUi() => SetOverlayEnabled(!Configuration.Enabled);

    public void ToggleLock()
    {
        Configuration.Locked = !Configuration.Locked;
        // Make sure the overlay is enabled and open so a lock/unlock is actually observable.
        SetOverlayEnabled(true);
    }
}
