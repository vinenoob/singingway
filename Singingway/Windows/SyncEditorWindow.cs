using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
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

    // While true, the target id tracks the currently playing song. Turned off when the
    // user types an id by hand or commits to a sync; re-armed each time the tool opens.
    private bool autoFollowId = true;

    // The id we last auto-filled the Title for, so we prefill the in-game song name once per
    // song change while following — without overwriting the user's edits every frame.
    private int lastTitledId = -1;

    // Space-to-stamp is read from the raw key state (works without ImGui keyboard focus).
    private bool spaceWasDown;
    private bool textInputActive;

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

        // Poll the raw Space key on the framework thread so stamping works regardless of
        // whether the overlay currently owns ImGui's keyboard focus.
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    public void Dispose() => Plugin.Framework.Update -= OnFrameworkUpdate;

    // Re-arm auto-follow each time the tool is opened so it grabs the current song.
    public override void OnOpen()
    {
        autoFollowId = true;
        lastTitledId = -1; // and refill the title from the current song's in-game name
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        // Only act during an open sync session, and never while the user is typing in a
        // text field (so Space inserts a space instead of stamping).
        if (!IsOpen || !syncing || textInputActive)
        {
            spaceWasDown = false;
            return;
        }

        var down = Plugin.KeyState[VirtualKey.SPACE];
        if (down && !spaceWasDown)
            Stamp(plugin.Clock.PositionMs); // fire once on the key-down edge
        spaceWasDown = down;

        // Consume the key so the in-game jump doesn't trigger while authoring.
        if (down)
            Plugin.KeyState[VirtualKey.SPACE] = false;
    }

    public override void Draw()
    {
        // Snapshot for the framework-thread Space handler: don't stamp while typing.
        textInputActive = ImGui.GetIO().WantTextInput;

        var curId = plugin.BgmWatcher.CurrentSongId;
        var pos = plugin.Clock.PositionMs;

        // Keep the target id pinned to the playing song until the user overrides it or
        // starts syncing (we don't want it shifting mid-stamp if the BGM changes).
        if (autoFollowId && !syncing && curId > 0)
        {
            targetBgmId = curId;

            // Prefill the Title with the in-game name once per song change. The user can edit
            // it freely afterward; it only refills when the followed song actually changes.
            if (curId != lastTitledId)
            {
                var name = plugin.ResolveBgmTitle((uint)curId);
                if (!string.IsNullOrEmpty(name))
                    titleBuf = name;
                lastTitledId = curId;
            }
        }

        ImGui.TextDisabled($"Playing: id {curId}    playhead {(pos is { } ms ? FormatMs(ms) : "--:--.---")}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Use current") && curId > 0)
        {
            targetBgmId = curId;
            autoFollowId = true;
            lastTitledId = -1; // re-arm the title prefill for this song
        }

        // Compare the value across the widget rather than trusting InputInt's return: it
        // also reports "edited" when we change targetBgmId externally (the auto-follow
        // above), which would otherwise switch following off the moment it kicks in.
        ImGui.SetNextItemWidth(120);
        var idBefore = targetBgmId;
        ImGui.InputInt("BGM id", ref targetBgmId);
        if (targetBgmId != idBefore)
            autoFollowId = false; // a genuine manual edit stops auto-follow
        if (autoFollowId && !syncing)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(following current song)");
        }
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
        // Space-to-stamp is handled on the framework thread (OnFrameworkUpdate) so it works
        // even when the overlay doesn't hold ImGui keyboard focus.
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
        autoFollowId = false; // lock the target id now that we're stamping against it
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
