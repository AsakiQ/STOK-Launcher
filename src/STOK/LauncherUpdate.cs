using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace STOK;

internal sealed partial class MainWindow
{
    private static readonly Version Installed = typeof(MainWindow).Assembly.GetName().Version!;
    private const string ReleasesUrl = "https://github.com/AsakiQ/STOK-Launcher/releases/";
    private static readonly HttpClient Releases = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
    private static readonly HttpClient Downloads = new() { Timeout = TimeSpan.FromMinutes(6) };
    private ReleaseInfo? available;

    private static async Task<ReleaseInfo?> Latest()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/AsakiQ/STOK-Launcher/releases/latest");
        request.Headers.UserAgent.ParseAdd($"STOK/{Installed.ToString(3)}");
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await Releases.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        return ReleaseInfo.Parse(json.RootElement, Installed);
    }

    private void DisplayRelease(ReleaseInfo? info)
    {
        available = info;
        updateResult.Text = info == null ? "Обновлений нет." : $"Доступна версия {info.Version}. Для установки нажмите «Играть».";
        releasePage.Visibility = info == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CheckLauncherUpdate(object sender, RoutedEventArgs e)
    {
        Diagnostics.Write("Проверка версии STOK");
        checkUpdate.IsEnabled = false;
        play.IsEnabled = false;
        releasePage.Visibility = Visibility.Collapsed;
        updateResult.Text = "Проверяем версию на GitHub…";
        try { DisplayRelease(await Latest()); }
        catch (Exception ex)
        {
            Diagnostics.Error("Обновление STOK", ex);
            updateResult.Text = "Не удалось проверить версию. Повторите позже.";
        }
        finally
        {
            Diagnostics.Write(updateResult.Text);
            checkUpdate.IsEnabled = play.IsEnabled = !busy && game is not { HasExited: false };
        }
    }

    private void OpenReleasePage(object sender, RoutedEventArgs e)
    {
        if (available == null) return;
        try
        {
            Process.Start(new ProcessStartInfo($"{ReleasesUrl}tag/stok-v{available.Version}") { UseShellExecute = true });
        }
        catch (Exception ex) { Diagnostics.Error("Обновление STOK", ex); updateResult.Text = "Не удалось открыть браузер."; }
    }

    // True means the current launch must stop (cancelled or handed off to the new version).
    private async Task<bool> UpdateBeforePlay()
    {
        Report("Проверка версии STOK на GitHub…", 0);
        ReleaseInfo? info;
        try { info = await Latest(); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            Diagnostics.Error("Проверка версии STOK", ex);
            bool proceed = Dispatcher.Invoke(() => MessageBox.Show(this,
                "GitHub не ответил. Продолжить проверку сборки с текущей версией STOK?",
                "STOK", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
            if (!proceed) Report("Запуск отменён.", 0);
            return !proceed;
        }
        Dispatcher.Invoke(() => DisplayRelease(info));
        if (info == null) return false;
        var answer = Dispatcher.Invoke(() => MessageBox.Show(this,
            $"Доступен STOK {info.Version} ({info.Size / 1048576d:0} МБ). Скачать с GitHub и установить?\n\nЛаунчер перезапустится и продолжит запуск игры. «Нет» — играть на текущей версии.",
            "Обновление STOK", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes));
        if (answer == MessageBoxResult.No) return false;
        if (answer != MessageBoxResult.Yes) { Report("Запуск отменён.", 0); return true; }

        Report($"Загрузка STOK {info.Version}…", 0);
        string exe = Environment.ProcessPath ?? throw new IOException("Не найден путь STOK.");
        var temp = exe + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var token = timeout.Token;
        try
        {
            using var response = await Downloads.GetAsync($"{ReleasesUrl}download/stok-v{info.Version}/STOK.exe",
                HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int n, last = 0;
                while ((n = await source.ReadAsync(buffer, token)) > 0)
                {
                    if (file.Position + n > info.Size) throw new InvalidDataException("Превышен размер обновления.");
                    await file.WriteAsync(buffer.AsMemory(0, n), token);
                    int percent = (int)(file.Position * 100 / info.Size);
                    if (percent > last)
                    {
                        last = percent;
                        Dispatcher.Invoke(() => { progress.Value = percent; this.percent.Text = $"{percent}%"; });
                    }
                }
                Report("Проверка SHA-256 обновления…", 100);
                await info.VerifyAsync(file, token);
                file.Flush(true);
            }
            var meta = FileVersionInfo.GetVersionInfo(temp);
            if (meta.OriginalFilename != "STOK.dll" && meta.OriginalFilename != "STOK.exe" ||
                new Version(meta.FileMajorPart, meta.FileMinorPart, meta.FileBuildPart) != info.Version)
                throw new InvalidDataException("Файл не соответствует версии STOK.");
            Report("Установка STOK и перезапуск…", 100);
            Dispatcher.Invoke(() =>
            {
                string backup = exe + ".previous-STOK";
                if (File.Exists(backup))
                {
                    if (FileVersionInfo.GetVersionInfo(backup).ProductName != "STOK")
                        throw new IOException("Путь резервной копии занят другим файлом.");
                    File.Delete(backup);
                }
                File.Move(exe, backup);
                try
                {
                    File.Move(temp, exe);
                    try
                    {
                        using var next = Process.Start(new ProcessStartInfo(exe) {
                            UseShellExecute = false, ArgumentList = { "--resume-play" }
                        }) ?? throw new IOException("Не удалось перезапустить STOK.");
                    }
                    catch { File.Move(exe, temp); throw; }
                }
                catch { File.Move(backup, exe); throw; }

                restartPending = true;
            });
            return true;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private bool restartPending;
}
