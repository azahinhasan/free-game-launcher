using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core;

/// <summary>
/// Finds a Steam app id for a game from another launcher by title, so its Steam cover can be used.
/// Uses Steam's public store search (no key). Strict matching: a missing cover beats a wrong one.
/// </summary>
public static partial class CoverSearch
{
    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Za-z])")] private static partial Regex WordBreak();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonWord();

    public static string SearchUrl(string title) =>
        $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(CleanTitle(title))}&cc=us&l=english";

    /// <summary>"RidersRepublic" to "Riders Republic", "Game_Name(TM)" to "Game Name".</summary>
    public static string CleanTitle(string title)
    {
        var t = title.Replace('_', ' ').Replace('.', ' ').Replace("\u2122", "").Replace("\u00AE", "").Replace("\u00A9", "");
        if (!t.Contains(' ')) t = WordBreak().Replace(t, " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    static string Norm(string s) => NonWord().Replace(CleanTitle(s).ToLowerInvariant().Replace("'", "").Replace("\u2019", ""), " ").Trim();

    public static string LegacyCoverUrl(string appId, string file = "library_600x900.jpg") => $"https://shared.steamstatic.com/store_item_assets/steam/apps/{appId}/{file}";

    /// <summary>Newer apps keep their portrait cover under a hashed path; Steam's public store API names it (no key).</summary>
    public static string AssetsUrl(string appId) =>
        "https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(
            $"{{\"ids\":[{{\"appid\":{appId}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}");

    /// <summary>The portrait cover URL from a GetItems response, or null.</summary>
    public static string? CoverUrlFromAssets(string appId, string json, string asset = "library_capsule_2x")
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.GetProperty("response").GetProperty("store_items").EnumerateArray())
            if (item.TryGetProperty("assets", out var a) && a.TryGetProperty(asset, out var cap) && cap.GetString() is { Length: > 0 } file)
                return $"https://shared.steamstatic.com/store_item_assets/steam/apps/{appId}/{file}";
        return null;
    }

    [GeneratedRegex(@"\b(goty|game of the year|deluxe|complete|definitive|ultimate|premium|remastered|repack|edition)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EditionWords();

    /// <summary>The title without edition words, for a second search when the store finds nothing ("The Witcher 3 Wild Hunt GOTY"); null if none.</summary>
    public static string? WithoutEdition(string title)
    {
        var t = Regex.Replace(EditionWords().Replace(CleanTitle(title), ""), @"\s+", " ").Trim(' ', '-', ':');
        return t.Length > 0 && t != CleanTitle(title) ? t : null;
    }

    /// <summary>Picks the matching app id from a store search response, or null.</summary>
    public static string? PickMatch(string title, string searchJson)
    {
        var q = Norm(title);
        if (q.Length == 0) return null;
        var items = new List<(string Id, string Name)>();
        using (var doc = JsonDocument.Parse(searchJson))
        {
            if (!doc.RootElement.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            foreach (var i in arr.EnumerateArray())
                if (i.TryGetProperty("type", out var type) && type.GetString() == "app" && i.TryGetProperty("id", out var id) && i.TryGetProperty("name", out var name))
                    items.Add((id.GetRawText(), Norm(name.GetString() ?? "")));
        }
        static bool HasWords(string hay, string needle) => $" {hay} ".Contains($" {needle} ");
        return items.FirstOrDefault(i => i.Name == q).Id
            ?? items.FirstOrDefault(i => Loose(i.Name) == Loose(q)).Id
            // "SpiderMan" for "Spider-Man"
            ?? items.FirstOrDefault(i => Squash(i.Name) == Squash(q)).Id
            // "Ghost Recon Breakpoint" in "Tom Clancy's Ghost Recon Breakpoint"
            ?? items.FirstOrDefault(i => HasWords(i.Name, q) && q.Split(' ').Length >= 2).Id
            // "Cyberpunk 2077 GOTY Edition" contains "Cyberpunk 2077"
            ?? items.FirstOrDefault(i => HasWords(q, i.Name) && i.Name.Split(' ').Length >= 2).Id;
    }

    // Folder names drop apostrophes and plural s: "Assassin Creed" for "Assassin's Creed".
    static string Loose(string s) => string.Join(' ', s.Split(' ').Select(w => w.Length > 3 ? w.TrimEnd('s') : w));
    static string Squash(string s) => s.Replace(" ", "");
    static bool SameTitle(string a, string b) => a == b || Loose(a) == Loose(b) || Squash(a) == Squash(b);

    /// <summary>Epic's local store cache: every owned game's pictures, by catalog item id.</summary>
    public static string EpicCatalogCache => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "cache", "prod", "catalog-cache.json");

    /// <summary>The item id from an Epic launch link "com.epicgames.launcher://apps/ns%3Aitem%3Aapp?...", or null.</summary>
    public static string? EpicItemId(string launchTarget)
    {
        var m = Regex.Match(launchTarget, @"^com\.epicgames\.launcher://apps/[^/?]*?%3A([^%/?]+)%3A", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The first picture URL of the given types ("DieselGameBoxTall" is portrait, "DieselGameBox" wide) from Epic's catalog cache, or null.</summary>
    public static string? EpicImageUrl(string catalogJson, string itemId, params string[] types)
    {
        using var doc = JsonDocument.Parse(catalogJson);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object
            || !items.TryGetProperty(itemId, out var entry) || !entry.TryGetProperty("item", out var item)
            || !item.TryGetProperty("keyImages", out var images) || images.ValueKind != JsonValueKind.Array) return null;
        foreach (var type in types)
            foreach (var i in images.EnumerateArray())
                if (i.TryGetProperty("type", out var t) && t.GetString() == type && i.TryGetProperty("url", out var u) && u.GetString() is { Length: > 0 } url)
                    return url;
        return null;
    }

    /// <summary>Wikipedia search for a game not sold on Steam (Switch games in a folder, for example).</summary>
    public static string WikiSearchUrl(string title) =>
        "https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&generator=search&gsrlimit=5"
        + "&prop=pageimages%7Cdescription&piprop=thumbnail&pithumbsize=600&pilicense=any&gsrsearch="
        + Uri.EscapeDataString(CleanTitle(title) + " video game");

    /// <summary>
    /// The box art URL from a Wikipedia search response, or null. Strict: the page title must be the game's title,
    /// the page must describe a video game, and the picture must be portrait or square (Switch box art often is; wide ones are logos or screenshots).
    /// </summary>
    public static string? WikiPickCover(string title, string json)
    {
        var q = Norm(title);
        if (q.Length == 0) return null;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("query", out var query) || !query.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return null;
        foreach (var p in pages.EnumerateArray())
        {
            if (!p.TryGetProperty("title", out var t) || !p.TryGetProperty("description", out var d) || !p.TryGetProperty("thumbnail", out var th)) continue;
            if (!(d.GetString() ?? "").Contains("video game", StringComparison.OrdinalIgnoreCase)) continue;
            // "Fortnite (video game)" is the page for "Fortnite"
            var name = Norm(Regex.Replace(t.GetString() ?? "", @"\s*\([^)]*\)\s*$", ""));
            // "Super Mario Galaxy 1" is the page "Super Mario Galaxy"
            if (!SameTitle(name, q) && !SameTitle(name, Regex.Replace(q, @" 1$", ""))) continue;
            if (th.TryGetProperty("width", out var w) && th.TryGetProperty("height", out var h) && h.GetInt32() >= w.GetInt32() * 0.9
                && th.TryGetProperty("source", out var s) && s.GetString() is { Length: > 0 } src)
                return src;
        }
        return null;
    }
}
