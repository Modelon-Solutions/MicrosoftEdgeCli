using System.Diagnostics;
using Microsoft.Win32;

namespace EdgeCli;

/// <summary>
/// Locates the Edge executable and user data directory, and detects whether Edge is running.
/// </summary>
public sealed class EdgeEnvironment
{
    public string UserDataDir { get; }
    public string ExecutablePath { get; }

    /// <summary>True when a non-default user data dir was supplied and must be forwarded to msedge.exe.</summary>
    public bool IsCustomUserDataDir { get; }

    public EdgeEnvironment(string? userDataDir, string? edgePath)
    {
        UserDataDir = Path.GetFullPath(userDataDir ?? DefaultUserDataDir).TrimEnd('\\');
        IsCustomUserDataDir = !string.Equals(UserDataDir, DefaultUserDataDir, StringComparison.OrdinalIgnoreCase);
        ExecutablePath = edgePath ?? FindEdgeExecutable();
    }

    private static readonly string DefaultUserDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Edge", "User Data");

    public string LocalStatePath => Path.Combine(UserDataDir, "Local State");

    private static string FindEdgeExecutable()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe");
            if (key?.GetValue(null) is string path && File.Exists(path))
                return path;
        }

        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        }.Select(root => Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"));

        return candidates.FirstOrDefault(File.Exists)
            ?? throw new CliException("Could not locate msedge.exe. Use --edge-path to specify it.");
    }

    /// <summary>
    /// Edge holds an exclusive lock on "lockfile" in the user data dir while it runs
    /// (including background / startup-boost mode).
    /// </summary>
    public bool IsEdgeRunning()
    {
        var lockFile = Path.Combine(UserDataDir, "lockfile");
        if (!File.Exists(lockFile))
            return false;

        try
        {
            using var _ = File.Open(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Throws unless Edge is closed. Edge rewrites "Local State" on exit, so profile changes
    /// made while it runs would be lost.
    /// </summary>
    public void EnsureEdgeClosed(bool closeEdge)
    {
        if (!IsEdgeRunning())
            return;

        if (!closeEdge)
            throw new CliException(
                "Microsoft Edge is running (possibly in the background). Close it first, or pass --close-edge.");

        Console.Error.WriteLine("Closing Microsoft Edge...");
        foreach (var process in EdgeProcessesForUserDataDir())
        {
            try { process.CloseMainWindow(); } catch (InvalidOperationException) { }
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (IsEdgeRunning() && DateTime.UtcNow < deadline)
            Thread.Sleep(250);

        foreach (var process in EdgeProcessesForUserDataDir())
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (IsEdgeRunning() && DateTime.UtcNow < deadline)
            Thread.Sleep(250);

        if (IsEdgeRunning())
            throw new CliException("Microsoft Edge could not be closed.");
    }

    /// <summary>
    /// Only the msedge.exe processes that use this user data dir, so closing a test or
    /// secondary data dir never touches the user's main browser (and vice versa).
    /// </summary>
    private List<Process> EdgeProcessesForUserDataDir()
    {
        var result = new List<Process>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedge.exe'");

        foreach (var item in searcher.Get())
        {
            var commandLine = item["CommandLine"] as string ?? "";
            if (!string.Equals(UserDataDirFromCommandLine(commandLine), UserDataDir, StringComparison.OrdinalIgnoreCase))
                continue;

            try { result.Add(Process.GetProcessById(Convert.ToInt32(item["ProcessId"]))); }
            catch (ArgumentException) { } // already exited
        }
        return result;
    }

    private string UserDataDirFromCommandLine(string commandLine)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            commandLine, "--user-data-dir=(?:\"(?<dir>[^\"]+)\"|(?<dir>\\S+))", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success)
            return DefaultUserDataDir;

        try { return Path.GetFullPath(match.Groups["dir"].Value.TrimEnd('\\')); }
        catch (ArgumentException) { return match.Groups["dir"].Value; }
    }
}

public sealed class CliException(string message) : Exception(message);
