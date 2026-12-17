using System.CommandLine;
using System.Text.Json;
using EdgeCli;

var userDataDirOption = new Option<string?>("--user-data-dir")
{
    Description = "Edge user data directory (default: %LOCALAPPDATA%\\Microsoft\\Edge\\User Data).",
    Recursive = true,
};
var edgePathOption = new Option<string?>("--edge-path")
{
    Description = "Path to msedge.exe (default: auto-detected).",
    Recursive = true,
};
var closeEdgeOption = new Option<bool>("--close-edge")
{
    Description = "Close running Edge processes first (profile changes require Edge to be closed).",
};

var acceptWarningOption = new Option<bool>("--accept-warning", "--acceptWarning")
{
    Description = "Accept the warning about modifying Edge's files directly without being asked.",
};

var root = new RootCommand("Manage Microsoft Edge profiles and launch sites from the command line.");
root.Options.Add(userDataDirOption);
root.Options.Add(edgePathOption);
// Running with no command shows help and succeeds (winget's post-install validation runs the bare command).
root.SetAction(r => new System.CommandLine.Help.HelpAction().Invoke(r));

EdgeEnvironment Env(ParseResult r) => new(r.GetValue(userDataDirOption), r.GetValue(edgePathOption));

// ---- profile management -------------------------------------------------------------------

var profileCommand = new Command("profile", "List, create, delete, import and export profiles.");
root.Subcommands.Add(profileCommand);

var listFormat = new FormatOptions();
var listCommand = new Command("list", "List Edge profiles.");
listFormat.AddTo(listCommand);
listCommand.Aliases.Add("ls");
listCommand.SetAction(r => Run(() =>
{
    var profiles = new ProfileStore(Env(r)).List();
    Output.Write(profiles, listFormat.Get(r),
        new Column<EdgeProfile>("Directory", p => p.Directory),
        new Column<EdgeProfile>("Name", p => p.Name),
        new Column<EdgeProfile>("Email", p => p.Account?.Email),
        new Column<EdgeProfile>("AccountType", p => p.Account?.Type),
        new Column<EdgeProfile>("Sync", p => p.Account?.SyncEnabled switch { true => "on", false => "off", null => null }));
}));
profileCommand.Subcommands.Add(listCommand);

var createNameArgument = new Argument<string>("name") { Description = "Display name of the new profile." };
var createCommand = new Command("create", "Create a new profile.") { createNameArgument, closeEdgeOption, acceptWarningOption };
createCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var store = new ProfileStore(env);
    var name = r.GetValue(createNameArgument)!;
    if (store.FindByName(name) is { } existing)
        throw new CliException($"A profile named '{name}' already exists ({existing.Directory}).");

    if (!ConfirmDirectEdit(r.GetValue(acceptWarningOption)))
        return;
    env.EnsureEdgeClosed(r.GetValue(closeEdgeOption));
    var profile = store.Create(name);
    Console.WriteLine($"Created profile '{profile.Name}' in '{profile.Directory}'.");
}));
profileCommand.Subcommands.Add(createCommand);

var deleteProfileArgument = new Argument<string>("profile") { Description = "Profile name or directory." };
var yesOption = new Option<bool>("--yes", "-y") { Description = "Do not ask for confirmation." };
var deleteCommand = new Command("delete", "Delete a profile and all its data.") { deleteProfileArgument, yesOption, closeEdgeOption, acceptWarningOption };
deleteCommand.Aliases.Add("rm");
deleteCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var store = new ProfileStore(env);
    var profile = store.Resolve(r.GetValue(deleteProfileArgument)!);

    if (!ConfirmDirectEdit(r.GetValue(acceptWarningOption)))
        return;
    if (!r.GetValue(yesOption))
    {
        Console.Write($"Delete profile '{profile.Name}' ({profile.Directory}) and all of its data? [y/N] ");
        if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Cancelled.");
            return;
        }
    }

    env.EnsureEdgeClosed(r.GetValue(closeEdgeOption));
    store.Delete(profile);
    Console.WriteLine($"Deleted profile '{profile.Name}' ({profile.Directory}).");
}));
profileCommand.Subcommands.Add(deleteCommand);

var exportOutputOption = new Option<string?>("--output", "-o") { Description = "File to write (default: stdout)." };
var exportProfilesOption = new Option<string[]>("--profile", "-p")
{
    Description = "Profile(s) to export, by name or directory (default: all).",
    AllowMultipleArgumentsPerToken = true,
};
var includeBookmarksOption = new Option<bool>("--include-bookmarks")
{
    Description = "Include favorites for every profile (by default only for profiles that are not syncing).",
};
var noBookmarksOption = new Option<bool>("--no-bookmarks") { Description = "Do not include any favorites." };
var exportCommand = new Command("export", "Export profiles to JSON. Favorites are included for profiles that are not syncing.")
{
    exportOutputOption, exportProfilesOption, includeBookmarksOption, noBookmarksOption,
};
exportCommand.SetAction(r => Run(() =>
{
    var store = new ProfileStore(Env(r));
    var selected = r.GetValue(exportProfilesOption) is { Length: > 0 } names
        ? names.Select(store.Resolve).DistinctBy(p => p.Directory).ToList()
        : store.List();

    var bookmarks = (r.GetValue(includeBookmarksOption), r.GetValue(noBookmarksOption)) switch
    {
        (true, true) => throw new CliException("Use either --include-bookmarks or --no-bookmarks, not both."),
        (true, false) => BookmarkExport.All,
        (false, true) => BookmarkExport.None,
        _ => BookmarkExport.Unsynced,
    };

    var file = new ProfileTransfer(store).Export(selected, bookmarks);
    var json = JsonSerializer.Serialize(file, ProfileTransfer.JsonOptions);

    if (r.GetValue(exportOutputOption) is { } output)
    {
        File.WriteAllText(output, json);
        Console.Error.WriteLine($"Exported {file.Profiles.Count} profile(s) to '{Path.GetFullPath(output)}'.");
        foreach (var (profile, entry) in selected.Zip(file.Profiles))
        {
            var favorites = entry.Bookmarks is not null
                ? $"favorites included{(ProfileTransfer.IsSynced(profile) ? "" : " (not synced)")}"
                : ProfileTransfer.IsSynced(profile) ? "favorites left to sync" : "no favorites";
            Console.Error.WriteLine($"  {profile.Name} [{profile.Directory}]: {favorites}");
        }
    }
    else
    {
        Console.WriteLine(json);
    }
}));
profileCommand.Subcommands.Add(exportCommand);

var importFileArgument = new Argument<string>("file") { Description = "JSON file produced by 'profile export'." };
var importCommand = new Command("import", "Create profiles from a JSON export (existing names are skipped).") { importFileArgument, closeEdgeOption, acceptWarningOption };
importCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var path = r.GetValue(importFileArgument)!;
    if (!File.Exists(path))
        throw new CliException($"File not found: '{path}'.");

    var file = JsonSerializer.Deserialize<ProfileExportFile>(File.ReadAllText(path), ProfileTransfer.JsonOptions)
        ?? throw new CliException("The import file is empty.");

    if (!ConfirmDirectEdit(r.GetValue(acceptWarningOption)))
        return;
    env.EnsureEdgeClosed(r.GetValue(closeEdgeOption));
    foreach (var result in new ProfileTransfer(new ProfileStore(env)).Import(file))
    {
        Console.WriteLine($"{result.Name}: {result.Status}{(result.Directory is null ? "" : $" [{result.Directory}]")}");
        if (result.SignInAs is not null)
            Console.WriteLine($"  sign in to this profile in Edge as {result.SignInAs} to restore the account" +
                (result.Workspaces > 0 ? $" and its {result.Workspaces} workspace(s)" : ""));
    }
}));
profileCommand.Subcommands.Add(importCommand);

// ---- launching ----------------------------------------------------------------------------

Option<string?> ProfileOption() => new("--profile", "-p")
{
    Description = "Profile name or directory (default: Default).",
};
Option<string?> AccountOption() => new("--account", "-a")
{
    Description = "Use the profile signed in with this account email.",
};

EdgeProfile ResolveTarget(ParseResult r, ProfileStore store, Option<string?> profileOption, Option<string?> accountOption)
{
    var profile = r.GetValue(profileOption);
    var account = r.GetValue(accountOption);
    if (profile is not null && account is not null)
        throw new CliException("Use either --profile or --account, not both.");

    return account is not null ? store.ResolveByAccount(account) : store.Resolve(profile ?? "Default");
}

var openProfileOption = ProfileOption();
var openAccountOption = AccountOption();
var openUrlsArgument = new Argument<string[]>("urls") { Description = "URL(s) to open.", Arity = ArgumentArity.ZeroOrMore };
var newWindowOption = new Option<bool>("--new-window", "-n") { Description = "Open in a new window." };
var inPrivateOption = new Option<bool>("--inprivate") { Description = "Open an InPrivate window." };
var openCommand = new Command("open", "Open URL(s) in Edge with a given profile.") { openUrlsArgument, openProfileOption, openAccountOption, newWindowOption, inPrivateOption };
openCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var profile = ResolveTarget(r, new ProfileStore(env), openProfileOption, openAccountOption);
    var urls = (r.GetValue(openUrlsArgument) ?? []).Select(EdgeLauncher.NormalizeUrl).ToList();
    new EdgeLauncher(env).OpenUrl(profile, urls, r.GetValue(newWindowOption), r.GetValue(inPrivateOption));
    Console.WriteLine($"Opened {(urls.Count == 0 ? "Edge" : string.Join(", ", urls))} with profile '{profile.Name}'.");
}));
root.Subcommands.Add(openCommand);

var appProfileOption = ProfileOption();
var appAccountOption = AccountOption();
var appUrlArgument = new Argument<string>("url") { Description = "Site to open as an app." };
var widthOption = new Option<int?>("--width") { Description = "Window width in pixels." };
var heightOption = new Option<int?>("--height") { Description = "Window height in pixels." };
var xOption = new Option<int?>("--x") { Description = "Window left position." };
var yOption = new Option<int?>("--y") { Description = "Window top position." };
var shortcutOption = new Option<bool>("--shortcut") { Description = "Create a shortcut instead of launching now." };
var shortcutNameOption = new Option<string?>("--name") { Description = "Shortcut name (default: the site's host name)." };
var shortcutFolderOption = new Option<string?>("--folder") { Description = "Folder for the shortcut (default: Desktop)." };
var appCommand = new Command("app", "Open a website in its own app window (no tabs or address bar).")
{
    appUrlArgument, appProfileOption, appAccountOption, widthOption, heightOption, xOption, yOption,
    shortcutOption, shortcutNameOption, shortcutFolderOption,
};
appCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var profile = ResolveTarget(r, new ProfileStore(env), appProfileOption, appAccountOption);
    var url = EdgeLauncher.NormalizeUrl(r.GetValue(appUrlArgument)!);
    var window = new AppWindowOptions(r.GetValue(widthOption), r.GetValue(heightOption), r.GetValue(xOption), r.GetValue(yOption));
    var launcher = new EdgeLauncher(env);

    if (r.GetValue(shortcutOption))
    {
        var name = r.GetValue(shortcutNameOption) ?? new Uri(url).Host;
        var path = launcher.CreateAppShortcut(profile, url, window, name, r.GetValue(shortcutFolderOption));
        Console.WriteLine($"Created shortcut '{path}'.");
        return;
    }

    launcher.OpenApp(profile, url, window);
    Console.WriteLine($"Opened {url} as an app with profile '{profile.Name}'.");
}));
root.Subcommands.Add(appCommand);

// ---- favorites ----------------------------------------------------------------------------

var favoritesCommand = new Command("favorites", "Read a profile's favorites (bookmarks).");
favoritesCommand.Aliases.Add("fav");
root.Subcommands.Add(favoritesCommand);

var favProfileOption = ProfileOption();
var favAccountOption = AccountOption();
var favFolderOption = new Option<string?>("--folder", "-f") { Description = "Only this folder, e.g. \"Favorites bar/Work\"." };
var favSearchOption = new Option<string?>("--search", "-s") { Description = "Only favorites whose name or URL contains this text." };
var favFlatOption = new Option<bool>("--flat") { Description = "List favorites with their folder path instead of as a tree." };
var favFormat = new FormatOptions();
var favListCommand = new Command("list", "List favorites (CSV/TSV are always flat; JSON keeps the tree unless --flat or --search).")
{
    favProfileOption, favAccountOption, favFolderOption, favSearchOption, favFlatOption,
};
favFormat.AddTo(favListCommand);
favListCommand.Aliases.Add("ls");
favListCommand.SetAction(r => Run(() =>
{
    var store = new ProfileStore(Env(r));
    var profile = ResolveTarget(r, store, favProfileOption, favAccountOption);
    var format = favFormat.Get(r);

    IReadOnlyList<Favorite> nodes = new FavoritesReader(store).ReadRoots(profile);
    if (r.GetValue(favFolderOption) is { } folder)
        nodes = FavoritesReader.SelectFolder(nodes, folder);

    var search = r.GetValue(favSearchOption);
    var flat = r.GetValue(favFlatOption) || search is not null || format is OutputFormat.Csv or OutputFormat.Tsv;

    if (format == OutputFormat.Json && !flat)
    {
        Console.WriteLine(JsonSerializer.Serialize(nodes, ProfileTransfer.JsonOptions));
        return;
    }

    if (flat)
    {
        var items = (search is null ? FavoritesReader.Flatten(nodes) : FavoritesReader.Search(nodes, search)).ToList();
        Output.Write(items, format,
            new Column<Favorite>("Folder", f => f.Folder),
            new Column<Favorite>("Name", f => f.Name),
            new Column<Favorite>("Url", f => f.Url),
            new Column<Favorite>("DateAdded", f => format == OutputFormat.Table ? Output.Date(f.DateAdded) : f.DateAdded?.ToString("o")));
        if (items.Count == 0)
            Console.Error.WriteLine("No favorites found.");
        return;
    }

    void PrintTree(IEnumerable<Favorite> level, int depth)
    {
        foreach (var node in level)
        {
            var indent = new string(' ', depth * 2);
            Console.WriteLine(node.IsFolder ? $"{indent}{node.Name}/" : $"{indent}{node.Name}  {node.Url}");
            PrintTree(node.Children ?? [], depth + 1);
        }
    }
    PrintTree(nodes, 0);
}));
favoritesCommand.Subcommands.Add(favListCommand);

// ---- workspaces ---------------------------------------------------------------------------

var workspaceCommand = new Command("workspace", "List and open Edge Workspaces (stored in OneDrive; requires a signed-in profile).");
workspaceCommand.Aliases.Add("ws");
root.Subcommands.Add(workspaceCommand);

var wsListProfileOption = ProfileOption();
var wsListAccountOption = AccountOption();
var wsAllOption = new Option<bool>("--all") { Description = "List workspaces of every profile." };
var wsFormat = new FormatOptions();
var wsListCommand = new Command("list", "List workspaces, most recently used first.") { wsListProfileOption, wsListAccountOption, wsAllOption };
wsFormat.AddTo(wsListCommand);
wsListCommand.Aliases.Add("ls");
wsListCommand.SetAction(r => Run(() =>
{
    var store = new ProfileStore(Env(r));
    var reader = new WorkspaceReader(store);
    var format = wsFormat.Get(r);

    var all = r.GetValue(wsAllOption);
    if (all && (r.GetValue(wsListProfileOption) is not null || r.GetValue(wsListAccountOption) is not null))
        throw new CliException("Use --all on its own, without --profile or --account.");

    var profiles = all ? store.List() : [ResolveTarget(r, store, wsListProfileOption, wsListAccountOption)];
    var workspaces = profiles.SelectMany(reader.Read).ToList();

    var columns = new List<Column<Workspace>>
    {
        new("Name", w => w.Name),
        new("LastUsed", w => format == OutputFormat.Table ? Output.Date(w.LastUsed) : w.LastUsed?.ToString("o")),
        new("Id", w => w.Id),
    };
    if (all)
        columns.Insert(0, new("Profile", w => w.Profile));

    Output.Write(workspaces, format, [.. columns]);
    if (workspaces.Count == 0)
        Console.Error.WriteLine("No workspaces found.");
}));
workspaceCommand.Subcommands.Add(wsListCommand);

var wsOpenProfileOption = ProfileOption();
var wsOpenAccountOption = AccountOption();
var wsNameArgument = new Argument<string>("workspace") { Description = "Workspace name or id." };
var wsOpenCommand = new Command("open", "Open a workspace.") { wsNameArgument, wsOpenProfileOption, wsOpenAccountOption };
wsOpenCommand.SetAction(r => Run(() =>
{
    var env = Env(r);
    var store = new ProfileStore(env);
    var profile = ResolveTarget(r, store, wsOpenProfileOption, wsOpenAccountOption);
    var workspace = new WorkspaceReader(store).Resolve(profile, r.GetValue(wsNameArgument)!);
    new EdgeLauncher(env).OpenWorkspace(profile, workspace);
    Console.WriteLine($"Opened workspace '{workspace.Name}' with profile '{profile.Name}'.");
}));
workspaceCommand.Subcommands.Add(wsOpenCommand);

return root.Parse(args).Invoke();

// Written to stderr so it never mixes with command output. Asks to continue unless --accept-warning was given.
static bool ConfirmDirectEdit(bool accepted)
{
    Console.Error.WriteLine(
        "warning: this command modifies Edge's files directly. This is not documented or supported by Microsoft " +
        "and may cause unwanted results (e.g. lost or corrupted profiles). Use at your own risk: edgecli is not " +
        "responsible for any resulting damage or data loss.");
    if (accepted)
        return true;

    Console.Error.Write("Continue? [y/N] ");
    if (string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
        return true;

    Console.WriteLine("Cancelled.");
    return false;
}

static int Run(Action action)
{
    try
    {
        action();
        return 0;
    }
    catch (CliException ex)
    {
        Console.Error.WriteLine($"error: {ex.Message}");
        return 1;
    }
}
