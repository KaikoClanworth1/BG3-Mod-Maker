using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

/// <summary>
/// Where the bytes of the game's files come from. Either the disk of the computer the app runs on, or the
/// computer of whoever has the page open (the page hands over the pieces that are asked for).
/// Paths are relative to the game's folder, with forward slashes ("Data/Gustav.pak").
/// </summary>
public interface IGameBytes
{
    bool Exists(string rel);
    /// <summary>The files directly inside a folder of the game, as relative paths.</summary>
    IEnumerable<string> List(string relDir);
    byte[] Read(string rel, long offset, int length);
}

public sealed class LocalGameBytes : IGameBytes, IDisposable
{
    private readonly string _root;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Microsoft.Win32.SafeHandles.SafeFileHandle> _open = new(StringComparer.OrdinalIgnoreCase);
    public LocalGameBytes(string root) => _root = root;

    public void Dispose()
    {
        foreach (var h in _open.Values) h.Dispose();
        _open.Clear();
    }
    private string Full(string rel) => Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));

    public bool Exists(string rel) => File.Exists(Full(rel));

    public IEnumerable<string> List(string relDir)
    {
        var dir = Full(relDir);
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir).Select(f => relDir.TrimEnd('/') + "/" + Path.GetFileName(f)).ToList();
    }

    public byte[] Read(string rel, long offset, int length)
    {
        var handle = _open.GetOrAdd(rel, r => File.OpenHandle(Full(r), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var buffer = new byte[length];
        var done = 0;
        while (done < length)
        {
            var n = RandomAccess.Read(handle, buffer.AsSpan(done), offset + done);
            if (n <= 0) throw new EndOfStreamException($"{rel} ends before {offset + length}.");
            done += n;
        }
        return buffer;
    }
}

/// <summary>One file as the game sees it: inside one of its archives, or (for an installed mod) read by LSLib.</summary>
public abstract class GameEntry
{
    public string Name = "";
    public abstract bool IsDeletion { get; }
    public abstract long Size { get; }
    public abstract byte[] Read();
}

public sealed class LslibEntry : GameEntry
{
    private readonly PackagedFileInfo _file;
    public LslibEntry(PackagedFileInfo file) { _file = file; Name = file.Name; }
    public override bool IsDeletion => _file.IsDeletion();
    public override long Size => (long)_file.Size();
    public override byte[] Read()
    {
        using var ms = new MemoryStream();
        using (var s = _file.CreateContentReader()) s.CopyTo(ms);
        return ms.ToArray();
    }
}

public sealed class PakEntry : GameEntry
{
    public required PakFile Pak;
    public int Part;
    public long Offset;
    public int SizeOnDisk;
    public int UncompressedSize;
    public byte Flags;

    public override bool IsDeletion => (Offset & 0x0000ffffffffffff) == 0xbeefdeadbeef;
    public override long Size => (Flags & 0x0F) == 0 ? SizeOnDisk : UncompressedSize;

    public override byte[] Read()
    {
        if (IsDeletion) throw new InvalidOperationException("Cannot read a deleted file.");
        if (SizeOnDisk == 0) return Array.Empty<byte>();
        var raw = Pak.Source.Read(Pak.PartPath(Part), Offset, SizeOnDisk);
        return (Flags & 0x0F) == 0 ? raw : CompressionHelpers.Decompress(raw, UncompressedSize, (CompressionFlags)Flags);
    }
}

/// <summary>
/// The list of files of one of the game's archives (format version 18, the one the released game uses),
/// read through <see cref="IGameBytes"/> so that the archive does not have to be on this computer.
/// </summary>
public sealed class PakFile
{
    public IGameBytes Source { get; }
    public string Rel { get; }
    public int Priority { get; private set; }
    public List<PakEntry> Files { get; } = new();

    private PakFile(IGameBytes source, string rel) { Source = source; Rel = rel; }

    /// <summary>"Data/Textures.pak" part 2 is "Data/Textures_2.pak".</summary>
    public string PartPath(int part) => part == 0 ? Rel : Rel[..^4] + "_" + part + Rel[^4..];

    public static PakFile Open(IGameBytes source, string rel)
    {
        var pak = new PakFile(source, rel);
        var head = source.Read(rel, 0, 40);
        if (BitConverter.ToUInt32(head, 0) != 0x4B50534C) throw new InvalidDataException($"{rel} is not a game archive.");
        var version = BitConverter.ToUInt32(head, 4);
        if (version != 18) throw new NotSupportedException($"{rel} has archive version {version}; version 18 is read.");
        var listOffset = (long)BitConverter.ToUInt64(head, 8);
        var listSize = (int)BitConverter.ToUInt32(head, 16);
        var flags = head[20];
        pak.Priority = head[21];
        if ((flags & 0x04) != 0) throw new NotSupportedException($"{rel} is a solid archive, which is not read.");
        if (listSize < 8) return pak;

        var list = source.Read(rel, listOffset, listSize);
        var count = BitConverter.ToInt32(list, 0);
        var packed = BitConverter.ToInt32(list, 4);
        const int entry = 272;
        var table = CompressionHelpers.Decompress(list.AsSpan(8, packed).ToArray(), count * entry, CompressionFlags.MethodLZ4);
        for (var i = 0; i < count; i++)
        {
            var at = i * entry;
            var end = Array.IndexOf(table, (byte)0, at, 256);
            pak.Files.Add(new PakEntry
            {
                Pak = pak,
                Name = Encoding.UTF8.GetString(table, at, (end < 0 ? at + 256 : end) - at),
                Offset = BitConverter.ToUInt32(table, at + 256) | ((long)BitConverter.ToUInt16(table, at + 260) << 32),
                Part = table[at + 262],
                Flags = table[at + 263],
                SizeOnDisk = (int)BitConverter.ToUInt32(table, at + 264),
                UncompressedSize = (int)BitConverter.ToUInt32(table, at + 268)
            });
        }
        return pak;
    }
}

public class RemoteFileInfo
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Last change, in milliseconds since 1970 (what the browser reports).</summary>
    public long Modified { get; set; }
}

public class RangeRequest
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public long Offset { get; set; }
    public int Length { get; set; }
}

/// <summary>
/// The game on the computer of whoever has the page open. The page tells which files the game's folder
/// holds; when a piece of one is needed it is asked of the page, which reads it from the user's disk and
/// sends it. Every piece is kept (in blocks of 1 MB), so it is fetched once and the same piece is never
/// asked for again, whichever computer the page is opened on next, as long as the game's files are the same.
/// </summary>
public sealed class RemoteGame : IGameBytes
{
    public const int Block = 1 << 20;
    /// <summary>The most a single request asks the page to send.</summary>
    private const int MaxBlocksPerRequest = 4;

    private readonly string _manifestPath = Path.Combine(SettingsStore.AppDataDir, "gamesource.json");
    private readonly string _blockRoot = Path.Combine(SettingsStore.CacheDir, "gamebytes");
    private readonly object _lock = new();
    private Dictionary<string, RemoteFileInfo> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (RangeRequest Request, RemoteFileInfo File, TaskCompletionSource Done)> _pending = new();
    private readonly Dictionary<string, Task> _inFlight = new(); // block file -> the request that brings it
    private readonly System.Threading.Channels.Channel<RangeRequest> _queue = System.Threading.Channels.Channel.CreateUnbounded<RangeRequest>();
    private DateTime _lastSeen = DateTime.MinValue;
    private long _received;
    private long _waiting;

    public RemoteGame()
    {
        try
        {
            if (File.Exists(_manifestPath))
                Set(JsonSerializer.Deserialize<List<RemoteFileInfo>>(File.ReadAllText(_manifestPath), Json.Options) ?? new());
        }
        catch { /* a manifest that cannot be read is the same as none */ }
    }

    private static string Norm(string rel) => rel.Replace('\\', '/').TrimStart('/');

    private void Set(List<RemoteFileInfo> files)
    {
        var map = new Dictionary<string, RemoteFileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            f.Path = Norm(f.Path);
            map[f.Path] = f;
        }
        lock (_lock) _files = map;
    }

    /// <summary>The game is known: its files were listed by a page at some time.</summary>
    public bool Known { get { lock (_lock) return _files.ContainsKey("Data/Gustav.pak"); } }

    /// <summary>A page is there right now to hand over pieces.</summary>
    public bool Connected => (DateTime.UtcNow - _lastSeen).TotalSeconds < 45;

    public long ReceivedBytes => Interlocked.Read(ref _received);
    public long WaitingBytes => Interlocked.Read(ref _waiting);
    public int FileCount { get { lock (_lock) return _files.Count; } }

    public bool ScriptExtender => Exists("bin/DWrite.dll");

    /// <summary>The page lists the game's files. True when they differ from what was known (a game update, another install).</summary>
    public bool Connect(List<RemoteFileInfo> files)
    {
        if (!files.Any(f => string.Equals(Norm(f.Path), "Data/Gustav.pak", StringComparison.OrdinalIgnoreCase)))
            throw new UserError("That folder is not a Baldur's Gate 3 install: it has no Data\\Gustav.pak in it.");
        bool changed;
        lock (_lock)
        {
            changed = files.Count(f => f.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) != _files.Values.Count(f => f.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) ||
                      files.Where(f => f.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                          .Any(f => !_files.TryGetValue(Norm(f.Path), out var old) || old.Size != f.Size || old.Modified != f.Modified);
        }
        Set(files);
        File.WriteAllText(_manifestPath, JsonSerializer.Serialize(files, Json.Options));
        _lastSeen = DateTime.UtcNow;
        return changed;
    }

    public bool Exists(string rel) { lock (_lock) return _files.ContainsKey(Norm(rel)); }

    public IEnumerable<string> List(string relDir)
    {
        var prefix = Norm(relDir).TrimEnd('/') + "/";
        lock (_lock)
            return _files.Keys.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.IndexOf('/', prefix.Length) < 0).ToList();
    }

    private string BlockDir(RemoteFileInfo f)
    {
        var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{f.Path.ToLowerInvariant()}|{f.Size}|{f.Modified}")))[..16];
        return Path.Combine(_blockRoot, Path.GetFileNameWithoutExtension(f.Path) + "-" + id);
    }

    public byte[] Read(string rel, long offset, int length)
    {
        RemoteFileInfo? file;
        lock (_lock) _files.TryGetValue(Norm(rel), out file);
        if (file == null) throw new FileNotFoundException($"The game's folder has no {rel}.");
        if (offset < 0 || offset + length > file.Size) throw new EndOfStreamException($"{rel} ends before {offset + length}.");
        if (length == 0) return Array.Empty<byte>();

        var dir = BlockDir(file);
        var first = offset / Block;
        var last = (offset + length - 1) / Block;
        var waits = new List<Task>();
        lock (_inFlight)
        {
            var missing = new List<long>();
            void Flush()
            {
                if (missing.Count == 0) return;
                waits.Add(Ask(file, dir, missing[0], missing.Count));
                missing.Clear();
            }
            for (var b = first; b <= last; b++)
            {
                var path = Path.Combine(dir, b.ToString());
                if (File.Exists(path)) { Flush(); continue; }
                if (_inFlight.TryGetValue(path, out var coming)) { Flush(); waits.Add(coming); continue; }
                if (missing.Count > 0 && (missing[^1] != b - 1 || missing.Count >= MaxBlocksPerRequest)) Flush();
                missing.Add(b);
            }
            Flush();
        }
        foreach (var w in waits)
        {
            try { w.GetAwaiter().GetResult(); }
            catch (TimeoutException)
            {
                throw new UserError("A piece of the game's files was asked of your browser and did not arrive. Keep the mod maker page open with your game folder connected, then try again.");
            }
        }

        var result = new byte[length];
        for (var b = first; b <= last; b++)
        {
            var block = File.ReadAllBytes(Path.Combine(dir, b.ToString()));
            var blockStart = b * Block;
            var from = Math.Max(offset, blockStart);
            var to = Math.Min(offset + length, blockStart + block.Length);
            if (to < Math.Min(offset + length, blockStart + Block)) throw new IOException($"A kept piece of {rel} is too short; delete {dir} and try again.");
            Buffer.BlockCopy(block, (int)(from - blockStart), result, (int)(from - offset), (int)(to - from));
        }
        return result;
    }

    /// <summary>Queue a request for some blocks (the caller holds the lock on the blocks in flight).</summary>
    private Task Ask(RemoteFileInfo file, string dir, long firstBlock, int count)
    {
        if (!Connected)
            throw new UserError("This needs a part of the game's files that has not been fetched yet. Connect your game folder (the button at the top of the page) and try again.");
        var start = firstBlock * Block;
        var request = new RangeRequest
        {
            Id = Guid.NewGuid().ToString("N"),
            Path = file.Path,
            Offset = start,
            Length = (int)Math.Min((long)count * Block, file.Size - start)
        };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[request.Id] = (request, file, done);
        Interlocked.Add(ref _waiting, request.Length);
        var paths = Enumerable.Range(0, count).Select(i => Path.Combine(dir, (firstBlock + i).ToString())).ToList();
        var task = done.Task.WaitAsync(TimeSpan.FromSeconds(120)).ContinueWith(t =>
        {
            lock (_inFlight) foreach (var p in paths) _inFlight.Remove(p);
            if (_pending.TryRemove(request.Id, out _)) Interlocked.Add(ref _waiting, -request.Length);
            if (t.IsFaulted) throw t.Exception!.InnerException!;
        }, TaskContinuationOptions.ExecuteSynchronously);
        foreach (var p in paths) _inFlight[p] = task;
        _queue.Writer.TryWrite(request);
        return task;
    }

    /// <summary>The page asks what to send; answers at once when something is wanted, else after a while with nothing.</summary>
    public async Task<List<RangeRequest>> Next(CancellationToken stop)
    {
        _lastSeen = DateTime.UtcNow;
        var batch = new List<RangeRequest>();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
        wait.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            if (await _queue.Reader.WaitToReadAsync(wait.Token))
                while (batch.Count < 8 && _queue.Reader.TryRead(out var r))
                    if (_pending.ContainsKey(r.Id)) batch.Add(r); // not one that was given up on
        }
        catch (OperationCanceledException) { }
        _lastSeen = DateTime.UtcNow;
        return batch;
    }

    /// <summary>The page sends a piece that was asked for.</summary>
    public void Deliver(string id, byte[] data)
    {
        _lastSeen = DateTime.UtcNow;
        if (!_pending.TryRemove(id, out var p)) return; // answered already, or given up on
        Interlocked.Add(ref _waiting, -p.Request.Length);
        if (data.Length != p.Request.Length)
        {
            p.Done.TrySetException(new UserError($"Your browser sent {data.Length} bytes of {p.Request.Path} where {p.Request.Length} were asked for. Was the game updated? Connect the game folder again."));
            return;
        }
        try
        {
            var dir = BlockDir(p.File);
            Directory.CreateDirectory(dir);
            for (var at = 0; at < data.Length; at += Block)
            {
                var path = Path.Combine(dir, ((p.Request.Offset + at) / Block).ToString());
                var tmp = path + "." + id + ".part";
                using (var f = File.Create(tmp)) f.Write(data, at, Math.Min(Block, data.Length - at));
                File.Move(tmp, path, true);
            }
            Interlocked.Add(ref _received, data.Length);
            p.Done.TrySetResult();
        }
        catch (Exception e) { p.Done.TrySetException(e); }
    }

    /// <summary>The page could not read a piece (the file is gone, permission was taken away).</summary>
    public void Fail(string id, string why)
    {
        if (!_pending.TryRemove(id, out var p)) return;
        Interlocked.Add(ref _waiting, -p.Request.Length);
        p.Done.TrySetException(new UserError($"Your browser could not read {p.Request.Path}: {why}"));
    }
}

/// <summary>
/// Which game the app works with: the install on this computer when there is one (and the setting does not
/// say otherwise), else the install of the person using the page, read through their browser.
/// </summary>
public sealed class GameSource
{
    private readonly SettingsStore _settings;
    public RemoteGame Remote { get; } = new();

    public GameSource(SettingsStore settings) => _settings = settings;

    /// <summary>"browser": the game is read from the user's computer through the page. "local": from this computer's disk.</summary>
    public string Mode
    {
        get
        {
            var forced = Environment.GetEnvironmentVariable("BG3MM_GAMESOURCE") is { Length: > 0 } env ? env : _settings.Current.GameSource;
            if (forced is "browser" or "local") return forced;
            return SettingsStore.IsValidGamePath(_settings.Current.GamePath) ? "local" : "browser";
        }
    }

    public bool IsBrowser => Mode == "browser";

    /// <summary>The game's files can be listed (reading a piece that was never fetched still needs the page).</summary>
    public bool Ok => IsBrowser ? Remote.Known : SettingsStore.IsValidGamePath(_settings.Current.GamePath);

    public bool ScriptExtender => IsBrowser
        ? Remote.ScriptExtender
        : Ok && File.Exists(Path.Combine(_settings.Current.GamePath, "bin", "DWrite.dll"));

    private LocalGameBytes? _local;
    private string _localPath = "";

    public IGameBytes Bytes()
    {
        if (!Ok)
            throw new UserError(IsBrowser
                ? "Your Baldur's Gate 3 folder is not connected yet. Use the Connect button at the top of the page."
                : "Baldur's Gate 3 was not found. Set the game location in Settings.");
        if (IsBrowser) return Remote;
        lock (this)
        {
            // one reader per game folder, kept: it holds the archives open
            var path = _settings.Current.GamePath;
            if (_local == null || !string.Equals(path, _localPath, StringComparison.OrdinalIgnoreCase))
            {
                _local?.Dispose();
                _local = new LocalGameBytes(_localPath = path);
            }
            return _local;
        }
    }
}
