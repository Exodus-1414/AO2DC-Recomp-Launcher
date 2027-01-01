using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace AO2DCLauncher;

internal sealed record KitProgress(string Status, double Percent);
internal static class BuildKitDownloader
{
    // Pinned official release asset; the size and digest were taken from the GitHub release API.
    internal const string Version = "1.7";
    internal const string ReleasePage = "https://github.com/BrewSparrow/ArmyOfTwoTDC-Recomp/releases/tag/1.7";
    internal const string DownloadUrl = "https://github.com/BrewSparrow/ArmyOfTwoTDC-Recomp/releases/download/1.7/Ao2TDC-win64.zip";
    internal const string ExpectedHash = "90b80b9f67e98d81cb9bfc2f69890a95f291b83ae72730a7b04e65d189e26475";
    internal const long ExpectedBytes = 129063522;
    internal const int MaxProjectPath = 96; // Upstream FSR-enabled build guard.
    private const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;
    private const long Reserve = 256L * 1024 * 1024;
    private const int MaxEntries = 200000;
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
        { "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com", "github-releases.githubusercontent.com" };

    internal static bool AllowedDownloadUri(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && AllowedHosts.Contains(uri.IdnHost);

    private static async Task<HttpResponseMessage> OpenDownload(HttpClient client, Uri url, CancellationToken cancellation)
    {
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (!AllowedDownloadUri(url)) throw new IOException("Unexpected build-kit download host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("AO2DCLauncher/0.5.1");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                Uri? location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new IOException("Build-kit download redirected without a destination.");
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                response.Dispose();
                throw new IOException("Build-kit download failed. HTTP " + status + ". Use Manual download if needed.");
            }
            return response;
        }
        throw new IOException("Too many build-kit redirects.");
    }

    internal static bool DigestMatches(byte[] hash, string expected) =>
        string.Equals(Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase);

    private static async Task DownloadVerified(string archive, IProgress<KitProgress>? progress, CancellationToken cancellation)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        using var response = await OpenDownload(client, new Uri(DownloadUrl), cancellation).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long contentLength && contentLength != ExpectedBytes)
            throw new InvalidDataException("Build-kit download size does not match the pinned release.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        await using var dest = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        long received = 0, previousPercent = -1;
        while (true)
        {
            // A stalled transfer is bounded even after headers have arrived.
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(60));
            int read;
            try { read = await source.ReadAsync(buffer.AsMemory(), readTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new IOException("Build-kit download timed out. Try again or download manually."); }
            if (read == 0) break;
            received += read;
            if (received > ExpectedBytes) throw new InvalidDataException("Build-kit download is larger than the pinned release.");
            hasher.AppendData(buffer, 0, read);
            await dest.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            long percent = received * 100 / ExpectedBytes;
            if (percent != previousPercent) { progress?.Report(new("Downloading upstream build kit", percent)); previousPercent = percent; }
        }
        if (received != ExpectedBytes || !DigestMatches(hasher.GetHashAndReset(), ExpectedHash))
            throw new InvalidDataException("Build-kit size or SHA-256 verification failed. No kit was installed.");
    }

    internal static string TargetDirectory(string parent) => Path.Combine(Path.GetFullPath(parent), "AO2DC-kit-" + Version);
    private static void CheckFreeSpace(string directory, long needed)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(directory)) ?? throw new IOException("Choose a local drive.");
        if (root.StartsWith(@"\\")) throw new IOException("Choose a local installation folder, not a network share.");
        if (new DriveInfo(root).AvailableFreeSpace < needed)
            throw new IOException("Not enough free disk space for the build-kit download or extraction.");
    }

    internal static async Task<string> InstallAsync(string parent, IProgress<KitProgress>? progress, CancellationToken cancellation, Action<string>? log = null)
    {
        parent = Path.GetFullPath(parent);
        if (!Directory.Exists(parent)) throw new IOException("Choose an existing local destination folder.");
        for (DirectoryInfo? dir = new(parent); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Choose a destination without linked or redirected folders.");
        string target = TargetDirectory(parent);
        if (target.Length > MaxProjectPath) throw new IOException("Choose a shorter destination (upstream build path limit: 96 characters).");
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("This kit destination already exists. Select its folder manually or choose another destination. No existing files were replaced.");
        CheckFreeSpace(parent, ExpectedBytes + Reserve);
        string stage = Path.Combine(parent, ".ao2dc-kit-" + Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(stage, "Ao2TDC-win64.zip");
        string unpacked = Path.Combine(stage, "unpacked");
        Directory.CreateDirectory(stage);
        log?.Invoke("Build-kit staging folder: " + stage);
        try
        {
            await DownloadVerified(archive, progress, cancellation).ConfigureAwait(false);
            log?.Invoke("Pinned upstream 1.7 archive SHA-256 matched: " + ExpectedHash);
            progress?.Report(new("Verifying and unpacking build kit", 0));
            using (var zip = ZipFile.OpenRead(archive))
            {
                var plan = InspectArchive(zip, MaxUnpackedBytes, cancellation);
                CheckFreeSpace(parent, plan.TotalBytes + Reserve);
                await ExtractPlan(plan, unpacked, progress, cancellation).ConfigureAwait(false);
            }
            string root = FindProjectRoot(unpacked);
            string relative = Path.GetRelativePath(unpacked, root);
            string finalProject = Path.GetFullPath(Path.Combine(target, relative));
            if (finalProject.Length > MaxProjectPath) throw new IOException("Extracted project path exceeds 96 characters; choose a shorter folder.");
            cancellation.ThrowIfCancellationRequested();
            // Rename a verified, complete staging directory into a new destination. Never replace an existing installation.
            Directory.Move(unpacked, target);
            try { File.Delete(archive); Directory.Delete(stage); }
            catch (IOException) { log?.Invoke("Temporary archive or staging folder retained: " + stage); }
            catch (UnauthorizedAccessException) { log?.Invoke("Temporary archive or staging folder retained: " + stage); }
            log?.Invoke("Verified upstream kit prepared: " + finalProject);
            return finalProject;
        }
        catch
        {
            // Do not delete any user files or wipe potentially useful partial data.
            log?.Invoke("Incomplete kit staging files retained at: " + stage);
            throw;
        }
    }

    private sealed record PlannedEntry(ZipArchiveEntry Entry, string Name, bool Directory);
    private sealed record ArchivePlan(IReadOnlyList<PlannedEntry> Entries, long TotalBytes);

    private static ArchivePlan InspectArchive(ZipArchive zip, long maxBytes, CancellationToken cancellation)
    {
        if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries) throw new InvalidDataException("Unreasonable number of build-kit archive entries.");
        var entries = new List<PlannedEntry>();
        var kinds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // true = directory
        var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            int mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || mode is not (0 or 0x4000 or 0x8000))
                throw new InvalidDataException("Linked or special files are not permitted inside the build-kit ZIP.");
            string raw = entry.FullName.Replace('\\', '/');
            bool directory = raw.EndsWith('/') || mode == 0x4000 || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0;
            string name = directory ? raw.TrimEnd('/') : raw;
            string[] parts = name.Split('/');
            if (parts.Length > 64 || name.Length > 1024 || parts.Any(p => !SafeComponent(p)))
                throw new InvalidDataException("Unsafe archive path.");
            if (!explicitNames.Add(name)) throw new InvalidDataException("Duplicate archive path.");
            string current = "";
            for (int i = 0; i < parts.Length; i++)
            {
                current = i == 0 ? parts[i] : current + "/" + parts[i];
                bool kind = i < parts.Length - 1 || directory;
                if (kinds.TryGetValue(current, out bool existing) && existing != kind)
                    throw new InvalidDataException("Archive file/directory collision.");
                kinds[current] = kind;
            }
            if (directory && entry.Length != 0) throw new InvalidDataException("Archive directory contains unexpected data.");
            if (!directory)
            {
                if (entry.Length < 0 || entry.Length > maxBytes - total) throw new InvalidDataException("Build-kit ZIP exceeds the permitted unpacked size.");
                total += entry.Length;
            }
            entries.Add(new(entry, name, directory));
        }
        return new(entries, total);
    }

    private static bool SafeComponent(string name)
    {
        if (name.Length == 0 || name.Length > 255 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))) return false;
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]));
    }

    private static async Task ExtractPlan(ArchivePlan plan, string destination, IProgress<KitProgress>? progress, CancellationToken cancellation)
    {
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Extraction destination must be new.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        long done = 0, previousPercent = -1;
        byte[] buffer = new byte[1024 * 1024];
        foreach (var item in plan.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(Path.Combine(root, item.Name.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ZIP path escapes the destination.");
            if (item.Directory) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = item.Entry.Open();
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true);
            long written = 0;
            while (true)
            {
                int n = await input.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false);
                if (n == 0) break;
                written += n;
                if (written > item.Entry.Length) throw new InvalidDataException("Archive entry exceeds declared size.");
                await output.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                done += n;
                long percent = plan.TotalBytes == 0 ? 100 : done * 100 / plan.TotalBytes;
                if (percent != previousPercent) { progress?.Report(new("Unpacking verified build kit", percent)); previousPercent = percent; }
            }
            if (written != item.Entry.Length) throw new InvalidDataException("Archive entry is truncated.");
        }
        progress?.Report(new("Build kit extracted", 100));
    }

    // Entry point for synthetic-fixture tests. Production uses the same inspection and extraction.
    internal static async Task ExtractArchiveAsync(ZipArchive zip, string destination, long maxBytes, CancellationToken cancellation = default)
    {
        var plan = InspectArchive(zip, maxBytes, cancellation);
        await ExtractPlan(plan, destination, null, cancellation).ConfigureAwait(false);
    }

    internal static string FindProjectRoot(string extracted)
    {
        // Accept root or up to two wrapper directories, without walking arbitrary depths.
        var candidates = new List<string> { extracted };
        var children = Directory.GetDirectories(extracted);
        candidates.AddRange(children);
        foreach (var child in children) candidates.AddRange(Directory.GetDirectories(child));
        var matches = candidates.Where(p =>
            File.Exists(Path.Combine(p, "build_from_dump.bat")) &&
            File.Exists(Path.Combine(p, "ao2dc_manifest.toml")) &&
            File.Exists(Path.Combine(p, "thirdparty", "rexglue-sdk", "CMakeLists.txt"))).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Archive does not contain one complete upstream build-kit root. Use manual setup.");
        return matches[0];
    }
}



