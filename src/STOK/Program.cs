using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Installer.NeoForge;
using Microsoft.Win32;

namespace STOK;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        using var mutex = new System.Threading.Mutex(true, "STOK-Launcher-Local", out bool first);
        if (!first) { MessageBox.Show("STOK уже открыт."); return; }
        new Application().Run(new MainWindow());
    }
}

internal sealed class MainWindow : Window
{
    readonly TextBox nick = new() { MaxLength = 16 };
    readonly TextBox ram = new() { Text = "6144" };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    readonly ProgressBar progress = new() { Height = 7, Minimum = 0, Maximum = 100 };
    readonly Button download = new() { Content = "ЗАГРУЗИТЬ / ОБНОВИТЬ" };
    readonly Button play = new() { Content = "ИГРАТЬ" };
    readonly Button import = new() { Content = "Импорт дополнений ZIP" };
    readonly Pack pack = new();
    Process? game;
    bool busy;

    public MainWindow()
    {
        Title = "STOK — Fantasy MC";
        Width = 680; Height = 520; MinWidth = 560; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush("#121A16"); Foreground = Brush("#E5EBDD");
        FontFamily = new FontFamily("Segoe UI");
        var panel = new StackPanel { Margin = new Thickness(36) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = "S T O K", FontSize = 46, FontWeight = FontWeights.Bold, Foreground = Brush("#B7DA91") });
        panel.Children.Add(new TextBlock { Text = "FANTASY MC  •  1.21.1  •  PRIVATE SERVER", FontSize = 14, Margin = new Thickness(0,0,0,22) });
        AddField(panel, "Никнейм игрока", nick);
        AddField(panel, "Оперативная память (МБ)", ram);
        foreach (var b in new[] { download, play, import })
        {
            b.Margin = new Thickness(0,8,0,0); b.Padding = new Thickness(10);
            b.FontWeight = FontWeights.SemiBold; b.Background = Brush(b == play ? "#B7DA91" : "#D8E2CF"); b.Foreground = Brush("#142017");
            panel.Children.Add(b);
        }
        progress.Margin = new Thickness(0,16,0,8); panel.Children.Add(progress); panel.Children.Add(status);
        var folder = new Button { Content = "Открыть папку игры", Margin = new Thickness(0,10,0,0) };
        folder.Click += (_,_) => { Directory.CreateDirectory(pack.Root); Process.Start(new ProcessStartInfo(pack.Root) { UseShellExecute = true }); };
        panel.Children.Add(folder);
        try
        {
            var s = pack.Settings();
            nick.Text = s.Nick; ram.Text = s.Ram.ToString();
        } catch { }
        status.Text = "Готов к установке. Используйте Minecraft Java Edition на законных основаниях.";
        download.Click += async (_,_) => await Run(async () =>
        {
            var s = Dispatcher.Invoke(ReadSettings); pack.Save(s);
            await pack.Install(Report);
            Report("Сборка установлена. Можно играть.", 100);
        });
        import.Click += async (_,_) =>
        {
            var dlg = new OpenFileDialog { Filter = "ZIP архив|*.zip" };
            if (dlg.ShowDialog() == true) await Run(async () =>
            {
                await pack.Import(dlg.FileName);
                Report("Дополнения проверены. Нажмите «Загрузить / обновить».", 100);
            });
        };
        play.Click += async (_,_) => await Run(async () =>
        {
            var s = Dispatcher.Invoke(ReadSettings); pack.Save(s);
            var version = await pack.Install(Report);
            Report("Запуск Minecraft…", 100);
            game = await pack.Launch(version, s);
            game.EnableRaisingEvents = true;
            game.Exited += (_,_) => Dispatcher.BeginInvoke(new Action(() => { if (!busy) SetButtons(true); status.Text = "Игра завершена. При ошибке проверьте logs/latest.log."; }));
            Report("Minecraft запущен.", 100);
        });
        Closing += (_,e) => { if (busy) { e.Cancel = true; MessageBox.Show("Дождитесь завершения операции."); } };
    }
    static SolidColorBrush Brush(string s) => (SolidColorBrush)new BrushConverter().ConvertFromString(s)!;
    static void AddField(StackPanel p, string label, TextBox field)
    {
        p.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0,4,0,3) });
        field.Padding = new Thickness(8); field.FontSize = 15; p.Children.Add(field);
    }
    PlayerSettings ReadSettings()
    {
        if (!Regex.IsMatch(nick.Text, "^[A-Za-z0-9_]{3,16}$")) throw new Exception("Ник: 3–16 латинских букв, цифр или _.");
        if (!int.TryParse(ram.Text, out int mb) || mb < 4096 || mb > 32768) throw new Exception("Укажите от 4096 до 32768 МБ с учётом памяти ПК.");
        return new(nick.Text, mb);
    }
    void SetButtons(bool enabled) { download.IsEnabled = play.IsEnabled = import.IsEnabled = enabled; }
    void Report(string message, double value)
    {
        Dispatcher.Invoke(() => { status.Text = message; progress.Value = Math.Clamp(value, 0, 100); });
    }
    async Task Run(Func<Task> action)
    {
        if (busy || (game != null && !game.HasExited)) return;
        busy = true; SetButtons(false);
        try { await Task.Run(action); }
        catch (Exception e)
        {
            status.Text = e.Message;
            try { Directory.CreateDirectory(pack.Root); File.AppendAllText(Path.Combine(pack.Root, "launcher.log"), DateTime.Now + " " + e + Environment.NewLine); } catch { }
        }
        finally { busy = false; SetButtons(game == null || game.HasExited); }
    }
}

internal record PlayerSettings(string Nick, int Ram);
internal sealed class Pack
{
    const string ManifestUrl = "https://raw.githubusercontent.com/AsakiQ/STOK-Launcher/main/modpack/manifest.json";
    const string Api = "https://api.modrinth.com/v2/";
    readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(15) };
    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "STOK");
    string Game => Path.Combine(Root, "game");
    string State => Path.Combine(Root, "managed.json");
    string Cache => Path.Combine(Root, "cache");
    string SettingsFile => Path.Combine(Root, "player.json");
    public Pack() { http.DefaultRequestHeaders.UserAgent.ParseAdd("STOK-Launcher/0.1.0 (github.com/AsakiQ/STOK-Launcher)"); }
    public PlayerSettings Settings() => File.Exists(SettingsFile) ? JsonSerializer.Deserialize<PlayerSettings>(File.ReadAllText(SettingsFile)) ?? new("",6144) : new("",6144);
    public void Save(PlayerSettings s) { Directory.CreateDirectory(Root); AtomicText(SettingsFile, JsonSerializer.Serialize(s)); }
    static void AtomicText(string target, string content) { File.WriteAllText(target + ".tmp", content); File.Move(target + ".tmp", target, true); }
    static string S(JsonElement j, string key) => j.GetProperty(key).GetString() ?? throw new InvalidDataException(key);
    static string Hash(string path, string algorithm)
    {
        using var file = File.OpenRead(path);
        using var h = IncrementalHash.CreateHash(new HashAlgorithmName(algorithm));
        byte[] buffer = new byte[128*1024]; int n;
        while ((n = file.Read(buffer)) > 0) h.AppendData(buffer,0,n);
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }
    static bool Match(string path, string alg, string hash) => File.Exists(path) && Hash(path,alg).Equals(hash,StringComparison.OrdinalIgnoreCase);
    static string Safe(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') || path.Contains('\\') || path.Split('/').Any(x => x is "." or ".." || x.Length == 0 || x.EndsWith('.') || x.EndsWith(' '))) throw new InvalidDataException("Недопустимый путь: " + path);
        var full = Path.GetFullPath(Path.Combine(root,path));
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(path);
        for (string? p = full; p != null && !p.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new IOException("Символическая ссылка: " + p);
        return full;
    }
    static bool Allowed(string p) => new[] {"mods/","config/","defaultconfigs/","resourcepacks/","shaderpacks/","kubejs/","scripts/","global_packs/","patchouli_books/","datapacks/","journeymap/","fancymenu/","resources/","options.txt","servers.dat"}.Any(x => x.EndsWith('/') ? p.StartsWith(x,StringComparison.Ordinal) : p == x);
    async Task<JsonDocument> Json(string url) => JsonDocument.Parse(await http.GetStringAsync(url));
    async Task Fetch(string url, string target, string alg, string hash)
    {
        if (Match(target,alg,hash)) return;
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme != "https") throw new InvalidDataException("Требуется HTTPS");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + ".part";
        try
        {
            using (var response = await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri?.Scheme != "https") throw new IOException("Небезопасный redirect");
                using var output = File.Create(tmp); await response.Content.CopyToAsync(output);
            }
            if (!Match(tmp,alg,hash)) throw new IOException("Не совпадает контрольная сумма: " + Path.GetFileName(target));
            File.Move(tmp,target,true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    async Task FetchAny(IEnumerable<string> urls,string target,string alg,string hash)
    {
        Exception? last = null;
        foreach (var url in urls) try { await Fetch(url,target,alg,hash); return; } catch (Exception e) { last=e; }
        throw new IOException("Не удалось скачать " + Path.GetFileName(target),last);
    }
    static void CopyEntry(ZipArchiveEntry entry, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".part";
        try { using (var input=entry.Open()) using (var output=File.Create(tmp)) input.CopyTo(output); File.Move(tmp,path,true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    public async Task Import(string zip)
    {
        using var doc = await Json(ManifestUrl);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var a in doc.RootElement.GetProperty("addons").EnumerateArray())
        {
            var name = S(a,"name"); var entry = archive.GetEntry("mods/"+name) ?? throw new IOException("В ZIP отсутствует " + name);
            var destination = Safe(Cache,"addons/"+name);
            var tmp=destination+".verify"; CopyEntry(entry,tmp);
            try { if (!Match(tmp,"SHA256",S(a,"sha256"))) throw new IOException("Неверная версия: "+name); File.Move(tmp,destination,true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
    public async Task<string> Install(Action<string,double> report)
    {
        Directory.CreateDirectory(Game); Directory.CreateDirectory(Cache);
        report("Получение манифеста STOK…", 0);
        using var manifest = await Json(ManifestUrl);
        var m = manifest.RootElement;
        if (m.GetProperty("schema").GetInt32()!=1) throw new IOException("Обновите лаунчер.");
        var mc=S(m,"minecraft"); var neo=S(m,"neoforge");
        using var version = await Json(Api+"version/"+Uri.EscapeDataString(S(m,"baseVersion")));
        var files=version.RootElement.GetProperty("files").EnumerateArray().ToArray();
        var mr=files.FirstOrDefault(x=>S(x,"filename").EndsWith(".mrpack",StringComparison.OrdinalIgnoreCase));
        if (mr.ValueKind==JsonValueKind.Undefined) throw new IOException("Не найден базовый .mrpack.");
        var archivePath=Path.Combine(Cache,"base.mrpack");
        await Fetch(S(mr,"url"),archivePath,"SHA512",S(mr.GetProperty("hashes"),"sha512"));
        using var zip=ZipFile.OpenRead(archivePath);
        using var index=JsonDocument.Parse((zip.GetEntry("modrinth.index.json") ?? throw new IOException("Нет индекса модпака")).Open());
        var deps=index.RootElement.GetProperty("dependencies");
        if (S(deps,"minecraft")!=mc || S(deps,"neoforge")!=neo) throw new IOException("Версии базовой сборки не совпадают с STOK.");
        var previous=File.Exists(State) ? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(State)) ?? new() : new Dictionary<string,string>();
        var next=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var managed=index.RootElement.GetProperty("files").EnumerateArray().Where(f=>!f.TryGetProperty("env",out var env)||!env.TryGetProperty("client",out var client)||client.GetString()=="required").ToArray();
        int done=0;
        foreach(var f in managed)
        {
            var path=S(f,"path");
            if(!Allowed(path)) throw new IOException("Неизвестный путь модпака: "+path);
            var target=Safe(Game,path);
            report("Модпак: "+Path.GetFileName(path),5+65.0*done++/Math.Max(1,managed.Length));
            var hash=S(f.GetProperty("hashes"),"sha512");
            if (!Match(target,"SHA512",hash)) await FetchAny(f.GetProperty("downloads").EnumerateArray().Select(x=>x.GetString()!),target,"SHA512",hash);
            next[path]=Hash(target,"SHA256");
        }
        foreach (var prefix in new[]{"overrides/","client-overrides/"})
        foreach (var entry in zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)&&!e.FullName.EndsWith('/')))
        {
            var path=entry.FullName[prefix.Length..];
            if (!Allowed(path)) continue; // Never touch worlds, accounts or executable files.
            var target=Safe(Game,path);
            if (!File.Exists(target) || (next.TryGetValue(path,out var currentHash) && Match(target,"SHA256",currentHash)) || (previous.TryGetValue(path,out var oldHash) && Match(target,"SHA256",oldHash)))
            {
                CopyEntry(entry,target); next[path]=Hash(target,"SHA256");
            }
        }
        var missing=new List<string>();
        foreach(var a in m.GetProperty("addons").EnumerateArray())
        {
            var name=S(a,"name"); var path="mods/"+name; var target=Safe(Game,path); var hash=S(a,"sha256");
            if (!Match(target,"SHA256",hash))
            {
                var cached=Safe(Cache,"addons/"+name);
                if (!Match(cached,"SHA256",hash))
                {
                    var urls=a.GetProperty("urls").EnumerateArray().Select(x=>x.GetString()!).ToList();
                    try
                    {
                        using var source=await Json(Api+"version_file/"+S(a,"sha1")+"?algorithm=sha1");
                        foreach(var file in source.RootElement.GetProperty("files").EnumerateArray())
                            if (S(file.GetProperty("hashes"),"sha1")==S(a,"sha1")) urls.Add(S(file,"url"));
                    } catch { }
                    try { await FetchAny(urls,cached,"SHA256",hash); }
                    catch { missing.Add(name); continue; }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(cached,target,true);
            }
            next[path]=hash;
        }
        if(missing.Count>0) throw new IOException("Импортируйте исходный Stok_Fantasy_MC_Addons.zip: "+string.Join(", ",missing));
        foreach(var old in previous)
            if(!next.ContainsKey(old.Key)&&old.Key.StartsWith("mods/")&&Allowed(old.Key))
            { var target=Safe(Game,old.Key); if(Match(target,"SHA256",old.Value)) File.Delete(target); }
        // First install Russian language; preserve subsequent player settings.
        var options=Path.Combine(Game,"options.txt");
        if(!File.Exists(options)) File.WriteAllText(options,"lang:ru_ru\n");
        report("Установка Minecraft и NeoForge…",80);
        var launcher=new MinecraftLauncher(new MinecraftPath(Game));
        var installer=new NeoForgeInstaller(launcher);
        var installed=await installer.Install(mc,neo,new NeoForgeInstallOptions());
        await launcher.InstallAsync(installed);
        AtomicText(State,JsonSerializer.Serialize(next));
        return installed;
    }
    public async Task<Process> Launch(string version,PlayerSettings s)
    {
        var launcher=new MinecraftLauncher(new MinecraftPath(Game));
        var process=await launcher.BuildProcessAsync(version,new MLaunchOption
        {
            MaximumRamMb=s.Ram,
            Session=MSession.CreateOfflineSession(s.Nick)
        });
        if(!process.Start()) throw new IOException("Не удалось запустить Java.");
        return process;
    }
}
