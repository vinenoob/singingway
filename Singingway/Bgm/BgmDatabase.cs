using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Singingway.Bgm;

/// <summary>
/// Per-track BGM info loaded from bundled, community-maintained tables plus built-in game data.
///
/// Names: Data/xiv_bgm_en.csv maps a BGM id directly to a song title (covers almost everything
/// you hear, not just orchestrion rolls). The in-game Orchestrion sheet is a fallback for
/// tracks newer than the bundled table.
///
/// Durations: Data/xiv_bgm_metadata.csv gives each track's total length in seconds. We treat
/// that length as the loop period — i.e. assume the song repeats after its full duration — so
/// lyrics replay correctly when a track loops, without needing the .scd loop markers.
///
/// Both CSVs come from perchbirdd/OrchestrionPlugin.
/// </summary>
public sealed class BgmDatabase
{
    private readonly IDataManager dataManager;

    // BGM id -> song title, from the bundled community CSV.
    private readonly Dictionary<uint, string> namesById = new();

    // BGM id -> total track length in milliseconds, from the bundled metadata CSV.
    private readonly Dictionary<uint, int> durationMsById = new();

    // BGM .scd file path -> orchestrion name, from built-in game data (name fallback).
    private readonly Dictionary<string, string> namesByFile = new(StringComparer.OrdinalIgnoreCase);

    // BGM id -> exact (intro, loop) ms read from the .scd, or null if it has no loop. Cached
    // (including misses) so we read each track's file at most once per session.
    private readonly Dictionary<uint, (int intro, int loop)?> scdLoopByBgmId = new();

    public BgmDatabase(IDataManager dataManager, string namesCsvPath, string metadataCsvPath)
    {
        this.dataManager = dataManager;
        LoadNames(namesCsvPath);
        LoadDurations(metadataCsvPath);
        LoadOrchestrionFallback();
    }

    /// <summary>The song name for a BGM id, or null if it isn't named in any source.</summary>
    public string? Resolve(uint bgmId)
    {
        if (namesById.TryGetValue(bgmId, out var name))
            return name;

        // Fall back to the in-game orchestrion name keyed by the track's .scd file.
        if (dataManager.GetExcelSheet<BGM>().TryGetRow(bgmId, out var row))
        {
            var file = row.File.ToString();
            if (!string.IsNullOrEmpty(file) && namesByFile.TryGetValue(file, out var orchName))
                return orchName;
        }

        return null;
    }

    /// <summary>The track's total length in ms, or 0 if unknown. Used as the assumed loop period.</summary>
    public int DurationMs(uint bgmId) => durationMsById.GetValueOrDefault(bgmId, 0);

    /// <summary>
    /// Exact loop window for a track, read from its .scd file (cached). Returns false if the
    /// track has no loop markers, so the caller can fall back to a heuristic.
    /// </summary>
    public bool TryGetScdLoop(uint bgmId, out int introMs, out int loopLenMs)
    {
        introMs = 0;
        loopLenMs = 0;

        if (!scdLoopByBgmId.TryGetValue(bgmId, out var cached))
        {
            cached = ReadScdLoop(bgmId);
            scdLoopByBgmId[bgmId] = cached; // remember misses too, so replays don't re-read the file
        }

        if (cached is not { } v) return false;
        (introMs, loopLenMs) = v;
        return true;
    }

    private (int intro, int loop)? ReadScdLoop(uint bgmId)
    {
        try
        {
            if (!dataManager.GetExcelSheet<BGM>().TryGetRow(bgmId, out var row)) return null;
            var file = row.File.ToString();
            if (string.IsNullOrEmpty(file)) return null;

            var res = dataManager.GetFile(file);
            if (res is null) return null;

            // Dump every entry's raw header so we can diagnose tracks whose loop comes out wrong.
            foreach (var e in ScdLoopReader.ReadEntries(res.Data))
                Plugin.Log.Information(
                    $"[Singingway] .scd bgm {bgmId} entry {e.Index}: codec {e.Codec} ch {e.ChannelCount} " +
                    $"{e.Frequency}Hz dataSize {e.DataSize} loopBytes {e.LoopStartByte}..{e.LoopEndByte} " +
                    $"aux {e.AuxChunkCount}");

            if (!ScdLoopReader.TryReadLoop(res.Data, out var introMs, out var loopMs)) return null;
            if (loopMs <= 0) return null;

            Plugin.Log.Information($"[Singingway] .scd loop for bgm {bgmId} ({file}): intro {introMs}ms, loop {loopMs}ms.");
            return (introMs, loopMs);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"[Singingway] Failed to read .scd loop for bgm {bgmId}.");
            return null;
        }
    }

    private void LoadNames(string csvPath)
    {
        ReadCsv(csvPath, "BGM name table", record =>
        {
            // Columns: ID,Title,Alt Title,Special Mode Title,Locations,Comments
            if (record.Count < 2 || !uint.TryParse(record[0], out var id)) return;
            var title = record[1];
            if (string.IsNullOrWhiteSpace(title) || title == "None") return;
            namesById[id] = title;
        });
        Plugin.Log.Information($"[Singingway] Loaded {namesById.Count} BGM song names.");
    }

    private void LoadDurations(string csvPath)
    {
        ReadCsv(csvPath, "BGM metadata table", record =>
        {
            // Columns: ID,Duration (seconds, may be fractional)
            if (record.Count < 2 || !uint.TryParse(record[0], out var id)) return;
            if (!double.TryParse(record[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return;
            var ms = (int)Math.Round(seconds * 1000);
            if (ms > 0) durationMsById[id] = ms;
        });
        Plugin.Log.Information($"[Singingway] Loaded {durationMsById.Count} BGM durations.");
    }

    private void LoadOrchestrionFallback()
    {
        try
        {
            // Orchestrion and OrchestrionPath are parallel sheets (same row ids): name + .scd path.
            var paths = dataManager.GetExcelSheet<OrchestrionPath>();
            foreach (var song in dataManager.GetExcelSheet<Orchestrion>())
            {
                var name = song.Name.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!paths.TryGetRow(song.RowId, out var path)) continue;

                var file = path.File.ToString();
                if (string.IsNullOrEmpty(file)) continue;

                namesByFile.TryAdd(file, name); // first name for a given file wins
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[Singingway] Failed to build orchestrion name fallback.");
        }
    }

    private static void ReadCsv(string csvPath, string label, Action<List<string>> onRecord)
    {
        if (!File.Exists(csvPath))
        {
            Plugin.Log.Warning($"[Singingway] {label} not found at {csvPath}.");
            return;
        }

        try
        {
            foreach (var record in ReadCsvRecords(File.ReadAllText(csvPath)))
                onRecord(record);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"[Singingway] Failed to read {label}.");
        }
    }

    /// <summary>
    /// Minimal RFC-4180-ish CSV reader: handles quoted fields, embedded commas/newlines, and
    /// doubled quotes ("") as an escaped quote. Yields one field list per record. The header
    /// row is yielded too; callers skip it by failing to parse its non-numeric id.
    /// </summary>
    private static IEnumerable<List<string>> ReadCsvRecords(string text)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; } // escaped quote
                    else inQuotes = false;
                }
                else sb.Append(c);
                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    fields.Add(sb.ToString());
                    sb.Clear();
                    break;
                case '\r':
                    break; // ignore; handled by \n
                case '\n':
                    fields.Add(sb.ToString());
                    sb.Clear();
                    if (fields.Count > 1 || fields[0].Length > 0)
                        yield return new List<string>(fields);
                    fields.Clear();
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        if (sb.Length > 0 || fields.Count > 0)
        {
            fields.Add(sb.ToString());
            if (fields.Count > 1 || fields[0].Length > 0)
                yield return fields;
        }
    }
}
