using System.IO;
using System.Runtime.InteropServices;

namespace Play;

internal static class VideoFiles
{
    private static readonly string[] Extensions =
    [
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv", ".ts",
        ".m2ts", ".mpg", ".mpeg", ".flv", ".3gp", ".ogv", ".vob", ".mts"
    ];

    public static string OpenFilter { get; } =
        "常见视频|" + string.Join(";", Extensions.Select(extension => "*" + extension)) + "|所有文件|*.*";

    public static (string? Previous, string? Next) FindAdjacent(string path)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            string? folder = Path.GetDirectoryName(fullPath);
            if (folder is null)
                return default;

            string currentName = Path.GetFileName(fullPath);
            string? previous = null;
            string? next = null;
            foreach (string candidate in Directory.EnumerateFiles(folder))
            {
                if (!Extensions.Contains(Path.GetExtension(candidate), StringComparer.OrdinalIgnoreCase))
                    continue;

                string name = Path.GetFileName(candidate);
                int order = CompareNames(name, currentName);
                if (order < 0 && (previous is null || CompareNames(name, Path.GetFileName(previous)) > 0))
                    previous = candidate;
                if (order > 0 &&
                    (next is null || CompareNames(name, Path.GetFileName(next)) < 0))
                    next = candidate;
            }
            return (previous, next);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static int CompareNames(string first, string second)
    {
        int result = StrCmpLogicalW(first, second);
        return result != 0 ? result : StringComparer.OrdinalIgnoreCase.Compare(first, second);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string first, string second);
}
