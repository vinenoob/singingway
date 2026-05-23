using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Singingway.Lyrics;

namespace Singingway.Windows;

/// <summary>
/// Tap-sync authoring tool. The user pastes plain lyric lines, plays the song from the
/// start, and stamps each line at the live playhead. We never generate copyrighted text;
/// the user supplies the words and the plugin captures accurate timing from the clock.
/// </summary>
public sealed class SyncEditorWindow : Window, IDisposable
{
    private static readonly Vector4 ActiveColor = new(1f, 0.85f, 0.40f, 1f);
    private static readonly Vector4 StampedColor = new(0.55f, 0.55f, 0.55f, 1f);

    private readonly Plugin plugin;

    // Target metadata.
    private int targetBgmId;
    private string titleBuf = string.Empty;
    private int introMs;
    private int loopMs;
    private int tapLatencyMs;

    // Authoring state.
    private string linesBuf = string.Empty;
    private readonly List<Take> takes = new();
    private int cursor;
    private bool syncing;
    private string statusMsg = string.Empty;

    private sealed class Take
    {
        public string Text = string.Empty;
        public int? TimeMs;
    }

    public SyncEditorWindow(Plugin plugin)
        : base("Singingway — Sync Editor###SingingwaySync")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        this.plugin = plugin;
    }

    public void Dispose() { }

    public override void Draw()
    {
        var curId = plugin.BgmWatcher.CurrentSongId;
        var pos = plugin.Clock.PositionMs;

        ImGui.TextDisabled($"Playing: id {curId}    playhead {(pos is { } ms ? FormatMs(ms) : "--:--.---")}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Use current id") && curId > 0)
            targetBgmId = curId;

        ImGui.SetNextItemWidth(120);
        ImGui.InputInt("BGM id", ref targetBgmId);
        ImGui.InputText("Title", ref titleBuf, 256);

        ImGui.SetNextItemWidth(120);
        ImGui.InputInt("Intro (ms)", ref introMs);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(120);
        ImGui.InputInt("Loop (ms)", ref loopMs);

        ImGui.SetNextItemWidth(120);
        ImGui.InputInt("Tap latency (ms)", ref tapLatencyMs);
        HelpMarker("Subtracted from each stamp to compensate for reaction time. Try 100-200 if your lines land late.");

        ImGui.Separator();

        if (!syncing)
            DrawSetup();
        else
            DrawSyncing(pos);

        if (statusMsg.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextWrapped(statusMsg);
        }
    }

    private void DrawSetup()
    {
        ImGui.TextWrapped("Paste the lyric lines (one per line). Blank lines become instrumental gaps.");
        ImGui.InputTextMultiline("##lines", ref linesBuf, 16384, new Vector2(-1, 200));

        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(linesBuf)))
        {
            if (ImGui.Button("Load lines & start syncing"))
                StartSync();
        }
    }

    private void DrawSyncing(long? pos)
    {
        // Space stamps when the window is focused and we're not typing in a field.
        var io = ImGui.GetIO();
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            && !io.WantTextInput
            && ImGui.IsKeyPressed(ImGuiKey.Space))
            Stamp(pos);

        ImGui.Text($"Next line: {Math.Min(cursor + 1, takes.Count)} / {takes.Count}");

        if (ImGui.Button("Stamp (Space)", new Vector2(150, 30)))
            Stamp(pos);
        ImGui.SameLine();
        if (ImGui.Button("Undo"))
            Undo();
        ImGui.SameLine();
        if (ImGui.Button("Reset times"))
            ResetStamps();
        ImGui.SameLine();
        if (ImGui.Button("Back to edit"))
            syncing = false;

        using (var child = ImRaii.Child("##takes", new Vector2(-1, 240), true))
        {
            if (child.Success)
            {
                for (var i = 0; i < takes.Count; i++)
                {
                    var t = takes[i];
                    var timeStr = t.TimeMs is { } ms ? FormatMs(ms) : "  --:--.---";
                    var label = $"{timeStr}   {(t.Text.Length > 0 ? t.Text : "♪")}";

                    if (i == cursor)
                    {
                        ImGui.TextColored(ActiveColor, label);
                        ImGui.SetScrollHereY(0.5f);
                    }
                    else if (t.TimeMs is not null)
                    {
                        ImGui.TextColored(StampedColor, label);
                    }
                    else
                    {
                        ImGui.TextUnformatted(label);
                    }
                }
            }
        }

        var canSave = targetBgmId > 0 && takes.Exists(static t => t.TimeMs is not null);
        using (ImRaii.Disabled(!canSave))
        {
            if (ImGui.Button("Save .lrc"))
                Save();
        }

        if (targetBgmId <= 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(set a BGM id > 0 to save)");
        }
    }

    private void StartSync()
    {
        takes.Clear();
        foreach (var raw in linesBuf.Replace("\r", string.Empty).Split('\n'))
            takes.Add(new Take { Text = raw.Trim() });

        cursor = 0;
        syncing = true;
        statusMsg = $"Loaded {takes.Count} lines. Restart the song from the beginning, then stamp each line as you hear it.";
    }

    private void Stamp(long? pos)
    {
        if (cursor >= takes.Count)
        {
            statusMsg = "All lines stamped — Save when ready.";
            return;
        }

        if (pos is not { } ms)
        {
            statusMsg = "No playhead — is a song currently playing?";
            return;
        }

        takes[cursor].TimeMs = Math.Max(0, (int)ms - tapLatencyMs);
        cursor++;
    }

    private void Undo()
    {
        if (cursor == 0) return;
        cursor--;
        takes[cursor].TimeMs = null;
    }

    private void ResetStamps()
    {
        foreach (var t in takes)
            t.TimeMs = null;
        cursor = 0;
    }

    private void Save()
    {
        var lines = new List<LyricLine>();
        foreach (var t in takes)
            if (t.TimeMs is { } ms)
                lines.Add(new LyricLine(ms, t.Text));
        lines.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));

        var lrc = LrcWriter.Build(titleBuf, (uint)targetBgmId, introMs, loopMs, lines);
        var path = plugin.Lyrics.WriteFile((uint)targetBgmId, lrc);
        plugin.ReloadLyrics();

        statusMsg = $"Saved {lines.Count} timed line(s) to {path} and reloaded.";
    }

    private static void HelpMarker(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }

    private static string FormatMs(long ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
}
