using System;
using System.Collections.Generic;
using System.IO;

namespace Singingway.Lyrics;

/// <summary>
/// Loads user-authored .lrc files from a directory and indexes them by BgmId.
/// Copyrighted lyrics are never bundled with the plugin — only a placeholder example
/// is seeded on first run so the pipeline is testable.
/// </summary>
public sealed class LyricsRepository
{
    private Dictionary<uint, SongLyrics> byBgmId = new();

    public string Directory { get; }
    public int Count => byBgmId.Count;

    public LyricsRepository(string directory) => Directory = directory;

    public bool TryGet(int bgmId, out SongLyrics lyrics)
    {
        if (bgmId > 0 && byBgmId.TryGetValue((uint)bgmId, out var found))
        {
            lyrics = found;
            return true;
        }

        lyrics = null!;
        return false;
    }

    /// <summary>Re-scans the lyrics directory and rebuilds the BgmId index.</summary>
    public void Reload()
    {
        var map = new Dictionary<uint, SongLyrics>();

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.lrc", SearchOption.TopDirectoryOnly))
                TryLoadFile(path, map);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"[Singingway] Failed to read lyrics directory '{Directory}'.");
        }

        byBgmId = map;
        Plugin.Log.Information($"[Singingway] Loaded lyrics for {byBgmId.Count} song(s) from {Directory}");
    }

    private static void TryLoadFile(string path, Dictionary<uint, SongLyrics> map)
    {
        var name = Path.GetFileName(path);
        try
        {
            var content = File.ReadAllText(path);
            var fileStem = Path.GetFileNameWithoutExtension(path);
            uint.TryParse(fileStem, out var fileNameId); // numeric filename is a fallback id
            // No title fallback: a file without [ti:] gets an empty Title so the display can
            // fall back to the real song name rather than showing the lyrics file's name.
            var song = LrcParser.Parse(content, fileNameId);

            if (song.BgmId == 0)
            {
                Plugin.Log.Warning($"[Singingway] '{name}' resolved to BgmId 0 (set a non-zero [bgm:] tag " +
                                   "or give the file a numeric name like 38.lrc); skipping.");
                return;
            }

            if (song.Lines.Count == 0)
            {
                Plugin.Log.Warning($"[Singingway] '{name}' parsed 0 lyric lines; skipping.");
                return;
            }

            if (map.ContainsKey(song.BgmId))
                Plugin.Log.Warning($"[Singingway] Duplicate lyrics for BgmId {song.BgmId}; '{name}' overrides the earlier file.");

            map[song.BgmId] = song;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"[Singingway] Failed to parse '{name}'.");
        }
    }

    /// <summary>Writes LRC text to &lt;bgmId&gt;.lrc in the lyrics directory and returns the path.</summary>
    public string WriteFile(uint bgmId, string content)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, $"{bgmId}.lrc");
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Copies the bundled example into the lyrics dir if the dir has no .lrc files yet.</summary>
    public void SeedExampleIfEmpty(string bundledExamplePath)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            using (var e = System.IO.Directory.EnumerateFiles(Directory, "*.lrc").GetEnumerator())
                if (e.MoveNext()) return; // already has files

            if (!File.Exists(bundledExamplePath)) return;

            var dest = Path.Combine(Directory, "example.lrc");
            File.Copy(bundledExamplePath, dest, overwrite: false);
            Plugin.Log.Information($"[Singingway] Seeded example lyrics file: {dest}");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[Singingway] Failed to seed example lyrics.");
        }
    }
}
