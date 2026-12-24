using System.Globalization;
using System.Numerics;
using System.Text;

namespace AloCore;

/// <summary>Wavefront OBJ import/export for bringing meshes in and out of ALO models.</summary>
public static class ObjIO
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed class ImportOptions
    {
        /// <summary>Convert from Y-up (Blender/Maya default export) to Alamo's Z-up.</summary>
        public bool YUpToZUp = true;
        public float Scale = 1f;
        public bool FlipV = true;
        public string Shader = "MeshGloss.fx";
    }

    /// <summary>Reads an OBJ into a mesh with one sub-mesh per material (split further at 65536 vertices).</summary>
    public static Mesh Import(string path, ImportOptions opt)
    {
        var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var uv = new List<Vector2>();
        var groups = new List<(string material, List<(int v, int t, int n)[]> faces)>();
        var current = (material: "default", faces: new List<(int, int, int)[]>());
        groups.Add(current);
        var mtlTextures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v": pos.Add(new(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vn": nrm.Add(new(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vt": uv.Add(new(F(parts, 1), parts.Length > 2 ? F(parts, 2) : 0)); break;
                case "usemtl":
                {
                    var name = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : "default";
                    var existing = groups.FindIndex(g => g.material == name);
                    if (existing >= 0) current = groups[existing];
                    else { current = (name, new()); groups.Add(current); }
                    break;
                }
                case "mtllib":
                    if (parts.Length > 1) ReadMtl(Path.Combine(dir, string.Join(' ', parts.Skip(1))), mtlTextures);
                    break;
                case "f":
                {
                    var corners = new (int, int, int)[parts.Length - 1];
                    for (int i = 1; i < parts.Length; i++)
                    {
                        var idx = parts[i].Split('/');
                        int v = Idx(idx[0], pos.Count);
                        int t = idx.Length > 1 && idx[1].Length > 0 ? Idx(idx[1], uv.Count) : -1;
                        int n = idx.Length > 2 && idx[2].Length > 0 ? Idx(idx[2], nrm.Count) : -1;
                        corners[i - 1] = (v, t, n);
                    }
                    for (int i = 1; i + 1 < corners.Length; i++)   // fan triangulation
                        current.faces.Add(new[] { corners[0], corners[i], corners[i + 1] });
                    break;
                }
            }
        }

        Vector3 Conv(Vector3 p) => opt.YUpToZUp ? new Vector3(p.X, -p.Z, p.Y) : p;

        var mesh = new Mesh { Name = Path.GetFileNameWithoutExtension(path).ToUpperInvariant() };
        foreach (var (material, faces) in groups.Where(g => g.faces.Count > 0))
        {
            var verts = new List<Vertex>(); var idx = new List<int>();
            var map = new Dictionary<(int, int, int), int>();
            bool missingNormals = false;

            void Flush()
            {
                if (idx.Count == 0) return;
                var sub = Editing.NewSubMesh(opt.Shader, verts, idx);
                if (missingNormals) ComputeFlatNormalsWhereMissing(sub);
                if (mtlTextures.TryGetValue(material, out var tex) && sub.GetParam("BaseTexture") is { } bt) bt.Texture = tex;
                mesh.SubMeshes.Add(sub);
                verts = new(); idx = new(); map.Clear(); missingNormals = false;
            }

            foreach (var face in faces)
            {
                if (verts.Count + 3 > 65536) Flush();
                foreach (var c in face)
                {
                    if (!map.TryGetValue(c, out int vi))
                    {
                        var v = new Vertex { Position = Conv(pos[c.v]) * opt.Scale, Color = Vector4.One };
                        if (c.n >= 0) v.Normal = Vector3.Normalize(Conv(nrm[c.n]));
                        else missingNormals = true;
                        if (c.t >= 0) v.UV0 = opt.FlipV ? new Vector2(uv[c.t].X, 1 - uv[c.t].Y) : uv[c.t];
                        vi = verts.Count; verts.Add(v); map[c] = vi;
                    }
                    idx.Add(vi);
                }
            }
            Flush();
        }
        if (mesh.SubMeshes.Count == 0) throw new InvalidDataException("The OBJ file contains no faces.");
        foreach (var s in mesh.SubMeshes) Editing.ComputeTangents(s);
        mesh.RecalculateBounds();
        return mesh;
    }

    static void ComputeFlatNormalsWhereMissing(SubMesh s)
    {
        var acc = new Vector3[s.Vertices.Length];
        for (int i = 0; i + 2 < s.Indices.Length; i += 3)
        {
            int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
            var n = Vector3.Cross(s.Vertices[b].Position - s.Vertices[a].Position, s.Vertices[c].Position - s.Vertices[a].Position);
            acc[a] += n; acc[b] += n; acc[c] += n;
        }
        for (int i = 0; i < acc.Length; i++)
            if (s.Vertices[i].Normal == Vector3.Zero && acc[i] != Vector3.Zero) s.Vertices[i].Normal = Vector3.Normalize(acc[i]);
    }

    static void ReadMtl(string path, Dictionary<string, string> textures)
    {
        if (!File.Exists(path)) return;
        string? mat = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("newmtl ")) mat = line[7..].Trim();
            else if (mat != null && line.StartsWith("map_Kd ", StringComparison.OrdinalIgnoreCase))
                textures[mat] = Path.GetFileName(line[7..].Trim().Split(' ').Last());
        }
    }

    static float F(string[] p, int i) => i < p.Length ? float.Parse(p[i], NumberStyles.Float, Inv) : 0f;
    static int Idx(string s, int count) { int i = int.Parse(s, Inv); return i < 0 ? count + i : i - 1; }

    /// <summary>
    /// Writes meshes to OBJ. With <paramref name="worldSpace"/> rigid meshes are placed by their bones
    /// (skinned meshes are already in model space). <paramref name="zUpToYUp"/> converts for Blender/Maya.
    /// </summary>
    public static void Export(string path, AloModel model, IEnumerable<Mesh> meshes, bool worldSpace = true, bool zUpToYUp = true)
    {
        var sb = new StringBuilder();
        var mtl = new StringBuilder();
        var mtlName = Path.GetFileNameWithoutExtension(path) + ".mtl";
        sb.AppendLine("# Exported by EaW ALO Studio");
        sb.AppendLine($"mtllib {mtlName}");
        var abs = model.ComputeAbsoluteTransforms();
        int baseIndex = 1;
        var materials = new HashSet<string>();

        Vector3 Conv(Vector3 p) => zUpToYUp ? new Vector3(p.X, p.Z, -p.Y) : p;

        foreach (var mesh in meshes)
        {
            sb.AppendLine($"o {mesh.Name}");
            for (int si = 0; si < mesh.SubMeshes.Count; si++)
            {
                var s = mesh.SubMeshes[si];
                var t = worldSpace && !s.IsSkinned && mesh.Bone >= 0 && mesh.Bone < abs.Length ? abs[mesh.Bone] : Matrix4x4.Identity;
                foreach (var v in s.Vertices)
                {
                    var p = Conv(Vector3.Transform(v.Position, t));
                    sb.AppendLine(string.Create(Inv, $"v {p.X:R} {p.Y:R} {p.Z:R}"));
                }
                foreach (var v in s.Vertices) sb.AppendLine(string.Create(Inv, $"vt {v.UV0.X:R} {1 - v.UV0.Y:R}"));
                foreach (var v in s.Vertices)
                {
                    var n = Conv(Vector3.TransformNormal(v.Normal, t));
                    if (n != Vector3.Zero) n = Vector3.Normalize(n);
                    sb.AppendLine(string.Create(Inv, $"vn {n.X:R} {n.Y:R} {n.Z:R}"));
                }
                var tex = s.GetParam("BaseTexture")?.Texture ?? "";
                var matName = $"{mesh.Name}_{si}";
                if (materials.Add(matName))
                {
                    mtl.AppendLine($"newmtl {matName}");
                    mtl.AppendLine("Kd 1 1 1");
                    if (tex.Length > 0) mtl.AppendLine($"map_Kd {Path.ChangeExtension(tex, ".dds")}");
                }
                sb.AppendLine($"usemtl {matName}");
                for (int i = 0; i + 2 < s.Indices.Length; i += 3)
                {
                    int a = s.Indices[i] + baseIndex, b = s.Indices[i + 1] + baseIndex, c = s.Indices[i + 2] + baseIndex;
                    sb.AppendLine($"f {a}/{a}/{a} {b}/{b}/{b} {c}/{c}/{c}");
                }
                baseIndex += s.Vertices.Length;
            }
        }
        File.WriteAllText(path, sb.ToString());
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, mtlName), mtl.ToString());
    }
}
