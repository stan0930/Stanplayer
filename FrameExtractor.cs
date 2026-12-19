using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows.Media.Imaging;

namespace Play;

internal sealed class FrameExtractor
{
    private static readonly Regex FrameTime = new(@"\bpts_time:(-?[\d.eE+-]+)", RegexOptions.CultureInvariant);
    private readonly string? executable = FindExecutable();

    public bool IsAvailable => executable is not null;

    public async Task<BitmapSource?> ReadAsync(string path, long milliseconds, CancellationToken cancellationToken)
    {
        if (executable is null)
            return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        string seconds = (milliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2",
            "-ss", seconds, "-i", path, "-map", "0:V:0", "-frames:v", "1",
            "-filter_threads", "1", "-vf", "scale=336:188:force_original_aspect_ratio=decrease",
            "-c:v", "mjpeg", "-threads", "1", "-f", "image2pipe", "pipe:1"
        })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        deadline.Token.ThrowIfCancellationRequested();
        process.Start();
        try
        {
            using var output = new MemoryStream();
            await Task.WhenAll(
                process.StandardOutput.BaseStream.CopyToAsync(output, deadline.Token),
                process.StandardError.ReadToEndAsync(deadline.Token),
                process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);

            if (process.ExitCode != 0 || output.Length == 0)
                return null;

            output.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = output;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            Stop(process);
        }
    }

    public async Task PrepareAsync(string path, long length, PreviewIndex index, CancellationToken cancellationToken)
    {
        if (executable is null)
            return;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        double secondsPerFrame = Math.Max(0.75, length / (1000d * (PreviewIndex.MaxFrames - 1)));
        string interval = secondsPerFrame.ToString("0.######", CultureInfo.InvariantCulture);
        string filter = $"select='key*(isnan(prev_selected_t)+gte(t-prev_selected_t,{interval}))'," +
            $"scale={PreviewIndex.Width}:{PreviewIndex.Height}:force_original_aspect_ratio=decrease:reset_sar=1," +
            $"pad={PreviewIndex.Width}:{PreviewIndex.Height}:(ow-iw)/2:(oh-ih)/2,format=bgr24,showinfo";
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "info", "-nostats", "-nostdin", "-threads", "1",
            "-skip_frame", "nokey", "-i", path, "-map", "0:V:0", "-an", "-sn", "-dn",
            "-filter_threads", "1", "-vf", filter, "-fps_mode", "passthrough",
            "-frames:v", PreviewIndex.MaxFrames.ToString(CultureInfo.InvariantCulture),
            "-c:v", "rawvideo", "-threads", "1", "-f", "rawvideo", "pipe:1"
        })
            process.StartInfo.ArgumentList.Add(argument);

        deadline.Token.ThrowIfCancellationRequested();
        if (!process.Start())
            return;

        try
        {
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            var timestamps = Channel.CreateUnbounded<long>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            Task readTimestamps = ReadFrameTimesAsync(process.StandardError, timestamps.Writer, deadline.Token);
            try
            {
                var stream = process.StandardOutput.BaseStream;
                while (true)
                {
                    byte[] pixels = GC.AllocateUninitializedArray<byte>(PreviewIndex.FrameSize);
                    int bytes = await stream.ReadAtLeastAsync(pixels, pixels.Length, false, deadline.Token).ConfigureAwait(false);
                    if (bytes != pixels.Length)
                        break;
                    long frameTime = await timestamps.Reader.ReadAsync(deadline.Token).ConfigureAwait(false);
                    index.Add(frameTime, pixels);
                }
            }
            catch (ChannelClosedException)
            {
            }
            finally
            {
                await readTimestamps.ConfigureAwait(false);
            }
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            Stop(process);
        }
    }

    private static async Task ReadFrameTimesAsync(StreamReader reader, ChannelWriter<long> timestamps, CancellationToken token)
    {
        try
        {
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                Match match = FrameTime.Match(line);
                if (line.StartsWith("[Parsed_showinfo_", StringComparison.Ordinal) && match.Success &&
                    double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out double time) &&
                    double.IsFinite(time) && time <= long.MaxValue / 1000d)
                    timestamps.TryWrite((long)Math.Max(0, Math.Round(time * 1000)));
            }
        }
        finally
        {
            timestamps.TryComplete();
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
    }

    internal static string? FindExecutable()
    {
        string bundledPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(bundledPath))
            return bundledPath;

        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string directory = folder.Trim('"');
            if (!Path.IsPathFullyQualified(directory))
                continue;

            string path = Path.Combine(directory, "ffmpeg.exe");
            if (File.Exists(path))
                return path;
        }

        return null;
    }
}
