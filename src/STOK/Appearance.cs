using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using XamlAnimatedGif;
using Path = System.IO.Path;

namespace STOK;

internal sealed partial class MainWindow
{
    private string background = "Moon";
    private string AppearancePath => Path.Combine(pack.Root, "appearance.txt");
    private string CustomPath => Path.Combine(pack.Root, "wallpaper.bin");

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void ToggleWindow(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void SetupAppearance()
    {
        options.Click += (_, _) => settingsPanel.Visibility =
            settingsPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        done.Click += (_, _) => settingsPanel.Visibility = Visibility.Collapsed;
        server.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText("157.85.85.155:21518");
                if (!busy) status.Text = "Адрес сервера скопирован.";
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "STOK"); }
        };
        motion.IsChecked = true;
        try
        {
            if (File.Exists(AppearancePath))
            {
                var lines = File.ReadAllLines(AppearancePath);
                if (lines.FirstOrDefault() is "Moon" or "Sunset" or "CC" or "Shadow" or "Plain" or "Custom")
                    background = lines[0];
                motion.IsChecked = lines.ElementAtOrDefault(1) != "False";
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        moon.Click += (_, _) => SelectBackground("Moon");
        sunset.Click += (_, _) => SelectBackground("Sunset");
        shadowWallpaper.Click += (_, _) => SelectBackground("Shadow");
        ccWallpaper.Click += (_, _) => SelectBackground("CC");
        plain.Click += (_, _) => SelectBackground("Plain");
        motion.Click += (_, _) => SelectBackground(background);
        choose.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Изображения и GIF|*.png;*.jpg;*.jpeg;*.gif" };
            if (picker.ShowDialog(this) == true) SelectBackground("Custom", picker.FileName);
        };
        Loaded += (_, _) => RefreshBackground();
        StateChanged += (_, _) =>
        {
            bool full = WindowState == WindowState.Maximized;
            maximizeButton.Content = full ? "\uE923" : "\uE922";
            maximizeButton.ToolTip = full ? "Восстановить" : "Развернуть";
            RefreshBackground();
        };
        sparks.Children.Add(weather);
        sparks.SizeChanged += (_, _) => { weather.Width = sparks.ActualWidth; weather.Height = sparks.ActualHeight; };
        Closed += (_, _) => weather.ShowScene(null);
    }

    private void SelectBackground(string key, string? file = null)
    {
        try
        {
            Directory.CreateDirectory(pack.Root);
            if (file != null)
            {
                var bytes = ReadWallpaper(file);
                File.WriteAllBytes(CustomPath + ".tmp", bytes);
                File.Move(CustomPath + ".tmp", CustomPath, true);
            }
            File.WriteAllLines(AppearancePath, new[] { key, motion.IsChecked.ToString() ?? "True" });
            background = key;
            RefreshBackground();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Фон STOK"); }
    }

    private static byte[] ReadWallpaper(string file)
    {
        if (new FileInfo(file).Length > 50 * 1024 * 1024)
            throw new IOException("Выберите файл до 50 МБ.");
        var bytes = File.ReadAllBytes(file);
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 24000000)
            throw new IOException("Выберите изображение до 24 мегапикселей.");
        return bytes;
    }

    private bool Animate => motion.IsChecked == true && WindowState != WindowState.Minimized;

    private void RefreshBackground()
    {
        AnimationBehavior.SetSourceStream(wall, null);
        wall.Source = null;
        weather.ShowScene(Animate ? background : null);
        if (WindowState == WindowState.Minimized || background == "Plain") return;
        if (background == "Custom")
        {
            try
            {
                var bytes = ReadWallpaper(CustomPath);
                if (Animate && bytes.AsSpan().StartsWith("GIF8"u8))
                    AnimationBehavior.SetSourceStream(wall, new MemoryStream(bytes));
                else
                {
                    using var stream = new MemoryStream(bytes);
                    wall.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                }
                return;
            }
            catch (Exception)
            {
                background = "Moon";
                weather.ShowScene(Animate ? background : null);
                status.Text = "Не удалось открыть свой фон. Выберите другой файл в настройках.";
            }
        }
        wall.Source = new BitmapImage(new Uri($"pack://application:,,,/{background}.jpg"));
    }

    private readonly WeatherLayer weather = new();
}

internal sealed class WeatherLayer : FrameworkElement
{
    private readonly System.Windows.Threading.DispatcherTimer timer =
        new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly System.Diagnostics.Stopwatch clock = new();
    private readonly (double X, double Y, double Depth, double Phase)[] seeds =
        new (double, double, double, double)[148];
    private string? scene;

    public WeatherLayer()
    {
        var random = new Random(73);
        for (int i = 0; i < seeds.Length; i++)
            seeds[i] = (random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble() * Math.Tau);
        timer.Tick += (_, _) => InvalidateVisual();
    }

    public void ShowScene(string? key)
    {
        // Moon is the legacy key for the snow landscape.
        scene = key is "Moon" or "Sunset" or "CC" or "Shadow" ? key : null;
        timer.Stop();
        clock.Reset();
        if (scene != null) { clock.Start(); timer.Start(); }
        InvalidateVisual();
    }

    private static Brush Glow(Color color, double core)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(color, 0));
        brush.GradientStops.Add(new GradientStop(color, core));
        color.A = 0;
        brush.GradientStops.Add(new GradientStop(color, 1));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush Snow = Glow(Color.FromRgb(128, 137, 149), .56);
    private static readonly Brush Firefly = Glow(Colors.White, .05);
    private static readonly Brush Ember = Glow(Color.FromRgb(255, 166, 52), .06);
    private static readonly Brush Violet = Glow(Color.FromRgb(170, 82, 255), .05);
    private static readonly Brush Mist = Glow(Color.FromRgb(135, 67, 241), .01);
    private static readonly Brush Sun = Glow(Color.FromRgb(255, 210, 94), .25);
    private static readonly Brush Moonlight = Glow(Color.FromRgb(231, 240, 255), .26);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, t = clock.Elapsed.TotalSeconds;
        if (scene == null || w <= 0 || h <= 0) return;
        bool snow = scene == "Moon", night = scene == "CC", shadow = scene == "Shadow";
        if (shadow)
        {
            for (int i = 0; i < 7; i++)
            {
                double phase = i * 2.4 + t * .38;
                var center = new Point(w * (i / 6d + .09 * Math.Sin(phase)),
                                       h * (.71 + .11 * Math.Cos(phase * 1.3)));
                dc.PushOpacity(.16 + .07 * Math.Sin(phase));
                dc.DrawEllipse(Mist, null, center, w * .32, h * .14);
                dc.Pop();
            }
        }
        else if (!snow)
        {
            // Match the wallpaper's centered UniformToFill crop.
            double aspect = 16d / 9;
            double width = Math.Max(w, h * aspect), height = width / aspect;
            var center = new Point(w / 2 + width * (night ? .245 : .01),
                                   h / 2 + height * (night ? -.406 : -.30));
            double radius = width * (night ? .28 : .23);
            dc.PushOpacity(.20 + .11 * Math.Sin(t * 1.24) + .035 * Math.Sin(t * 2.71));
            dc.DrawEllipse(night ? Moonlight : Sun, null, center, radius, radius);
            dc.Pop();
        }

        int count = snow ? seeds.Length : night ? 39 : 64;
        for (int i = 0; i < count; i++)
        {
            var (x, y, d, phase) = seeds[i];
            double size = .8 + 1.9 * d;
            double drift = Math.Sin(t * (.44 + .34 * d) + phase);
            if (snow)
            {
                double fall = (y * (h + 12) + t * (22 + 60 * d)) % (h + 12);
                double left = (x * (w + 80) + t * (7 + d * 13)) % (w + 80);
                dc.PushOpacity(.38 + .47 * d);
                dc.DrawEllipse(Snow, null, new Point(left - 40 + drift * 16, fall - 6), size, size * 1.15);
            }
            else
            {
                double progress = (y + t * (.053 + .081 * d)) % 1;
                double top = night ? y * h + 26 * Math.Cos(t * .62 + phase) : h * (.98 - .83 * progress);
                double alpha = .52 + .46 * Math.Sin(t * (1.3 + d) + phase);
                double left = x * w + drift * (night ? 38 : 17);
                if (shadow)
                {
                    left += (x < .5 ? -1 : 1) * progress * w * .14;
                    if (top < h * .48 && Math.Abs(left - w * .5) < w * .18) continue;
                }
                var point = new Point(left, top);
                dc.PushOpacity(night ? alpha : alpha * Math.Sin(progress * Math.PI));
                dc.DrawEllipse(shadow ? Violet : night ? Firefly : Ember, null, point, size * 3, size * 3);
                dc.DrawEllipse(shadow ? Brushes.Lavender : night ? Brushes.White : Brushes.LightGoldenrodYellow, null, point, size * .7, size * (shadow ? 1.45 : .78));
            }
            dc.Pop();
        }
    }
}
