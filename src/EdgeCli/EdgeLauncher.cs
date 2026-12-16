using System.Diagnostics;

namespace EdgeCli;

public sealed record AppWindowOptions(int? Width, int? Height, int? X, int? Y);

/// <summary>Starts msedge.exe with a profile, either as a normal browser window or as a standalone app window.</summary>
public sealed class EdgeLauncher(EdgeEnvironment env)
{
    public void OpenUrl(EdgeProfile profile, IEnumerable<string> urls, bool newWindow, bool inPrivate)
    {
        var args = BaseArguments(profile);
        if (newWindow) args.Add("--new-window");
        if (inPrivate) args.Add("--inprivate");
        args.AddRange(urls);
        Start(args);
    }

    /// <summary>Opens a workspace the same way Edge's taskbar jump list does.</summary>
    public void OpenWorkspace(EdgeProfile profile, Workspace workspace)
    {
        var args = BaseArguments(profile);
        args.Add($"--launch-workspace={workspace.Id}");
        Start(args);
    }

    public void OpenApp(EdgeProfile profile, string url, AppWindowOptions window) =>
        Start(AppArguments(profile, url, window));

    public List<string> AppArguments(EdgeProfile profile, string url, AppWindowOptions window)
    {
        var args = BaseArguments(profile);
        args.Add($"--app={NormalizeUrl(url)}");
        if (window.Width is { } w && window.Height is { } h) args.Add($"--window-size={w},{h}");
        if (window.X is { } x && window.Y is { } y) args.Add($"--window-position={x},{y}");
        return args;
    }

    /// <summary>Creates a Windows .lnk that launches the site as an app window with the given profile.</summary>
    public string CreateAppShortcut(EdgeProfile profile, string url, AppWindowOptions window, string name, string? folder)
    {
        folder ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Directory.CreateDirectory(folder);

        var invalid = Path.GetInvalidFileNameChars();
        var fileName = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()) + ".lnk";
        var shortcutPath = Path.Combine(folder, fileName);

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new CliException("WScript.Shell is not available; cannot create shortcuts.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = env.ExecutablePath;
        shortcut.Arguments = string.Join(' ', AppArguments(profile, url, window).Select(QuoteArgument));
        shortcut.WorkingDirectory = Path.GetDirectoryName(env.ExecutablePath);
        shortcut.IconLocation = $"{env.ExecutablePath},0";
        shortcut.Description = $"{name} ({profile.Name})";
        shortcut.Save();

        return shortcutPath;
    }

    private List<string> BaseArguments(EdgeProfile profile)
    {
        var args = new List<string>();
        if (env.IsCustomUserDataDir)
            args.Add($"--user-data-dir={env.UserDataDir}");
        args.Add($"--profile-directory={profile.Directory}");
        return args;
    }

    private void Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(env.ExecutablePath) { UseShellExecute = false };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        Process.Start(psi);
    }

    /// <summary>Adds https:// when no scheme is given, so "outlook.office.com" works.</summary>
    public static string NormalizeUrl(string url)
    {
        string[] schemeless = ["about:", "edge:", "file:", "data:", "mailto:"];
        if (url.Contains("://") || schemeless.Any(s => url.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            return url;
        return File.Exists(url) ? new Uri(Path.GetFullPath(url)).AbsoluteUri : "https://" + url;
    }

    private static string QuoteArgument(string arg) =>
        arg.Contains(' ') || arg.Contains('"') ? "\"" + arg.Replace("\"", "\\\"") + "\"" : arg;
}
