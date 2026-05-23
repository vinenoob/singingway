using System.Collections.Generic;
using System.Text;

namespace Singingway.Lyrics;

/// <summary>Serializes lyrics back into LRC text (used by the in-app sync editor).</summary>
public static class LrcWriter
{
    public static string Build(string title, uint bgmId, int introMs, int loopMs, IReadOnlyList<LyricLine> lines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Authored with Singingway's sync editor.");
        if (!string.IsNullOrWhiteSpace(title))
            sb.AppendLine($"[ti:{title}]");
        sb.AppendLine($"[bgm:{bgmId}]");
        if (introMs > 0)
            sb.AppendLine($"[intro:{FormatTime(introMs)}]");
        if (loopMs > 0)
            sb.AppendLine($"[loop:{FormatTime(loopMs)}]");
        sb.AppendLine();

        foreach (var line in lines)
            sb.AppendLine($"[{FormatTime(line.TimeMs)}]{line.Text}");

        return sb.ToString();
    }

    /// <summary>Formats milliseconds as mm:ss.cc (centiseconds, the standard LRC precision).</summary>
    private static string FormatTime(int ms)
    {
        if (ms < 0) ms = 0;
        var totalCs = (ms + 5) / 10; // round to nearest centisecond
        var cs = totalCs % 100;
        var totalSec = totalCs / 100;
        var sec = totalSec % 60;
        var min = totalSec / 60;
        return $"{min:00}:{sec:00}.{cs:00}";
    }
}
