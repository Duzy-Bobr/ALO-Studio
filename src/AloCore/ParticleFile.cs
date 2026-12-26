using System.Numerics;

namespace AloCore;

/// <summary>One editable value of an emitter, as stored in its property chunk.</summary>
public sealed record ParticleProperty(byte Id, string Label, ParticleProperty.Kind Type, string Section, string? Tip = null, string[]? Options = null, int[]? OptionValues = null)
{
    public enum Kind
    {
        Bool, Int, Float, Vector, Color, Choice,
        /// <summary>Shown with the opposite sign of what the file stores.</summary>
        Negated,
        /// <summary>The file stores how much is random (0..1); shown as the smallest value in percent.</summary>
        MinimumPercent,
        /// <summary>0..1 in the file, shown in percent.</summary>
        Percent,
        /// <summary>A count where the file writes -1 for "endless"; shown as 0.</summary>
        EndlessCount,
        /// <summary>Inverted yes/no.</summary>
        NotBool,
    }

    const string Look = "Look", Spawn = "Spawning", Motion = "Motion", Special = "Special";

    /// <summary>In the order the game's files store them.</summary>
    public static readonly ParticleProperty[] All =
    {
        new(0x04, "Blend mode", Kind.Choice, Look, "Additive glows, Transparent covers (smoke), Inverse darkens",
            new[] { "None", "Additive", "Transparent", "Inverse", "Depth: Additive", "Depth: Transparent", "Depth: Inverse", "Diffuse Transparent", "Stencil darken", "Stencil darken blur", "Heat", "Bump map", "Decal bump map", "Scanlines" }),
        new(0x07, "Spawn in bursts", Kind.Bool, Spawn, "Off: a steady stream"),
        new(0x08, "Particles move with the effect", Kind.Bool, Motion, "On: glow that stays on the projectile. Off: trail that stays behind"),
        new(0x09, "Inward speed", Kind.Negated, Motion, "Units per second towards the centre; negative = outward"),
        new(0x0A, "Acceleration", Kind.Vector, Motion, "Units per second², X Y Z"),
        new(0x0B, "Inward acceleration", Kind.Negated, Motion),
        new(0x0C, "Gravity", Kind.Float, Motion, "Units per second² downwards"),
        new(0x0F, "Lifetime", Kind.Float, Spawn, "Longest life of a particle in seconds"),
        new(0x10, "Frames in texture", Kind.Int, Look, "64 = the texture is a sheet of 8 x 8 pictures"),
        new(0x12, "Minimum size %", Kind.MinimumPercent, Look, "Each particle gets a random size between this and 100%"),
        new(0x13, "Minimum lifetime %", Kind.MinimumPercent, Spawn),
        new(0x17, "Random angle variation %", Kind.Percent, Look),
        new(0x23, "Random turning direction", Kind.Bool, Look),
        new(0x24, "Start delay", Kind.Float, Spawn, "Seconds"),
        new(0x25, "Time between bursts", Kind.Float, Spawn, "Seconds"),
        new(0x26, "Particles per burst", Kind.Int, Spawn),
        new(0x27, "Number of bursts", Kind.EndlessCount, Spawn, "0 = endless"),
        new(0x28, "Inherit parent movement %", Kind.Percent, Motion, "How far particles are carried along by what spawned them"),
        new(0x2A, "Particles per second", Kind.Int, Spawn, "Used when bursts are off"),
        new(0x2C, "Random colour added", Kind.Color, Look, "Red Green Blue Alpha, 0 to 1. The preview shows the average"),
        new(0x2D, "Random colour is grey", Kind.Bool, Look),
        new(0x2E, "Always face camera", Kind.NotBool, Look),
        new(0x2F, "On the ground", Kind.Choice, Special, "Not previewed", new[] { "Nothing", "Disappear", "Bounce", "Stick" }),
        new(0x30, "Bounciness", Kind.Float, Special),
        new(0x31, "Affected by wind", Kind.Bool, Special, "Not previewed"),
        new(0x32, "Freeze after", Kind.Float, Special, "Seconds; 0 = never"),
        new(0x33, "Skip the first", Kind.Float, Special, "Seconds that have already passed when the effect starts"),
        new(0x34, "Emit from mesh", Kind.Choice, Special, "Not previewed", new[] { "No", "Random vertex", "Random point", "Every vertex" }),
        new(0x35, "Acceleration turns with the object", Kind.Bool, Motion),
        new(0x3B, "Heat distortion", Kind.Bool, Special, "Not previewed"),
        new(0x3C, "Mesh emit offset", Kind.Float, Special),
        new(0x3D, "Weather particle", Kind.Bool, Special, "Not previewed"),
        new(0x3E, "Weather cube size", Kind.Float, Special),
        new(0x41, "Has tail", Kind.Bool, Look, "Stretches the particle away from where it flies"),
        new(0x42, "Tail length", Kind.Float, Look),
        new(0x46, "Shows through objects", Kind.Bool, Special, "No depth test"),
        new(0x47, "Weather distance", Kind.Float, Special),
        new(0x48, "Fixed random angle", Kind.Bool, Look, "Each particle keeps a random angle instead of turning"),
    };

    public static ParticleProperty Get(byte id) => All.First(p => p.Id == id);
}

/// <summary>
/// A particle effect file open for editing. Edits change only the chunk they are about, so fields the editor
/// does not know survive, and an unedited file saves byte for byte.
/// </summary>
public sealed class ParticleFile
{
    List<ChunkNode> _roots;

    /// <summary>The effect as currently edited. Replaced after every edit.</summary>
    public ParticleEffect Effect { get; private set; }

    ParticleFile(List<ChunkNode> roots) { _roots = roots; Effect = ParticleEffect.Read(roots); }

    public static ParticleFile Load(byte[] data) => new(ChunkNode.ParseAll(data));
    public byte[] Save() => ChunkNode.Serialize(_roots);

    ChunkNode Root => _roots.First(c => c.Type == 0x900);
    List<ChunkNode> EmitterNodes => (Root.Find(0x800) ?? throw new InvalidDataException("The effect has no emitter list.")).Children;
    ChunkNode Node(int emitter) => EmitterNodes.Where(c => c.Type == 0x700).ElementAt(emitter);

    void Reread() => Effect = ParticleEffect.Read(_roots);

    /// <summary>The state for undo.</summary>
    public byte[] Snapshot() => Save();
    public void Restore(byte[] snapshot) { _roots = ChunkNode.ParseAll(snapshot); Reread(); }

    // ================================================================ whole effect

    /// <summary>A new effect with one glowing emitter.</summary>
    public static ParticleFile New(string name)
    {
        var root = new ChunkNode(0x900, new[]
        {
            new ChunkNode(0, Bin.StrBytes(name)), new ChunkNode(1, Bin.U32Bytes(0)),
            new ChunkNode(0x800, new[] { NewEmitter("glow") }), new ChunkNode(2, new byte[] { 0 }),
        });
        return new ParticleFile(new List<ChunkNode> { root });
    }

    public string Name => Effect.Name;
    public void SetName(string name)
    {
        if (Root.Find(0) is { IsContainer: false } n) n.Data = Bin.StrBytes(name);
        else Root.Children.Insert(0, new ChunkNode(0, Bin.StrBytes(name)));
        Reread();
    }

    /// <summary>Particles live on after the object that carried the effect is gone.</summary>
    public bool LeaveParticles
    {
        get => Root.Children.LastOrDefault(c => c.Type == 2 && !c.IsContainer) is { Data.Length: > 0 } c && c.Data[0] != 0;
        set
        {
            if (Root.Children.LastOrDefault(c => c.Type == 2 && !c.IsContainer) is { } c) c.Data = new[] { (byte)(value ? 1 : 0) };
            else Root.Children.Add(new ChunkNode(2, new[] { (byte)(value ? 1 : 0) }));
            Reread();
        }
    }

    // ================================================================ properties

    static ChunkNode PropertyNode(ChunkNode emitter)
    {
        if (emitter.Find(2) is { } n) return n;
        n = new ChunkNode(2, Array.Empty<byte>());
        emitter.Children.Insert(0, n);
        return n;
    }

    static byte[]? Raw(ChunkNode emitter, byte id) => MiniChunk.Parse(PropertyNode(emitter).Data).FirstOrDefault(m => m.Type == id)?.Data;

    static void SetRaw(ChunkNode emitter, byte id, byte[] value)
    {
        var node = PropertyNode(emitter);
        var minis = MiniChunk.Parse(node.Data);
        if (minis.FirstOrDefault(m => m.Type == id) is { } hit) hit.Data = value;
        else
        {
            // keep the order the game's own files use
            int rank = Array.IndexOf(FileOrder, id), at = minis.Count;
            for (int i = minis.Count - 1; i >= 0; i--)
                if (Array.IndexOf(FileOrder, minis[i].Type) > rank) at = i;
            minis.Insert(at, new MiniChunk(id, value));
        }
        node.Data = MiniChunk.Build(minis);
    }

    /// <summary>The value as shown: 1 number for most, 3 for vectors, 4 for colours. Null when the file does not have it.</summary>
    public float[]? Get(int emitter, ParticleProperty p)
    {
        var d = Raw(Node(emitter), p.Id);
        if (d == null || d.Length < SizeOf(p.Type)) return null;
        // many files store a strength that is switched off: show what the game applies
        if (p.Id == 0x28 && !InheritsMotion(Node(emitter))) return new[] { 0f };
        return p.Type switch
        {
            ParticleProperty.Kind.Bool => new[] { d[0] != 0 ? 1f : 0 },
            ParticleProperty.Kind.NotBool => new[] { d[0] != 0 ? 0f : 1 },
            ParticleProperty.Kind.Int or ParticleProperty.Kind.Choice => new[] { (float)Bin.I32(d, 0) },
            ParticleProperty.Kind.EndlessCount => new[] { (float)Math.Max(0, Bin.I32(d, 0)) },
            ParticleProperty.Kind.Negated => new[] { Bin.F32(d, 0) == 0 ? 0 : -Bin.F32(d, 0) },
            ParticleProperty.Kind.MinimumPercent => new[] { MathF.Round((1 - Bin.F32(d, 0)) * 100, 3) },
            ParticleProperty.Kind.Percent => new[] { MathF.Round(Bin.F32(d, 0) * 100, 3) },
            _ => Enumerable.Range(0, SizeOf(p.Type) / 4).Select(i => Bin.F32(d, i * 4)).ToArray(),
        };
    }

    /// <summary>The game ignores the strength in 0x28 unless this is set.</summary>
    static bool InheritsMotion(ChunkNode emitter) => Raw(emitter, 0x43) is { } on && on.Any(b => b != 0);

    static int SizeOf(ParticleProperty.Kind k) => k switch
    {
        ParticleProperty.Kind.Bool or ParticleProperty.Kind.NotBool => 1,
        ParticleProperty.Kind.Vector => 12,
        ParticleProperty.Kind.Color => 16,
        _ => 4,
    };

    public void Set(int emitter, ParticleProperty p, params float[] v)
    {
        if (v.Any(x => !float.IsFinite(x))) throw new ArgumentException("Not a number.");
        var node = Node(emitter);
        SetRaw(node, p.Id, p.Type switch
        {
            ParticleProperty.Kind.Bool => new[] { (byte)(v[0] != 0 ? 1 : 0) },
            ParticleProperty.Kind.NotBool => new[] { (byte)(v[0] != 0 ? 0 : 1) },
            ParticleProperty.Kind.Int => Bin.U32Bytes((uint)Math.Clamp(v[0], 0, 100000)),
            ParticleProperty.Kind.Choice => Bin.U32Bytes((uint)Math.Clamp((int)v[0], 0, p.Options!.Length - 1)),
            ParticleProperty.Kind.EndlessCount => Bin.U32Bytes(v[0] <= 0 ? uint.MaxValue : (uint)Math.Min(v[0], 100000)),
            ParticleProperty.Kind.Negated => Bin.F32Bytes(-v[0]),
            ParticleProperty.Kind.MinimumPercent => Bin.F32Bytes(1 - Math.Clamp(v[0], 0, 100) / 100),
            ParticleProperty.Kind.Percent => Bin.F32Bytes(v[0] / 100),
            _ => v.SelectMany(Bin.F32Bytes).ToArray(),
        });
        if (p.Id == 0x28 && (v[0] != 0) != InheritsMotion(node)) SetRaw(node, 0x43, new[] { (byte)(v[0] != 0 ? 1 : 0) });
        if (p.Id is 0x0F or 0x13) WriteLifetimeGroup(node);
        Reread();
    }

    /// <summary>The file keeps the lifetime a second time, as the range of the second random group.</summary>
    static void WriteLifetimeGroup(ChunkNode emitter)
    {
        var g = GroupNodes(emitter).ElementAtOrDefault(1);
        if (g == null || Raw(emitter, 0x0F) is not { Length: 4 } life) return;
        float max = Bin.F32(life, 0), random = Raw(emitter, 0x13) is { Length: 4 } r ? Bin.F32(r, 0) : 0;
        Bin.PutI32(g.Data, 0, 1);
        Bin.PutV3(g.Data, 4, new Vector3(0, max * (1 - random), 0));
        Bin.PutV3(g.Data, 16, new Vector3(0, max, 0));
    }

    static void SetText(ChunkNode emitter, uint type, string text)
    {
        if (emitter.Find(type) is { IsContainer: false } n) { n.Data = Bin.StrBytes(text); return; }
        uint[] order = { 0x02, 0x03, 0x16, 0x29, 0x01, 0x36, 0x45 };
        int rank = Array.IndexOf(order, type), at = emitter.Children.FindIndex(c => Array.IndexOf(order, c.Type) > rank);
        emitter.Children.Insert(at < 0 ? emitter.Children.Count : at, new ChunkNode(type, Bin.StrBytes(text)));
    }

    public void SetEmitterName(int emitter, string name) { SetText(Node(emitter), 0x16, name); Reread(); }
    public void SetTexture(int emitter, string file) { SetText(Node(emitter), 0x03, file); Reread(); }

    public string BumpTexture(int emitter) => Node(emitter).Find(0x45) is { } n ? Bin.Str(n.Data) : "";
    public void SetBumpTexture(int emitter, string file)
    {
        if (file.Length > 0) SetText(Node(emitter), 0x45, file);
        else Node(emitter).Children.RemoveAll(c => c.Type == 0x45);
        Reread();
    }

    // ================================================================ random groups

    static IEnumerable<ChunkNode> GroupNodes(ChunkNode emitter) =>
        (emitter.Find(0x29)?.Children ?? new()).Select(g => g.Find(0x1101)).OfType<ChunkNode>().Where(g => g.Data.Length >= 64);

    /// <summary>Changes the start speed or the spawn position.</summary>
    public void SetGroup(int emitter, bool position, ParticleEffect.RandomVector v)
    {
        var g = GroupNodes(Node(emitter)).ElementAtOrDefault(position ? 2 : 0) ?? throw new InvalidDataException("This emitter has no such block.");
        WriteGroup(g.Data, v);
        Reread();
    }

    static byte[] WriteGroup(byte[] d, ParticleEffect.RandomVector v)
    {
        Bin.PutI32(d, 0, (int)v.Shape);
        Bin.PutV3(d, 4, v.Min); Bin.PutV3(d, 16, v.Max); Bin.PutF32(d, 28, v.Side);
        Bin.PutF32(d, 32, v.SphereRadius); Bin.PutU32(d, 36, v.SphereSurface ? 1u : 0);
        Bin.PutF32(d, 40, v.CylinderRadius); Bin.PutU32(d, 44, v.CylinderSurface ? 1u : 0); Bin.PutF32(d, 48, v.CylinderHeight);
        Bin.PutV3(d, 52, v.Value);
        return d;
    }

    // ================================================================ tracks

    /// <summary>Replaces a value-over-life track. Keys run from time 0 to 1; both ends must be there.</summary>
    public void SetTrack(int emitter, int track, IReadOnlyList<(float time, float value)> keys, int interpolation)
    {
        WriteTrack(Node(emitter), track, keys, interpolation);
        Reread();
    }

    static void WriteTrack(ChunkNode emitter, int track, IReadOnlyList<(float time, float value)> keys, int interpolation)
    {
        var sorted = keys.OrderBy(k => k.time).ToList();
        if (sorted.Count < 2) throw new ArgumentException("A track needs a start and an end.");
        if (sorted.Any(k => !float.IsFinite(k.value) || !float.IsFinite(k.time))) throw new ArgumentException("Not a number.");
        var list = emitter.Find(1)?.Children ?? throw new InvalidDataException("This emitter has no tracks.");
        int head = -1, seen = -1;
        for (int i = 0; i < list.Count && head < 0; i++) if (list[i].Type == 0 && ++seen == track) head = i;
        if (head < 0) throw new InvalidDataException("This emitter does not have that track.");
        bool color = track < 4;
        byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255);
        byte[] End(float v) => color ? new[] { Byte(v) } : Bin.F32Bytes(v);
        list[head].Data = MiniChunk.Build(new[] { new MiniChunk(2, End(sorted[0].value)), new MiniChunk(3, End(sorted[^1].value)), new MiniChunk(4, Bin.U32Bytes((uint)interpolation)) });
        var middle = MiniChunk.Build(sorted.Skip(1).Take(sorted.Count - 2).Select(k =>
            new MiniChunk(5, (color ? Bin.U32Bytes(Byte(k.value)) : Bin.F32Bytes(k.value)).Concat(Bin.F32Bytes(Math.Clamp(k.time, 0.0001f, 0.9999f))).ToArray())));
        if (head + 1 < list.Count && list[head + 1].Type == 1) list[head + 1].Data = middle;
        else list.Insert(head + 1, new ChunkNode(1, middle));
    }

    // ================================================================ emitters

    public enum Role { Root, DuringLife, OnDeath }

    /// <summary>What spawns an emitter: (-1, Root) when it runs on its own.</summary>
    public (int parent, Role role) ParentOf(int emitter)
    {
        for (int i = 0; i < Effect.Emitters.Count; i++)
        {
            if (Effect.Emitters[i].SpawnDuringLife == emitter) return (i, Role.DuringLife);
            if (Effect.Emitters[i].SpawnOnDeath == emitter) return (i, Role.OnDeath);
        }
        return (-1, Role.Root);
    }

    static (int death, int life) Links(ChunkNode emitter)
    {
        int death = -1, life = -1;
        if (emitter.Find(0x36) is { } n)
            foreach (var m in MiniChunk.Parse(n.Data).Where(m => m.Data.Length >= 4))
                if (m.Type == 0x37) death = Bin.I32(m.Data, 0); else if (m.Type == 0x39) life = Bin.I32(m.Data, 0);
        return (death, life);
    }

    static void SetLinks(ChunkNode emitter, int death, int life)
    {
        if (Links(emitter) == (death, life)) return;
        var data = MiniChunk.Build(new[] { new MiniChunk(0x37, Bin.U32Bytes((uint)death)), new MiniChunk(0x39, Bin.U32Bytes((uint)life)) });
        if (emitter.Find(0x36) is { } n) { n.Data = data; return; }
        int at = emitter.Children.FindIndex(c => c.Type == 0x45);
        emitter.Children.Insert(at < 0 ? emitter.Children.Count : at, new ChunkNode(0x36, data));
    }

    /// <summary>Adds an emitter, on its own or spawned by the particles of <paramref name="parent"/>. Returns its index.</summary>
    public int AddEmitter(Role role = Role.Root, int parent = -1, string name = "emitter")
    {
        if (role != Role.Root)
        {
            var (death, life) = Links(Node(parent));
            if ((role == Role.OnDeath ? death : life) >= 0) throw new InvalidOperationException("That emitter already spawns another one there.");
        }
        return Insert(NewEmitter(name, burst: role == Role.OnDeath), role, parent);
    }

    int Insert(ChunkNode node, Role role, int parent)
    {
        EmitterNodes.Add(node);
        int index = EmitterNodes.Count(c => c.Type == 0x700) - 1;
        SetRaw(node, 0x14, Bin.U32Bytes((uint)index));
        if (role != Role.Root)
        {
            var (death, life) = Links(Node(parent));
            SetLinks(Node(parent), role == Role.OnDeath ? index : death, role == Role.DuringLife ? index : life);
        }
        Reread();
        return index;
    }

    /// <summary>Copies an emitter as one that runs on its own. Emitters it spawns are not copied.</summary>
    public int Duplicate(int emitter)
    {
        var copy = Node(emitter).Clone();
        SetLinks(copy, -1, -1);
        SetText(copy, 0x16, Effect.Emitters[emitter].Name + " copy");
        return Insert(copy, Role.Root, -1);
    }

    /// <summary>The emitter and everything it spawns.</summary>
    public List<int> WithChildren(int emitter)
    {
        var all = new List<int>();
        void Add(int i)
        {
            if (i < 0 || i >= Effect.Emitters.Count || all.Contains(i)) return;
            all.Add(i);
            Add(Effect.Emitters[i].SpawnDuringLife);
            Add(Effect.Emitters[i].SpawnOnDeath);
        }
        Add(emitter);
        return all;
    }

    /// <summary>Deletes an emitter together with the emitters it spawns.</summary>
    public void Delete(int emitter)
    {
        var gone = WithChildren(emitter);
        if (gone.Count >= Effect.Emitters.Count) throw new InvalidOperationException("An effect needs at least one emitter.");
        var nodes = EmitterNodes.Where(c => c.Type == 0x700).ToList();
        var newIndex = new Dictionary<int, int>();
        for (int i = 0, n = 0; i < nodes.Count; i++) if (!gone.Contains(i)) newIndex[i] = n++;
        foreach (int i in gone) EmitterNodes.Remove(nodes[i]);
        foreach (var (old, now) in newIndex)
        {
            var (death, life) = Links(nodes[old]);
            SetLinks(nodes[old], death < 0 ? death : newIndex.GetValueOrDefault(death, -1), life < 0 ? life : newIndex.GetValueOrDefault(life, -1));
            if (now != old) SetRaw(nodes[old], 0x14, Bin.U32Bytes((uint)now));
        }
        Reread();
    }

    // ================================================================ new emitters

    /// <summary>Property order and sizes of the game's own files.</summary>
    static readonly byte[] FileOrder =
    {
        0x04, 0x05, 0x06, 0x07, 0x43, 0x08, 0x09, 0x0A, 0x0C, 0x0F, 0x12, 0x13, 0x49, 0x10, 0x14, 0x15, 0x17, 0x0B, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2A, 0x2B, 0x2C, 0x2D, 0x2E,
        0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x42, 0x44, 0x46, 0x47, 0x48, 0x11,
    };

    static ChunkNode NewEmitter(string name, bool burst = false)
    {
        byte[] F(float v) => Bin.F32Bytes(v);
        byte[] I(int v) => Bin.U32Bytes((uint)v);
        byte[] B(bool v) => new[] { (byte)(v ? 1 : 0) };
        var node = new ChunkNode(0x700, new[]
        {
            new ChunkNode(0x02, MiniChunk.Build(new (byte id, byte[] data)[]
            {
                (0x04, I(1)), (0x05, I(1)), (0x07, B(burst)), (0x43, B(false)), (0x08, B(!burst)), (0x09, F(0)), (0x0A, Bin.V3Bytes(Vector3.Zero)), (0x0C, F(0)), (0x0F, F(1)),
                (0x12, F(0)), (0x13, F(0)), (0x10, I(64)), (0x14, I(0)), (0x15, B(true)), (0x17, F(0)), (0x0B, F(0)), (0x23, B(false)), (0x24, F(0)), (0x25, F(1)),
                (0x26, I(burst ? 10 : 1)), (0x27, I(-1)), (0x28, F(0)), (0x2A, I(10)), (0x2B, B(true)), (0x2C, new byte[16]), (0x2D, B(false)), (0x2E, B(false)),
                (0x2F, I(0)), (0x30, F(0)), (0x31, B(false)), (0x32, F(0)), (0x33, F(0)), (0x34, I(0)), (0x35, B(false)), (0x3B, B(false)), (0x3C, F(0)), (0x3D, B(false)),
                (0x3E, F(1000)), (0x3F, F(50)), (0x40, F(100)), (0x41, B(false)), (0x42, F(1)), (0x44, B(false)), (0x46, B(false)), (0x47, F(0)), (0x48, B(false)),
            }.Select(x => new MiniChunk(x.id, x.data)))),
            new ChunkNode(0x03, Bin.StrBytes("p_particle_master.tga")),
            new ChunkNode(0x16, Bin.StrBytes(name)),
            new ChunkNode(0x29, new[] { Still(), Still(), Still() }.Select(g => new ChunkNode(0x1100, new[] { new ChunkNode(0x1101, g) }))),
            new ChunkNode(0x01, Enumerable.Range(0, 7).SelectMany(_ => new[] { new ChunkNode(0, Array.Empty<byte>()), new ChunkNode(1, Array.Empty<byte>()) })),
            new ChunkNode(0x36, MiniChunk.Build(new[] { new MiniChunk(0x37, I(-1)), new MiniChunk(0x39, I(-1)) })),
            new ChunkNode(0x45, Bin.StrBytes("p_particle_depth_master.tga")),
        });
        // orange glow that fades out; additive effects fade through their colour
        (float, float)[] Fade(float v) => new[] { (0f, v), (1f, 0f) };
        (float, float)[] Flat(float v) => new[] { (0f, v), (1f, v) };
        WriteTrack(node, 0, Fade(1), 0); WriteTrack(node, 1, Fade(0.5f), 0); WriteTrack(node, 2, Fade(0.15f), 0); WriteTrack(node, 3, Flat(1), 0);
        WriteTrack(node, 4, Flat(10), 0); WriteTrack(node, 5, Flat(2), 2); WriteTrack(node, 6, Flat(0), 0);
        WriteLifetimeGroup(node);
        if (burst) WriteGroup(GroupNodes(node).First().Data, new ParticleEffect.RandomVector { Shape = ParticleEffect.Shape.Sphere, SphereRadius = 20 });
        return node;

        static byte[] Still() => WriteGroup(new byte[64], new ParticleEffect.RandomVector { SphereRadius = 10, CylinderRadius = 10, CylinderHeight = 10, Side = 10 });
    }
}
