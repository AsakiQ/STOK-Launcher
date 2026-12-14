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
                if (lines.FirstOrDefault() is "Moon" or "Sunset" or "Night" or "Noir" or "Plain" or "Custom")
                    background = lines[0];
                motion.IsChecked = lines.ElementAtOrDefault(1) != "False";
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        moon.Click += (_, _) => SelectBackground("Moon");
        sunset.Click += (_, _) => SelectBackground("Sunset");
        night.Click += (_, _) => SelectBackground("Night");
        noir.Click += (_, _) => SelectBackground("Noir");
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
        sparks.SizeChanged += (_, _) => DrawSparks();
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
        DrawSparks();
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
                status.Text = "Не удалось открыть свой фон. Выберите другой файл в настройках.";
            }
        }
        wall.Source = new BitmapImage(new Uri($"pack://application:,,,/{background}.jpg"));
    }

    private void DrawSparks()
    {
        sparks.Children.Clear();
        if (!Animate || background is "Custom" or "Plain") return;
        var random = new Random(71);
        for (int i = 0; i < 34; i++)
        {
            double size = 2 + random.NextDouble() * 3;
            var dot = new Ellipse { Width = size, Height = size, RenderTransform = new TranslateTransform() };
            dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
            dot.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                ShadowDepth = 0, BlurRadius = 9, Color = ((NeonTheme)themePicker.SelectedItem).Accent, Opacity = 1
            };
            Canvas.SetLeft(dot, random.NextDouble() * sparks.ActualWidth);
            Canvas.SetTop(dot, random.NextDouble() * sparks.ActualHeight);
            sparks.Children.Add(dot);
            var duration = TimeSpan.FromSeconds(4 + random.NextDouble() * 6);
            dot.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, -120, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            dot.RenderTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, random.Next(-40, 41), duration / 2)
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(.08, .94, duration / 3)
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
    }
}
