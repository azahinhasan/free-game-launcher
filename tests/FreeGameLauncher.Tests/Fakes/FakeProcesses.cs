using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Tests.Fakes;

public sealed class FakeProcesses : IProcesses
{
    public List<ProcessInfo> Running { get; } = [];
    public List<(string Target, string? Args)> Started { get; } = [];
    public Action<string, string?>? OnStart { get; set; }
    int nextId = 100;

    public ProcessInfo Add(string name, string? exePath)
    {
        var p = new ProcessInfo(nextId++, name, exePath, DateTime.UtcNow);
        lock (Running) Running.Add(p);
        return p;
    }

    public void RemoveAll(string name) { lock (Running) Running.RemoveAll(p => p.Name == name); }

    public IReadOnlyList<ProcessInfo> List(string? name = null)
    {
        if (name is null) FullLists++;
        lock (Running) return Running.Where(p => name is null || p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public void Start(string target, string? arguments = null, string? workingDir = null, bool runAsAdmin = false)
    {
        Started.Add((target, arguments));
        OnStart?.Invoke(target, arguments);
    }

    /// <summary>A launcher that is asked to close does: tests do not wait for the time a real one is given.</summary>
    public void CloseWindow(int id) => Kill(id);

    public void Kill(int id) { lock (Running) Running.RemoveAll(p => p.Id == id); }

    public bool IsRunning(ProcessInfo p) { lock (Running) return Running.Any(r => r.Id == p.Id); }

    /// <summary>How often every process was listed: watching a running game must not do that each time.</summary>
    public int FullLists { get; private set; }
}
