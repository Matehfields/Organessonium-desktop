using System.IO;

namespace Organessonium.Services;

internal static class DesktopPaths
{
    internal static StringComparison Comparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static StringComparer Comparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static string DataParent()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Application Support");
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            return xdg != null && Path.IsPathFullyQualified(xdg) ? xdg : Path.Combine(home, ".local", "share");
        }
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrWhiteSpace(roaming) ? Path.Combine(home, ".config") : roaming;
    }

    internal static string? FindTool(string name)
    {
        var executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        if (OperatingSystem.IsMacOS()) candidates = [.. candidates, "/opt/homebrew/bin", "/usr/local/bin"];
        return candidates.Select(path => path.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(path => Path.Combine(path, executable)).FirstOrDefault(File.Exists);
    }
}
