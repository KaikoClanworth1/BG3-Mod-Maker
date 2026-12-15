using LSLib.LS;

namespace ModMaker;

/// <summary>
/// The game's texture archives (plain DDS files and virtual-texture tile sets). They are large and
/// only needed for showing stock bodies, heads and hair, so they are opened on first use.
/// </summary>
public class TexturePaks : IDisposable
{
    private readonly IGameBytes _game;
    private readonly object _lock = new();
    private Dictionary<string, GameEntry>? _files;

    public TexturePaks(IGameBytes game) => _game = game;

    private Dictionary<string, GameEntry> Index
    {
        get
        {
            lock (_lock)
            {
                if (_files != null) return _files;
                var files = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in new[] { "Textures.pak", "Gustav_Textures.pak", "VirtualTextures.pak" })
                {
                    var pak = "Data/" + name;
                    if (!_game.Exists(pak)) continue;
                    try
                    {
                        foreach (var file in PakFile.Open(_game, pak).Files)
                        {
                            if (!file.IsDeletion) files[file.Name] = file;
                        }
                    }
                    catch (UserError) { throw; }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"Could not open {pak}: {e.Message}");
                    }
                }
                return _files = files;
            }
        }
    }

    public bool Exists(string path) => Index.ContainsKey(path.Replace('\\', '/'));

    public IEnumerable<string> Find(Func<string, bool> predicate) => Index.Keys.Where(predicate).ToList();

    public byte[]? Read(string path)
    {
        if (!Index.TryGetValue(path.Replace('\\', '/'), out var file)) return null;
        return file.Read();
    }

    /// <summary>Copy a file out of the archives unless it is already there. False when the game has no such file.</summary>
    public bool ExtractTo(string path, string destination)
    {
        if (File.Exists(destination)) return true;
        if (!Index.TryGetValue(path.Replace('\\', '/'), out var file)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        lock (_lock)
        {
            var tmp = destination + ".part";
            File.WriteAllBytes(tmp, file.Read());
            File.Move(tmp, destination, true);
        }
        return true;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _files = null;
        }
    }
}
