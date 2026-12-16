using System.Text.Json.Nodes;

namespace EdgeCli;

public sealed record Workspace(string Name, string Id, DateTimeOffset? DateAdded, DateTimeOffset? LastUsed, string Profile);

/// <summary>
/// Edge Workspaces live in OneDrive. Locally, Edge only keeps an index of them as folders under
/// the "workspaces_v2" root of the profile's Bookmarks file; the folder GUID is the workspace id.
/// </summary>
public sealed class WorkspaceReader(ProfileStore store)
{
    public const string BookmarksRootKey = "workspaces_v2";

    public IReadOnlyList<Workspace> Read(EdgeProfile profile)
    {
        var path = store.BookmarksPath(profile);
        if (!File.Exists(path))
            return [];

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (JsonNode.Parse(stream)?["roots"]?[BookmarksRootKey]?["children"] is not JsonArray children)
            return [];

        return children
            .OfType<JsonObject>()
            .Where(node => node["guid"] is not null)
            .Select(node => new Workspace(
                node["name"]?.GetValue<string>() ?? "",
                node["guid"]!.GetValue<string>(),
                ChromeTime.Parse(node["date_added"]?.GetValue<string>()),
                ChromeTime.Parse(node["date_last_used"]?.GetValue<string>()),
                profile.Name))
            .OrderByDescending(w => w.LastUsed ?? w.DateAdded)
            .ToList();
    }

    /// <summary>Finds a workspace by name or id.</summary>
    public Workspace Resolve(EdgeProfile profile, string nameOrId)
    {
        var workspaces = Read(profile);
        var byId = workspaces.FirstOrDefault(w => w.Id.Equals(nameOrId, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
            return byId;

        var byName = workspaces.Where(w => w.Name.Equals(nameOrId, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count switch
        {
            1 => byName[0],
            0 => throw new CliException($"No workspace named '{nameOrId}' in profile '{profile.Name}'. Run 'workspace list' to see them."),
            _ => throw new CliException($"Several workspaces are named '{nameOrId}'. Use the workspace id instead."),
        };
    }
}

public static class ChromeTime
{
    /// <summary>Chromium stores times as microseconds since 1601-01-01 UTC.</summary>
    public static DateTimeOffset? Parse(string? value) =>
        long.TryParse(value, out var micros) && micros > 0
            ? new DateTimeOffset(DateTime.FromFileTimeUtc(micros * 10))
            : null;
}
