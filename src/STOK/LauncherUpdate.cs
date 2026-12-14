using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace STOK;

internal sealed partial class MainWindow
{
    private static readonly Version Installed = typeof(MainWindow).Assembly.GetName().Version!;
    private static readonly HttpClient Releases = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 1024 * 1024
    };
    private Version? available;

    private async void CheckLauncherUpdate(object sender, RoutedEventArgs e)
    {
        Diagnostics.Write("Проверка версии STOK");
        checkUpdate.IsEnabled = false;
        releasePage.Visibility = Visibility.Collapsed;
        available = null;
        updateResult.Text = "Проверяем версию на GitHub…";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/AsakiQ/STOK-Launcher/releases/latest");
            request.Headers.UserAgent.ParseAdd($"STOK/{Installed.ToString(3)}");
            using var response = await Releases.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                updateResult.Text = "Нет опубликованных обновлений.";
                return;
            }
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var root = json.RootElement;
            var tag = root.GetProperty("tag_name").GetString();
            if (tag == null || !tag.StartsWith("stok-v", StringComparison.Ordinal) ||
                !Version.TryParse(tag[6..], out var version) || version.Build < 0 ||
                version.Revision >= 0 || tag != $"stok-v{version}" ||
                !root.GetProperty("assets").EnumerateArray().Any(a => a.GetProperty("name").GetString() == "STOK.exe"))
            {
                updateResult.Text = "Нет опубликованных обновлений.";
                return;
            }
            if (version <= Installed)
            {
                updateResult.Text = "Обновлений нет.";
                return;
            }
            available = version;
            updateResult.Text = $"Доступна версия {version}. Установка вручную.";
            releasePage.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException ex) { Diagnostics.Error("Обновление STOK", ex); updateResult.Text = "GitHub не ответил. Повторите позже."; }
        catch (HttpRequestException ex) { Diagnostics.Error("Обновление STOK", ex); updateResult.Text = "Не удалось связаться с GitHub. Повторите позже."; }
        catch (Exception ex) { Diagnostics.Error("Обновление STOK", ex); updateResult.Text = "Не удалось прочитать данные выпуска."; }
        finally { Diagnostics.Write(updateResult.Text); checkUpdate.IsEnabled = true; }
    }

    private void OpenReleasePage(object sender, RoutedEventArgs e)
    {
        if (available == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(
                $"https://github.com/AsakiQ/STOK-Launcher/releases/tag/stok-v{available}")
                { UseShellExecute = true });
        }
        catch (Exception ex) { Diagnostics.Error("Обновление STOK", ex); updateResult.Text = "Не удалось открыть браузер."; }
    }
}
