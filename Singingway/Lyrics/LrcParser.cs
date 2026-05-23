using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Singingway.Lyrics;

/// <summary>
/// Parses LRC-style lyric text into a <see cref="SongLyrics"/>.
///
/// Supported tags:
///   [mm:ss.xx] text     timed line; centisecond or millisecond fraction; multiple tags per line allowed
///   [ti:Title]          song title
///   [bgm:NN] / [id:NN]   BGM row id this file maps to (falls back to a numeric filename)
///   [intro:mm:ss.xx]     intro length (also accepts a plain millisecond integer)
///   [loop:mm:ss.xx]      loop length  (also accepts a plain millisecond integer)
///   [offset:±ms]         standard LRC global offset (positive = lyrics appear earlier)
///
/// Lines beginning with '#' are comments.
/// </summary>
public static partial class LrcParser
{
    public static SongLyrics Parse(string content, uint fallbackBgmId = 0, string fallbackTitle = "")
    {
        var bgmId = fallbackBgmId;
        var title = fallbackTitle;
        var introMs = 0;
        var loopMs = 0;
        var offsetMs = 0;
        var lines = new List<LyricLine>();

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            // Consume leading [..] tags; whatever remains on the line is lyric text.
            var cursor = 0;
            var times = new List<int>();
            while (cursor < line.Length)
            {
                var m = TagRegex().Match(line, cursor);
                if (!m.Success || m.Index != cursor) break;
                cursor = m.Index + m.Length;

                var body = m.Groups["body"].Value;
                if (TryParseTimestamp(body, out var ms))
                {
                    times.Add(ms);
                    continue;
                }

                var idx = body.IndexOf(':');
                if (idx <= 0) continue;
                var key = body[..idx].Trim().ToLowerInvariant();
                var value = body[(idx + 1)..].Trim();
                switch (key)
                {
                    case "ti": title = value; break;
                    case "bgm" or "id": uint.TryParse(value, out bgmId); break;
                    case "intro": introMs = ParseFlexibleMs(value); break;
                    case "loop": loopMs = ParseFlexibleMs(value); break;
                    case "offset":
                        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out offsetMs);
                        break;
                }
            }

            if (times.Count == 0) continue;

            var text = line[cursor..].Trim();
            foreach (var t in times)
                lines.Add(new LyricLine(t, text));
        }

        // Standard LRC offset: positive value makes lyrics appear earlier.
        if (offsetMs != 0)
            for (var i = 0; i < lines.Count; i++)
                lines[i] = lines[i] with { TimeMs = Math.Max(0, lines[i].TimeMs - offsetMs) };

        lines.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));

        return new SongLyrics
        {
            BgmId = bgmId,
            Title = title,
            IntroLenMs = introMs,
            LoopLenMs = loopMs,
            Lines = lines,
        };
    }

    private static bool TryParseTimestamp(string body, out int ms)
    {
        ms = 0;
        var m = TimestampRegex().Match(body);
        if (!m.Success) return false;

        var minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var frac = m.Groups[3].Success ? m.Groups[3].Value : string.Empty;

        var fracMs = frac.Length switch
        {
            0 => 0,
            1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100, // tenths
            2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,  // centiseconds (standard LRC)
            _ => int.Parse(frac[..3], CultureInfo.InvariantCulture),  // milliseconds
        };

        ms = ((minutes * 60) + seconds) * 1000 + fracMs;
        return true;
    }

    /// <summary>Parses a value that may be either a mm:ss.xx timestamp or a plain integer of milliseconds.</summary>
    private static int ParseFlexibleMs(string value)
    {
        if (value.Contains(':') && TryParseTimestamp(value, out var ms)) return ms;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    [GeneratedRegex(@"\[(?<body>[^\]]*)\]")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"^(\d+):([0-5]?\d)(?:[.:](\d{1,3}))?$")]
    private static partial Regex TimestampRegex();
}
