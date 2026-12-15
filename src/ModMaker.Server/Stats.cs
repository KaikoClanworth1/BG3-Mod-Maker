namespace ModMaker;

/// <summary>One "new entry" block from a Stats/Generated/Data/*.txt file.</summary>
public class StatEntry
{
    public string Name = "";
    public string Type = "";
    public string? Using;
    public string Source = "";
    /// <summary>The entry of the same name this one replaced. An override "using" its own name builds on it.</summary>
    public StatEntry? Replaced;
    /// <summary>Data lines in file order, so an entry can be re-emitted faithfully.</summary>
    public List<KeyValuePair<string, string>> Data = new();

    public string? Get(string key)
    {
        for (var i = Data.Count - 1; i >= 0; i--)
            if (Data[i].Key == key) return Data[i].Value;
        return null;
    }
}

public class StatFile
{
    public Dictionary<string, StatEntry> Entries = new(StringComparer.Ordinal);
    public List<StatEntry> Ordered = new();

    /// <summary>Parse and merge; an entry in a later file replaces an earlier one with the same name, as in game.</summary>
    public void Merge(string text, string source)
    {
        StatEntry? cur = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//")) continue;
            var parts = Quoted(line);
            if (line.StartsWith("new entry") && parts.Count >= 1)
            {
                cur = new StatEntry { Name = parts[0], Source = source };
                if (Entries.TryGetValue(cur.Name, out var old)) { Ordered.Remove(old); cur.Replaced = old; }
                Entries[cur.Name] = cur;
                Ordered.Add(cur);
            }
            else if (cur == null) continue;
            else if (line.StartsWith("type") && parts.Count >= 1) cur.Type = parts[0];
            else if (line.StartsWith("using") && parts.Count >= 1) cur.Using = parts[0];
            else if (line.StartsWith("data") && parts.Count >= 2) cur.Data.Add(new(parts[0], parts[1]));
        }
    }

    /// <summary>Value of a field, following the "using" inheritance chain.</summary>
    public string? Resolve(StatEntry entry, string key)
    {
        var seen = 0;
        for (var e = entry; e != null && seen++ < 32;)
        {
            var v = e.Get(key);
            if (v != null) return v;
            // an override that names itself ("using" its own name, as the Honour module does) builds on what it replaced
            if (e.Using == e.Name) { e = e.Replaced; continue; }
            if (e.Using == null || !Entries.TryGetValue(e.Using, out e)) break;
        }
        return null;
    }

    private static List<string> Quoted(string line)
    {
        var result = new List<string>();
        var i = 0;
        while (true)
        {
            var start = line.IndexOf('"', i);
            if (start < 0) break;
            var end = line.IndexOf('"', start + 1);
            if (end < 0) break;
            result.Add(line.Substring(start + 1, end - start - 1));
            i = end + 1;
        }
        return result;
    }
}
