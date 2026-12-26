using System.Numerics;

namespace AloCore;

/// <summary>Structural edits that keep every cross reference (parents, connections, proxies, skins) consistent.</summary>
public static class Editing
{
    // ================================================================ bones

    public static string UniqueBoneName(AloModel m, string baseName)
    {
        baseName = string.IsNullOrWhiteSpace(baseName) ? "BONE" : baseName.Trim();
        if (m.FindBone(baseName) < 0) return baseName;
        for (int i = 1; ; i++)
        {
            var n = $"{baseName}_{i:00}";
            if (m.FindBone(n) < 0) return n;
        }
    }

    public static int AddBone(AloModel m, int parent, string name, Matrix4x4? relative = null)
    {
        m.Bones.Add(new Bone
        {
            Name = UniqueBoneName(m, name),
            Parent = parent,
            Relative = relative ?? Matrix4x4.Identity,
        });
        return m.Bones.Count - 1;
    }

    /// <summary>
    /// Applies a permutation: <paramref name="order"/>[newIndex] = oldIndex. Entries may be missing
    /// (bones being deleted); references to a deleted bone are redirected via <paramref name="redirect"/>.
    /// </summary>
    static void RemapBones(AloModel m, IReadOnlyList<int> order, Func<int, int>? redirect = null)
    {
        var map = Enumerable.Repeat(-1, m.Bones.Count).ToArray();
        for (int i = 0; i < order.Count; i++) map[order[i]] = i;

        int Map(int old)
        {
            int guard = 0;
            while (old >= 0 && old < map.Length && map[old] < 0 && guard++ < 4096)
                old = redirect != null ? redirect(old) : -1;
            return old >= 0 && old < map.Length ? map[old] : -1;
        }

        var newBones = order.Select(o => m.Bones[o]).ToList();
        foreach (var b in newBones) b.Parent = Map(b.Parent);
        foreach (var o in m.Objects) if (o.Bone >= 0) o.Bone = Map(o.Bone);
        foreach (var p in m.Proxies) p.Bone = Map(p.Bone);
        foreach (var d in m.Dazzles) d.Bone = Math.Max(0, Map(d.Bone));
        foreach (var mesh in m.Meshes)
            foreach (var s in mesh.SubMeshes)
                if (s.SkinMap != null)
                    for (int i = 0; i < s.SkinMap.Count; i++) s.SkinMap[i] = Math.Max(0, Map(s.SkinMap[i]));
        m.Bones = newBones;
    }

    /// <summary>Orders bones so every parent precedes its children (the format requires it).</summary>
    public static void SortBonesTopologically(AloModel m)
    {
        var order = new List<int>();
        var placed = new bool[m.Bones.Count];
        void Place(int b, int depth)
        {
            if (placed[b] || depth > 4096) return;
            int p = m.Bones[b].Parent;
            if (p >= 0 && p < m.Bones.Count && !placed[p]) Place(p, depth + 1);
            if (!placed[b]) { placed[b] = true; order.Add(b); }
        }
        for (int i = 0; i < m.Bones.Count; i++) Place(i, 0);
        if (order.Select((o, i) => o == i).All(x => x)) return;
        RemapBones(m, order);
    }

    /// <summary>
    /// Deletes a bone. Children move to its parent keeping their world transform; meshes attached to it are
    /// re-attached to the parent with their vertices baked so they stay in place; proxies on it are removed.
    /// </summary>
    public static void DeleteBone(AloModel m, int bone)
    {
        if (m.Bones[bone].Parent < 0 && m.Bones.Count(b => b.Parent < 0) <= 1)
            throw new InvalidOperationException("The root bone cannot be deleted.");

        var b = m.Bones[bone];
        int parent = b.Parent;
        foreach (int c in m.Children(bone).ToList())
        {
            m.Bones[c].Relative = m.Bones[c].Relative * b.Relative;
            m.Bones[c].Parent = parent;
        }
        foreach (var o in m.Objects.Where(o => o.Bone == bone))
        {
            if (o is Mesh mesh && !mesh.SubMeshes.Any(s => s.IsSkinned)) TransformGeometry(mesh, b.Relative);
            o.Bone = parent;
        }
        m.Proxies.RemoveAll(p => p.Bone == bone);
        Turrets.Remove(m, bone);
        var order = Enumerable.Range(0, m.Bones.Count).Where(i => i != bone).ToList();
        RemapBones(m, order, old => old == bone ? parent : -1);
        SortBonesTopologically(m);
    }

    /// <summary>Changes a bone's parent. With <paramref name="keepWorld"/> the bone stays where it is in the scene.</summary>
    public static void Reparent(AloModel m, int bone, int newParent, bool keepWorld = true)
    {
        if (newParent == bone || (newParent >= 0 && m.IsAncestor(bone, newParent)))
            throw new InvalidOperationException("A bone cannot be parented to itself or one of its descendants.");
        if (keepWorld)
        {
            var world = m.AbsoluteTransform(bone);
            var parentWorld = newParent >= 0 ? m.AbsoluteTransform(newParent) : Matrix4x4.Identity;
            Matrix4x4.Invert(parentWorld, out var inv);
            m.Bones[bone].Relative = world * inv;
        }
        m.Bones[bone].Parent = newParent;
        SortBonesTopologically(m);
    }

    /// <summary>Sets the bone's world transform (relative is recomputed from the parent).</summary>
    public static void SetWorldTransform(AloModel m, int bone, Matrix4x4 world)
    {
        int p = m.Bones[bone].Parent;
        var parentWorld = p >= 0 ? m.AbsoluteTransform(p) : Matrix4x4.Identity;
        Matrix4x4.Invert(parentWorld, out var inv);
        m.Bones[bone].Relative = world * inv;
    }

    /// <summary>Copies a bone (and optionally its sub-tree, meshes and proxies) under the same parent.</summary>
    public static int DuplicateBone(AloModel m, int bone, bool withChildren, bool withAttachments)
    {
        var map = new Dictionary<int, int>();
        void Copy(int src, int parent)
        {
            var b = m.Bones[src].Clone();
            b.Id = Bone.NewId();
            b.Name = UniqueBoneName(m, m.Bones[src].Name);
            b.Parent = parent;
            m.Bones.Add(b);
            int idx = m.Bones.Count - 1;
            map[src] = idx;
            if (withChildren)
                foreach (int c in m.Children(src).Where(c => !map.ContainsKey(c) && c < idx).ToList()) Copy(c, idx);
        }
        Copy(bone, m.Bones[bone].Parent);

        if (withAttachments)
        {
            foreach (var (src, dst) in map.ToList())
            {
                foreach (var o in m.Objects.Where(o => o.Bone == src).ToList())
                {
                    var clone = o.CloneObject();
                    clone.Name = UniqueObjectName(m, o.Name);
                    clone.Bone = dst;
                    m.Objects.Add(clone);
                }
                foreach (var p in m.Proxies.Where(p => p.Bone == src).ToList())
                {
                    var c = p.Clone();
                    c.Bone = dst;
                    m.Proxies.Add(c);
                }
                if (Turrets.On(m, src) is { } turret)
                    Turrets.Set(m, dst, turret.Source, Turrets.NextName(Turrets.StemOf(turret.FileName), n => Turrets.IsUsed(m, n)));
            }
        }
        return map[bone];
    }

    // ================================================================ objects

    public static string UniqueObjectName(AloModel m, string baseName)
    {
        bool Taken(string n) => m.Objects.Any(o => string.Equals(o.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(baseName)) return baseName;
        for (int i = 1; ; i++) { var n = $"{baseName}_{i:00}"; if (!Taken(n)) return n; }
    }

    public static void DeleteObject(AloModel m, SceneObject o, bool deleteBoneIfUnused)
    {
        int bone = o.Bone;
        m.Objects.Remove(o);
        if (deleteBoneIfUnused && bone > 0 && bone < m.Bones.Count
            && !m.Objects.Any(x => x.Bone == bone) && !m.Proxies.Any(p => p.Bone == bone)
            && !m.Children(bone).Any() && !m.Meshes.Any(x => x.SubMeshes.Any(s => s.SkinMap?.Contains(bone) == true)))
            DeleteBone(m, bone);
    }

    /// <summary>Duplicates a mesh together with a new bone (copied from its own bone) so it can be moved independently.</summary>
    public static Mesh DuplicateMesh(AloModel m, Mesh mesh)
    {
        var copy = mesh.Clone();
        copy.Name = UniqueObjectName(m, mesh.Name);
        if (mesh.Bone >= 0 && !mesh.SubMeshes.Any(s => s.IsSkinned))
        {
            var b = m.Bones[mesh.Bone];
            copy.Bone = AddBone(m, b.Parent, copy.Name, b.Relative);
        }
        m.Objects.Add(copy);
        return copy;
    }

    /// <summary>Adds a mesh with its own bone under <paramref name="parentBone"/>.</summary>
    public static Mesh AddMesh(AloModel m, Mesh mesh, int parentBone, Matrix4x4? boneTransform = null)
    {
        mesh.Name = UniqueObjectName(m, string.IsNullOrWhiteSpace(mesh.Name) ? "MESH" : mesh.Name);
        mesh.Bone = AddBone(m, parentBone, mesh.Name, boneTransform);
        mesh.RecalculateBounds();
        foreach (var s in mesh.SubMeshes) s.GeometryDirty = true;
        m.Objects.Add(mesh);
        return mesh;
    }

    public static Proxy AddProxy(AloModel m, int bone, string name)
    {
        var p = new Proxy { Name = name, Bone = bone };
        m.Proxies.Add(p);
        return p;
    }

    // ================================================================ geometry

    /// <summary>Transforms all vertices of a mesh (positions, normals, tangent frame) and refreshes bounds / collision.</summary>
    public static void TransformGeometry(Mesh mesh, Matrix4x4 t)
    {
        Matrix4x4.Invert(t, out var inv);
        var nrm = Matrix4x4.Transpose(inv);
        bool flip = t.GetDeterminant() < 0;
        foreach (var s in mesh.SubMeshes)
        {
            for (int i = 0; i < s.Vertices.Length; i++)
            {
                ref var v = ref s.Vertices[i];
                v.Position = Vector3.Transform(v.Position, t);
                v.Normal = SafeNormalize(Vector3.TransformNormal(v.Normal, nrm));
                v.Tangent = SafeNormalize(Vector3.TransformNormal(v.Tangent, t));
                v.Binormal = SafeNormalize(Vector3.TransformNormal(v.Binormal, t));
            }
            if (flip) FlipWinding(s);
            s.GeometryDirty = true;
        }
        mesh.RecalculateBounds();
    }

    public static void FlipWinding(SubMesh s)
    {
        for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            (s.Indices[i + 1], s.Indices[i + 2]) = (s.Indices[i + 2], s.Indices[i + 1]);
        s.GeometryDirty = true;
    }

    public static void FlipNormals(Mesh mesh)
    {
        foreach (var s in mesh.SubMeshes)
        {
            for (int i = 0; i < s.Vertices.Length; i++) s.Vertices[i].Normal = -s.Vertices[i].Normal;
            FlipWinding(s);
        }
    }

    static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-20f ? Vector3.Normalize(v) : v;

    /// <summary>Scales the whole model: bone offsets, geometry, lights. Linked animations get the factor when saved.</summary>
    public static void ScaleModel(AloModel m, float factor)
    {
        foreach (var b in m.Bones)
        {
            var r = b.Relative;
            r.M41 *= factor; r.M42 *= factor; r.M43 *= factor;
            b.Relative = r;
        }
        var s = Matrix4x4.CreateScale(factor);
        foreach (var mesh in m.Meshes) TransformGeometry(mesh, s);
        foreach (var l in m.Lights)
        {
            l.FarAttenuationEnd *= factor; l.FarAttenuationStart *= factor;
        }
        m.AnimationScale *= factor;
    }

    /// <summary>Recomputes per-vertex tangents and binormals from UV0 (needed for bump shaders).</summary>
    public static void ComputeTangents(SubMesh s)
    {
        var tan = new Vector3[s.Vertices.Length];
        var bin = new Vector3[s.Vertices.Length];
        for (int i = 0; i + 2 < s.Indices.Length; i += 3)
        {
            int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
            var va = s.Vertices[a]; var vb = s.Vertices[b]; var vc = s.Vertices[c];
            var e1 = vb.Position - va.Position; var e2 = vc.Position - va.Position;
            var d1 = vb.UV0 - va.UV0; var d2 = vc.UV0 - va.UV0;
            float r = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(r) < 1e-12f) continue;
            r = 1f / r;
            var t = (e1 * d2.Y - e2 * d1.Y) * r;
            var bt = (e2 * d1.X - e1 * d2.X) * r;
            tan[a] += t; tan[b] += t; tan[c] += t;
            bin[a] += bt; bin[b] += bt; bin[c] += bt;
        }
        for (int i = 0; i < s.Vertices.Length; i++)
        {
            var n = s.Vertices[i].Normal;
            var t = tan[i] - n * Vector3.Dot(n, tan[i]);
            if (t.LengthSquared() < 1e-12f) t = Vector3.Cross(n, MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
            t = Vector3.Normalize(t);
            var b = Vector3.Cross(n, t);
            if (Vector3.Dot(b, bin[i]) < 0) b = -b;
            s.Vertices[i].Tangent = t;
            s.Vertices[i].Binormal = b;
        }
    }

    // ================================================================ creation helpers

    public static SubMesh NewSubMesh(string shader, List<Vertex> verts, List<int> idx)
    {
        if (verts.Count > 65536) throw new InvalidOperationException($"Sub-mesh has {verts.Count} vertices; the limit is 65536. Split the mesh.");
        var s = new SubMesh
        {
            Shader = shader,
            Params = ShaderLibrary.DefaultParams(shader),
            VertexFormat = ShaderLibrary.VertexFormatFor(shader),
            Vertices = verts.ToArray(),
            Indices = idx.Select(i => (ushort)i).ToArray(),
            GeometryDirty = true,
        };
        for (int i = 0; i < s.Vertices.Length; i++) s.Vertices[i].Color = Vector4.One;
        ComputeTangents(s);
        return s;
    }

    public static Mesh CreateBox(string name, Vector3 size, string shader = "MeshGloss.fx")
    {
        var verts = new List<Vertex>(); var idx = new List<int>();
        var h = size / 2;
        (Vector3 n, Vector3 u, Vector3 v)[] faces =
        {
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ),
            (Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY),
        };
        foreach (var (n, u, v) in faces)
        {
            int start = verts.Count;
            for (int k = 0; k < 4; k++)
            {
                float su = k is 1 or 2 ? 1 : -1, sv = k >= 2 ? 1 : -1;
                verts.Add(new Vertex { Position = (n + u * su + v * sv) * h, Normal = n, UV0 = new((su + 1) / 2, 1 - (sv + 1) / 2) });
            }
            idx.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
        }
        var mesh = new Mesh { Name = name };
        mesh.SubMeshes.Add(NewSubMesh(shader, verts, idx));
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh CreatePlane(string name, float width, float length, string shader = "MeshGloss.fx")
    {
        var verts = new List<Vertex>
        {
            new() { Position = new(-width / 2, -length / 2, 0), Normal = Vector3.UnitZ, UV0 = new(0, 1) },
            new() { Position = new(width / 2, -length / 2, 0), Normal = Vector3.UnitZ, UV0 = new(1, 1) },
            new() { Position = new(width / 2, length / 2, 0), Normal = Vector3.UnitZ, UV0 = new(1, 0) },
            new() { Position = new(-width / 2, length / 2, 0), Normal = Vector3.UnitZ, UV0 = new(0, 0) },
        };
        var mesh = new Mesh { Name = name };
        mesh.SubMeshes.Add(NewSubMesh(shader, verts, new() { 0, 1, 2, 0, 2, 3 }));
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh CreateCylinder(string name, float radius, float height, int segments = 16, string shader = "MeshGloss.fx")
    {
        var verts = new List<Vertex>(); var idx = new List<int>();
        for (int i = 0; i <= segments; i++)
        {
            float a = i * MathF.Tau / segments;
            var n = new Vector3(MathF.Cos(a), MathF.Sin(a), 0);
            verts.Add(new Vertex { Position = n * radius, Normal = n, UV0 = new((float)i / segments, 1) });
            verts.Add(new Vertex { Position = n * radius + new Vector3(0, 0, height), Normal = n, UV0 = new((float)i / segments, 0) });
        }
        for (int i = 0; i < segments; i++)
        {
            int a = i * 2;
            idx.AddRange(new[] { a, a + 2, a + 3, a, a + 3, a + 1 });
        }
        foreach (var (z, nz) in new[] { (0f, -1f), (height, 1f) })
        {
            int center = verts.Count;
            verts.Add(new Vertex { Position = new(0, 0, z), Normal = new(0, 0, nz), UV0 = new(0.5f, 0.5f) });
            for (int i = 0; i <= segments; i++)
            {
                float a = i * MathF.Tau / segments;
                verts.Add(new Vertex { Position = new(MathF.Cos(a) * radius, MathF.Sin(a) * radius, z), Normal = new(0, 0, nz), UV0 = new(0.5f + MathF.Cos(a) / 2, 0.5f - MathF.Sin(a) / 2) });
            }
            for (int i = 0; i < segments; i++)
                idx.AddRange(nz > 0 ? new[] { center, center + 1 + i, center + 2 + i } : new[] { center, center + 2 + i, center + 1 + i });
        }
        var mesh = new Mesh { Name = name };
        mesh.SubMeshes.Add(NewSubMesh(shader, verts, idx));
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh CreateSphere(string name, float radius, int rings = 12, int segments = 24, string shader = "MeshGloss.fx")
    {
        var verts = new List<Vertex>(); var idx = new List<int>();
        for (int r = 0; r <= rings; r++)
        {
            float phi = MathF.PI * r / rings;
            for (int s = 0; s <= segments; s++)
            {
                float th = MathF.Tau * s / segments;
                var n = new Vector3(MathF.Sin(phi) * MathF.Cos(th), MathF.Sin(phi) * MathF.Sin(th), MathF.Cos(phi));
                verts.Add(new Vertex { Position = n * radius, Normal = n, UV0 = new((float)s / segments, (float)r / rings) });
            }
        }
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = r * (segments + 1) + s, b = a + segments + 1;
                idx.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            }
        var mesh = new Mesh { Name = name };
        mesh.SubMeshes.Add(NewSubMesh(shader, verts, idx));
        mesh.RecalculateBounds();
        return mesh;
    }

    // ================================================================ validation

    public static List<string> Validate(AloModel m)
    {
        var issues = new List<string>();
        var dupes = m.Bones.GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && !string.IsNullOrWhiteSpace(g.Key)).ToList();
        if (dupes.Count > 0)
            issues.Add("Bone names used more than once (fine for proxy bones, but hardpoints and attachments look bones up by name): "
                + string.Join(", ", dupes.Take(8).Select(g => $"{g.Key} ×{g.Count()}")) + (dupes.Count > 8 ? ", ..." : ""));
        for (int i = 0; i < m.Bones.Count; i++)
        {
            var b = m.Bones[i];
            if (string.IsNullOrWhiteSpace(b.Name)) issues.Add($"Bone {i} has no name.");
            if (b.Parent >= i) issues.Add($"Bone '{b.Name}' comes before its parent.");
            if (b.Parent < 0 && i != 0) issues.Add($"Bone '{b.Name}' has no parent (only the first bone should be a root).");
        }
        foreach (var o in m.Objects)
        {
            if (o.Bone < 0) issues.Add($"'{o.Name}' is not connected to a bone and will not be placed in game.");
            else if (o.Bone >= m.Bones.Count) issues.Add($"'{o.Name}' points to a bone that does not exist.");
        }
        foreach (var p in m.Proxies)
            if (p.Bone < 0 || p.Bone >= m.Bones.Count) issues.Add($"Proxy '{p.Name}' points to a bone that does not exist.");
        foreach (var mesh in m.Meshes)
        {
            if (mesh.SubMeshes.Count == 0) issues.Add($"Mesh '{mesh.Name}' has no sub-meshes.");
            foreach (var s in mesh.SubMeshes)
            {
                bool rskin = s.Shader.StartsWith("RSkin", StringComparison.OrdinalIgnoreCase);
                if (rskin && !s.IsSkinned) issues.Add($"Mesh '{mesh.Name}' uses {s.Shader} but has no skin data.");
                if (s.IsSkinned && s.SkinMap!.Count > 24) issues.Add($"Mesh '{mesh.Name}' is skinned to {s.SkinMap.Count} bones; Alamo supports 24 per sub-mesh.");
                if (s.Vertices.Length > 65536) issues.Add($"Mesh '{mesh.Name}' has more than 65536 vertices in one sub-mesh.");
                if (s.Indices.Any(i => i >= s.Vertices.Length)) issues.Add($"Mesh '{mesh.Name}' has indices past the end of its vertex list.");
                if (s.Indices.Length / 3 > 65535 && (mesh.Collidable || s.CollisionTree != null))
                    issues.Add($"Collidable mesh '{mesh.Name}' has too many triangles for a collision tree.");
            }
        }
        return issues;
    }
}
