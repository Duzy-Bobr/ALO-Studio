using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace AloCore;

/// <summary>
/// One node of an Alamo chunk file. A chunk is either a container (high bit of the
/// size field set) holding child chunks, or a data chunk holding raw bytes.
/// Data chunks may themselves hold "mini chunks" (1 byte type, 1 byte size).
/// </summary>
public sealed class ChunkNode
{
    public uint Type;
    public bool IsContainer;
    public List<ChunkNode> Children = new();
    public byte[] Data = Array.Empty<byte>();

    public ChunkNode() { }
    public ChunkNode(uint type, byte[] data) { Type = type; Data = data; }
    public ChunkNode(uint type, IEnumerable<ChunkNode> children)
    {
        Type = type;
        IsContainer = true;
        Children.AddRange(children);
    }

    public ChunkNode? Find(uint type) => Children.FirstOrDefault(c => c.Type == type);

    public ChunkNode Clone()
    {
        var n = new ChunkNode { Type = Type, IsContainer = IsContainer, Data = (byte[])Data.Clone() };
        foreach (var c in Children) n.Children.Add(c.Clone());
        return n;
    }

    public override string ToString() => $"0x{Type:X} {(IsContainer ? $"[{Children.Count}]" : $"{Data.Length}b")}";

    // ---------------------------------------------------------------- parsing

    public static List<ChunkNode> ParseAll(byte[] buffer) => Parse(buffer, 0, buffer.Length);

    public static List<ChunkNode> Parse(byte[] buf, int offset, int end)
    {
        var list = new List<ChunkNode>();
        while (offset < end)
        {
            if (end - offset < 8) throw new InvalidDataException($"Truncated chunk header at 0x{offset:X}");
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset + 4));
            offset += 8;
            bool container = (size & 0x80000000) != 0;
            int len = (int)(size & 0x7FFFFFFF);
            if (offset + len > end) throw new InvalidDataException($"Chunk 0x{type:X} at 0x{offset - 8:X} overruns its parent");
            var node = new ChunkNode { Type = type, IsContainer = container };
            if (container) node.Children = Parse(buf, offset, offset + len);
            else node.Data = buf.AsSpan(offset, len).ToArray();
            list.Add(node);
            offset += len;
        }
        return list;
    }

    // ---------------------------------------------------------------- writing

    public int TotalSize => 8 + PayloadSize;
    public int PayloadSize => IsContainer ? Children.Sum(c => c.TotalSize) : Data.Length;

    public void Write(Stream s)
    {
        Span<byte> hdr = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr, Type);
        uint size = (uint)PayloadSize;
        if (IsContainer) size |= 0x80000000;
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..], size);
        s.Write(hdr);
        if (IsContainer) foreach (var c in Children) c.Write(s);
        else s.Write(Data);
    }

    public static byte[] Serialize(IEnumerable<ChunkNode> nodes)
    {
        using var ms = new MemoryStream();
        foreach (var n in nodes) n.Write(ms);
        return ms.ToArray();
    }
}

public sealed class MiniChunk
{
    public byte Type;
    public byte[] Data;
    public MiniChunk(byte type, byte[] data) { Type = type; Data = data; }

    public static List<MiniChunk> Parse(byte[] data)
    {
        var list = new List<MiniChunk>();
        int o = 0;
        while (o < data.Length)
        {
            if (data.Length - o < 2) throw new InvalidDataException("Truncated mini chunk");
            byte t = data[o], s = data[o + 1];
            o += 2;
            if (o + s > data.Length) throw new InvalidDataException("Mini chunk overruns its chunk");
            list.Add(new MiniChunk(t, data.AsSpan(o, s).ToArray()));
            o += s;
        }
        return list;
    }

    public static byte[] Build(IEnumerable<MiniChunk> minis)
    {
        using var ms = new MemoryStream();
        foreach (var m in minis)
        {
            if (m.Data.Length > 255) throw new InvalidDataException($"Mini chunk {m.Type} is longer than 255 bytes");
            ms.WriteByte(m.Type);
            ms.WriteByte((byte)m.Data.Length);
            ms.Write(m.Data);
        }
        return ms.ToArray();
    }
}

/// <summary>Little-endian helpers for chunk payloads.</summary>
public static class Bin
{
    public static readonly Encoding Latin1 = Encoding.Latin1;

    public static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o));
    public static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o));
    public static float F32(byte[] d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o));
    public static Vector3 V3(byte[] d, int o) => new(F32(d, o), F32(d, o + 4), F32(d, o + 8));
    public static Vector4 V4(byte[] d, int o) => new(F32(d, o), F32(d, o + 4), F32(d, o + 8), F32(d, o + 12));

    public static void PutI32(byte[] d, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(o), v);
    public static void PutU32(byte[] d, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(o), v);
    public static void PutF32(byte[] d, int o, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o), v);
    public static void PutV3(byte[] d, int o, Vector3 v) { PutF32(d, o, v.X); PutF32(d, o + 4, v.Y); PutF32(d, o + 8, v.Z); }
    public static void PutV4(byte[] d, int o, Vector4 v) { PutF32(d, o, v.X); PutF32(d, o + 4, v.Y); PutF32(d, o + 8, v.Z); PutF32(d, o + 12, v.W); }

    public static byte[] U32Bytes(uint v) { var b = new byte[4]; PutU32(b, 0, v); return b; }
    public static byte[] F32Bytes(float v) { var b = new byte[4]; PutF32(b, 0, v); return b; }
    public static byte[] V3Bytes(Vector3 v) { var b = new byte[12]; PutV3(b, 0, v); return b; }
    public static byte[] V4Bytes(Vector4 v) { var b = new byte[16]; PutV4(b, 0, v); return b; }

    /// <summary>Reads a NUL-terminated string. Anything after the first NUL is ignored.</summary>
    public static string Str(byte[] d)
    {
        int n = Array.IndexOf(d, (byte)0);
        return Latin1.GetString(d, 0, n < 0 ? d.Length : n);
    }

    public static byte[] StrBytes(string s)
    {
        var b = new byte[Latin1.GetByteCount(s) + 1];
        Latin1.GetBytes(s, 0, s.Length, b, 0);
        return b;
    }

    /// <summary>
    /// Writes a string keeping the original byte layout when the text is unchanged
    /// (some exporters leave garbage after the terminator), otherwise a clean NUL-terminated string.
    /// </summary>
    public static byte[] StrBytes(string s, byte[]? original)
        => original != null && Str(original) == s ? original : StrBytes(s);
}
