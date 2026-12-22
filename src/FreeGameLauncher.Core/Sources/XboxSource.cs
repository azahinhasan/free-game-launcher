using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace FreeGameLauncher.Core.Sources;

/// <summary>
/// Xbox app / Microsoft Store (PC Game Pass) games. Each drive the Xbox app installs to has a hidden \.GamingRoot file
/// naming its games folder (e.g. XboxGames); each game there has Content\MicrosoftGame.config. Games start through
/// shell:AppsFolder\&lt;package family name&gt;!&lt;app id&gt;. Older Store apps outside these folders are not found.
/// </summary>
public sealed class XboxSource(string? folder = null, IEnumerable<string>? driveRoots = null) : IGameSource
{
    public string Id => SourceIds.Xbox;

    IEnumerable<string> Drives() => driveRoots ??
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);

    /// <summary>The games folders: the one chosen in Settings, else every one a .GamingRoot file names.</summary>
    public IReadOnlyList<string> Libraries() => folder is { } f ? [f] :
        Drives().SelectMany(root => GamingRoot(Path.Combine(root, ".GamingRoot")).Select(rel => Path.Combine(root, rel)))
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>.GamingRoot: "RGBX", a 4-byte count, then UTF-16 folder names ending in \0. Unreadable gives none.</summary>
    public static IReadOnlyList<string> GamingRoot(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            var b = File.ReadAllBytes(file);
            if (b.Length <= 8 || Encoding.ASCII.GetString(b, 0, 4) != "RGBX") return [];
            return Encoding.Unicode.GetString(b, 8, (b.Length - 8) / 2 * 2).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().TrimStart('\\')).Where(s => s.Length > 0).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public Task<SourceStatus> DetectAsync(CancellationToken ct)
    {
        var libs = Libraries();
        return Task.FromResult(new SourceStatus(libs.Count > 0, libs.Count > 0 ? string.Join(", ", libs) : null));
    }

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        var libs = Libraries();
        if (libs.Count == 0) return ScanResult.Failed("No Xbox games folder was found.");
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        foreach (var lib in libs)
            foreach (var dir in Directory.EnumerateDirectories(lib))
            {
                ct.ThrowIfCancellationRequested();
                var content = Path.Combine(dir, "Content");
                var config = new[] { Path.Combine(content, "MicrosoftGame.config"), Path.Combine(dir, "MicrosoftGame.config") }.FirstOrDefault(File.Exists);
                if (config is null) continue; // GameSave, Shaders and half-installed games
                try { if (Read(config, dir) is { } g) games.Add(g); }
                catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
                { warnings.Add($"Skipped {Path.GetFileName(dir)}: {e.Message}"); }
            }
        return new ScanResult(games, warnings, true);
    }, ct);

    ScannedGame? Read(string config, string gameDir)
    {
        var root = XDocument.Load(config).Root;
        XElement? E(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        var identity = E(root, "Identity");
        var name = identity?.Attribute("Name")?.Value;
        var publisher = identity?.Attribute("Publisher")?.Value;
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(publisher)) return null;

        var exe = E(root, "ExecutableList")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Executable");
        var appId = exe?.Attribute("Id")?.Value is { Length: > 0 } id ? id : "Game";
        var exePath = exe?.Attribute("Name")?.Value is { Length: > 0 } n ? Path.Combine(Path.GetDirectoryName(config)!, n) : null;
        // DefaultDisplayName can be an ms-resource: reference that only Windows can resolve; the folder name is then better.
        var title = E(root, "ShellVisuals")?.Attribute("DefaultDisplayName")?.Value is { Length: > 0 } t && !t.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
            ? t : Path.GetFileName(gameDir);
        return new ScannedGame(Id, name, title, gameDir, exePath, $@"shell:AppsFolder\{name}_{PublisherId(publisher)}!{appId}", null);
    }

    /// <summary>
    /// The 13-character publisher id in a package family name: the first 8 bytes of SHA-256 over the UTF-16 publisher,
    /// read as 65 bits (one zero bit added), 5 bits per character of Crockford's base32.
    /// </summary>
    public static string PublisherId(string publisher)
    {
        const string Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(publisher));
        var bits = string.Concat(hash.Take(8).Select(b => Convert.ToString(b, 2).PadLeft(8, '0'))) + "0";
        return string.Concat(Enumerable.Range(0, 13).Select(i => Alphabet[Convert.ToInt32(bits.Substring(i * 5, 5), 2)]));
    }
}
