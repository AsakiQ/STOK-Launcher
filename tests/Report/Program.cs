using STOK;
using System.Net;
using System.Net.Http;

for (int i = 0; i < 250; i++) Diagnostics.Write($"Event {i}");
Diagnostics.Error("Загрузка " + Diagnostics.FileLabel(Path.Combine("Users","PrivateUser","test.jar")),
    new HttpRequestException("https://example.org/?token=Secret", null, HttpStatusCode.NotFound));
var report = Diagnostics.Snapshot();
if (report.Length > 1750 || !report.Contains("test.jar") || !report.Contains("HTTP 404")
    || report.Contains("PrivateUser") || report.Contains("Secret") || !report.Contains("Event 249"))
    throw new Exception("Invalid STOK diagnostics");

var bytes = new byte[] {1, 2, 3};
var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
var metadata = System.Text.Json.JsonSerializer.SerializeToElement(new {
    draft = false, prerelease = false, tag_name = "stok-v1.2.10",
    assets = new[] { new {name="STOK.exe", size=3, digest="sha256:" + digest} }
});
if (ReleaseInfo.Parse(metadata, new Version(1,2,10,0)) != null ||
    ReleaseInfo.Parse(metadata, new Version(1,3,0)) != null)
    throw new Exception("Downgrade or repeat installation");
var release = ReleaseInfo.Parse(metadata, new Version(1,2,9,0)) ?? throw new Exception("Missed update");
await release.VerifyAsync(new MemoryStream(bytes), default);
foreach(var bad in new [] {new byte[]{0},new byte[]{1,2,4}})
{
    try { await release.VerifyAsync(new MemoryStream(bad), default); }
    catch (InvalidDataException) { continue; }
    throw new Exception("Invalid update accepted");
}

var game = Path.Combine(Path.GetTempPath(), "Тест Stok " + Guid.NewGuid());
Directory.CreateDirectory(game);
try
{
    var options = Path.Combine(game, "options.txt");
    var file = Path.Combine(game, "resourcepacks", RussianPack.Name);
    if (!RussianPack.Defaults("options.txt","lang:en_us\nresourcePacks:[]").Contains("lang:ru_ru") ||
        !RussianPack.Defaults("config.toml","defaultResourcePacks = []").Contains(RussianPack.Id))
        throw new Exception("Fantasy defaults");
    RussianPack.Install(game);
    var initial = File.ReadAllText(options);
    if (!initial.Contains("lang:ru_ru") || !initial.Contains(RussianPack.Id)) throw new Exception("Clean install");
    var zipBytes = File.ReadAllBytes(file);
    using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
    {
        if (zip.Entries.Count < 86) throw new Exception("Missing embedded assets");
        foreach (var item in zip.Entries.Where(i => i.FullName.EndsWith(".json") || i.FullName=="pack.mcmeta"))
        {
            using var stream = item.Open();
            using var json = System.Text.Json.JsonDocument.Parse(stream);
            if (item.FullName=="pack.mcmeta" && json.RootElement.GetProperty("pack").GetProperty("pack_format").GetInt32()!=34)
                throw new Exception("Wrong pack version");
        }
    }
    const string custom = "lang:fr_fr\r\nresourcePacks:[\"vanilla\",\"file/mine.zip\"]\r\nfov:0.1\r\n";
    var enabled = RussianPack.Enable(custom);
    if (!enabled.Contains("file/mine.zip\",\"" + RussianPack.Id) || !enabled.StartsWith("lang:fr_fr\r\n") ||
        !enabled.EndsWith("fov:0.1\r\n") || enabled != RussianPack.Enable(enabled)) throw new Exception("Pack order");
    File.WriteAllText(options, custom);
    File.WriteAllText(file,"broken");
    RussianPack.Install(game);
    if (!zipBytes.SequenceEqual(File.ReadAllBytes(file)) || File.ReadAllText(options)!=custom)
        throw new Exception("Repair or opt-out");
    File.Delete(file);
    RussianPack.Install(game);
    if (!File.Exists(file) || File.ReadAllText(options)!=custom) throw new Exception("Missing pack");
    File.Delete(Path.Combine(game,".stok-ru-enabled-once"));
    File.WriteAllText(options,"resourcePacks:[broken");
    try { RussianPack.Install(game); throw new Exception("Accepted invalid options"); }
    catch (System.Text.Json.JsonException) { }
    if (File.ReadAllText(options)!="resourcePacks:[broken") throw new Exception("Changed malformed file");
    File.WriteAllText(options,custom);
    RussianPack.Install(game);
    if (File.ReadAllText(options)!=enabled || File.ReadAllText(options+".stok-ru.bak")!=custom)
        throw new Exception("Existing profile backup");
    Console.WriteLine("Stok Russian tests passed");
}
finally { Directory.Delete(game, true); }
