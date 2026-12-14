using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace STOK;

internal sealed partial class MainWindow : Window
{
    private readonly Pack pack = new();
    private Process? game;
    private bool busy;
    private bool themeInitialized;

    public MainWindow(bool resume = false)
    {
        InitializeComponent();
        LoadTheme();
        SetupAppearance();
        installedVersion.Text = $"Stok  ·  {Installed.ToString(3)}";
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            int enabled = 1;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        };

        try
        {
            var settings = pack.Settings();
            nick.Text = settings.Nick;
            ram.Text = settings.Ram.ToString();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Text.Json.JsonException) { }

        Diagnostics.Write("Окно открыто");
        status.Text = string.IsNullOrWhiteSpace(nick.Text) ? "Введите никнейм для запуска игры." : "Нажмите «Играть», чтобы проверить сборку и запустить Minecraft.";
        import.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "ZIP-архив|*.zip" };
            if (dialog.ShowDialog(this) == true)
                await Run("Импорт", async () =>
                {
                    await pack.Import(dialog.FileName);
                    Report("Дополнения проверены. Нажмите «Играть».", 100);
                });
        };
        play.Click += async (_, _) => await PlayAsync(false);
        if (resume)
        {
            ContentRendered += ResumePlay;
            async void ResumePlay(object? sender, EventArgs e)
            {
                ContentRendered -= ResumePlay;
                await PlayAsync(true);
            }
        }
        Task PlayAsync(bool afterUpdate) => Run("Подготовка к запуску", async () =>
        {
            var settings = Dispatcher.Invoke(ReadSettings);
            Diagnostics.Write($"Память игры {settings.Ram} МБ");
            pack.Save(settings);
            if (!afterUpdate && await UpdateBeforePlay()) return;
            Report(afterUpdate ? $"Stok обновлён до {Installed.ToString(3)}. Проверяем сборку…" : "Проверка игровой сборки…", 0);
            var version = await pack.Install(Report);
            Report("Запуск Minecraft…", 100);
            var process = await pack.Launch(version, settings);
            Dispatcher.Invoke(() =>
            {
                game = process;
                process.Exited += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Diagnostics.Write($"Minecraft завершён, код {process.ExitCode}");
                    if (game != process || busy) return;
                    SetButtons(true);
                    SetState("Игра завершена");
                    status.Text = process.ExitCode == 0
                        ? "Minecraft закрыт."
                        : "Minecraft завершился с ошибкой. Подробности в game/logs/latest.log.";
                }));
                process.EnableRaisingEvents = true;
                if (!process.HasExited)
                    Report("Minecraft запущен.", 100);
            });
        });
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(pack.Root);
                Process.Start(new ProcessStartInfo(pack.Root) { UseShellExecute = true });
            }
            catch (Exception error) { ShowError(error); }
        };
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            MessageBox.Show(this, "Дождитесь завершения операции.", "STOK");
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private string ThemePath => Path.Combine(pack.Root, "theme.txt");

    private void LoadTheme()
    {
        themePicker.ItemsSource = Themes;
        string? saved = null;
        try
        {
            if (File.Exists(ThemePath))
                saved = File.ReadAllText(ThemePath).Trim();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        themePicker.SelectedItem = Themes.FirstOrDefault(theme => theme.Key == saved) ?? Themes[0];
        themeInitialized = true;
    }

    private void ChangeTheme(object sender, SelectionChangedEventArgs e)
    {
        if (themePicker.SelectedItem is not NeonTheme theme) return;

        var accent = theme.Accent;
        play.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = accent, ShadowDepth = 0, BlurRadius = 20, Opacity = .52
        };
        Resources["AccentBrush"] = theme.Swatch;
        Resources["AccentSoft"] = new SolidColorBrush(Tint(accent, 27));
        Resources["AccentLine"] = new SolidColorBrush(Tint(accent, 101));
        Resources["Atmosphere"] = new RadialGradientBrush(theme.Atmosphere, Color.FromRgb(14, 15, 18))
        {
            Center = new Point(.76, .28), GradientOrigin = new Point(.76, .28),
            RadiusX = .74, RadiusY = .72
        };
        Resources["OrbitGlow"] = new RadialGradientBrush(Tint(accent, 65), Tint(accent, 0));

        if (!themeInitialized) return;
        try
        {
            Directory.CreateDirectory(pack.Root);
            File.WriteAllText(ThemePath, theme.Key);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Color Tint(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static readonly NeonTheme[] Themes =
    [
        new("obsidian", "Obsidian Neon", Color.FromRgb(227, 228, 235), Color.FromRgb(47, 48, 54)),
        new("mint", "Mint Aura Neon", Color.FromRgb(147, 242, 220), Color.FromRgb(26, 50, 47))
    ];

    private sealed record NeonTheme(string Key, string Name, Color Accent, Color Atmosphere)
    {
        public SolidColorBrush Swatch { get; } = new(Accent);
    }

    private PlayerSettings ReadSettings()
    {
        if (!Regex.IsMatch(nick.Text, "^[A-Za-z0-9_]{3,16}$"))
            throw new ArgumentException("Никнейм должен содержать от 3 до 16 латинских букв, цифр или символов _.");
        if (!int.TryParse(ram.Text, out int mb) || mb < 4096 || mb > 32768)
            throw new ArgumentException("Укажите от 4096 до 32768 МБ с учётом памяти ПК.");
        return new PlayerSettings(nick.Text, mb);
    }

    private void SetButtons(bool enabled)
    {
        checkUpdate.IsEnabled = play.IsEnabled = import.IsEnabled = enabled;
        nick.IsReadOnly = ram.IsReadOnly = !enabled;
    }

    private void SetState(string label, bool error = false)
    {
        stateLabel.Text = label;
        if (error)
            stateLabel.Foreground = new SolidColorBrush(Color.FromRgb(255, 132, 154));
        else
            stateLabel.SetResourceReference(ForegroundProperty, "AccentBrush");
    }

    private string stage = "STOK";

    private async void CopyDiagnostics(object sender, RoutedEventArgs e)
    {
        copyLog.IsEnabled = false;
        try
        {
            var report = Diagnostics.Snapshot();
            if (!string.IsNullOrWhiteSpace(nick.Text))
                report = report.Replace(nick.Text, "[ник]", StringComparison.OrdinalIgnoreCase);
            Clipboard.SetText(report);
            copyLog.Content = "Скопировано в буфер";
        }
        catch (Exception) { copyLog.Content = "Повторите копирование"; }
        await Task.Delay(1800);
        copyLog.Content = "Скопировать журнал";
        copyLog.IsEnabled = true;
    }

    private void Report(string message, double value)
    {
        Dispatcher.Invoke(() =>
        {
            if (message.StartsWith("Проверка мода · ", StringComparison.Ordinal))
            {
                if (!stage.StartsWith("Проверка мода · ", StringComparison.Ordinal)) Diagnostics.Write("Проверка модов");
                stage = "Проверка мода · " + Diagnostics.FileLabel(message["Проверка мода · ".Length..]);
            }
            else if (message != "Подготовка…")
            {
                stage = message;
                Diagnostics.Write(message);
            }
            status.Text = message;
            progress.Value = Math.Clamp(value, 0, 100);
            percent.Text = $"{progress.Value:0}%";
        });
    }

    private void ShowError(Exception error)
    {
        Diagnostics.Error(stage, error);
        SetState("Ошибка", error: true);
        status.Text = error.Message;
        try
        {
            Directory.CreateDirectory(pack.Root);
            File.AppendAllText(Path.Combine(pack.Root, "launcher.log"), DateTime.Now + " " + error + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task Run(string phase, Func<Task> action)
    {
        if (busy || game is { HasExited: false }) return;

        stage = phase;
        Diagnostics.Write(phase);
        busy = true;
        SetButtons(false);
        SetState(phase);
        Report("Подготовка…", 0);
        try
        {
            if (phase == "Подготовка к запуску") game = null;
            await Task.Run(action);
            if (game is { HasExited: false })
                SetState("Игра запущена");
            else if (game is not null && phase == "Подготовка к запуску")
            {
                SetState("Игра завершена");
                status.Text = game.ExitCode == 0
                    ? "Minecraft закрыт."
                    : "Minecraft завершился с ошибкой. Подробности в game/logs/latest.log.";
            }
            else
                SetState("Готово");
        }
        catch (Exception error) { ShowError(error); }
        finally
        {
            busy = false;
            if (restartPending) Application.Current.Shutdown();
            else SetButtons(game is not { HasExited: false });
        }
    }
}
