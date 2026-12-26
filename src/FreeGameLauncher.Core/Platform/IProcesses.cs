using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FreeGameLauncher.Core.Platform;

public sealed record ProcessInfo(int Id, string Name, string? ExePath, DateTime? StartTimeUtc)
{
    /// <summary>Runs as administrator or as another user: this app can see it but not close it.</summary>
    public bool Protected { get; init; }
}

/// <summary>Process listing and starting, behind an interface so tests can fake it.</summary>
public interface IProcesses
{
    IReadOnlyList<ProcessInfo> List(string? name = null);
    /// <summary>Starts a URI or exe through the shell (allows the UAC prompt and protocol links).</summary>
    void Start(string target, string? arguments = null, string? workingDir = null, bool runAsAdmin = false);
    /// <summary>Asks the program to close, as its window's close button does. It may refuse, or only hide in the tray.</summary>
    void CloseWindow(int id);
    void Kill(int id);
    /// <summary>True while this very process still runs (not another one that was given its number later).</summary>
    bool IsRunning(ProcessInfo p);
}

public sealed class WindowsProcesses : IProcesses
{
    const int Terminate = 0x0001, QueryLimited = 0x1000;
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    const uint StillActive = 259;

    public IReadOnlyList<ProcessInfo> List(string? name = null)
    {
        var list = new List<ProcessInfo>();
        foreach (var p in name is null ? Process.GetProcesses() : Process.GetProcessesByName(name))
        {
            using (p)
            {
                var (path, isProtected) = PathOf(p.Id);
                list.Add(new ProcessInfo(p.Id, p.ProcessName, path, null) { Protected = isProtected });
            }
        }
        return list;
    }

    /// <summary>
    /// The exe's path. Process.MainModule fails for a game run as administrator or guarded by anti-cheat, so such a game
    /// was never seen running; this lighter question is allowed for them, and costs far less for every other process.
    /// </summary>
    static (string? Path, bool Protected) PathOf(int pid)
    {
        var handle = OpenProcess(Terminate | QueryLimited, false, pid);
        var isProtected = handle == IntPtr.Zero;
        if (isProtected) handle = OpenProcess(QueryLimited, false, pid);
        if (handle == IntPtr.Zero) return (null, true); // a system process, or it has just ended
        try
        {
            var name = new StringBuilder(1024);
            var size = name.Capacity;
            return (QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString(0, size) : null, isProtected);
        }
        finally { CloseHandle(handle); }
    }

    public void Start(string target, string? arguments = null, string? workingDir = null, bool runAsAdmin = false)
    {
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;
        if (!string.IsNullOrWhiteSpace(workingDir)) psi.WorkingDirectory = workingDir;
        if (runAsAdmin) psi.Verb = "runas";
        Process.Start(psi)?.Dispose();
    }

    public void CloseWindow(int id)
    {
        try { using var p = Process.GetProcessById(id); p.CloseMainWindow(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* already gone, or it has no window */ }
    }

    /// <summary>One cheap question about one process: watching a game this way costs far less than listing every process.</summary>
    public bool IsRunning(ProcessInfo p)
    {
        var handle = OpenProcess(QueryLimited, false, p.Id);
        if (handle == IntPtr.Zero) return false;
        try
        {
            // An ended process stays openable while another program (its launcher) holds on to it: ask if it still runs.
            if (!GetExitCodeProcess(handle, out var code) || code != StillActive) return false;
            if (p.ExePath is null) return true;
            var name = new StringBuilder(1024);
            var size = name.Capacity;
            return QueryFullProcessImageName(handle, 0, name, ref size) && string.Equals(name.ToString(0, size), p.ExePath, StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(handle); }
    }

    public void Kill(int id)
    {
        try { using var p = Process.GetProcessById(id); p.Kill(); } catch (ArgumentException) { /* already gone */ }
    }
}
