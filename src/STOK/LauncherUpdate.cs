using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace STOK;

internal sealed partial class MainWindow
{
    private async void CheckLauncherUpdate(object? sender, EventArgs e)
    {
        ContentRendered -= CheckLauncherUpdate;
        if (Environment.GetEnvironmentVariable("STOK_CI_TEST") == "1") return;
        try
        {
            if (await Task.Run(LauncherUpdate.InstallAsync) && !busy)
                status.Text = "STOK обновлён. Новая версия откроется при следующем запуске.";
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(pack.Root);
                File.WriteAllText(Path.Combine(pack.Root, "update.log"), $"{DateTime.Now:g} {ex.Message}");
            }
            catch (Exception) { /* A read-only folder must not prevent launch. */ }
        }
    }
}

internal static class LauncherUpdate
{
    private const string Releases = "https://github.com/AsakiQ/STOK-Launcher/releases/";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static async Task<bool> InstallAsync()
    {
        string exe = Environment.ProcessPath!;
        string backup = exe + ".stok-previous";
        if (File.Exists(backup)) File.Delete(backup);
        using var check = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var doc = JsonDocument.Parse(await Client.GetByteArrayAsync(
            Releases + "latest/download/update.json", check.Token));
        var metadata = doc.RootElement;
        var version = Version.Parse(metadata.GetProperty("version").GetString()!);
        var current = typeof(LauncherUpdate).Assembly.GetName().Version!;
        if (version.Revision >= 0 || version.Build < 0 || version <= current) return false;
        long size = metadata.GetProperty("size").GetInt64();
        var digest = Convert.FromHexString(metadata.GetProperty("sha256").GetString()!);
        if (size is < 1 or > 314572800 || digest.Length != 32)
            throw new InvalidDataException("Invalid update metadata");

        string temp = exe + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        try
        {
            using var response = await Client.GetAsync(Releases + $"download/stok-v{version}/STOK.exe",
                HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await source.ReadAsync(buffer, token)) > 0)
                {
                    if (file.Position + n > size) throw new InvalidDataException("Oversized download");
                    await file.WriteAsync(buffer.AsMemory(0, n), token);
                }
                if (file.Length != size) throw new InvalidDataException("Incomplete download");
                file.Position = 0;
                if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(file, token), digest))
                    throw new InvalidDataException("SHA-256 mismatch");
                file.Flush(true);
            }
            // Keep the running image available until the replacement succeeds.
            Application.Current.Dispatcher.Invoke(() =>
            {
                File.Move(exe, backup);
                try { File.Move(temp, exe); }
                catch { File.Move(backup, exe); throw; }
            });
            return true;
        }
        finally { File.Delete(temp); }
    }
}
