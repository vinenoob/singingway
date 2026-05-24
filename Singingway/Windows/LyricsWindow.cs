using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Singingway.Lyrics;

namespace Singingway.Windows;

public sealed class LyricsWindow : Window, IDisposable
{
    private static readonly Vector4 SungColor = new(0.45f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 ActiveColor = new(1f, 0.85f, 0.40f, 1f);
    private static readonly Vector4 UpcomingColor = new(0.72f, 0.72f, 0.72f, 1f);

    // Eight surrounding directions for the floating renderer's text outline (scaled at draw time).
    private static readonly Vector2[] OutlineOffsets =
    [
        new(-1f, -1f), new(0f, -1f), new(1f, -1f),
        new(-1f,  0f),               new(1f,  0f),
        new(-1f,  1f), new(0f,  1f), new(1f,  1f),
    ];

    // Lyrics hide during long instrumental stretches: keep a line up for a moment after it's
    // sung, and bring the next one in shortly before it starts. The dead time between (e.g. an
    // outro, or the tail before the track loops back) shows nothing instead of a stale line.
    private const long LingerMs = 8000;     // keep the last-sung line visible this long after it
    private const long ShowAheadMs = 10000; // and surface the next line this long before it starts

    // Locked = a clean, click-through karaoke overlay: no chrome, no background, fixed.
    private const ImGuiWindowFlags LockedFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoFocusOnAppearing |
        ImGuiWindowFlags.NoInputs;

    private readonly Plugin plugin;

    public LyricsWindow(Plugin plugin)
        : base("Singingway##LyricsOverlay")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(320, 160),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        this.plugin = plugin;
    }

    public void Dispose() { }

    // Master switch + graceful hide. Disabled => never draw. Unlocked => always draw so the
    // control bar stays reachable. Locked => only draw when there's a lyric to show right now,
    // so the overlay vanishes (no Begin at all) when nothing is playing or during long gaps.
    public override bool DrawConditions()
    {
        if (!plugin.Configuration.Enabled) return false;
        if (!plugin.Configuration.Locked) return true;
        return HasRenderableKaraoke(out _, out _);
    }

    // A song with lyrics, a live playhead, AND a lyric worth showing at this moment (not in a
    // long instrumental gap). Outputs the song and the offset-adjusted position for the caller.
    private bool HasRenderableKaraoke(out SongLyrics song, out long positionMs)
    {
        positionMs = 0;
        if (!plugin.Lyrics.TryGet(plugin.BgmWatcher.CurrentSongId, out song) || song.Lines.Count == 0)
            return false;
        if (plugin.Clock.PositionMs is not { } pos)
            return false;

        positionMs = pos + plugin.Configuration.SyncOffsetMs;
        return ShouldShowLyrics(song, positionMs);
    }

    // Closing the window via its title-bar X is the same as disabling the overlay, so the
    // checkbox and the command stay in sync. Guarded so the programmatic close that
    // SetOverlayEnabled(false) triggers doesn't recurse.
    public override void OnClose()
    {
        if (plugin.Configuration.Enabled)
            plugin.SetOverlayEnabled(false);
    }

    public override void PreDraw()
        => Flags = plugin.Configuration.Locked ? LockedFlags : ImGuiWindowFlags.None;

    public override void Draw()
    {
        var locked = plugin.Configuration.Locked;

        // Unlocked: show a small control bar so the overlay can be positioned and managed.
        if (!locked)
            DrawControlBar();

        if (HasRenderableKaraoke(out var song, out var positionMs))
        {
            if (plugin.Configuration.FloatingOverlay)
                DrawFloatingKaraoke(song, positionMs);
            else
                DrawKaraoke(song, positionMs);
        }
        else if (!locked && !CurrentSongHasLyrics())
            DrawStatus(); // no authored lyrics for this track: show detection info + how to add them

        // Otherwise (locked, or unlocked mid-gap) the lyric area is intentionally blank.
    }

    private bool CurrentSongHasLyrics()
        => plugin.Lyrics.TryGet(plugin.BgmWatcher.CurrentSongId, out var song) && song.Lines.Count > 0;

    private void DrawControlBar()
    {
        if (ImGui.Button("Lock overlay"))
        {
            plugin.Configuration.Locked = true;
            plugin.Configuration.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button("Settings"))
            plugin.ToggleConfigUi();
        ImGui.SameLine();
        if (ImGui.Button("Reload"))
            plugin.ReloadLyrics();
        ImGui.SameLine();
        if (ImGui.Button("Sync"))
            plugin.ToggleSyncUi();
        ImGui.Separator();
    }

    private void DrawKaraoke(SongLyrics song, long positionMs)
    {
        // Header: title + playhead time. Explicit [ti:] wins, else the known song name,
        // else the bare id — never the lyrics file's name.
        ImGui.TextColored(UpcomingColor, plugin.DisplayTitle(song));
        var clock = FormatMs(positionMs);
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(clock).X);
        ImGui.TextDisabled(clock);
        ImGui.Separator();

        var active = FindActiveLine(song.Lines, positionMs);

        using var child = ImRaii.Child("##lyrics", Vector2.Zero, false);
        if (!child.Success) return;

        var fontScale = Math.Clamp(plugin.Configuration.FontScale, 0.5f, 4f);
        ImGui.SetWindowFontScale(fontScale);

        for (var i = 0; i < song.Lines.Count; i++)
        {
            var line = song.Lines[i];
            var color = i < active ? SungColor : i == active ? ActiveColor : UpcomingColor;
            var text = line.Text.Length > 0 ? line.Text : "♪"; // music note for instrumental gaps

            DrawCenteredLine(text, color);

            if (i == active)
                ImGui.SetScrollHereY(0.5f); // keep the active line centered
        }

        ImGui.SetWindowFontScale(1f);
    }

    // Free-floating renderer: draws the lyric via the foreground draw list so it sits over the game
    // with no box — but anchors to the overlay window's rect, so the usual unlock -> drag -> lock
    // flow repositions it just like the in-window list. Glyphs get a black halo to stay legible
    // over any scene, and the active line gets a left-to-right karaoke wipe driven by the playhead.
    private void DrawFloatingKaraoke(SongLyrics song, long positionMs)
    {
        var lines = song.Lines;
        var active = FindActiveLine(lines, positionMs);

        // The active line centers in the window's rect; drag the (unlocked) window to place it.
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var centerX = winPos.X + (winSize.X * 0.5f);
        var anchorY = winPos.Y + (winSize.Y * 0.5f);

        var font = ImGui.GetFont();
        var fontScale = Math.Clamp(plugin.Configuration.FontScale, 0.5f, 4f);
        var fontSize = ImGui.GetFontSize() * fontScale;
        var lineHeight = fontSize * 1.4f;
        var draw = ImGui.GetForegroundDrawList();

        // A few lines of context around the active one so the singer sees what's coming.
        const int above = 1, below = 2;
        for (var i = active - above; i <= active + below; i++)
        {
            if (i < 0 || i >= lines.Count) continue;

            var text = lines[i].Text.Length > 0 ? lines[i].Text : "♪";
            var size = ImGui.CalcTextSize(text) * fontScale; // base measure, scaled to our font size
            var pos = new Vector2(
                centerX - (size.X * 0.5f),
                anchorY + ((i - active) * lineHeight) - (size.Y * 0.5f));

            if (i == active)
            {
                DrawWipeLine(draw, font, fontSize, pos, size, text, LineProgress(lines, i, positionMs));
            }
            else
            {
                // Sung lines sit dimmer than upcoming; both fade back so the active line leads.
                var color = i < active ? SungColor : UpcomingColor;
                color.W *= 0.7f;
                DrawOutlinedText(draw, font, fontSize, pos, text, color);
            }
        }
    }

    // The active line drawn twice: the whole line in the "unsung" color, then the highlight color
    // clipped to [start .. progress] so it sweeps across the line as it's sung.
    private static void DrawWipeLine(
        ImDrawListPtr draw, ImFontPtr font, float fontSize, Vector2 pos, Vector2 size, string text, float progress)
    {
        DrawOutlinedText(draw, font, fontSize, pos, text, UpcomingColor);

        var clipMin = new Vector2(pos.X - fontSize, pos.Y - fontSize);
        var clipMax = new Vector2(pos.X + (size.X * Math.Clamp(progress, 0f, 1f)), pos.Y + size.Y + fontSize);
        draw.PushClipRect(clipMin, clipMax, true);
        draw.AddText(font, fontSize, pos, ImGui.ColorConvertFloat4ToU32(ActiveColor), text);
        draw.PopClipRect();
    }

    // Text with a black halo: stamped in black around eight directions, then the fill on top.
    // Keeps lyrics readable over bright water or a dark dungeon with no background panel.
    private static void DrawOutlinedText(
        ImDrawListPtr draw, ImFontPtr font, float fontSize, Vector2 pos, string text, Vector4 color)
    {
        var thickness = MathF.Max(1f, fontSize / 22f);
        var outline = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, color.W));
        foreach (var offset in OutlineOffsets)
            draw.AddText(font, fontSize, pos + (offset * thickness), outline, text);

        draw.AddText(font, fontSize, pos, ImGui.ColorConvertFloat4ToU32(color), text);
    }

    // How far through the active line the playhead is (0..1), driving the wipe. The last line has
    // no following timestamp, so assume a few seconds.
    private static float LineProgress(IReadOnlyList<LyricLine> lines, int i, long positionMs)
    {
        long start = lines[i].TimeMs;
        var end = i + 1 < lines.Count ? lines[i + 1].TimeMs : start + 4000;
        if (end <= start) return 1f;
        return (float)Math.Clamp((positionMs - start) / (double)(end - start), 0d, 1d);
    }

    private static void DrawCenteredLine(string text, Vector4 color)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var size = ImGui.CalcTextSize(text);

        ImGui.PushStyleColor(ImGuiCol.Text, color);
        if (size.X <= avail)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ((avail - size.X) * 0.5f));
            ImGui.TextUnformatted(text);
        }
        else
        {
            ImGui.TextWrapped(text);
        }
        ImGui.PopStyleColor();
    }

    /// <summary>
    /// Returns the index of the active line: the largest index whose TimeMs is &lt;= positionMs,
    /// or -1 if the playhead is before the first line. O(log n), allocation-free.
    /// </summary>
    private static int FindActiveLine(IReadOnlyList<LyricLine> lines, long positionMs)
    {
        int lo = 0, hi = lines.Count - 1, result = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (lines[mid].TimeMs <= positionMs)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return result;
    }

    /// <summary>
    /// Whether a lyric is worth showing at <paramref name="positionMs"/>: true if a line was sung
    /// recently (within <see cref="LingerMs"/>) or the next line this pass starts soon (within
    /// <see cref="ShowAheadMs"/>). Past the last line there is nothing more to show until the
    /// track loops, so we hide and let the wrap (which resets the position) bring lyrics back.
    /// </summary>
    private bool ShouldShowLyrics(SongLyrics song, long positionMs)
    {
        var lines = song.Lines;
        var active = FindActiveLine(lines, positionMs);

        // Keep the current line up briefly after it's sung.
        if (active >= 0 && positionMs - lines[active].TimeMs <= LingerMs)
            return true;

        // Surface the next line as it approaches — but only a real next line in this pass.
        // (active == -1, i.e. before the first line / just after a loop wrap, is handled here too.)
        if (active < lines.Count - 1)
            return lines[active + 1].TimeMs - positionMs <= ShowAheadMs;

        return false; // past the last line: hide until the loop brings lyrics back
    }

    private void DrawStatus()
    {
        ImGui.TextDisabled("Now playing (detected):");
        ImGui.TextWrapped(plugin.CurrentSongDisplay);

        ImGui.Spacing();
        ImGui.TextDisabled("Playhead:");
        ImGui.SameLine();
        var pos = plugin.Clock.PositionMs;
        ImGui.Text(pos is { } ms ? FormatMs(ms) : "--:--.---");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextDisabled($"Lyrics loaded: {plugin.Lyrics.Count} song(s)");
        ImGui.TextWrapped("No lyrics for the current track. Author a file named <id>.lrc (or set " +
                          "[bgm:<id>]) in the lyrics folder, then Reload.");
    }

    private static string FormatMs(long ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
}
