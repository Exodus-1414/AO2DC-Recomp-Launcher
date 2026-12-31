using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace AO2DCLauncher;

// Read-only Xbox DVD filesystem importer. No disc modifications or game code generation.
internal static class DiscImage
{
    private const int Sector = 2048;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MICROSOFT*XBOX*MEDIA");
    private sealed record Entry(string Path, long Offset, long Length, bool Directory);

    public static void Extract(string image, string destination, IProgress<double>? progress = null)
    {
        using var source = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Import destination must not exist.");
        List<Entry>? entries = null;
        // Trimmed XISO and common retail Xbox 360 XGD3/XGD2 game partitions.
        foreach (long partition in new long[] { 0, 0x02080000, 0x0FD90000 })
        {
            if (partition + 33 * Sector > source.Length) continue;
            var descriptor = new byte[Sector];
            source.Position = partition + 32 * Sector;
            source.ReadExactly(descriptor);
            if (!descriptor.AsSpan(0, Magic.Length).SequenceEqual(Magic) ||
                !descriptor.AsSpan(Sector - Magic.Length).SequenceEqual(Magic)) continue;
            var candidate = new List<Entry>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<long>();
            ReadDirectory(U32(descriptor, 20), U32(descriptor, 24), "", 0);
            if (!candidate.Any(x => !x.Directory && x.Path.Equals("default.xex", StringComparison.OrdinalIgnoreCase)))
                continue;
            entries = candidate;
            break;

            long Extent(uint sector, uint size)
            {
                long offset = checked(partition + (long)sector * Sector);
                if (offset < partition || offset > source.Length || size > source.Length - offset)
                    throw new InvalidDataException("Disc extent exceeds the image.");
                return offset;
            }
            void ReadDirectory(uint sector, uint size, string parent, int depth)
            {
                if (size == 0) return;
                if (depth > 64 || size > 32 * 1024 * 1024)
                    throw new InvalidDataException("Unsupported directory size or depth.");
                long offset = Extent(sector, size);
                if (!directories.Add(offset)) throw new InvalidDataException("Repeated directory extent.");
                var table = new byte[checked((int)size)];
                source.Position = offset;
                source.ReadExactly(table);
                var pending = new Stack<int>();
                var seen = new HashSet<int>();
                pending.Push(0);
                while (pending.Count > 0)
                {
                    int p = pending.Pop();
                    if (!seen.Add(p) || p < 0 || p > table.Length - 14)
                        throw new InvalidDataException("Invalid directory tree.");
                    int len = table[p + 13];
                    if (len == 0 || p + 14 + len > table.Length)
                        throw new InvalidDataException("Invalid disc filename.");
                    string name = Encoding.Latin1.GetString(table, p + 14, len);
                    ValidateName(name);
                    string relative = Path.Combine(parent, name);
                    if (!paths.Add(relative) || candidate.Count >= 250000)
                        throw new InvalidDataException("Duplicate path or too many entries.");
                    uint dataSector = U32(table, p + 4);
                    uint dataSize = U32(table, p + 8);
                    bool directory = (table[p + 12] & 0x10) != 0;
                    long dataOffset = dataSize == 0 ? 0 : Extent(dataSector, dataSize);
                    candidate.Add(new Entry(relative, dataOffset, dataSize, directory));
                    if (directory) ReadDirectory(dataSector, dataSize, relative, depth + 1);
                    int left = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(p, 2)) * 4;
                    int right = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(p + 2, 2)) * 4;
                    if (left != 0) pending.Push(left);
                    if (right != 0) pending.Push(right);
                }
            }
        }
        if (entries is null)
            throw new InvalidDataException("No supported Xbox 360 game partition found. Try an extracted disc folder instead.");
        long total = entries.Where(e => !e.Directory).Sum(e => e.Length), done = 0;
        if (total > source.Length) throw new InvalidDataException("Disc file sizes exceed the image size.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        byte[] buffer = new byte[1024 * 1024];
        long lastReport = -1;
        foreach (var entry in entries)
        {
            string target = Path.GetFullPath(Path.Combine(root, entry.Path));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unsafe disc path.");
            if (entry.Directory) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.Position = entry.Offset;
            long remaining = entry.Length;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, buffer.Length);
                source.ReadExactly(buffer.AsSpan(0, count));
                output.Write(buffer, 0, count);
                done += count; remaining -= count;
                long percent = total == 0 ? 100 : done * 100 / total;
                if (percent != lastReport) { progress?.Report(percent); lastReport = percent; }
            }
        }
        progress?.Report(100);
    }

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static void ValidateName(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)) ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                "123456789¹²³".Contains(stem[3])))
            throw new InvalidDataException("Unsafe disc filename.");
    }
}
