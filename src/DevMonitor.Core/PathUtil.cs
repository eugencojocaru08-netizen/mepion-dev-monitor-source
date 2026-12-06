using System.Runtime.InteropServices;

namespace DevMonitor.Core;

internal static class PathUtil
{
    /// <summary>Full path with platform separators and no trailing separator (git prints forward slashes on Windows).</summary>
    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    /// <summary>
    /// True when both paths name the same directory. On Windows the comparison is case-insensitive and
    /// 8.3 short names (e.g. OFFICE~1) are expanded first.
    /// </summary>
    public static bool SameDirectory(string a, string b)
    {
        var left = Canonical(a);
        var right = Canonical(b);
        return OperatingSystem.IsWindows()
            ? string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            : string.Equals(left, right, StringComparison.Ordinal);
    }

    private static string Canonical(string path)
    {
        var normalized = Normalize(path);
        return OperatingSystem.IsWindows() ? Normalize(ToLongPath(normalized)) : normalized;
    }

    private static string ToLongPath(string path)
    {
        var buffer = new char[1024];
        var length = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint bufferLength);
}
