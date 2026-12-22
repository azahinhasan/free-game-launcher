using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace FreeGameLauncher.App.Services;

/// <summary>One running copy. A second start passes its arguments to the first through a named pipe, then exits.</summary>
public sealed class SingleInstance : IDisposable
{
    const string Name = "FreeGameLauncher-SingleInstance";
    readonly Mutex mutex;
    readonly CancellationTokenSource cts = new();

    SingleInstance(Mutex mutex) => this.mutex = mutex;

    /// <summary>Null when another copy is running (the arguments were sent to it).</summary>
    public static SingleInstance? TryStart(string[] args)
    {
        var m = new Mutex(true, Name, out var created);
        if (created) return new SingleInstance(m);
        m.Dispose();
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            pipe.Connect(3000);
            using var w = new StreamWriter(pipe);
            w.WriteLine(JsonSerializer.Serialize(args));
        }
        catch (Exception) { /* first copy is starting or hung; nothing more we can do */ }
        return null;
    }

    public void Listen(Action<string[]> onArgs) => Task.Run(async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cts.Token);
                using var r = new StreamReader(pipe);
                var line = await r.ReadLineAsync(cts.Token);
                onArgs(line is null ? [] : JsonSerializer.Deserialize<string[]>(line) ?? []);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Serilog.Log.Warning(e, "Single-instance pipe error"); }
        }
    });

    public void Dispose()
    {
        cts.Cancel();
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
