using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using System.Windows;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Installer.NeoForge;

namespace STOK;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        bool resume = args is ["--resume-play"];
        using var mutex = new System.Threading.Mutex(false, "STOK-Launcher-Local");
        try
        {
            if (!mutex.WaitOne(resume ? 20000 : 0)) { MessageBox.Show("STOK уже открыт."); return; }
        }
        catch (AbandonedMutexException) { /* The previous instance closed unexpectedly. */ }
        Diagnostics.Start();
        try { new Application().Run(new MainWindow(resume)); }
        catch (Exception ex) { Diagnostics.Error("Запуск STOK", ex); throw; }
        finally { mutex.ReleaseMutex(); }
    }
}

internal record PlayerSettings(string Nick, int Ram);
internal sealed class Pack
{
    const string ManifestUrl = "https://raw.githubusercontent.com/AsakiQ/STOK-Launcher/main/modpack/manifest.json";
    const string Mirror = "https://github.com/AsakiQ/STOK-Launcher/releases/download/stok-fantasy-1.13.4/";
    const string BaseHash = "6c0fe3f41913e0eb6db858c84a2b812ac535675118f3a451603d65c70ddbfdc91781ef3a449191aa10ad4f1f0665b7fe7d355e7608aeec1cfc6cc0f11c4802c0";
    const string Bundle = "Stok-Fantasy-1.13.4.zip";
    const string BundleHash = "06da870e0ea32f83a19477f0dd85fd039e4a2c46cc583bfd14210c7514b0baff";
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
    async Task Fetch(string url, string target, string alg, string hash, Action<string,double>? progress = null)
    {
        if (Match(target,alg,hash)) return;
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme != "https") throw new InvalidDataException("Требуется HTTPS");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var label = Diagnostics.FileLabel(target);
        Diagnostics.Write($"Загрузка · {label}");
        var tmp = target + ".part";
        try
        {
            using (var response = await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri?.Scheme != "https") throw new IOException("Небезопасный redirect");
                using var output = File.Create(tmp);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(45));
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new byte[131072];
                long total = response.Content.Headers.ContentLength ?? 0, last = -1;
                int count;
                while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0,count), timeout.Token);
                    if (progress != null && output.Position / 4194304 != last)
                    {
                        last = output.Position / 4194304;
                        progress($"GitHub · Fantasy MC · {output.Position / 1048576} МБ из {total / 1048576} МБ",
                            5 + 35 * Math.Clamp(output.Position / (double)Math.Max(total,1),0,1));
                    }
                }
            }
            if (!Match(tmp,alg,hash)) throw new IOException("Не совпадает контрольная сумма: " + Path.GetFileName(target));
            File.Move(tmp,target,true);
            Diagnostics.Write($"Проверено · {label}");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    async Task FetchAny(IEnumerable<string> urls,string target,string alg,string hash)
    {
        Exception? last = null;
        foreach (var url in urls) try { await Fetch(url,target,alg,hash); return; } catch (Exception e) { Diagnostics.Error("Загрузка " + Diagnostics.FileLabel(target), e); last=e; }
        throw new IOException("Не удалось скачать " + Path.GetFileName(target),last);
    }
    static void CopyEntry(ZipArchiveEntry entry, string path, string? sha512 = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".part";
        try { using (var input=entry.Open()) using (var output=File.Create(tmp)) input.CopyTo(output);
            if (sha512 != null && !Match(tmp,"SHA512",sha512))
                throw new InvalidDataException("Ошибка проверки файла " + entry.Name);
            File.Move(tmp,path,true);
        }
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
        report("Получение версии Fantasy MC…", 1);
        var archivePath=Path.Combine(Cache,"base.mrpack");
        var mirrored = S(m,"baseVersion") == "8uGJNTRY";
        report("Проверка архива Fantasy MC…", 3);
        if (mirrored)
        {
            await FetchAny(new[] { Mirror + "base.mrpack", "https://cdn.modrinth.com/data/Qh5QFdgD/versions/8uGJNTRY/Fantasy%20MC%20NeoForge-1.13.4.mrpack" },
                archivePath,"SHA512",BaseHash);
        }
        else
        {
            using var version = await Json(Api+"version/"+Uri.EscapeDataString(S(m,"baseVersion")));
            var files=version.RootElement.GetProperty("files").EnumerateArray().ToArray();
            var mr=files.FirstOrDefault(x=>S(x,"filename").EndsWith(".mrpack",StringComparison.OrdinalIgnoreCase));
            if (mr.ValueKind==JsonValueKind.Undefined) throw new IOException("Не найден базовый .mrpack.");
            await Fetch(S(mr,"url"),archivePath,"SHA512",S(mr.GetProperty("hashes"),"sha512"));
        }
        using var zip=ZipFile.OpenRead(archivePath);
        using var index=JsonDocument.Parse((zip.GetEntry("modrinth.index.json") ?? throw new IOException("Нет индекса модпака")).Open());
        var deps=index.RootElement.GetProperty("dependencies");
        if (S(deps,"minecraft")!=mc || S(deps,"neoforge")!=neo) throw new IOException("Версии базовой сборки не совпадают с STOK.");
        var previous=File.Exists(State) ? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(State)) ?? new() : new Dictionary<string,string>();
        var next=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var managed=index.RootElement.GetProperty("files").EnumerateArray().Where(f=>!f.TryGetProperty("env",out var env)||!env.TryGetProperty("client",out var client)||client.GetString()=="required").ToArray();
        // Download the GitHub bundle only if a managed file actually needs repair.
        ZipArchive? bundle = null;
        bool attempted = false;
        int done=0;
        try
        {
            foreach(var f in managed)
            {
                var path=S(f,"path");
                if(!Allowed(path)) throw new IOException("Неизвестный путь модпака: "+path);
                var target=Safe(Game,path);
                double position = (mirrored ? 40 : 5) + (mirrored ? 30.0 : 65.0) * done++ / Math.Max(1, managed.Length);
                report("Проверка мода · " + Path.GetFileName(path), position);
                var hash=S(f.GetProperty("hashes"),"sha512");
                if (!Match(target,"SHA512",hash))
                {
                    if (mirrored && !attempted)
                    {
                        attempted = true;
                        try
                        {
                            string cachePath = Safe(Cache,Bundle);
                            report("Проверка кэша Fantasy MC…", 5);
                            await Fetch(Mirror + Bundle,cachePath,"SHA256",BundleHash,report);
                            bundle = ZipFile.OpenRead(cachePath);
                        }
                        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException)
                        {
                            Diagnostics.Error("Зеркало GitHub · переход к оригиналам", ex);
                        }
                    }
                    if (bundle?.GetEntry(path) is { } entry)
                    {
                        report("Установка · " + entry.Name,position);
                        CopyEntry(entry,target,hash);
                    }
                    else
                    {
                        report("Загрузка мода · " + Path.GetFileName(path), position);
                        await FetchAny(f.GetProperty("downloads").EnumerateArray().Select(x=>x.GetString()!),target,"SHA512",hash);
                    }
                }
                next[path]=Hash(target,"SHA256");
            }
        }
        finally { bundle?.Dispose(); }
        report("Проверка конфигурации сборки…", 70);
        foreach (var prefix in new[]{"overrides/","client-overrides/"})
        foreach (var entry in zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)&&!e.FullName.EndsWith('/')))
        {
            var path=entry.FullName[prefix.Length..];
            if (!Allowed(path)) continue; // Never touch worlds, accounts or executable files.
            var target=Safe(Game,path);
            if (path == "options.txt" && File.Exists(target)) continue;
            if (!File.Exists(target) || (next.TryGetValue(path,out var currentHash) && Match(target,"SHA256",currentHash)) || (previous.TryGetValue(path,out var oldHash) && Match(target,"SHA256",oldHash)))
            {
                bool fresh = !File.Exists(target) && !File.Exists(Path.Combine(Game,"options.txt"));
                CopyEntry(entry,target);
                if (fresh && mirrored && path is ("config/defaultoptions/options.txt" or "config/defaultoptions-common.toml"))
                    AtomicText(target, RussianPack.Defaults(path, File.ReadAllText(target)));
                next[path]=Hash(target,"SHA256");
            }
        }
        report("Проверка дополнений…", 74);
        var missing=new List<string>();
        foreach(var a in m.GetProperty("addons").EnumerateArray())
        {
            var name=S(a,"name"); var path="mods/"+name; var target=Safe(Game,path); var hash=S(a,"sha256");
            if (!Match(target,"SHA256",hash))
            {
                var cached=Safe(Cache,"addons/"+name);
                if (!Match(cached,"SHA256",hash))
                {
                    report("Загрузка дополнения · " + name, 76);
                    var urls=a.GetProperty("urls").EnumerateArray().Select(x=>x.GetString()!).ToList();
                    try { await FetchAny(urls,cached,"SHA256",hash); }
                    catch { missing.Add(name); continue; }
                }
                report("Установка дополнения · " + name, 77);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(cached,target,true);
            }
            next[path]=hash;
        }
        if(missing.Count>0) throw new IOException("Импортируйте исходный Stok_Fantasy_MC_Addons.zip: "+string.Join(", ",missing));
        foreach(var old in previous)
            if(!next.ContainsKey(old.Key)&&old.Key.StartsWith("mods/")&&Allowed(old.Key))
            { var target=Safe(Game,old.Key); if(Match(target,"SHA256",old.Value)) File.Delete(target); }
        report("Проверка русификатора Stok…", 79);
        try { RussianPack.Install(Game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or System.Text.DecoderFallbackException)
        {
            Diagnostics.Error("Русификатор Stok · запуск без изменения перевода", ex);
        }
        report("Установка Minecraft и NeoForge…",80);
        var launcher=new MinecraftLauncher(new MinecraftPath(Game));
        var installer=new NeoForgeInstaller(launcher);
        var installed=await installer.Install(mc,neo);
        report("Проверка файлов Minecraft…", 90);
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
