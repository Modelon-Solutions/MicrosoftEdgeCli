using System.Text.Json;
using System.Text.Json.Nodes;

namespace EdgeCli;

public sealed record EdgeProfile(string Directory, string Name, string? UserName, string? AvatarIcon, string Path, EdgeAccount? Account)
{
    public bool IsDefault => Directory.Equals("Default", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The account a profile is signed in with, as recorded in Local State. Contains no credentials.</summary>
public sealed record EdgeAccount(
    string Email,
    string? DisplayName,
    string? FirstName,
    string? LastName,
    string Type,
    string? TenantId,
    string? HostedDomain,
    bool? SyncEnabled,
    bool? IsManaged);

/// <summary>
/// Reads and writes the profile registry kept in Edge's "Local State" file (profile.info_cache).
/// Unknown fields are preserved by working on a JsonNode tree.
/// </summary>
public sealed class ProfileStore(EdgeEnvironment env)
{
    private const string DefaultAvatar = "chrome://theme/IDR_PROFILE_AVATAR_0";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = false };

    public IReadOnlyList<EdgeProfile> List()
    {
        var state = LoadLocalState();
        var cache = InfoCache(state);
        var order = ProfilesOrder(state);

        return cache
            .Select(kv => ToProfile(kv.Key, kv.Value!.AsObject()))
            .OrderBy(p => order.IndexOf(p.Directory) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(p => p.Directory, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Finds a profile by directory name ("Profile 1") or display name ("Work").</summary>
    public EdgeProfile Resolve(string nameOrDirectory)
    {
        var profiles = List();
        var byDir = profiles.FirstOrDefault(p => p.Directory.Equals(nameOrDirectory, StringComparison.OrdinalIgnoreCase));
        if (byDir is not null)
            return byDir;

        var byName = profiles.Where(p => p.Name.Equals(nameOrDirectory, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count switch
        {
            1 => byName[0],
            0 => throw new CliException($"No profile named '{nameOrDirectory}'. Run 'list' to see available profiles."),
            _ => throw new CliException(
                $"Several profiles are named '{nameOrDirectory}' ({string.Join(", ", byName.Select(p => p.Directory))}). Use the directory name instead."),
        };
    }

    /// <summary>Finds the profile signed in with the given account email.</summary>
    public EdgeProfile ResolveByAccount(string email)
    {
        var matches = List()
            .Where(p => string.Equals(p.Account?.Email, email.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CliException($"No profile is signed in as '{email}'. Run 'profile list' to see accounts."),
            _ => throw new CliException(
                $"Several profiles are signed in as '{email}' ({string.Join(", ", matches.Select(p => p.Directory))}). Use --profile instead."),
        };
    }

    public EdgeProfile? FindByName(string name) =>
        List().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public EdgeProfile Create(string name, string? avatarIcon = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new CliException("Profile name cannot be empty.");

        var state = LoadLocalState();
        var profileNode = ProfileNode(state);
        var cache = InfoCache(state);

        var directory = NextProfileDirectory(cache);
        var path = Path.Combine(env.UserDataDir, directory);
        System.IO.Directory.CreateDirectory(path);

        // Seed Preferences so Edge picks up the name even if it rebuilds its cache.
        var prefs = new JsonObject
        {
            ["profile"] = new JsonObject
            {
                ["name"] = name,
                ["using_default_name"] = false,
            },
        };
        File.WriteAllText(System.IO.Path.Combine(path, "Preferences"), prefs.ToJsonString(WriteOptions));

        cache[directory] = new JsonObject
        {
            ["name"] = name,
            ["shortcut_name"] = name,
            ["is_using_default_name"] = false,
            ["avatar_icon"] = avatarIcon ?? DefaultAvatar,
            ["is_using_default_avatar"] = avatarIcon is null,
            ["edge_profile_can_be_deleted"] = true,
            ["edge_profile_can_be_edited"] = true,
            ["active_time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        };

        var order = profileNode["profiles_order"] as JsonArray ?? [];
        order.Add(directory);
        profileNode["profiles_order"] = order;

        var created = profileNode["profiles_created"]?.GetValue<int>() ?? 0;
        profileNode["profiles_created"] = created + 1;

        SaveLocalState(state);
        return ToProfile(directory, cache[directory]!.AsObject());
    }

    public void Delete(EdgeProfile profile)
    {
        if (profile.IsDefault)
            throw new CliException("The 'Default' profile cannot be deleted.");

        var state = LoadLocalState();
        var profileNode = ProfileNode(state);
        var cache = InfoCache(state);

        cache.Remove(profile.Directory);
        RemoveFromArray(profileNode["profiles_order"] as JsonArray, profile.Directory);
        RemoveFromArray(profileNode["last_active_profiles"] as JsonArray, profile.Directory);

        if (string.Equals(profileNode["last_used"]?.GetValue<string>(), profile.Directory, StringComparison.OrdinalIgnoreCase))
            profileNode["last_used"] = "Default";

        SaveLocalState(state);

        if (System.IO.Directory.Exists(profile.Path))
            DeleteDirectory(profile.Path);
    }

    public string BookmarksPath(EdgeProfile profile) => System.IO.Path.Combine(profile.Path, "Bookmarks");

    private JsonObject LoadLocalState()
    {
        if (!File.Exists(env.LocalStatePath))
            throw new CliException($"Edge 'Local State' not found at '{env.LocalStatePath}'. Has Edge been run with this user data dir?");

        using var stream = File.Open(env.LocalStatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return JsonNode.Parse(stream)?.AsObject()
            ?? throw new CliException("Edge 'Local State' is empty or invalid.");
    }

    private void SaveLocalState(JsonObject state)
    {
        // Keep one backup and write atomically so a crash never leaves Edge with a corrupt file.
        File.Copy(env.LocalStatePath, env.LocalStatePath + ".edgecli.bak", overwrite: true);
        var temp = env.LocalStatePath + ".edgecli.tmp";
        File.WriteAllText(temp, state.ToJsonString(WriteOptions));
        File.Move(temp, env.LocalStatePath, overwrite: true);
    }

    private static JsonObject ProfileNode(JsonObject state)
    {
        if (state["profile"] is not JsonObject profile)
        {
            profile = new JsonObject();
            state["profile"] = profile;
        }
        return profile;
    }

    private static JsonObject InfoCache(JsonObject state)
    {
        var profile = ProfileNode(state);
        if (profile["info_cache"] is not JsonObject cache)
        {
            cache = new JsonObject();
            profile["info_cache"] = cache;
        }
        return cache;
    }

    private static List<string> ProfilesOrder(JsonObject state) =>
        (ProfileNode(state)["profiles_order"] as JsonArray)?
            .Select(n => n?.GetValue<string>() ?? "")
            .ToList() ?? [];

    private string NextProfileDirectory(JsonObject cache)
    {
        for (var i = 1; ; i++)
        {
            var candidate = $"Profile {i}";
            if (!cache.ContainsKey(candidate) && !System.IO.Directory.Exists(System.IO.Path.Combine(env.UserDataDir, candidate)))
                return candidate;
        }
    }

    private EdgeProfile ToProfile(string directory, JsonObject info) => new(
        directory,
        String(info, "name") ?? directory,
        String(info, "user_name"),
        String(info, "avatar_icon"),
        System.IO.Path.Combine(env.UserDataDir, directory),
        ToAccount(info));

    private static EdgeAccount? ToAccount(JsonObject info)
    {
        if (String(info, "user_name") is not { } email)
            return null;

        return new EdgeAccount(
            email,
            String(info, "gaia_name"),
            String(info, "edge_account_first_name") ?? String(info, "gaia_given_name"),
            String(info, "edge_account_last_name"),
            Number(info, "edge_account_type") switch
            {
                1 => "MicrosoftAccount",
                2 => "WorkOrSchool",
                null => "Unknown",
                var n => $"Unknown ({n})",
            },
            String(info, "edge_account_tenant_id"),
            String(info, "hosted_domain"),
            Bool(info, "edge_sync_enabled"),
            Number(info, "is_managed") is { } managed ? managed != 0 : null);
    }

    // Local State values are loosely typed, so read them defensively.
    private static string? String(JsonObject info, string key) =>
        info[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static long? Number(JsonObject info, string key) =>
        info[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    private static bool? Bool(JsonObject info, string key) =>
        info[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static void RemoveFromArray(JsonArray? array, string value)
    {
        if (array is null)
            return;
        for (var i = array.Count - 1; i >= 0; i--)
        {
            if (string.Equals(array[i]?.GetValue<string>(), value, StringComparison.OrdinalIgnoreCase))
                array.RemoveAt(i);
        }
    }

    private static void DeleteDirectory(string path)
    {
        foreach (var file in System.IO.Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        System.IO.Directory.Delete(path, recursive: true);
    }
}
