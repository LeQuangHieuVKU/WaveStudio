using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WaveStudio.Core.Lyrics;

public sealed record LyricCue(long StartUs, long EndUs, string Text);

/// <summary>
/// Pure stdlib parser &amp; exporter for LRC (.lrc) and SubRip (.srt) timed lyrics.
/// </summary>
public static partial class LyricsParser
{
    private const long DefaultTailDurationUs = 4_000_000; // 4s for final LRC line

    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:[\.:](\d{1,3}))?\]")]
    private static partial Regex LrcTagRegex();

    [GeneratedRegex(@"(\d{2}):(\d{2}):(\d{2})[,\.](\d{3})\s*-->\s*(\d{2}):(\d{2}):(\d{2})[,\.](\d{3})")]
    private static partial Regex SrtTimeRegex();

    public static IReadOnlyList<LyricCue> Parse(string filePath, string content)
    {
        string ext = Path.GetExtension(filePath ?? string.Empty).ToLowerInvariant();
        return ext == ".srt" || content.Contains("-->", StringComparison.Ordinal)
            ? ParseSrt(content)
            : ParseLrc(content);
    }

    public static IReadOnlyList<LyricCue> ParseLrc(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        List<(long StartUs, string Text)> raw = [];
        foreach (string line in content.Replace("\r\n", "\n").Split('\n'))
        {
            MatchCollection matches = LrcTagRegex().Matches(line);
            if (matches.Count == 0)
            {
                continue;
            }

            string text = LrcTagRegex().Replace(line, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (Match m in matches)
            {
                long min = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                long sec = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                long fracUs = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value;
                    fracUs = frac.Length switch
                    {
                        1 => long.Parse(frac, CultureInfo.InvariantCulture) * 100_000,
                        2 => long.Parse(frac, CultureInfo.InvariantCulture) * 10_000,
                        _ => long.Parse(frac[..3], CultureInfo.InvariantCulture) * 1_000
                    };
                }

                long startUs = (min * 60 + sec) * 1_000_000 + fracUs;
                raw.Add((startUs, text));
            }
        }

        raw.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        List<LyricCue> cues = new(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            long start = raw[i].StartUs;
            long end = i + 1 < raw.Count && raw[i + 1].StartUs > start
                ? raw[i + 1].StartUs
                : start + DefaultTailDurationUs;
            cues.Add(new LyricCue(start, Math.Max(start + 200_000, end), raw[i].Text));
        }

        return cues;
    }

    public static IReadOnlyList<LyricCue> ParseSrt(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        string normalized = content.TrimStart('\uFEFF').Replace("\r\n", "\n");
        string[] blocks = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        List<LyricCue> cues = [];

        foreach (string block in blocks)
        {
            string[] lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            int timeLineIdx = -1;
            Match? match = null;
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = SrtTimeRegex().Match(lines[i]);
                if (m.Success)
                {
                    timeLineIdx = i;
                    match = m;
                    break;
                }
            }

            if (match is null || timeLineIdx + 1 >= lines.Length)
            {
                continue;
            }

            long startUs = ToMicroseconds(match, 1);
            long endUs = Math.Max(startUs + 200_000, ToMicroseconds(match, 5));
            string text = string.Join('\n', lines.Skip(timeLineIdx + 1).Select(l => l.Trim())).Trim();
            if (!string.IsNullOrWhiteSpace(text))
            {
                cues.Add(new LyricCue(startUs, endUs, text));
            }
        }

        cues.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        return cues;
    }

    public static string ExportToSrt(IReadOnlyList<LyricCue> cues)
    {
        StringBuilder sb = new();
        for (int i = 0; i < cues.Count; i++)
        {
            LyricCue cue = cues[i];
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.Append(FormatSrtTime(cue.StartUs));
            sb.Append(" --> ");
            sb.AppendLine(FormatSrtTime(cue.EndUs));
            sb.AppendLine(cue.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static long ToMicroseconds(Match m, int groupOffset)
    {
        long h = long.Parse(m.Groups[groupOffset].Value, CultureInfo.InvariantCulture);
        long min = long.Parse(m.Groups[groupOffset + 1].Value, CultureInfo.InvariantCulture);
        long sec = long.Parse(m.Groups[groupOffset + 2].Value, CultureInfo.InvariantCulture);
        long ms = long.Parse(m.Groups[groupOffset + 3].Value, CultureInfo.InvariantCulture);
        return ((h * 3600 + min * 60 + sec) * 1000 + ms) * 1000;
    }

    private static string FormatSrtTime(long us)
    {
        long totalMs = Math.Max(0, us / 1000);
        long ms = totalMs % 1000;
        long totalSec = totalMs / 1000;
        long sec = totalSec % 60;
        long totalMin = totalSec / 60;
        long min = totalMin % 60;
        long hr = totalMin / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{hr:D2}:{min:D2}:{sec:D2},{ms:D3}");
    }
}
