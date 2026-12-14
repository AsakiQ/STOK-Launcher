using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace STOK;

internal sealed record ReleaseInfo(Version Version, long Size, string Digest)
{
    internal static ReleaseInfo? Parse(JsonElement root, Version current)
    {
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        string? tag = root.GetProperty("tag_name").GetString();
        if (tag == null || !tag.StartsWith("stok-v", StringComparison.Ordinal)) return null;
        if (!System.Version.TryParse(tag[6..], out var v) || v.Build < 0 ||
            v.Revision >= 0 || tag != $"stok-v{v}")
            throw new InvalidDataException("Некорректная версия STOK.");
        if (v <= current) return null;
        var assets = root.GetProperty("assets").EnumerateArray()
            .Where(item => item.GetProperty("name").GetString() == "STOK.exe").ToArray();
        if (assets.Length != 1) throw new InvalidDataException("В выпуске нет единственного файла STOK.exe.");
        long size = assets[0].GetProperty("size").GetInt64();
        var digest = assets[0].GetProperty("digest").GetString();
        if (size is < 1 or > 314572800 || digest == null || digest.Length != 71 ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException("GitHub не предоставил корректный размер или SHA-256.");
        return new(v, size, digest[7..]);
    }

    internal async Task VerifyAsync(Stream stream, CancellationToken token)
    {
        if (stream.Length != Size) throw new InvalidDataException("Неверный размер обновления STOK.");
        stream.Position = 0;
        if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(stream, token), Convert.FromHexString(Digest)))
            throw new InvalidDataException("SHA-256 обновления STOK не совпадает. Установка отменена.");
    }
}
