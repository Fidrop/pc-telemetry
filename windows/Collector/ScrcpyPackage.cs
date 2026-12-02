using System.IO.Compression;
using System.Security.Cryptography;

namespace PcTelemetry;

internal static class ScrcpyPackage
{
    internal const string Version = "5.0.1";
    private const string Asset = "scrcpy-win64-v" + Version;
    private const string DownloadUrl = "https://github.com/Genymobile/scrcpy/releases/download/v" + Version + "/" + Asset + ".zip";
    private const string Sha256 = "B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5";
    private const int ArchiveBytes = 11264634;
    private static string CacheRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PcTelemetry", "tools");
    private static string Installed => Path.Combine(CacheRoot, Asset);

    internal static string? Find() =>
        new[] { Path.Combine(AppContext.BaseDirectory, "scrcpy"), Installed }.FirstOrDefault(IsComplete);

    private static bool IsComplete(string directory) =>
        File.Exists(Path.Combine(directory, "scrcpy.exe")) && File.Exists(Path.Combine(directory, "scrcpy-server")) &&
        File.Exists(Path.Combine(directory, "adb.exe"));

    internal static async Task InstallAsync(CancellationToken token)
    {
        if (Find() is not null) return;
        Directory.CreateDirectory(CacheRoot);
        var temporary = Directory.CreateTempSubdirectory("pctelemetry-scrcpy-");
        try
        {
            var archive = Path.Combine(temporary.FullName, Asset + ".zip");
            using (var http = new HttpClient())
            using (var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = File.Create(archive);
                var buffer = new byte[81920];
                int total = 0;
                while (true)
                {
                    int size = await input.ReadAsync(buffer, token);
                    if (size == 0) break;
                    total += size;
                    if (total > ArchiveBytes) throw new InvalidDataException("scrcpy 下载文件大小不符。");
                    await output.WriteAsync(buffer.AsMemory(0, size), token);
                }
                if (total != ArchiveBytes) throw new InvalidDataException("scrcpy 下载不完整。");
            }
            await Task.Run(() => InstallArchive(archive, CacheRoot), token);
        }
        finally { temporary.Delete(recursive: true); }
    }

    internal static void InstallArchive(string archive, string destination)
    {
        using (var file = File.OpenRead(archive))
        {
            if (file.Length != ArchiveBytes || Convert.ToHexString(SHA256.HashData(file)) != Sha256)
                throw new InvalidDataException("scrcpy 下载校验失败。请重试或从其官方发布页下载。");
        }
        var staging = Path.Combine(destination, ".scrcpy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            ZipFile.ExtractToDirectory(archive, staging);
            var extracted = Path.Combine(staging, Asset);
            if (!IsComplete(extracted)) throw new InvalidDataException("scrcpy 下载缺少运行文件。");
            Directory.Move(extracted, Path.Combine(destination, Asset));
        }
        finally { Directory.Delete(staging, recursive: true); }
    }
}
