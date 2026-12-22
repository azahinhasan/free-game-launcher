using System.Diagnostics;

namespace FreeGameLauncher.Core.Platform;

public sealed record ProcessInfo(int Id, string Name, string? ExePath, DateTime? StartTimeUtc);

/// <summary>Process listing and starting, behind an interface so tests can fake it.</summary>
public interface IProcesses
{
    IReadOnlyList<ProcessInfo> List(string? name = null);
    /// <summary>Starts a URI or exe through the shell (allows the UAC prompt and protocol links).</summary>
    void Start(string target, string? arguments = null, string? workingDir = null, bool runAsAdmin = false);
    void Kill(int id);
}

public sealed class WindowsProcesses : IProcesses
{
    public IReadOnlyList<ProcessInfo> List(string? name = null)
    {
        var list = new List<ProcessInfo>();
        foreach (var p in name is null ? Process.GetProcesses() : Process.GetProcessesByName(name))
        {
            using (p)
            {
                string? path = null; DateTime? start = null;
                // Access denied for elevated/system processes; they are not ours to track anyway.
                try { path = p.MainModule?.FileName; start = p.StartTime.ToUniversalTime(); } catch { }
                list.Add(new ProcessInfo(p.Id, p.ProcessName, path, start));
            }
        }
        return list;
    }

    public void Start(string target, string? arguments = null, string? workingDir = null, bool runAsAdmin = false)
    {
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;
        if (!string.IsNullOrWhiteSpace(workingDir)) psi.WorkingDirectory = workingDir;
        if (runAsAdmin) psi.Verb = "runas";
        Process.Start(psi)?.Dispose();
    }

    public void Kill(int id)
    {
        try { using var p = Process.GetProcessById(id); p.Kill(); } catch (ArgumentException) { /* already gone */ }
    }
}
