using System.Numerics;
using System.Runtime.InteropServices;

namespace AloCore;

public enum BillboardMode : uint
{
    Disable, Parallel, Face, ZAxisView, ZAxisLight, ZAxisWind, SunlightGlow, Sun
}

public enum ShaderParamType { Int, Float, Float3, Texture, Float4 }

public enum LightKind : uint { Omni, Directional, Spot }

/// <summary>The 144-byte vertex stored in chunk 0x10007 (Alamo MASTER_VERTEX).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 UV0, UV1, UV2, UV3;
    public Vector3 Tangent;
    public Vector3 Binormal;
    public Vector4 Color;
    public Vector4 Unused;
    public uint Bone0, Bone1, Bone2, Bone3;
    public float Weight0, Weight1, Weight2, Weight3;

    public const int Size = 144;
    public const int OldSize = 128; // chunk 0x10005: same layout without "Unused"
}

public sealed class Bone
{
    static int _nextId;
    /// <summary>Identity that survives renames, re-sorting and undo snapshots (used to keep animations linked).</summary>
    public int Id = Interlocked.Increment(ref _nextId);
    public static int NewId() => Interlocked.Increment(ref _nextId);

    public string Name = "BONE";
    public int Parent = -1;
    public bool Visible = true;
    public BillboardMode Billboard;
    /// <summary>Transform relative to the parent bone (row-vector convention, translation in M41..M43).</summary>
    public Matrix4x4 Relative = Matrix4x4.Identity;

    // round-trip details
    internal bool HasBillboardField = true;   // chunk 0x206 (true) or 0x205 (false)
    internal uint VisibleRaw = 1;
    internal byte[]? RawName;
    internal byte[]? DataTail;

    public Bone Clone()
    {
        var b = (Bone)MemberwiseClone();
        return b;
    }

    public override string ToString() => Name;
}

public sealed class ShaderParam
{
    public ShaderParamType Type;
    public string Name = "";
    public int Int;
    public float Float;
    public Vector3 Float3;
    public Vector4 Float4;
    public string Texture = "";

    internal List<MiniChunk>? RawMinis; // original layout, reused while unchanged
    internal string? RawSignature;

    public ShaderParam() { }
    public ShaderParam(ShaderParamType type, string name) { Type = type; Name = name; }

    public ShaderParam Clone()
    {
        var p = (ShaderParam)MemberwiseClone();
        return p;
    }

    internal string Signature() => $"{Type}|{Name}|{Int}|{BitConverter.SingleToInt32Bits(Float)}|{Float3}|{Float4}|{Texture}";

    public string ValueText => Type switch
    {
        ShaderParamType.Int => Int.ToString(),
        ShaderParamType.Float => Float.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
        ShaderParamType.Float3 => Fmt(Float3.X, Float3.Y, Float3.Z),
        ShaderParamType.Float4 => Fmt(Float4.X, Float4.Y, Float4.Z, Float4.W),
        _ => Texture,
    };

    static string Fmt(params float[] f) => string.Join(", ", f.Select(x => x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)));
}

public sealed class SubMesh
{
    public string Shader = "MeshGloss.fx";
    public List<ShaderParam> Params = new();
    public string VertexFormat = "alD3dVertNU2";
    public Vertex[] Vertices = Array.Empty<Vertex>();
    public ushort[] Indices = Array.Empty<ushort>();
    /// <summary>Skin map: vertex bone indices index into this list, which holds model bone indices. Null when not skinned.</summary>
    public List<int>? SkinMap;

    /// <summary>Original collision tree (chunk 0x1200). Reused as-is unless the geometry changed.</summary>
    public ChunkNode? CollisionTree;
    /// <summary>Set whenever vertices/indices change so the collision tree gets rebuilt on save.</summary>
    public bool GeometryDirty;

    internal bool OldVertexLayout;
    internal byte[]? RawShaderName, RawFormatName, CountsTail;
    internal List<ChunkNode> ExtraMaterialChunks = new();
    internal List<ChunkNode> ExtraDataChunks = new();

    public int TriangleCount => Indices.Length / 3;
    public bool IsSkinned => SkinMap is { Count: > 0 };

    public ShaderParam? GetParam(string name) => Params.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public SubMesh Clone()
    {
        var s = (SubMesh)MemberwiseClone();
        s.Params = Params.Select(p => p.Clone()).ToList();
        s.Vertices = (Vertex[])Vertices.Clone();
        s.Indices = (ushort[])Indices.Clone();
        s.SkinMap = SkinMap?.ToList();
        s.CollisionTree = CollisionTree?.Clone();
        s.ExtraMaterialChunks = ExtraMaterialChunks.Select(c => c.Clone()).ToList();
        s.ExtraDataChunks = ExtraDataChunks.Select(c => c.Clone()).ToList();
        return s;
    }
}

public abstract class SceneObject
{
    public string Name = "";
    /// <summary>Bone this object is connected to, or -1 when it has no connection.</summary>
    public int Bone = -1;
    internal byte[]? RawName;
    public abstract SceneObject CloneObject();
    public override string ToString() => Name;
}

public sealed class Mesh : SceneObject
{
    public Vector3 BoundsMin, BoundsMax;
    public bool Hidden;
    public bool Collidable;
    public List<SubMesh> SubMeshes = new();

    internal uint Unknown402;
    internal uint HiddenRaw, CollidableRaw;
    internal byte[]? InfoTail;
    internal List<ChunkNode> ExtraChunks = new();

    public int VertexCount => SubMeshes.Sum(s => s.Vertices.Length);
    public int TriangleCount => SubMeshes.Sum(s => s.TriangleCount);

    public override SceneObject CloneObject() => Clone();
    public Mesh Clone()
    {
        var m = (Mesh)MemberwiseClone();
        m.SubMeshes = SubMeshes.Select(s => s.Clone()).ToList();
        m.ExtraChunks = ExtraChunks.Select(c => c.Clone()).ToList();
        return m;
    }

    public void RecalculateBounds()
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var s in SubMeshes)
            foreach (var v in s.Vertices) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
        if (min.X > max.X) { min = max = Vector3.Zero; }
        BoundsMin = min; BoundsMax = max;
    }
}

public sealed class Light : SceneObject
{
    public LightKind Kind;
    public Vector3 Color = Vector3.One;
    public float Intensity = 1;
    public float FarAttenuationEnd, FarAttenuationStart, HotspotSize, FalloffSize;
    internal byte[]? DataTail;

    public override SceneObject CloneObject() => (Light)MemberwiseClone();
}

public sealed class Proxy
{
    public string Name = "PROXY";
    public int Bone;
    public bool Hidden;
    public bool AltDecreaseStayHidden;

    internal bool HasHiddenField, HasAltField;
    internal byte[]? RawName;
    internal uint HiddenRaw, AltRaw;

    public Proxy Clone() => (Proxy)MemberwiseClone();
    public override string ToString() => Name;
}

/// <summary>Universe at War dazzle. Kept as raw mini chunks; only the bone reference is interpreted.</summary>
public sealed class Dazzle
{
    public List<MiniChunk> Minis = new();
    public string Name => Minis.FirstOrDefault(m => m.Type == 11) is { } m ? Bin.Str(m.Data) : "DAZZLE";
    public int Bone
    {
        get => Minis.FirstOrDefault(m => m.Type == 10) is { } m ? (int)Bin.U32(m.Data, 0) : 0;
        set { if (Minis.FirstOrDefault(m => m.Type == 10) is { } m) Bin.PutU32(m.Data, 0, (uint)value); }
    }
    public Dazzle Clone() => new() { Minis = Minis.Select(m => new MiniChunk(m.Type, (byte[])m.Data.Clone())).ToList() };
}

public sealed class AloModel
{
    public List<Bone> Bones = new();
    /// <summary>Meshes and lights in file order. Connections refer to positions in this list.</summary>
    public List<SceneObject> Objects = new();
    public List<Proxy> Proxies = new();
    public List<Dazzle> Dazzles = new();
    /// <summary>Turret models placed on bones. Kept with the model for undo, but not part of the ALO file.</summary>
    public List<TurretAttachment> Turrets = new();

    /// <summary>Total scale applied with Scale Model since loading; animations get the same factor when saved.</summary>
    public float AnimationScale = 1f;

    /// <summary>Problems found while loading (corrupt references and the like).</summary>
    public List<string> LoadWarnings = new();

    internal byte[]? SkeletonTail;
    internal bool HasDazzleCount;
    internal List<(int obj, int bone)>? OriginalConnections;
    internal List<ChunkNode> ExtraTopChunks = new();

    public IEnumerable<Mesh> Meshes => Objects.OfType<Mesh>();
    public IEnumerable<Light> Lights => Objects.OfType<Light>();

    public AloModel Clone()
    {
        var m = (AloModel)MemberwiseClone();
        m.Bones = Bones.Select(b => b.Clone()).ToList();
        m.Objects = Objects.Select(o => o.CloneObject()).ToList();
        m.Proxies = Proxies.Select(p => p.Clone()).ToList();
        m.Dazzles = Dazzles.Select(d => d.Clone()).ToList();
        m.Turrets = Turrets.ToList();
        m.OriginalConnections = OriginalConnections?.ToList();
        m.LoadWarnings = LoadWarnings.ToList();
        m.ExtraTopChunks = ExtraTopChunks.Select(c => c.Clone()).ToList();
        return m;
    }

    public int FindBone(string name) => Bones.FindIndex(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Absolute (model-space) transform of every bone.</summary>
    public Matrix4x4[] ComputeAbsoluteTransforms()
    {
        var abs = new Matrix4x4[Bones.Count];
        for (int i = 0; i < Bones.Count; i++)
        {
            var b = Bones[i];
            abs[i] = b.Parent >= 0 && b.Parent < i ? b.Relative * abs[b.Parent] : b.Relative;
        }
        return abs;
    }

    public Matrix4x4 AbsoluteTransform(int bone)
    {
        var m = Matrix4x4.Identity;
        int guard = 0;
        while (bone >= 0 && bone < Bones.Count && guard++ < 4096)
        {
            m *= Bones[bone].Relative;
            bone = Bones[bone].Parent;
        }
        return m;
    }

    public IEnumerable<int> Children(int bone)
    {
        for (int i = 0; i < Bones.Count; i++) if (Bones[i].Parent == bone) yield return i;
    }

    public bool IsAncestor(int ancestor, int bone)
    {
        int guard = 0;
        for (int b = Bones[bone].Parent; b >= 0 && guard++ < 4096; b = Bones[b].Parent)
            if (b == ancestor) return true;
        return false;
    }
}
