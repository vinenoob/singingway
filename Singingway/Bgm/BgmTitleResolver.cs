using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Singingway.Bgm;

/// <summary>
/// Resolves a human-readable song name for a BGM track.
///
/// Primary source is a bundled, community-maintained table that maps BGM id directly to a
/// song title (Data/xiv_bgm_en.csv, from perchbirdd/OrchestrionPlugin) — this covers almost
/// all tracks you actually hear, not just unlockable orchestrion rolls.
///
/// As a fallback for tracks too new for the bundled table, we also build a name map from
/// built-in game data: the Orchestrion ("music player") sheet has names, and its
/// OrchestrionPath sibling points each entry at the same <c>.scd</c> file the BGM sheet uses,
/// so matching on that file path names any track that exists as an orchestrion roll.
///
/// Anything not found in either source has no known name; the caller falls back to the file path.
/// </summary>
public sealed class BgmTitleResolver
{
    private readonly IDataManager dataManager;

    // BGM id -> song title, from the bundled community CSV.
    private readonly Dictionary<uint, string> namesById = new();

    // BGM .scd file path -> orchestrion name, from built-in game data (fallback).
    private readonly Dictionary<string, string> namesByFile = new(StringComparer.OrdinalIgnoreCase);

    public BgmTitleResolver(IDataManager dataManager, string csvPath)
    {
        this.dataManager = dataManager;
        LoadCsv(csvPath);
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

    private void LoadCsv(string csvPath)
    {
        if (!File.Exists(csvPath))
        {
            Plugin.Log.Warning($"[Singingway] BGM name table not found at {csvPath}; song names limited to in-game data.");
            return;
        }

        try
        {
            // Columns: ID,Title,Alt Title,Special Mode Title,Locations,Comments (all quoted).
            foreach (var record in ReadCsvRecords(File.ReadAllText(csvPath)))
            {
                if (record.Count < 2) continue;
                if (!uint.TryParse(record[0], out var id)) continue; // skips the header row too

                var title = record[1];
                if (string.IsNullOrWhiteSpace(title) || title == "None") continue;

                namesById[id] = title;
            }

            Plugin.Log.Information($"[Singingway] Loaded {namesById.Count} BGM song names.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[Singingway] Failed to read BGM name table.");
        }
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

    /// <summary>
    /// Minimal RFC-4180-ish CSV reader: handles quoted fields, embedded commas/newlines, and
    /// doubled quotes ("") as an escaped quote. Yields one field list per record.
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
