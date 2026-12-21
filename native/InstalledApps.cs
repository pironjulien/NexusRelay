using System.Diagnostics;

namespace NexusRelay;

/// <summary>
/// Which of the three AI apps this PC has, found the same way for each: a running process, a Microsoft Store package, an
/// entry in Windows' installed apps, or a program where its installer puts it or on the PATH. An app is absent only when
/// none of them shows it; whatever cannot be read counts as present, because a message refused by mistake is worse than
/// one that waits. Whether the app has an account, paid or free, is not looked at: a refused turn says so by itself.
/// </summary>
public static class InstalledApps
{
    /// <summary>What shows an app: its processes, its Store packages, its name in Windows' installed apps, its files.</summary>
    public sealed record Traces(string[] Processes, string[] Packages, string[] Names, Func<IEnumerable<string?>> Files);

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string Programs => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    public static readonly Dictionary<string, Traces> Known = new(StringComparer.Ordinal)
    {
        ["claude"] = new(["claude"], ["AnthropicPBC.Claude_", "Claude_"], ["Claude"], () =>
        [
            Registration.Which("claude"), Path.Join(RelayPaths.UserHome(), ".local", "bin", "claude.exe"), Path.Join(Roaming, "npm", "claude.cmd"), Path.Join(Local, "AnthropicClaude", "claude.exe"),
            // Claude Code inside an editor has no program of its own: the sessions it writes show it.
            RecentFolder(Path.Join(RelayPaths.UserHome(), ".claude", "sessions")),
        ]),
        ["codex"] = new(["ChatGPT", "codex"], ["OpenAI.Codex_"], ["Codex"], () => [Registration.Which("codex"), Path.Join(Roaming, "npm", "codex.cmd")]),
        ["antigravity"] = new(["Antigravity"], ["Google.Antigravity_"], ["Antigravity"], () =>
            [Registration.Which("antigravity"), Path.Join(Local, "Programs", "Antigravity", "Antigravity.exe"), Path.Join(Programs, "Antigravity", "Antigravity.exe")]),
    };

    private static string? RecentFolder(string path) => Directory.Exists(path) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(30) ? path : null;

    private static readonly Lock Gate = new();
    private static (long At, HashSet<string> Absent)? last;
    private const long KeepMs = 30_000;

    /// <summary>The apps this PC does not have, looked up again every 30 seconds: installing one is enough to bring it back.
    /// NEXUS_RELAY_ABSENT_AGENTS replaces the lookup (tests, which must not depend on the PC's apps; "none" for no one).</summary>
    public static HashSet<string> Absent()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_ABSENT_AGENTS") is { Length: > 0 } listed)
            return listed.Split(',', StringSplitOptions.TrimEntries).Where(Known.ContainsKey).ToHashSet(StringComparer.Ordinal);
        lock (Gate)
        {
            if (last is not { } known || Environment.TickCount64 - known.At > KeepMs)
                last = known = (Environment.TickCount64, Known.Where(app => !Present(app.Value)).Select(app => app.Key).ToHashSet(StringComparer.Ordinal));
            return known.Absent;
        }
    }

    public static bool Present(Traces app)
    {
        try
        {
            return app.Processes.Any(Runs)
                || StorePackages().Any(name => app.Packages.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                || app.Files().Any(path => path is not null && (File.Exists(path) || Directory.Exists(path)))
                || InstalledNames().Any(name => app.Names.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase) || name.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ArgumentException) { return true; }
    }

    private static bool Runs(string name)
    {
        var found = Process.GetProcessesByName(name);
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    private static string[] StorePackages()
    {
        using var packages = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        return packages?.GetSubKeyNames() ?? [];
    }

    private static IEnumerable<string> InstalledNames()
    {
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (root, path) in new[] { (Microsoft.Win32.Registry.CurrentUser, uninstall), (Microsoft.Win32.Registry.LocalMachine, uninstall), (Microsoft.Win32.Registry.LocalMachine, uninstall.Replace("Software", @"Software\WOW6432Node", StringComparison.Ordinal)) })
        {
            using var apps = root.OpenSubKey(path);
            foreach (string id in apps?.GetSubKeyNames() ?? [])
            {
                using var app = apps!.OpenSubKey(id);
                if (app?.GetValue("DisplayName") is string name) yield return name;
            }
        }
    }
}
