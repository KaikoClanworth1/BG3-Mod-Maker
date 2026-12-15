using System.IO.Compression;

namespace ModMaker;

// The game's model files (.GR2) are compressed in a way only one library can undo: granny2.dll, which comes with
// LSLib's official "ExportTool" download. The mod maker does not carry that file itself. The installer fetches it
// from LSLib's release page, and when it is missing the app offers to fetch it (one click, about 6 MB).

public static class ModelReader
{
    public const string Source = "https://github.com/Norbyte/lslib/releases/download/v1.20.4/ExportTool-v1.20.4.zip";
    private const string Wanted = "Packed/granny2.dll";
    private static string Dll => Path.Combine(AppContext.BaseDirectory, "granny2.dll");
    private static readonly SemaphoreSlim One = new(1, 1);

    public static bool Installed => File.Exists(Dll);

    public static async Task Install()
    {
        await One.WaitAsync();
        try
        {
            if (Installed) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BG3ModMaker");
            byte[] zip;
            try { zip = await http.GetByteArrayAsync(Source); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                throw new UserError("The model reader could not be downloaded. Check the internet connection and try again.");
            }
            if (zip.Length > 40_000_000) throw new UserError("The download is not what was expected, so it was not used.");
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(Wanted, StringComparison.OrdinalIgnoreCase))
                        ?? throw new UserError("The download is not what was expected, so it was not used.");
            if (entry.Length is < 200_000 or > 5_000_000) throw new UserError("The download is not what was expected, so it was not used.");
            var fresh = Dll + ".new";
            try
            {
                entry.ExtractToFile(fresh, true);
                File.Move(fresh, Dll, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new UserError($"The model reader could not be saved next to the app ({e.Message}).");
            }
        }
        finally { One.Release(); }
    }
}
