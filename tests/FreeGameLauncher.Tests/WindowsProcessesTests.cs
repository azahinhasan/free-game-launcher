using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Tests;

public class WindowsProcessesTests
{
    [Fact]
    public void List_FindsThisProcessWithItsPath()
    {
        var me = new WindowsProcesses().List().Single(p => p.Id == Environment.ProcessId);

        Assert.Equal(Environment.ProcessPath, me.ExePath, ignoreCase: true);
        Assert.False(me.Protected); // our own process: we may close it
    }

    [Fact]
    public void List_ByName_FindsOnlyThatName()
    {
        var name = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        var found = new WindowsProcesses().List(name);

        Assert.Contains(found, p => p.Id == Environment.ProcessId);
        Assert.All(found, p => Assert.Equal(name, p.Name, ignoreCase: true));
    }
}
