using System.IO;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.App.Services;

/// <summary>Watches Steam and Epic install lists and the game folders, and asks for a sync 5 seconds after the last change.</summary>
public sealed class InstallWatcher(Action<string> syncSource) : IDisposable
{
    readonly List<FileSystemWatcher> watchers = [];
    readonly Dictionary<string, Timer> timers = [];

    public void Start(SteamInstall steam, string? epicManifestDir, IEnumerable<string> gameFolders)
    {
        Stop();
        if (steam.IsInstalled)
        {
            IReadOnlyList<string> libs;
            try { libs = new SteamSource(steam).LibraryFolders(); } catch (Exception) { libs = []; }
            foreach (var lib in libs) Watch(Path.Combine(lib, "steamapps"), "*.acf", SourceIds.Steam);
        }
        Watch(epicManifestDir ?? EpicSource.DefaultManifestDir, "*.item", SourceIds.Epic);
        Watch(Path.GetDirectoryName(EpicSource.DefaultJournal)!, "installations.jsonl", SourceIds.Epic); // the new launcher
        foreach (var folder in gameFolders)
        {
            // A new game folder appearing, or any .exe below it changing.
            Watch(folder, "*", SourceIds.Folder, NotifyFilters.DirectoryName, subdirs: false);
            Watch(folder, "*.exe", SourceIds.Folder, NotifyFilters.FileName, subdirs: true);
        }
    }

    void Watch(string dir, string filter, string source, NotifyFilters notify = NotifyFilters.FileName | NotifyFilters.LastWrite, bool subdirs = false)
    {
        if (!Directory.Exists(dir)) return;
        var w = new FileSystemWatcher(dir, filter) { NotifyFilter = notify, IncludeSubdirectories = subdirs, EnableRaisingEvents = true };
        FileSystemEventHandler h = (_, _) => Bump(source);
        w.Created += h; w.Changed += h; w.Deleted += h;
        w.Renamed += (_, _) => Bump(source);
        watchers.Add(w);
    }

    void Bump(string source)
    {
        lock (timers)
        {
            if (timers.TryGetValue(source, out var t)) t.Change(5000, Timeout.Infinite);
            else timers[source] = new Timer(_ => syncSource(source), null, 5000, Timeout.Infinite);
        }
    }

    public void Stop()
    {
        foreach (var w in watchers) w.Dispose();
        watchers.Clear();
        lock (timers) { foreach (var t in timers.Values) t.Dispose(); timers.Clear(); }
    }

    public void Dispose() => Stop();
}
