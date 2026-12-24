using System.Numerics;
using System.Runtime.InteropServices;

namespace AloCore;

/// <summary>Reads and writes Alamo model (.ALO) files.</summary>
public static class AloFile
{
    // chunk ids
    const uint Skeleton = 0x200, SkeletonInfo = 0x201, BoneChunk = 0x202, BoneName = 0x203, BoneData = 0x205, BoneDataBillboard = 0x206;
    const uint MeshChunk = 0x400, MeshName = 0x401, MeshInfo = 0x402;
    const uint SubMeshData = 0x10000, SubMeshCounts = 0x10001, VertexFormat = 0x10002, Indices = 0x10004, OldVertices = 0x10005, SkinMap = 0x10006, Vertices = 0x10007;
    const uint Material = 0x10100, ShaderName = 0x10101;
    const uint ParamInt = 0x10102, ParamFloat = 0x10103, ParamFloat3 = 0x10104, ParamTexture = 0x10105, ParamFloat4 = 0x10106;
    public const uint CollisionTreeChunk = 0x1200;
    const uint LightChunk = 0x1300, LightName = 0x1301, LightData = 0x1302;
    const uint Connections = 0x600, ConnInfo = 0x601, Connection = 0x602, ProxyChunk = 0x603, DazzleChunk = 0x604;
    const uint ParticleSystem = 0x900;

    public static AloModel Load(string path) => Load(File.ReadAllBytes(path));

    public static AloModel Load(byte[] data)
    {
        var top = ChunkNode.ParseAll(data);
        if (top.Any(c => c.Type == ParticleSystem))
            throw new NotSupportedException("This ALO is a particle system, not a model. Only models can be edited.");
        if (top.Count == 0 || top[0].Type != Skeleton)
            throw new InvalidDataException("Not an Alamo model: the file does not start with a skeleton chunk.");

        var model = new AloModel();
        foreach (var node in top)
        {
            switch (node.Type)
            {
                case Skeleton: ReadSkeleton(model, node); break;
                case MeshChunk: model.Objects.Add(ReadMesh(node)); break;
                case LightChunk: model.Objects.Add(ReadLight(node)); break;
                case Connections: ReadConnections(model, node); break;
                default: model.ExtraTopChunks.Add(node); break;
            }
        }
        return model;
    }

    // ================================================================ reading

    static void ReadSkeleton(AloModel model, ChunkNode node)
    {
        int declared = 0;
        foreach (var c in node.Children)
        {
            if (c.Type == SkeletonInfo)
            {
                model.SkeletonTail = c.Data.Length > 4 ? c.Data[4..] : null;
                declared = c.Data.Length >= 4 ? Bin.I32(c.Data, 0) : 0;
            }
            else if (c.Type == BoneChunk) model.Bones.Add(ReadBone(c));
        }
        if (declared != model.Bones.Count)
            model.LoadWarnings.Add($"Skeleton declares {declared} bones but contains {model.Bones.Count}.");
        for (int i = 0; i < model.Bones.Count; i++)
            if (model.Bones[i].Parent >= i)
                model.LoadWarnings.Add($"Bone {i} ({model.Bones[i].Name}) has parent {model.Bones[i].Parent}, which does not come before it.");
    }

    static Bone ReadBone(ChunkNode node)
    {
        var bone = new Bone();
        var nameChunk = node.Find(BoneName) ?? throw new InvalidDataException("Bone without name");
        bone.RawName = nameChunk.Data;
        bone.Name = Bin.Str(nameChunk.Data);

        var data = node.Find(BoneDataBillboard) ?? node.Find(BoneData) ?? throw new InvalidDataException($"Bone {bone.Name} has no data");
        var d = data.Data;
        int o = 0;
        bone.Parent = Bin.I32(d, o); o += 4;
        bone.VisibleRaw = Bin.U32(d, o); o += 4;
        bone.Visible = bone.VisibleRaw != 0;
        bone.HasBillboardField = data.Type == BoneDataBillboard;
        if (bone.HasBillboardField) { bone.Billboard = (BillboardMode)Bin.U32(d, o); o += 4; }
        var f = new float[12];
        for (int i = 0; i < 12; i++, o += 4) f[i] = Bin.F32(d, o);
        bone.Relative = FromFile(f);
        bone.DataTail = o < d.Length ? d[o..] : null;
        return bone;
    }

    /// <summary>The file stores a 3x4 column-vector matrix; convert to a row-vector Matrix4x4.</summary>
    static Matrix4x4 FromFile(float[] f) => new(
        f[0], f[4], f[8], 0,
        f[1], f[5], f[9], 0,
        f[2], f[6], f[10], 0,
        f[3], f[7], f[11], 1);

    static float[] ToFile(Matrix4x4 m) => new[]
    {
        m.M11, m.M21, m.M31, m.M41,
        m.M12, m.M22, m.M32, m.M42,
        m.M13, m.M23, m.M33, m.M43,
    };

    static Mesh ReadMesh(ChunkNode node)
    {
        var mesh = new Mesh();
        var kids = node.Children;
        for (int i = 0; i < kids.Count; i++)
        {
            var c = kids[i];
            switch (c.Type)
            {
                case MeshName:
                    mesh.RawName = c.Data; mesh.Name = Bin.Str(c.Data); break;
                case MeshInfo:
                {
                    var d = c.Data;
                    mesh.BoundsMin = Bin.V3(d, 4);
                    mesh.BoundsMax = Bin.V3(d, 16);
                    mesh.Unknown402 = Bin.U32(d, 28);
                    mesh.HiddenRaw = Bin.U32(d, 32);
                    mesh.CollidableRaw = Bin.U32(d, 36);
                    mesh.Hidden = mesh.HiddenRaw != 0;
                    mesh.Collidable = mesh.CollidableRaw != 0;
                    mesh.InfoTail = d.Length > 40 ? d[40..] : null;
                    break;
                }
                case Material:
                {
                    var sub = new SubMesh();
                    ReadMaterial(sub, c);
                    if (i + 1 < kids.Count && kids[i + 1].Type == SubMeshData) ReadSubMeshData(sub, kids[++i]);
                    mesh.SubMeshes.Add(sub);
                    break;
                }
                default:
                    mesh.ExtraChunks.Add(c); break;
            }
        }
        return mesh;
    }

    static void ReadMaterial(SubMesh sub, ChunkNode node)
    {
        foreach (var c in node.Children)
        {
            ShaderParamType? type = c.Type switch
            {
                ParamInt => ShaderParamType.Int,
                ParamFloat => ShaderParamType.Float,
                ParamFloat3 => ShaderParamType.Float3,
                ParamTexture => ShaderParamType.Texture,
                ParamFloat4 => ShaderParamType.Float4,
                _ => null,
            };
            if (c.Type == ShaderName) { sub.RawShaderName = c.Data; sub.Shader = Bin.Str(c.Data); continue; }
            if (type == null) { sub.ExtraMaterialChunks.Add(c); continue; }

            var p = new ShaderParam { Type = type.Value };
            var minis = MiniChunk.Parse(c.Data);
            foreach (var m in minis)
            {
                if (m.Type == 1) p.Name = Bin.Str(m.Data);
                else if (m.Type == 2)
                {
                    switch (p.Type)
                    {
                        case ShaderParamType.Int: p.Int = Bin.I32(m.Data, 0); break;
                        case ShaderParamType.Float: p.Float = Bin.F32(m.Data, 0); break;
                        case ShaderParamType.Float3: p.Float3 = Bin.V3(m.Data, 0); break;
                        case ShaderParamType.Float4: p.Float4 = Bin.V4(m.Data, 0); break;
                        case ShaderParamType.Texture: p.Texture = Bin.Str(m.Data); break;
                    }
                }
            }
            p.RawMinis = minis;
            p.RawSignature = p.Signature();
            sub.Params.Add(p);
        }
    }

    static void ReadSubMeshData(SubMesh sub, ChunkNode node)
    {
        foreach (var c in node.Children)
        {
            switch (c.Type)
            {
                case SubMeshCounts:
                    sub.CountsTail = c.Data.Length > 8 ? c.Data[8..] : null; break;
                case VertexFormat:
                    sub.RawFormatName = c.Data; sub.VertexFormat = Bin.Str(c.Data); break;
                case Vertices:
                    sub.Vertices = MemoryMarshal.Cast<byte, Vertex>(c.Data.AsSpan(0, c.Data.Length / Vertex.Size * Vertex.Size)).ToArray();
                    break;
                case OldVertices:
                {
                    sub.OldVertexLayout = true;
                    int n = c.Data.Length / Vertex.OldSize;
                    sub.Vertices = new Vertex[n];
                    var tmp = new byte[Vertex.Size];
                    for (int i = 0; i < n; i++)
                    {
                        Array.Clear(tmp);
                        Buffer.BlockCopy(c.Data, i * Vertex.OldSize, tmp, 0, 96);            // up to and including Color
                        Buffer.BlockCopy(c.Data, i * Vertex.OldSize + 96, tmp, 112, 32);     // bone indices + weights
                        sub.Vertices[i] = MemoryMarshal.Read<Vertex>(tmp);
                    }
                    break;
                }
                case Indices:
                    sub.Indices = MemoryMarshal.Cast<byte, ushort>(c.Data.AsSpan(0, c.Data.Length & ~1)).ToArray(); break;
                case SkinMap:
                    sub.SkinMap = MemoryMarshal.Cast<byte, int>(c.Data.AsSpan(0, c.Data.Length & ~3)).ToArray().ToList(); break;
                case CollisionTreeChunk:
                    sub.CollisionTree = c; break;
                default:
                    sub.ExtraDataChunks.Add(c); break;
            }
        }
    }

    static Light ReadLight(ChunkNode node)
    {
        var light = new Light();
        foreach (var c in node.Children)
        {
            if (c.Type == LightName) { light.RawName = c.Data; light.Name = Bin.Str(c.Data); }
            else if (c.Type == LightData)
            {
                var d = c.Data;
                light.Kind = (LightKind)Bin.U32(d, 0);
                light.Color = Bin.V3(d, 4);
                light.Intensity = Bin.F32(d, 16);
                light.FarAttenuationEnd = Bin.F32(d, 20);
                light.FarAttenuationStart = Bin.F32(d, 24);
                light.HotspotSize = Bin.F32(d, 28);
                light.FalloffSize = Bin.F32(d, 32);
                light.DataTail = d.Length > 36 ? d[36..] : null;
            }
        }
        return light;
    }

    static void ReadConnections(AloModel model, ChunkNode node)
    {
        var conns = new List<(int, int)>();
        foreach (var c in node.Children)
        {
            switch (c.Type)
            {
                case ConnInfo:
                    model.HasDazzleCount = MiniChunk.Parse(c.Data).Any(m => m.Type == 9);
                    break;
                case Connection:
                {
                    int obj = -1, bone = -1;
                    foreach (var m in MiniChunk.Parse(c.Data))
                    {
                        if (m.Type == 2) obj = Bin.I32(m.Data, 0);
                        else if (m.Type == 3) bone = Bin.I32(m.Data, 0);
                    }
                    conns.Add((obj, bone));
                    if (obj >= 0 && obj < model.Objects.Count && bone >= 0 && bone < model.Bones.Count) model.Objects[obj].Bone = bone;
                    else model.LoadWarnings.Add($"Connection of object {obj} to bone {bone} points outside the model and was dropped.");
                    break;
                }
                case ProxyChunk:
                {
                    var p = new Proxy();
                    foreach (var m in MiniChunk.Parse(c.Data))
                    {
                        switch (m.Type)
                        {
                            case 5: p.RawName = m.Data; p.Name = Bin.Str(m.Data); break;
                            case 6: p.Bone = Bin.I32(m.Data, 0); break;
                            case 7: p.HasHiddenField = true; p.HiddenRaw = Bin.U32(m.Data, 0); p.Hidden = p.HiddenRaw != 0; break;
                            case 8: p.HasAltField = true; p.AltRaw = Bin.U32(m.Data, 0); p.AltDecreaseStayHidden = p.AltRaw != 0; break;
                        }
                    }
                    if (p.Bone < 0 || p.Bone >= model.Bones.Count)
                        model.LoadWarnings.Add($"Proxy {p.Name} points to missing bone {p.Bone}.");
                    model.Proxies.Add(p);
                    break;
                }
                case DazzleChunk:
                {
                    var inner = c.IsContainer ? c.Children.FirstOrDefault() : c;
                    model.Dazzles.Add(new Dazzle { Minis = inner != null ? MiniChunk.Parse(inner.Data) : new() });
                    break;
                }
            }
        }
        model.OriginalConnections = conns;
    }

    // ================================================================ writing

    public static void Save(AloModel model, string path)
    {
        var bytes = Save(model);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, true);
    }

    public static byte[] Save(AloModel model)
    {
        var top = new List<ChunkNode> { WriteSkeleton(model) };
        foreach (var o in model.Objects)
            top.Add(o is Mesh m ? WriteMesh(m) : WriteLight((Light)o));
        top.Add(WriteConnections(model));
        top.AddRange(model.ExtraTopChunks);
        return ChunkNode.Serialize(top);
    }

    static ChunkNode WriteSkeleton(AloModel model)
    {
        var info = new byte[4 + (model.SkeletonTail?.Length ?? 124)];
        Bin.PutU32(info, 0, (uint)model.Bones.Count);
        model.SkeletonTail?.CopyTo(info, 4);
        var node = new ChunkNode(Skeleton, new[] { new ChunkNode(SkeletonInfo, info) });
        foreach (var b in model.Bones) node.Children.Add(WriteBone(b));
        return node;
    }

    static ChunkNode WriteBone(Bone b)
    {
        bool billboard = b.HasBillboardField || b.Billboard != BillboardMode.Disable;
        var d = new byte[(billboard ? 12 : 8) + 48 + (b.DataTail?.Length ?? 0)];
        int o = 0;
        Bin.PutI32(d, o, b.Parent); o += 4;
        Bin.PutU32(d, o, b.Visible == (b.VisibleRaw != 0) ? b.VisibleRaw : (b.Visible ? 1u : 0u)); o += 4;
        if (billboard) { Bin.PutU32(d, o, (uint)b.Billboard); o += 4; }
        foreach (var f in ToFile(b.Relative)) { Bin.PutF32(d, o, f); o += 4; }
        b.DataTail?.CopyTo(d, o);
        return new ChunkNode(BoneChunk, new[]
        {
            new ChunkNode(BoneName, Bin.StrBytes(b.Name, b.RawName)),
            new ChunkNode(billboard ? BoneDataBillboard : BoneData, d),
        });
    }

    static ChunkNode WriteMesh(Mesh m)
    {
        var info = new byte[40 + (m.InfoTail?.Length ?? 88)];
        Bin.PutU32(info, 0, (uint)m.SubMeshes.Count);
        Bin.PutV3(info, 4, m.BoundsMin);
        Bin.PutV3(info, 16, m.BoundsMax);
        Bin.PutU32(info, 28, m.Unknown402);
        Bin.PutU32(info, 32, m.Hidden == (m.HiddenRaw != 0) ? m.HiddenRaw : (m.Hidden ? 1u : 0u));
        Bin.PutU32(info, 36, m.Collidable == (m.CollidableRaw != 0) ? m.CollidableRaw : (m.Collidable ? 1u : 0u));
        m.InfoTail?.CopyTo(info, 40);

        var node = new ChunkNode(MeshChunk, new[]
        {
            new ChunkNode(MeshName, Bin.StrBytes(m.Name, m.RawName)),
            new ChunkNode(MeshInfo, info),
        });
        foreach (var s in m.SubMeshes)
        {
            node.Children.Add(WriteMaterial(s));
            node.Children.Add(WriteSubMeshData(s, m.Collidable));
        }
        node.Children.AddRange(m.ExtraChunks);
        return node;
    }

    static ChunkNode WriteMaterial(SubMesh s)
    {
        var node = new ChunkNode(Material, new[] { new ChunkNode(ShaderName, Bin.StrBytes(s.Shader, s.RawShaderName)) });
        foreach (var p in s.Params)
        {
            uint type = p.Type switch
            {
                ShaderParamType.Int => ParamInt,
                ShaderParamType.Float => ParamFloat,
                ShaderParamType.Float3 => ParamFloat3,
                ShaderParamType.Texture => ParamTexture,
                _ => ParamFloat4,
            };
            List<MiniChunk> minis;
            if (p.RawMinis != null && p.RawSignature == p.Signature()) minis = p.RawMinis;
            else
            {
                byte[] value = p.Type switch
                {
                    ShaderParamType.Int => Bin.U32Bytes((uint)p.Int),
                    ShaderParamType.Float => Bin.F32Bytes(p.Float),
                    ShaderParamType.Float3 => Bin.V3Bytes(p.Float3),
                    ShaderParamType.Float4 => Bin.V4Bytes(p.Float4),
                    _ => Bin.StrBytes(p.Texture),
                };
                minis = new() { new MiniChunk(1, Bin.StrBytes(p.Name)), new MiniChunk(2, value) };
            }
            node.Children.Add(new ChunkNode(type, MiniChunk.Build(minis)));
        }
        node.Children.AddRange(s.ExtraMaterialChunks);
        return node;
    }

    static ChunkNode WriteSubMeshData(SubMesh s, bool collidable)
    {
        if (s.Vertices.Length > ushort.MaxValue + 1)
            throw new InvalidDataException($"A sub-mesh has {s.Vertices.Length} vertices; Alamo uses 16-bit indices (max 65536).");

        var counts = new byte[8 + (s.CountsTail?.Length ?? 120)];
        Bin.PutU32(counts, 0, (uint)s.Vertices.Length);
        Bin.PutU32(counts, 4, (uint)(s.Indices.Length / 3));
        s.CountsTail?.CopyTo(counts, 8);

        byte[] verts;
        if (s.OldVertexLayout)
        {
            verts = new byte[s.Vertices.Length * Vertex.OldSize];
            var all = MemoryMarshal.AsBytes(s.Vertices.AsSpan()).ToArray();
            for (int i = 0; i < s.Vertices.Length; i++)
            {
                Buffer.BlockCopy(all, i * Vertex.Size, verts, i * Vertex.OldSize, 96);
                Buffer.BlockCopy(all, i * Vertex.Size + 112, verts, i * Vertex.OldSize + 96, 32);
            }
        }
        else verts = MemoryMarshal.AsBytes(s.Vertices.AsSpan()).ToArray();

        var node = new ChunkNode(SubMeshData, new[]
        {
            new ChunkNode(SubMeshCounts, counts),
            new ChunkNode(VertexFormat, Bin.StrBytes(s.VertexFormat, s.RawFormatName)),
            new ChunkNode(s.OldVertexLayout ? OldVertices : Vertices, verts),
            new ChunkNode(Indices, MemoryMarshal.AsBytes(s.Indices.AsSpan()).ToArray()),
        });
        if (s.SkinMap != null)
            node.Children.Add(new ChunkNode(SkinMap, MemoryMarshal.AsBytes(s.SkinMap.ToArray().AsSpan()).ToArray()));

        // Untouched sub-meshes keep their original tree (some collidable meshes ship without one).
        // Edited geometry gets a fresh tree whenever the mesh is collidable or already had one.
        var tree = s.CollisionTree;
        if (s.GeometryDirty)
            tree = collidable || tree != null ? CollisionTree.Build(s) : null;
        if (tree != null) node.Children.Add(tree);

        node.Children.AddRange(s.ExtraDataChunks);
        return node;
    }

    static ChunkNode WriteLight(Light l)
    {
        var d = new byte[36 + (l.DataTail?.Length ?? 0)];
        Bin.PutU32(d, 0, (uint)l.Kind);
        Bin.PutV3(d, 4, l.Color);
        Bin.PutF32(d, 16, l.Intensity);
        Bin.PutF32(d, 20, l.FarAttenuationEnd);
        Bin.PutF32(d, 24, l.FarAttenuationStart);
        Bin.PutF32(d, 28, l.HotspotSize);
        Bin.PutF32(d, 32, l.FalloffSize);
        l.DataTail?.CopyTo(d, 36);
        return new ChunkNode(LightChunk, new[]
        {
            new ChunkNode(LightName, Bin.StrBytes(l.Name, l.RawName)),
            new ChunkNode(LightData, d),
        });
    }

    static ChunkNode WriteConnections(AloModel model)
    {
        var conns = new List<(int obj, int bone)>();
        for (int i = 0; i < model.Objects.Count; i++)
            if (model.Objects[i].Bone >= 0) conns.Add((i, model.Objects[i].Bone));

        // Keep the original order (and duplicates) when the connections did not change.
        var orig = model.OriginalConnections;
        if (orig != null)
        {
            var effective = new Dictionary<int, int>();
            foreach (var (o, b) in orig) effective[o] = b;
            if (effective.Count == conns.Count && conns.All(c => effective.TryGetValue(c.obj, out var b) && b == c.bone)
                && orig.All(c => c.obj >= 0 && c.obj < model.Objects.Count))
                conns = orig;
        }

        var infoMinis = new List<MiniChunk>
        {
            new(1, Bin.U32Bytes((uint)conns.Count)),
            new(4, Bin.U32Bytes((uint)model.Proxies.Count)),
        };
        if (model.HasDazzleCount || model.Dazzles.Count > 0) infoMinis.Add(new(9, Bin.U32Bytes((uint)model.Dazzles.Count)));

        var node = new ChunkNode(Connections, new[] { new ChunkNode(ConnInfo, MiniChunk.Build(infoMinis)) });
        foreach (var (o, b) in conns)
            node.Children.Add(new ChunkNode(Connection, MiniChunk.Build(new MiniChunk[] { new(2, Bin.U32Bytes((uint)o)), new(3, Bin.U32Bytes((uint)b)) })));

        foreach (var p in model.Proxies)
        {
            var minis = new List<MiniChunk> { new(5, Bin.StrBytes(p.Name, p.RawName)), new(6, Bin.U32Bytes((uint)p.Bone)) };
            if (p.HasHiddenField || p.Hidden)
                minis.Add(new(7, Bin.U32Bytes(p.Hidden == (p.HiddenRaw != 0) ? p.HiddenRaw : (p.Hidden ? 1u : 0u))));
            if (p.HasAltField || p.AltDecreaseStayHidden)
                minis.Add(new(8, Bin.U32Bytes(p.AltDecreaseStayHidden == (p.AltRaw != 0) ? p.AltRaw : (p.AltDecreaseStayHidden ? 1u : 0u))));
            node.Children.Add(new ChunkNode(ProxyChunk, MiniChunk.Build(minis)));
        }

        foreach (var dz in model.Dazzles)
            node.Children.Add(new ChunkNode(DazzleChunk, new[] { new ChunkNode(0, MiniChunk.Build(dz.Minis)) }));
        return node;
    }
}
