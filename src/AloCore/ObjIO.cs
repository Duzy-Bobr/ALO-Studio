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
        /// <summary>Shader per OBJ material; materials that are not listed get <see cref="Shader"/>.</summary>
        public IReadOnlyDictionary<string, string>? MaterialShaders;
        /// <summary>Tells whether the mod or the game has a texture. Used to find textures the MTL file does not name.</summary>
        public Func<string, bool>? HasTexture;
    }

    public sealed class Material
    {
        public required string Name { get; init; }
        public string? Base, Normal, Emissive;
    }

    /// <summary>A part of an OBJ file (an "o" object or a "g" group) with its faces per material.</summary>
    public sealed class Part
    {
        public required string Name { get; init; }
        internal List<(string material, List<(int v, int t, int n)[]> faces)> Faces { get; } = new();
        public IEnumerable<string> Materials => Faces.Select(f => f.material);
    }

    /// <summary>A parsed OBJ file.</summary>
    public sealed class Scene
    {
        internal readonly List<Vector3> Positions = new(), Normals = new();
        internal readonly List<Vector2> Uvs = new();
        internal string Folder = ".";
        public string Name { get; internal set; } = "";
        /// <summary>The objects of the file, or its groups when it does not have several objects.</summary>
        public List<Part> Parts { get; internal set; } = new();
        /// <summary>The materials that faces use, in file order.</summary>
        public List<Material> Materials { get; internal set; } = new();
    }

    /// <summary>Reads an OBJ into one mesh with one sub-mesh per material (split further at 65536 vertices).</summary>
    public static Mesh Import(string path, ImportOptions opt) => Build(Read(path), opt, separate: false)[0];

    public static Scene Read(string path)
    {
        var scene = new Scene { Name = Path.GetFileNameWithoutExtension(path), Folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "." };
        var pos = scene.Positions; var nrm = scene.Normals; var uv = scene.Uvs;
        var library = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        var objects = new List<Part>(); var groups = new List<Part>();
        string material = "default", objectName = "", groupName = "";
        List<(int, int, int)[]>? toObject = null, toGroup = null; // null: look the lists up again at the next face

        static List<(int, int, int)[]> FacesOf(List<Part> parts, string name, string material)
        {
            var part = parts.Find(p => p.Name == name);
            if (part == null) parts.Add(part = new Part { Name = name });
            int i = part.Faces.FindIndex(f => f.material == material);
            if (i < 0) { i = part.Faces.Count; part.Faces.Add((material, new())); }
            return part.Faces[i].faces;
        }

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string rest = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : "";
            switch (parts[0])
            {
                case "v": pos.Add(new(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vn": nrm.Add(new(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vt": uv.Add(new(F(parts, 1), parts.Length > 2 ? F(parts, 2) : 0)); break;
                case "o": objectName = rest; toObject = null; break;
                case "g": groupName = rest; toGroup = null; break;
                case "usemtl": material = rest.Length > 0 ? rest : "default"; toObject = toGroup = null; break;
                case "mtllib":
                    if (rest.Length > 0) ReadMtl(Path.Combine(scene.Folder, rest), library);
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
                    toObject ??= FacesOf(objects, objectName, material);
                    toGroup ??= FacesOf(groups, groupName, material);
                    for (int i = 1; i + 1 < corners.Length; i++)   // fan triangulation
                    {
                        var tri = new[] { corners[0], corners[i], corners[i + 1] };
                        toObject.Add(tri);
                        toGroup.Add(tri);
                    }
                    break;
                }
            }
        }

        foreach (var list in new[] { objects, groups })
        {
            foreach (var p in list) p.Faces.RemoveAll(f => f.faces.Count == 0);
            list.RemoveAll(p => p.Faces.Count == 0);
        }
        scene.Parts = objects.Count > 1 || groups.Count < 2 ? objects : groups;
        if (scene.Parts.Count == 0) throw new InvalidDataException("The OBJ file contains no faces.");
        scene.Materials = scene.Parts.SelectMany(p => p.Materials).Distinct()
            .Select(n => library.TryGetValue(n, out var m) ? new Material { Name = n, Base = m.Base, Normal = m.Normal, Emissive = m.Emissive } : new Material { Name = n }).ToList();
        return scene;
    }

    /// <summary>
    /// Builds one mesh per part, or a single mesh from the whole file. Each mesh has one sub-mesh per material
    /// (split further at 65536 vertices).
    /// </summary>
    public static List<Mesh> Build(Scene scene, ImportOptions opt, bool separate)
    {
        var result = new List<Mesh>();
        if (separate)
            foreach (var part in scene.Parts)
                result.Add(BuildMesh(scene, opt, part.Name.Length > 0 ? part.Name : scene.Name.ToUpperInvariant(), part.Faces));
        else
        {
            var all = scene.Materials.Select(m => (m.Name, scene.Parts.SelectMany(p => p.Faces).Where(f => f.material == m.Name).SelectMany(f => f.faces).ToList())).ToList();
            result.Add(BuildMesh(scene, opt, scene.Name.ToUpperInvariant(), all));
        }
        return result;
    }

    static Mesh BuildMesh(Scene scene, ImportOptions opt, string name, List<(string material, List<(int v, int t, int n)[]> faces)> groups)
    {
        var pos = scene.Positions; var nrm = scene.Normals; var uv = scene.Uvs;
        Vector3 Conv(Vector3 p) => opt.YUpToZUp ? new Vector3(p.X, -p.Z, p.Y) : p;

        var mesh = new Mesh { Name = name };
        foreach (var (material, faces) in groups)
        {
            var info = scene.Materials.First(m => m.Name == material);
            var verts = new List<Vertex>(); var idx = new List<int>();
            var map = new Dictionary<(int, int, int), int>();
            bool missingNormals = false;

            void Flush()
            {
                if (idx.Count == 0) return;
                var sub = Editing.NewSubMesh(opt.MaterialShaders?.GetValueOrDefault(material) ?? opt.Shader, verts, idx);
                if (missingNormals) ComputeFlatNormalsWhereMissing(sub);
                SetTextures(sub, info, t => Exists(scene, opt, t));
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
        foreach (var s in mesh.SubMeshes) Editing.ComputeTangents(s);
        mesh.RecalculateBounds();
        return mesh;
    }

    // ================================================================ textures

    static bool Exists(Scene scene, ImportOptions opt, string texture) =>
        opt.HasTexture?.Invoke(texture) == true ||
        new[] { ".dds", ".tga" }.Any(e => File.Exists(Path.Combine(scene.Folder, Path.ChangeExtension(texture, e))));

    static void SetTextures(SubMesh sub, Material m, Func<string, bool> exists)
    {
        bool glow = sub.Shader.Contains("Additive", StringComparison.OrdinalIgnoreCase);
        var texture = (glow ? m.Emissive : null) ?? m.Base ?? TextureFromName(m.Name, exists);
        if (texture == null) return;
        if (sub.GetParam("BaseTexture") is { } b) b.Texture = texture;
        if (sub.GetParam("NormalTexture") is { } n && (m.Normal ?? NormalMapFor(texture, exists)) is { } normal) n.Texture = normal;
    }

    /// <summary>
    /// The Blender Alamo plugin keeps its textures inside a node group, so Blender writes none of them to the MTL file.
    /// It names materials "TEXTURE Material" though, which leads back to the base texture.
    /// </summary>
    static string? TextureFromName(string material, Func<string, bool> exists)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(material, @"[ _]Material\d*(\.\d+)?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\.(dds|tga|\d+)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        return exists(name + ".tga") ? name + ".tga" : null;
    }

    /// <summary>
    /// Finds the normal map that belongs to a base texture by the names the shipped models use: NAME_BUMP, NAME_BC or NAME_B.
    /// Damage and variant textures (NAME_D1, NAME_ALT2) mostly share the normal map of NAME.
    /// </summary>
    public static string? NormalMapFor(string baseTexture, Func<string, bool> exists)
    {
        var name = Path.GetFileNameWithoutExtension(baseTexture);
        var plain = System.Text.RegularExpressions.Regex.Replace(name, @"_(D|ALT)\d$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var ext = Path.GetExtension(baseTexture);
        foreach (var stem in new[] { name, plain }.Distinct())
            foreach (var suffix in new[] { "_BUMP", "_BC", "_B", "_N", "_NORMAL" })
                if (exists(stem + suffix + ext)) return stem + suffix + ext;
        return null;
    }

    /// <summary>A shader that fits what the file says about a material, or null when nothing points to a special one.</summary>
    public static string? SuggestShader(Scene scene, Material m)
    {
        if (m.Name.Equals("SHADOW", StringComparison.OrdinalIgnoreCase)) return "MeshShadowVolume.fx";
        if (m.Name.Equals("COLLISION", StringComparison.OrdinalIgnoreCase)) return "MeshCollision.fx";
        if (m.Emissive != null && m.Base == null) return "MeshAdditive.fx";
        // glow meshes use the hull's texture name plus _L or _LIGHTS. Without the hull next to it, _L more likely means "left"
        static string Stem(Material x) => System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(x.Base) ?? x.Name, @"[ _]Material\d*(\.\d+)?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var name = Stem(m);
        var hull = System.Text.RegularExpressions.Regex.Replace(name, "_(L|LIGHTS)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return hull != name && scene.Materials.Any(x => Stem(x).Equals(hull, StringComparison.OrdinalIgnoreCase)) ? "MeshAdditive.fx"
            : m.Normal != null ? "MeshBumpColorize.fx" : null;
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

    static void ReadMtl(string path, Dictionary<string, Material> materials)
    {
        if (!File.Exists(path)) return;
        Material? mat = null;
        foreach (var raw in File.ReadLines(path))
        {
            var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            switch (parts[0].ToLowerInvariant())
            {
                case "newmtl":
                    mat = new Material { Name = string.Join(' ', parts.Skip(1)) };
                    materials[mat.Name] = mat;
                    break;
                case "map_kd" when mat != null: mat.Base = TextureName(parts); break;
                case "map_ke" when mat != null: mat.Emissive = TextureName(parts); break;
                case "map_bump" or "bump" or "norm" when mat != null: mat.Normal ??= TextureName(parts); break;
            }
        }
    }

    /// <summary>The file name of a texture statement, without its options (-bm 1.0, -o 0 0 0, ...) and folder.</summary>
    static string? TextureName(string[] parts)
    {
        int i = 1;
        while (i < parts.Length && parts[i].Length > 1 && parts[i][0] == '-')
        {
            int most = parts[i].ToLowerInvariant() switch
            {
                "-o" or "-s" or "-t" => 3,
                "-mm" => 2,
                "-blendu" or "-blendv" or "-bm" or "-boost" or "-cc" or "-clamp" or "-imfchan" or "-texres" or "-type" => 1,
                _ => 0,
            };
            if (most == 0) break; // a file name that starts with a dash
            bool numbers = most > 1;
            i++;
            for (int k = 0; k < most && i < parts.Length - 1 && (!numbers || float.TryParse(parts[i], NumberStyles.Float, Inv, out _)); k++) i++;
        }
        var file = Path.GetFileName(string.Join(' ', parts.Skip(i)).Replace('/', '\\'));
        if (file.Length == 0) return null;
        // models name their textures .tga or .dds; other formats have to be converted for the game anyway
        return Path.GetExtension(file).ToLowerInvariant() is ".tga" or ".dds" ? file : Path.ChangeExtension(file, ".tga");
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
                    if (s.GetParam("NormalTexture")?.Texture is { Length: > 0 } bump) mtl.AppendLine($"map_Bump {Path.ChangeExtension(bump, ".dds")}");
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
