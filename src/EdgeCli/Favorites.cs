using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EdgeCli;

public sealed class Favorite
{
    public required string Name { get; init; }
    public string? Url { get; init; }

    /// <summary>Slash-separated folder path, e.g. "Favorites bar/Work".</summary>
    public required string Folder { get; init; }

    public DateTimeOffset? DateAdded { get; init; }
    public List<Favorite>? Children { get; init; }

    [JsonIgnore] public bool IsFolder => Url is null;
    [JsonIgnore] public string Path => Folder.Length == 0 ? Name : $"{Folder}/{Name}";
}

/// <summary>Reads a profile's favorites from its "Bookmarks" file (safe while Edge runs).</summary>
public sealed class FavoritesReader(ProfileStore store)
{
    // Edge's top-level folders, in the order the UI shows them. "workspaces_v2" holds the
    // workspace index rather than favorites, so it is read by WorkspaceReader instead.
    private static readonly string[] RootKeys = ["bookmark_bar", "other", "synced"];

    public IReadOnlyList<Favorite> ReadRoots(EdgeProfile profile)
    {
        var path = store.BookmarksPath(profile);
        if (!File.Exists(path))
            return [];

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (JsonNode.Parse(stream)?["roots"] is not JsonObject roots)
            return [];

        return RootKeys
            .Select(key => roots[key] as JsonObject)
            .OfType<JsonObject>()
            .Select(node => ToFavorite(node, ""))
            .ToList();
    }

    /// <summary>Narrows to a folder given as a slash-separated path, e.g. "Favorites bar/Work".</summary>
    public static IReadOnlyList<Favorite> SelectFolder(IReadOnlyList<Favorite> roots, string folderPath)
    {
        var segments = folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyList<Favorite> level = roots;
        Favorite? current = null;

        foreach (var segment in segments)
        {
            current = level.FirstOrDefault(f => f.IsFolder && f.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"Folder '{folderPath}' not found (no '{segment}').");
            level = current.Children ?? [];
        }

        return current is null ? roots : [current];
    }

    public static IEnumerable<Favorite> Flatten(IEnumerable<Favorite> nodes)
    {
        foreach (var node in nodes)
        {
            if (!node.IsFolder)
                yield return node;
            foreach (var child in Flatten(node.Children ?? []))
                yield return child;
        }
    }

    public static IEnumerable<Favorite> Search(IEnumerable<Favorite> nodes, string text) =>
        Flatten(nodes).Where(f =>
            f.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            (f.Url?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));

    private static Favorite ToFavorite(JsonObject node, string folder)
    {
        var name = node["name"]?.GetValue<string>() ?? "";
        var isFolder = node["type"]?.GetValue<string>() == "folder";
        var childFolder = folder.Length == 0 ? name : $"{folder}/{name}";

        return new Favorite
        {
            Name = name,
            Folder = folder,
            Url = isFolder ? null : node["url"]?.GetValue<string>() ?? "",
            DateAdded = ChromeTime.Parse(node["date_added"]?.GetValue<string>()),
            Children = isFolder
                ? (node["children"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Select(child => ToFavorite(child, childFolder))
                    .ToList()
                : null,
        };
    }
}
