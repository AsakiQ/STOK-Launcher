using STOK;
using System.Net;
using System.Net.Http;

for (int i = 0; i < 250; i++) Diagnostics.Write($"Event {i}");
Diagnostics.Error("Загрузка " + Diagnostics.FileLabel(@"C:\Users\PrivateUser\test.jar"),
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
