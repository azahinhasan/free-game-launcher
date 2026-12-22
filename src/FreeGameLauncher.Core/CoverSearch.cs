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

    /// <summary>"RidersRepublic" → "Riders Republic", "Game_Name™" → "Game Name".</summary>
    public static string CleanTitle(string title)
    {
        var t = title.Replace('_', ' ').Replace('.', ' ').Replace("™", "").Replace("®", "").Replace("©", "");
        if (!t.Contains(' ')) t = WordBreak().Replace(t, " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    static string Norm(string s) => NonWord().Replace(CleanTitle(s).ToLowerInvariant().Replace("'", ""), " ").Trim();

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
            // "Ghost Recon Breakpoint" in "Tom Clancy's Ghost Recon Breakpoint"
            ?? items.FirstOrDefault(i => HasWords(i.Name, q) && q.Split(' ').Length >= 2).Id
            // "Cyberpunk 2077 GOTY Edition" contains "Cyberpunk 2077"
            ?? items.FirstOrDefault(i => HasWords(q, i.Name) && i.Name.Split(' ').Length >= 2).Id;
    }
}
