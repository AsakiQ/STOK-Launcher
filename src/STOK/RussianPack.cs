using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace STOK;

internal static class RussianPack
{
    internal const string Name = "Stok-Russian-managed.zip";
    internal const string Id = "file/" + Name;
    const string Prefix = "StokPack/";

    // A fixed timestamp and order make identical builds produce identical pack bytes.
    internal static byte[] Build()
    {
        var assembly = typeof(RussianPack).Assembly;
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var name in assembly.GetManifestResourceNames()
                         .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                string path = name[Prefix.Length..].Replace('\\', '/');
                if (path is not ("pack.mcmeta" or "CREDITS.txt") &&
                    !System.Text.RegularExpressions.Regex.IsMatch(path, @"^assets/[a-z0-9_.-]+/lang/ru_ru\.json$"))
                    throw new InvalidDataException("Неизвестный ресурс перевода: " + path);
                var entry = zip.CreateEntry(path);
                entry.LastWriteTime = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                using var input = assembly.GetManifestResourceStream(name)!;
                using var output = entry.Open();
                input.CopyTo(output);
            }
        }
        buffer.Position = 0;
        using var check = new ZipArchive(buffer, ZipArchiveMode.Read);
        if (check.GetEntry("pack.mcmeta") == null || check.GetEntry("assets/fantasticore/lang/ru_ru.json") == null)
            throw new InvalidDataException("Встроенный перевод неполон.");
        return buffer.ToArray();
    }

    static void Write(string path, byte[] bytes, string? backup = null)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!SHA256.HashData(File.ReadAllBytes(temp)).SequenceEqual(SHA256.HashData(bytes)))
                throw new IOException("Ошибка проверки записи русификатора.");
            if (backup != null && File.Exists(path)) File.Replace(temp, path, backup);
            else File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    // Adapt only the known defaults from Fantasy MC during initial extraction.
    internal static string Defaults(string path, string text) =>
        path.EndsWith(".toml", StringComparison.Ordinal)
            ? text.Replace("defaultResourcePacks = []", "defaultResourcePacks = [" + JsonSerializer.Serialize(Id) + "]")
            : Enable(text.Replace("lang:en_us", "lang:ru_ru"));

    internal static string Enable(string text)
    {
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split(newline).ToList();
        const string key = "resourcePacks:";
        var matches = lines.FindAll(l => l.StartsWith(key, StringComparison.Ordinal));
        if (matches.Count > 1) throw new InvalidDataException("Несколько списков ресурспаков.");
        var packs = matches.Count == 0 ? new List<string>() :
            JsonSerializer.Deserialize<List<string>>(matches[0][key.Length..])
            ?? throw new InvalidDataException("Пустой список ресурспаков.");
        if (packs.Contains(Id)) return text;
        packs.Add(Id);
        var value = key + JsonSerializer.Serialize(packs);
        if (matches.Count == 1) lines[lines.IndexOf(matches[0])] = value;
        else lines.Insert(lines[^1] == "" ? lines.Count-1 : lines.Count, value);
        return string.Join(newline, lines);
    }

    internal static void Install(string game)
    {
        var folder = Path.Combine(game, "resourcepacks");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Name);
        var marker = Path.Combine(game, ".stok-ru-enabled-once");
        var options = Path.Combine(game, "options.txt");
        var data = Build();
        var digest = SHA256.HashData(data);
        if (!File.Exists(path) || !SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(digest))
        {
            if (File.Exists(path) && !File.Exists(marker))
                throw new IOException("Имя " + Name + " занято. Переименуйте свой пакет.");
            Write(path, data, Path.Combine(game, ".stok-ru-previous.zip"));
        }

        // Stable pack ID: subsequent updates never re-enable a pack disabled in Minecraft.
        if (File.Exists(marker) && File.Exists(options)) return;
        bool existing = File.Exists(options);
        var original = existing ? File.ReadAllBytes(options) : Array.Empty<byte>();
        var utf8 = new UTF8Encoding(false, true);
        bool bom = original.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string before = existing ? utf8.GetString(original, bom ? 3 : 0, original.Length - (bom ? 3 : 0)) : "lang:ru_ru\n";
        string after = Enable(before);
        if (before != after)
        {
            if (existing && !File.ReadAllBytes(options).SequenceEqual(original))
                throw new IOException("Настройки изменились во время установки.");
            Write(options, utf8.GetBytes((bom ? "\uFEFF" : "") + after), options + ".stok-ru.bak");
        }
        Write(marker, digest);
    }
}
