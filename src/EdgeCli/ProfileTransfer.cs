using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EdgeCli;

public sealed class ProfileExportFile
{
    public int Version { get; set; } = 1;
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
    public List<ProfileExportEntry> Profiles { get; set; } = [];
}

public sealed class ProfileExportEntry
{
    public required string Name { get; set; }
    public string? Directory { get; set; }
    public string? AvatarIcon { get; set; }

    /// <summary>Signed-in account, for reference. Import cannot sign in, so it only reports it.</summary>
    public EdgeAccount? Account { get; set; }

    /// <summary>Workspaces the profile had, for reference. They live in OneDrive and return when the account signs in.</summary>
    public List<WorkspaceExportEntry>? Workspaces { get; set; }

    /// <summary>The "roots" object of the profile's Bookmarks file, when exported with --include-bookmarks.</summary>
    public JsonNode? Bookmarks { get; set; }
}

public enum BookmarkExport
{
    /// <summary>Only for profiles that are not syncing, since sync won't bring their favorites back.</summary>
    Unsynced,
    All,
    None,
}

public sealed record WorkspaceExportEntry(string Name, string Id);

public sealed record ImportResult(string Name, string Status, string? Directory, string? SignInAs = null, int Workspaces = 0);

/// <summary>Exports profile definitions (and optionally bookmarks) to JSON, and recreates them from it.</summary>
public sealed class ProfileTransfer(ProfileStore store)
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Keep quotes and accented names readable; output goes to files and terminals, never HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public ProfileExportFile Export(IEnumerable<EdgeProfile> profiles, BookmarkExport bookmarks)
    {
        var file = new ProfileExportFile();
        foreach (var profile in profiles)
        {
            var include = bookmarks switch
            {
                BookmarkExport.All => true,
                BookmarkExport.Unsynced => !IsSynced(profile),
                _ => false,
            };

            file.Profiles.Add(new ProfileExportEntry
            {
                Name = profile.Name,
                Directory = profile.Directory,
                AvatarIcon = profile.AvatarIcon,
                Account = profile.Account,
                Workspaces = new WorkspaceReader(store).Read(profile) is { Count: > 0 } workspaces
                    ? workspaces.Select(w => new WorkspaceExportEntry(w.Name, w.Id)).ToList()
                    : null,
                Bookmarks = include ? ReadBookmarkRoots(profile) : null,
            });
        }
        return file;
    }

    public static bool IsSynced(EdgeProfile profile) => profile.Account?.SyncEnabled == true;

    /// <summary>Creates every profile in the file whose name does not already exist.</summary>
    public IReadOnlyList<ImportResult> Import(ProfileExportFile file)
    {
        var results = new List<ImportResult>();
        foreach (var entry in file.Profiles)
        {
            var existing = store.FindByName(entry.Name);
            if (existing is not null)
            {
                results.Add(new ImportResult(entry.Name, "skipped (already exists)", existing.Directory));
                continue;
            }

            var created = store.Create(entry.Name, entry.AvatarIcon);
            if (entry.Bookmarks is JsonObject roots)
                WriteBookmarkRoots(created, roots);

            results.Add(new ImportResult(
                entry.Name,
                entry.Bookmarks is null ? "created" : "created with bookmarks",
                created.Directory,
                entry.Account?.Email,
                entry.Workspaces?.Count ?? 0));
        }
        return results;
    }

    private JsonNode? ReadBookmarkRoots(EdgeProfile profile)
    {
        var path = store.BookmarksPath(profile);
        if (!File.Exists(path))
            return null;

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (JsonNode.Parse(stream)?["roots"]?.DeepClone() is not JsonObject roots)
            return null;

        // The workspace index belongs to the account's OneDrive, not to the favorites.
        roots.Remove(WorkspaceReader.BookmarksRootKey);
        return roots;
    }

    private void WriteBookmarkRoots(EdgeProfile profile, JsonObject roots)
    {
        // No checksum: Edge recomputes it and accepts a file without one.
        var cleanRoots = roots.DeepClone().AsObject();
        cleanRoots.Remove(WorkspaceReader.BookmarksRootKey); // older exports included it
        var bookmarks = new JsonObject
        {
            ["roots"] = cleanRoots,
            ["version"] = 1,
        };
        File.WriteAllText(store.BookmarksPath(profile), bookmarks.ToJsonString(JsonOptions));
    }
}
