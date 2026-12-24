using System.Text;

namespace AloCore;

/// <summary>Read-only access to Petroglyph MEG archives (format v1, and unencrypted v2/v3).</summary>
public sealed class MegArchive
{
    public sealed record Entry(string Name, long Start, uint Size);

    public string Path { get; }
    public IReadOnlyList<Entry> Entries => _entries;
    readonly List<Entry> _entries = new();
    readonly Dictionary<string, Entry> _byName = new(StringComparer.OrdinalIgnoreCase);

    public MegArchive(string path)
    {
        Path = path;
        using var fs = File.OpenRead(path);
        using var r = new BinaryReader(fs, Encoding.ASCII);
        uint a = r.ReadUInt32();
        int version = 1;
        uint numStrings, numFiles;
        if (a == 0xFFFFFFFF || a == 0x8FFFFFFF)
        {
            if (a == 0x8FFFFFFF) throw new NotSupportedException("Encrypted MEG archives are not supported.");
            r.ReadUInt32();               // 0x3F7D70A4
            r.ReadUInt32();               // data start
            numStrings = r.ReadUInt32();
            numFiles = r.ReadUInt32();
            r.ReadUInt32();               // string table size
            version = 2;
        }
        else
        {
            numStrings = a;
            numFiles = r.ReadUInt32();
        }

        var names = new string[numStrings];
        for (int i = 0; i < numStrings; i++)
        {
            int len = r.ReadUInt16();
            names[i] = Encoding.ASCII.GetString(r.ReadBytes(len));
        }

        // v3 records start with a 16-bit flags field; detect by probing the first record
        long recStart = fs.Position;
        if (version == 2 && numFiles > 0)
        {
            fs.Position = recStart;
            ushort flags = r.ReadUInt16();
            fs.Position = recStart;
            if (flags == 0 && LooksLikeV3(r, numFiles, numStrings, fs.Length)) version = 3;
            fs.Position = recStart;
        }

        for (int i = 0; i < numFiles; i++)
        {
            uint size, start, nameIndex;
            if (version == 3)
            {
                r.ReadUInt16(); r.ReadUInt32(); r.ReadUInt32();
                size = r.ReadUInt32(); start = r.ReadUInt32(); nameIndex = r.ReadUInt16();
            }
            else
            {
                r.ReadUInt32(); r.ReadUInt32();
                size = r.ReadUInt32(); start = r.ReadUInt32(); nameIndex = r.ReadUInt32();
            }
            if (nameIndex >= numStrings) continue;
            var e = new Entry(names[nameIndex].Replace('/', '\\'), start, size);
            _entries.Add(e);
            _byName.TryAdd(e.Name, e);
        }
    }

    static bool LooksLikeV3(BinaryReader r, uint numFiles, uint numStrings, long fileLen)
    {
        r.ReadUInt16(); r.ReadUInt32(); r.ReadUInt32();
        uint size = r.ReadUInt32(), start = r.ReadUInt32();
        ushort nameIndex = r.ReadUInt16();
        return nameIndex < numStrings && (long)start + size <= fileLen;
    }

    public Entry? Find(string name) => _byName.TryGetValue(name.Replace('/', '\\'), out var e) ? e : null;

    public byte[] Read(Entry e)
    {
        using var fs = File.OpenRead(Path);
        fs.Position = e.Start;
        var buf = new byte[e.Size];
        fs.ReadExactly(buf);
        return buf;
    }
}
