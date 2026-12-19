using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Play;

internal sealed class SubtitleText
{
    private static readonly Regex CueTiming = new(
        @"^(?<start>\d+:\d{2}:\d{2},\d{3})\s+-->\s+(?<end>\d+:\d{2}:\d{2},\d{3})",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Formatting = new(@"</?(?:i|b|u|font)(?:\s+[^>]*)?>|\{\\[^}]*\}", RegexOptions.IgnoreCase);
    private readonly Cue[] cues;

    private SubtitleText(Cue[] cues) => this.cues = cues;

    public string At(long time)
    {
        int low = 0;
        int high = cues.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (cues[middle].Start <= time)
                low = middle + 1;
            else
                high = middle;
        }

        if (low == 0 || cues[low - 1].End <= time)
            return "";
        return cues[low - 1].Text;
    }

    public static async Task<SubtitleText?> LoadAsync(string path, int trackIndex, CancellationToken token)
    {
        string? executable = FrameExtractor.FindExecutable();
        if (executable is null)
            return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            }
        };
        foreach (string arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-i", path, "-map",
            $"0:s:{trackIndex.ToString(CultureInfo.InvariantCulture)}", "-c:s", "srt", "-f", "srt", "pipe:1"
        })
            process.StartInfo.ArgumentList.Add(arg);

        deadline.Token.ThrowIfCancellationRequested();
        try
        {
            if (!process.Start())
                return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }

        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(output, process.StandardError.ReadToEndAsync(deadline.Token),
                process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(await output.ConfigureAwait(false)) : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }
        }
    }

    private static SubtitleText? Parse(string text)
    {
        var cues = new List<Cue>();
        foreach (string block in text.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            Match timing = CueTiming.Match(block);
            if (!timing.Success || !TryReadTime(timing.Groups["start"].Value, out long start) ||
                !TryReadTime(timing.Groups["end"].Value, out long end))
                continue;

            int firstLineEnd = block.IndexOf('\n', timing.Index);
            if (firstLineEnd < 0)
                continue;

            string label = WebUtility.HtmlDecode(Formatting.Replace(block[(firstLineEnd + 1)..], "")).Trim();
            if (label.Length > 0 && end > start)
                cues.Add(new Cue(start, end, label));
        }
        return cues.Count == 0 ? null : new SubtitleText(cues.OrderBy(cue => cue.Start).ToArray());
    }

    private static bool TryReadTime(string value, out long time)
    {
        time = 0;
        int separator = value.IndexOf(':');
        if (!int.TryParse(value.AsSpan(0, separator), CultureInfo.InvariantCulture, out int hours) ||
            !TimeSpan.TryParseExact(value[(separator + 1)..], @"mm\:ss\,fff", CultureInfo.InvariantCulture, out TimeSpan remaining))
            return false;
        time = hours * 3600000L + (long)remaining.TotalMilliseconds;
        return true;
    }

    private sealed record Cue(long Start, long End, string Text);
}
