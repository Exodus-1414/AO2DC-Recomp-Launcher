using AO2DCLauncher;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

static void Require(bool result, string label)
{
    if (!result) throw new Exception("Build-kit test failed: " + label);
}
static MemoryStream Zip(params (string Name, string Content, int? Attr)[] entries)
{
    var stream = new MemoryStream();
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        foreach (var item in entries)
        {
            var entry = zip.CreateEntry(item.Name);
            if (item.Attr.HasValue) entry.ExternalAttributes = item.Attr.Value;
            if (item.Content.Length > 0)
            {
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(item.Content);
            }
        }
    stream.Position = 0;
    return stream;
}
string root = Path.Combine(Path.GetTempPath(), "kit-fixture-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    Require(BuildKitDownloader.AllowedDownloadUri(new Uri(BuildKitDownloader.DownloadUrl)), "pinned URL");
    Require(BuildKitDownloader.AllowedDownloadUri(new Uri("https://release-assets.githubusercontent.com/path")), "asset redirect");
    Require(!BuildKitDownloader.AllowedDownloadUri(new Uri("http://github.com/path")), "HTTPS only");
    Require(!BuildKitDownloader.AllowedDownloadUri(new Uri("https://github.com.evil.example/path")), "exact trusted host");
    Require(!BuildKitDownloader.AllowedDownloadUri(new Uri("https://user@github.com/path")), "no credentials");
    Require(!BuildKitDownloader.AllowedDownloadUri(new Uri("https://github.com:1234/path")), "default HTTPS port only");
    byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes("synthetic package"));
    Require(BuildKitDownloader.DigestMatches(digest, Convert.ToHexString(digest).ToLowerInvariant()), "matching digest");
    Require(!BuildKitDownloader.DigestMatches(digest, new string('0', 64)), "reject mismatched digest");

    using (var stream = Zip(
        ("wrapper/build_from_dump.bat", "fixture only", null),
        ("wrapper/ao2dc_manifest.toml", "fixture only", null),
        ("wrapper/thirdparty/rexglue-sdk/CMakeLists.txt", "fixture only", null),
        ("wrapper/empty/", "", null)))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
    {
        string output = Path.Combine(root, "valid");
        await BuildKitDownloader.ExtractArchiveAsync(zip, output, 1024);
        Require(BuildKitDownloader.FindProjectRoot(output) == Path.Combine(output, "wrapper"), "wrapped kit root");
        Require(File.ReadAllText(Path.Combine(output, "wrapper", "build_from_dump.bat")) == "fixture only", "exact contents");
        Require(Directory.Exists(Path.Combine(output, "wrapper", "empty")), "empty directory");
        try { await BuildKitDownloader.ExtractArchiveAsync(zip, output, 1024); throw new Exception("Overwrote existing output"); }
        catch (IOException) { }
    }

    async Task Reject(string name, long size, params (string Name, string Content, int? Attr)[] entries)
    {
        string dest = Path.Combine(root, name);
        using var stream = Zip(entries);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        bool rejected = false;
        try { await BuildKitDownloader.ExtractArchiveAsync(zip, dest, size); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected && !Directory.Exists(dest), "reject " + name + " before touching output");
    }
    await Reject("traversal", 4096, ("../escape.txt", "x", null));
    await Reject("backslash-traversal", 4096, ("folder\\..\\escape", "x", null));
    await Reject("absolute", 4096, ("/escape", "x", null));
    await Reject("drive", 4096, ("C:/escape", "x", null));
    await Reject("device", 4096, ("CON.txt", "x", null));
    await Reject("alternate-stream", 4096, ("file:stream", "x", null));
    await Reject("trailing-space", 4096, ("file ", "x", null));
    await Reject("duplicate", 4096, ("Test.txt", "x", null), ("test.TXT", "x", null));
    await Reject("file-dir-collision", 4096, ("folder/child", "x", null), ("folder", "x", null));
    await Reject("linked", 4096, ("link", "x", unchecked((int)0xA0000000u)));
    await Reject("reparse", 4096, ("link", "x", (int)FileAttributes.ReparsePoint));
    await Reject("unpacked-limit", 2, ("large", "123", null));
    using (var stream = Zip(("file", "x", null)))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
    {
        using var cts = new CancellationTokenSource(); cts.Cancel();
        string dest = Path.Combine(root, "canceled");
        bool canceled = false;
        try { await BuildKitDownloader.ExtractArchiveAsync(zip, dest, 1024, cts.Token); }
        catch (OperationCanceledException) { canceled = true; }
        Require(canceled && !Directory.Exists(dest), "cancellation before output");
    }
    string missing = Path.Combine(root, "missing");
    Directory.CreateDirectory(missing);
    bool noKit = false;
    try { BuildKitDownloader.FindProjectRoot(missing); } catch (InvalidDataException) { noKit = true; }
    Require(noKit, "missing kit root");
    Require(!File.Exists(Path.Combine(root, "escape.txt")), "no escaped file");
    Console.WriteLine("Build-kit downloader offline policy/extraction tests passed. No external kit or game files were downloaded.");
}
finally { Directory.Delete(root, true); }

// Explicit integration mode: download and unpack the pinned official source kit only.
// It never executes the kit and never uses a real game disc or title update.
if (args.Contains("--live", StringComparer.Ordinal))
{
    string parent = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath(),
        "kit-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(parent);
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        string kit = await BuildKitDownloader.InstallAsync(parent, null, timeout.Token, Console.WriteLine);
        Require(File.Exists(Path.Combine(kit, "build_from_dump.bat")), "live build script");
        Require(File.Exists(Path.Combine(kit, "ao2dc_manifest.toml")), "live manifest");
        Require(File.Exists(Path.Combine(kit, "thirdparty", "rexglue-sdk", "CMakeLists.txt")), "live SDK");
        Require(!File.Exists(Path.Combine(kit, "assets", "default.xex")), "no bundled game executable");
        Console.WriteLine("Live pinned upstream kit download and unpack passed; no kit scripts were executed.");
    }
    finally { Directory.Delete(parent, true); }
}
