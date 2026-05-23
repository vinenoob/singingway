using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Singingway.Lyrics;

namespace Singingway.Windows;

public sealed class LyricsWindow : Window, IDisposable
{
    private static readonly Vector4 SungColor = new(0.45f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 ActiveColor = new(1f, 0.85f, 0.40f, 1f);
    private static readonly Vector4 UpcomingColor = new(0.72f, 0.72f, 0.72f, 1f);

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

    public override void Draw()
    {
        var songId = plugin.BgmWatcher.CurrentSongId;
        var hasLyrics = plugin.Lyrics.TryGet(songId, out var song) && song.Lines.Count > 0;

        // Render karaoke only when we have lyrics AND an anchored playhead.
        if (hasLyrics && plugin.Clock.PositionMs is { } rawPos)
            DrawKaraoke(song, rawPos + plugin.Configuration.SyncOffsetMs);
        else
            DrawStatus();
    }

    private void DrawKaraoke(SongLyrics song, long positionMs)
    {
        // Header: title + playhead time.
        ImGui.TextColored(UpcomingColor, song.Title.Length > 0 ? song.Title : $"BGM {song.BgmId}");
        var clock = FormatMs(positionMs);
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(clock).X);
        ImGui.TextDisabled(clock);
        ImGui.Separator();

        var active = FindActiveLine(song.Lines, positionMs);

        using var child = Dalamud.Interface.Utility.Raii.ImRaii.Child("##lyrics", Vector2.Zero, false);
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

        ImGui.Spacing();
        if (ImGui.Button("Settings"))
            plugin.ToggleConfigUi();
        ImGui.SameLine();
        if (ImGui.Button("Reload lyrics"))
            plugin.ReloadLyrics();
        ImGui.SameLine();
        if (ImGui.Button("Sync new lyrics"))
            plugin.ToggleSyncUi();
    }

    private static string FormatMs(long ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
}
