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
        var label = Diagnostics.FileLabel(target);
        Diagnostics.Write($"Загрузка · {label}");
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
        report("Получение версии Fantasy MC…", 1);
        using var version = await Json(Api+"version/"+Uri.EscapeDataString(S(m,"baseVersion")));
        var files=version.RootElement.GetProperty("files").EnumerateArray().ToArray();
        var mr=files.FirstOrDefault(x=>S(x,"filename").EndsWith(".mrpack",StringComparison.OrdinalIgnoreCase));
        if (mr.ValueKind==JsonValueKind.Undefined) throw new IOException("Не найден базовый .mrpack.");
        var archivePath=Path.Combine(Cache,"base.mrpack");
        report("Проверка архива Fantasy MC…", 3);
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
            double position = 5 + 65.0 * done++ / Math.Max(1, managed.Length);
            report("Проверка мода · " + Path.GetFileName(path), position);
            var hash=S(f.GetProperty("hashes"),"sha512");
            if (!Match(target,"SHA512",hash))
            {
                report("Загрузка мода · " + Path.GetFileName(path), position);
                await FetchAny(f.GetProperty("downloads").EnumerateArray().Select(x=>x.GetString()!),target,"SHA512",hash);
            }
            next[path]=Hash(target,"SHA256");
        }
        report("Проверка конфигурации сборки…", 70);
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
                    try
                    {
                        using var source=await Json(Api+"version_file/"+S(a,"sha1")+"?algorithm=sha1");
                        foreach(var file in source.RootElement.GetProperty("files").EnumerateArray())
                            if (S(file.GetProperty("hashes"),"sha1")==S(a,"sha1")) urls.Add(S(file,"url"));
                    } catch { }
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
        // First install Russian language; preserve subsequent player settings.
        var options=Path.Combine(Game,"options.txt");
        if(!File.Exists(options)) File.WriteAllText(options,"lang:ru_ru\n");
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
