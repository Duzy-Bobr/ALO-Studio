using System.Numerics;

namespace AloCore;

/// <summary>
/// Builds the per-sub-mesh collision tree (chunk 0x1200) used by collidable meshes.
///
/// Layout (reverse engineered from the shipped models):
///   0x1201  mini chunks: 0 = box min (float3), 1 = box max (float3), 2 = node count, 3 = triangle count
///   0x1202  nodes, 10 bytes each:
///             byte[6]  box min xyz / max xyz, quantized 0..255 relative to the parent node's box
///             ushort   triangle count (0 = inner node)
///             ushort   inner node: index of first child (second child follows it)
///                      leaf: first entry in the 0x1203 triangle list
///   0x1203  ushort triangle indices, grouped per leaf
/// </summary>
public static class CollisionTree
{
    const int MaxLeafTriangles = 2;

    struct Node
    {
        public byte[] Q; // 6 bytes
        public ushort Count;
        public ushort Index;
    }

    public static ChunkNode? Build(SubMesh sub)
    {
        int nTri = sub.Indices.Length / 3;
        if (nTri == 0 || sub.Vertices.Length == 0) return null;
        if (nTri > ushort.MaxValue) throw new InvalidDataException("Too many triangles for a collision tree.");

        var triMin = new Vector3[nTri];
        var triMax = new Vector3[nTri];
        var centroid = new Vector3[nTri];
        for (int t = 0; t < nTri; t++)
        {
            var a = Pos(sub, sub.Indices[t * 3]);
            var b = Pos(sub, sub.Indices[t * 3 + 1]);
            var c = Pos(sub, sub.Indices[t * 3 + 2]);
            triMin[t] = Vector3.Min(a, Vector3.Min(b, c));
            triMax[t] = Vector3.Max(a, Vector3.Max(b, c));
            centroid[t] = (a + b + c) / 3f;
        }

        var all = Enumerable.Range(0, nTri).ToArray();
        Bounds(all, triMin, triMax, out var rootMin, out var rootMax);

        var nodes = new List<Node> { default };
        var triList = new List<ushort>(nTri);

        void Process(int nodeIndex, int[] tris, Vector3 pMin, Vector3 pMax)
        {
            Bounds(tris, triMin, triMax, out var bMin, out var bMax);
            var q = Quantize(bMin, bMax, pMin, pMax, out var dMin, out var dMax);
            var node = new Node { Q = q };

            if (tris.Length <= MaxLeafTriangles)
            {
                node.Count = (ushort)tris.Length;
                node.Index = (ushort)triList.Count;
                foreach (var t in tris) triList.Add((ushort)t);
                nodes[nodeIndex] = node;
                return;
            }

            // split at the median along the longest axis of the centroid bounds
            var cMin = new Vector3(float.MaxValue); var cMax = new Vector3(float.MinValue);
            foreach (var t in tris) { cMin = Vector3.Min(cMin, centroid[t]); cMax = Vector3.Max(cMax, centroid[t]); }
            var ext = cMax - cMin;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            var sorted = tris.OrderBy(t => axis == 0 ? centroid[t].X : axis == 1 ? centroid[t].Y : centroid[t].Z).ToArray();
            int half = sorted.Length / 2;

            int first = nodes.Count;
            if (first + 1 > ushort.MaxValue) throw new InvalidDataException("Collision tree too large.");
            nodes.Add(default); nodes.Add(default);
            node.Count = 0;
            node.Index = (ushort)first;
            nodes[nodeIndex] = node;
            Process(first, sorted[..half], dMin, dMax);
            Process(first + 1, sorted[half..], dMin, dMax);
        }

        Process(0, all, rootMin, rootMax);

        var info = MiniChunk.Build(new MiniChunk[]
        {
            new(0, Bin.V3Bytes(rootMin)),
            new(1, Bin.V3Bytes(rootMax)),
            new(2, Bin.U32Bytes((uint)nodes.Count)),
            new(3, Bin.U32Bytes((uint)triList.Count)),
        });
        var nodeBytes = new byte[nodes.Count * 10];
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            Buffer.BlockCopy(n.Q, 0, nodeBytes, i * 10, 6);
            BitConverter.TryWriteBytes(nodeBytes.AsSpan(i * 10 + 6), n.Count);
            BitConverter.TryWriteBytes(nodeBytes.AsSpan(i * 10 + 8), n.Index);
        }
        var triBytes = new byte[triList.Count * 2];
        for (int i = 0; i < triList.Count; i++) BitConverter.TryWriteBytes(triBytes.AsSpan(i * 2), triList[i]);

        return new ChunkNode(AloFile.CollisionTreeChunk, new[]
        {
            new ChunkNode(0x1201, info),
            new ChunkNode(0x1202, nodeBytes),
            new ChunkNode(0x1203, triBytes),
        });
    }

    static Vector3 Pos(SubMesh s, int i) => i < s.Vertices.Length ? s.Vertices[i].Position : Vector3.Zero;

    static void Bounds(int[] tris, Vector3[] tMin, Vector3[] tMax, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue); max = new Vector3(float.MinValue);
        foreach (var t in tris) { min = Vector3.Min(min, tMin[t]); max = Vector3.Max(max, tMax[t]); }
    }

    /// <summary>Conservatively quantizes a box relative to its parent and returns the dequantized box.</summary>
    static byte[] Quantize(Vector3 min, Vector3 max, Vector3 pMin, Vector3 pMax, out Vector3 dMin, out Vector3 dMax)
    {
        var q = new byte[6];
        Span<float> lo = stackalloc float[3]; Span<float> hi = stackalloc float[3];
        for (int a = 0; a < 3; a++)
        {
            float pl = pMin[a], ph = pMax[a], ext = ph - pl;
            int qmin, qmax;
            if (ext <= 1e-12f) { qmin = 0; qmax = 255; }
            else
            {
                qmin = Math.Clamp((int)MathF.Floor((min[a] - pl) / ext * 255f), 0, 255);
                qmax = Math.Clamp((int)MathF.Ceiling((max[a] - pl) / ext * 255f), 0, 255);
                if (qmax < qmin) qmax = qmin;
            }
            q[a] = (byte)qmin; q[a + 3] = (byte)qmax;
            lo[a] = pl + qmin / 255f * ext;
            hi[a] = pl + qmax / 255f * ext;
        }
        dMin = new Vector3(lo[0], lo[1], lo[2]);
        dMax = new Vector3(hi[0], hi[1], hi[2]);
        return q;
    }

    /// <summary>Checks that every triangle is inside the boxes of all nodes leading to it. Used by tests.</summary>
    public static string? Validate(ChunkNode tree, SubMesh sub)
    {
        var info = MiniChunk.Parse(tree.Find(0x1201)!.Data);
        var rootMin = Bin.V3(info.First(m => m.Type == 0).Data, 0);
        var rootMax = Bin.V3(info.First(m => m.Type == 1).Data, 0);
        var nodes = tree.Find(0x1202)!.Data;
        var list = tree.Find(0x1203)!.Data;
        var seen = new HashSet<int>();
        string? err = null;

        void Walk(int i, Vector3 pMin, Vector3 pMax, int depth)
        {
            if (err != null) return;
            if (depth > 200 || i * 10 + 10 > nodes.Length) { err = $"bad node {i}"; return; }
            var ext = pMax - pMin;
            var mn = new Vector3(pMin.X + nodes[i * 10] / 255f * ext.X, pMin.Y + nodes[i * 10 + 1] / 255f * ext.Y, pMin.Z + nodes[i * 10 + 2] / 255f * ext.Z);
            var mx = new Vector3(pMin.X + nodes[i * 10 + 3] / 255f * ext.X, pMin.Y + nodes[i * 10 + 4] / 255f * ext.Y, pMin.Z + nodes[i * 10 + 5] / 255f * ext.Z);
            int count = BitConverter.ToUInt16(nodes, i * 10 + 6), idx = BitConverter.ToUInt16(nodes, i * 10 + 8);
            if (count == 0) { Walk(idx, mn, mx, depth + 1); Walk(idx + 1, mn, mx, depth + 1); return; }
            var eps = (pMax - pMin).Length() * 1e-4f + 1e-4f;
            for (int k = 0; k < count; k++)
            {
                int t = BitConverter.ToUInt16(list, (idx + k) * 2);
                seen.Add(t);
                for (int j = 0; j < 3; j++)
                {
                    var p = Pos(sub, sub.Indices[t * 3 + j]);
                    if (p.X < mn.X - eps || p.Y < mn.Y - eps || p.Z < mn.Z - eps || p.X > mx.X + eps || p.Y > mx.Y + eps || p.Z > mx.Z + eps)
                    { err = $"triangle {t} outside leaf {i}"; return; }
                }
            }
        }
        Walk(0, rootMin, rootMax, 0);
        if (err == null && seen.Count != sub.Indices.Length / 3) err = $"tree covers {seen.Count} of {sub.Indices.Length / 3} triangles";
        return err;
    }
}
