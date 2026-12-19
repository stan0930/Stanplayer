using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;

namespace Play;

internal sealed class FrameExtractor
{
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
