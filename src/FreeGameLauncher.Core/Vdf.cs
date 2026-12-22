using ValveKeyValue;

namespace FreeGameLauncher.Core;

/// <summary>Thin helpers over ValveKeyValue for Valve text KeyValues files. Keys are matched without case.</summary>
public static class Vdf
{
    static readonly KVSerializer Text = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
    // Steam writes \" and \\ in its files (e.g. localconfig.vdf, library paths); without this the parse fails or paths double up.
    static readonly KVSerializerOptions Escaped = new() { HasEscapeSequences = true };

    public static KVDocument Load(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Text.Deserialize(fs, Escaped);
    }

    public static KVDocument Parse(string text)
    {
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        return Text.Deserialize(ms, Escaped);
    }

    public static string Serialize(KVDocument doc)
    {
        using var ms = new MemoryStream();
        Text.Serialize(ms, doc, Escaped);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    public static IEnumerable<KeyValuePair<string, KVObject>> Children(this KVObject obj) =>
        obj.ValueType == KVValueType.Collection ? obj.Children : [];

    public static KVObject? Child(this KVObject? obj, string key)
    {
        if (obj is null) return null;
        foreach (var (k, v) in obj.Children())
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    /// <summary>Walks a path of keys, e.g. obj.Path("Software", "Valve", "Steam", "apps").</summary>
    public static KVObject? Path(this KVObject? obj, params string[] keys)
    {
        foreach (var k in keys) obj = obj.Child(k);
        return obj;
    }

    public static string? Str(this KVObject? obj, string key)
    {
        var c = obj.Child(key);
        return c is null || c.ValueType == KVValueType.Collection ? null : (string)c;
    }

    public static long Long(this KVObject? obj, string key) =>
        long.TryParse(obj.Str(key), out var v) ? v : 0;

    /// <summary>Sets a value, reusing the existing key's spelling if present.</summary>
    public static void Set(this KVObject obj, string key, string value)
    {
        var existing = obj.Children().Select(c => c.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        obj[existing ?? key] = value;
    }

    public static bool Has(this KVObject obj, string key) => obj.Child(key) is not null;
}
