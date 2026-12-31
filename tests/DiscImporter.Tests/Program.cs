using AO2DCLauncher;
using System.Buffers.Binary;
using System.Text;

string root = Path.Combine(Path.GetTempPath(), "ao2dc-import-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    const int Sector = 2048;
    byte[] image = new byte[40 * Sector];
    byte[] magic = Encoding.ASCII.GetBytes("MICROSOFT*XBOX*MEDIA");
    magic.CopyTo(image, 32 * Sector);
    magic.CopyTo(image, 33 * Sector - magic.Length);
    void U32(int p, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(p, 4), value);
    void U16(int p, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(p, 2), value);
    void Entry(int p, string name, uint sector, uint len, bool dir = false)
    {
        U32(p + 4, sector); U32(p + 8, len);
        image[p + 12] = dir ? (byte)16 : (byte)0;
        image[p + 13] = (byte)name.Length;
        Encoding.ASCII.GetBytes(name).CopyTo(image, p + 14);
    }
    U32(32 * Sector + 20, 33); U32(32 * Sector + 24, Sector);
    int dir = 33 * Sector;
    U16(dir + 2, 8);
    Entry(dir, "default.xex", 35, 3);
    Entry(dir + 32, "Data", 34, Sector, true);
    Entry(34 * Sector, "test.txt", 36, 3);
    Encoding.ASCII.GetBytes("abc").CopyTo(image, 35 * Sector);
    Encoding.ASCII.GetBytes("xyz").CopyTo(image, 36 * Sector);
    string iso = Path.Combine(root, "synthetic.iso");
    File.WriteAllBytes(iso, image);
    string output = Path.Combine(root, "out");
    DiscImage.Extract(iso, output);
    if (File.ReadAllText(Path.Combine(output, "default.xex")) != "abc" ||
        File.ReadAllText(Path.Combine(output, "Data", "test.txt")) != "xyz" ||
        !File.ReadAllBytes(iso).SequenceEqual(image))
        throw new Exception("Extraction or read-only test failed.");

    // A sparse retail-style synthetic partition also exercises relative sectors.
    string retail = Path.Combine(root, "retail-synthetic.iso");
    using (var stream = File.Create(retail)) { stream.Position = 0x02080000; stream.Write(image); }
    DiscImage.Extract(retail, Path.Combine(root, "retail-out"));
    if (File.ReadAllText(Path.Combine(root, "retail-out", "Data", "test.txt")) != "xyz")
        throw new Exception("Partition offset test failed.");

    void Reject(string label)
    {
        File.WriteAllBytes(iso, image);
        string bad = Path.Combine(root, label);
        try { DiscImage.Extract(iso, bad); }
        catch (InvalidDataException) { if (Directory.Exists(bad)) throw new Exception("Malformed input created output."); return; }
        throw new Exception("Accepted malformed input: " + label);
    }
    U32(dir + 4, 999999);
    Reject("out-of-bounds");
    U32(dir + 4, 35);
    Entry(34 * Sector, "../escape", 36, 3);
    Reject("unsafe-path");
    Entry(34 * Sector, "test.txt", 36, 3);
    U16(dir + 32 + 2, 8);
    Reject("cycle");
    Console.WriteLine("Synthetic disc importer tests passed.");
}
finally { Directory.Delete(root, true); }
