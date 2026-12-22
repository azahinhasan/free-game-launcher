namespace FreeGameLauncher.Tests.Fakes;

/// <summary>A throw-away folder for fixture files. Never the real Steam folder.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("fgl-test-").FullName;

    public string Write(string relative, string content)
    {
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
