using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AloCore;
using Matrix4x4 = System.Numerics.Matrix4x4;
using NVec3 = System.Numerics.Vector3;

namespace AloStudio;

/// <summary>Plays the particle effects of a model's proxies in the 3D view.</summary>
public sealed class ProxyPreview
{
    /// <summary>An effect with its colours and texture frames baked into square cells, because WPF cannot tint single particles.</summary>
    sealed class Look
    {
        public required ParticleEffect Effect;
        /// <summary>First cell and number of cells of each emitter; no cells = not drawn.</summary>
        public required Dictionary<ParticleEffect.Emitter, (int first, int count)> Cells;
        public required Dictionary<ParticleEffect.Emitter, DecodedImage> Images;
        public required int CellCount;
        public byte[]? Pixels; // cells one below the other, PixelSize wide
        public int PixelSize;
        public int AtlasStart;
    }

    sealed class Instance
    {
        public required string Key;
        public required int Bone;
        public required Look Look;
        public required ParticleSimulation Simulation;
    }

    /// <summary>Atlas cells per emitter whose look changes over a particle's life.</summary>
    const int LifeSteps = 16;

    readonly Dictionary<string, Look?> _looks = new(StringComparer.OrdinalIgnoreCase);
    List<Instance> _instances = new();
    // One sorted mesh with one single-pass material: WPF fills the depth buffer even for see-through
    // surfaces, so with several meshes or passes near smoke would erase the glow behind it.
    readonly GeometryModel3D _mesh = new();
    List<Look> _atlasLooks = new();
    int _columns = 1;
    double _inset;

    /// <summary>Points at the scene's key light. Lit from there the surface is at full brightness, so textures keep their own colours.</summary>
    static readonly Vector3D TowardsKeyLight = new(0.5, -0.6, 0.8);

    public ModelVisual3D Visual { get; } = new();
    public bool Any => _instances.Count > 0;
    public int ParticleCount => _instances.Sum(i => i.Simulation.Particles.Count);
    public int EffectCount => _instances.Count;

    NVec3 _flight;
    /// <summary>World velocity of the whole model; effects trail behind it.</summary>
    public NVec3 Flight { get => _flight; set { _flight = value; foreach (var i in _instances) i.Simulation.Flight = value; } }

    /// <summary>The effect being edited: used instead of the file of that name.</summary>
    (string fileName, ParticleEffect effect)? _edited;
    public void SetEdited(string fileName, ParticleEffect effect)
    {
        _edited = (fileName, effect);
        foreach (var name in _looks.Keys.Where(n => ProxyFile.Names(n, fileName)).ToList()) _looks.Remove(name);
    }

    public void Restart() { foreach (var i in _instances) i.Simulation.Restart(); }

    /// <summary>The space the particles take up in the first seconds.</summary>
    public (NVec3 min, NVec3 max)? Bounds(Matrix4x4[] bones)
    {
        var min = new NVec3(float.MaxValue); var max = new NVec3(float.MinValue);
        foreach (var i in _instances.Where(i => i.Bone < bones.Length))
        {
            var trial = new ParticleSimulation(i.Look.Effect, 1, _flight) { Repeat = false };
            for (int step = 0; step < 15; step++)
            {
                trial.Advance(0.2);
                foreach (var p in trial.Particles.Where(p => i.Look.Cells[p.Emitter].count > 0 && !p.Emitter.Muted))
                {
                    var at = NVec3.Transform(p.Position, bones[i.Bone]) + p.WorldOffset;
                    min = NVec3.Min(min, at - new NVec3(p.Size / 2)); max = NVec3.Max(max, at + new NVec3(p.Size / 2));
                }
            }
        }
        return min.X <= max.X ? (min, max) : null;
    }

    public ProxyPreview() => Visual.Content = _mesh;

    /// <summary>Forgets loaded effects, for when the texture and model folders change.</summary>
    public void Clear() { _looks.Clear(); _instances.Clear(); _atlasLooks.Clear(); _mesh.Geometry = null; }

    /// <summary>Damage effects wait for their switch, like in the game, but the selected proxy always plays.</summary>
    public static bool IsShown(AloModel m, Proxy p, Settings settings, Proxy? selected) =>
        settings.ShowProxies && (settings.ShowHiddenProxies || p == selected || !(p.Hidden || ProxyFile.AltLevel(p.Name) > 0 || HardpointXml.IsHardpointDamageProxy(m, p)));

    /// <summary>Starts and stops effects to match the model. Effects that were already playing carry on.</summary>
    public void Sync(AloModel? model, TextureResolver? files, Settings settings, Proxy? selected)
    {
        var old = _instances.ToDictionary(i => i.Key);
        _instances = new();
        if (model != null && files != null)
            for (int i = 0; i < model.Proxies.Count; i++)
            {
                var p = model.Proxies[i];
                if (p.Bone < 0 || p.Bone >= model.Bones.Count || !IsShown(model, p, settings, selected) || LookFor(p.Name, files) is not { } look) continue;
                var key = $"{i}|{p.Bone}|{p.Name}";
                if (!old.TryGetValue(key, out var inst) || inst.Look != look)
                {
                    inst = new Instance { Key = key, Bone = p.Bone, Look = look, Simulation = new ParticleSimulation(look.Effect, seed: i + 1, _flight) };
                    if (!look.Effect.BurnsOut) inst.Simulation.Advance(1.5); // start with the effect already burning
                }
                _instances.Add(inst);
            }
        if (_instances.Count == 0) _mesh.Geometry = null;
        else BuildAtlas(_instances.Select(i => i.Look).Distinct().ToList());
    }

    public void Advance(double seconds) { foreach (var i in _instances) i.Simulation.Advance(seconds); }

    /// <summary>Rebuilds the particle quads for the current bone positions and camera.</summary>
    public void Draw(Matrix4x4[] bones, Func<int, bool> boneHidden, NVec3 camera, NVec3 target)
    {
        if (_instances.Count == 0) return;
        var back = NVec3.Normalize(camera - target);
        var right = NVec3.Cross(NVec3.UnitZ, back);
        right = right.LengthSquared() > 1e-8f ? NVec3.Normalize(right) : NVec3.UnitX;
        var up = NVec3.Cross(back, right);

        var all = new List<(ParticleSimulation.Particle p, Look look, NVec3 at, float depth, NVec3 velocity)>();
        foreach (var inst in _instances)
        {
            if (inst.Bone >= bones.Length || boneHidden(inst.Bone)) continue;
            var bone = bones[inst.Bone];
            foreach (var p in inst.Simulation.Particles)
            {
                if (inst.Look.Cells[p.Emitter].count == 0 || p.Size <= 0 || p.Emitter.Muted) continue;
                var at = NVec3.Transform(p.Position, bone) + p.WorldOffset;
                float depth = NVec3.Dot(at - camera, back);
                if (depth < 0) all.Add((p, inst.Look, at, depth, p.Emitter.HasTail ? NVec3.TransformNormal(p.Velocity, bone) + p.WorldVelocity : default));
            }
        }
        all.Sort((a, b) => a.depth.CompareTo(b.depth)); // farthest first

        var pos = new Point3DCollection(all.Count * 4);
        var nrm = new Vector3DCollection(all.Count * 4);
        var uv = new PointCollection(all.Count * 4);
        var idx = new Int32Collection(all.Count * 6);
        double cell = 1.0 / _columns;
        foreach (var (p, look, at, _, velocity) in all)
        {
            // flat particles seen from below are mirrored, so they always face the camera side
            var (x, y) = p.Emitter.WorldOriented ? (NVec3.UnitX, camera.Z >= at.Z ? NVec3.UnitY : -NVec3.UnitY) : (right, up);
            float angle = p.Rotation, tail = 1, speed = velocity.Length();
            if (speed > 1e-4f)
            {
                // a tail pulls out the one corner that points against the flight; fast carried particles grow longer ones
                float vx = NVec3.Dot(velocity, x), vy = NVec3.Dot(velocity, y);
                angle += MathF.Atan2(vy, vx) + MathF.PI / 4;
                float stretch = p.Emitter.TailSize * (p.Emitter.ParentLink != 0 ? speed / 1000 : 1) * MathF.Sqrt(vx * vx + vy * vy) / speed;
                tail = Math.Max(1, stretch / MathF.Sqrt(2));
            }
            float c = MathF.Cos(angle) * p.Size / 2, s = MathF.Sin(angle) * p.Size / 2;
            var a = x * c + y * s; var b = y * c - x * s;
            int n = pos.Count;
            void Corner(NVec3 v) { pos.Add(new Point3D(v.X, v.Y, v.Z)); nrm.Add(TowardsKeyLight); }
            Corner(at - a - b); Corner(at + a - b); Corner(at + a + b); Corner(at + (b - a) * tail);
            var (first, count) = look.Cells[p.Emitter];
            int k = look.AtlasStart + first + Math.Min(count - 1, (int)(p.Age * count));
            double u0 = (k % _columns + _inset) * cell, u1 = (k % _columns + 1 - _inset) * cell;
            double v0 = (k / _columns + _inset) * cell, v1 = (k / _columns + 1 - _inset) * cell;
            uv.Add(new Point(u0, v1)); uv.Add(new Point(u1, v1)); uv.Add(new Point(u1, v0)); uv.Add(new Point(u0, v0));
            idx.Add(n); idx.Add(n + 1); idx.Add(n + 2); idx.Add(n); idx.Add(n + 2); idx.Add(n + 3);
        }
        var g = new MeshGeometry3D { Positions = pos, Normals = nrm, TextureCoordinates = uv, TriangleIndices = idx };
        g.Freeze();
        _mesh.Geometry = g;
    }

    // ================================================================ atlas

    static bool IsAdditive(ParticleEffect.Emitter e) => e.BlendMode is 1 or 4;

    Look? LookFor(string proxyName, TextureResolver files)
    {
        if (_looks.TryGetValue(proxyName, out var look)) return look;
        if (_edited is { } edited && ProxyFile.Names(proxyName, edited.fileName)) return _looks[proxyName] = Prepare(edited.effect, files);
        try { look = ProxyFile.Find(files, proxyName) is { } f && ParticleEffect.IsParticleFile(f.Data) ? Prepare(ParticleEffect.Load(f.Data), files) : null; }
        catch { look = null; } // damaged effect files: the proxy panel says why nothing is drawn
        return _looks[proxyName] = look;
    }

    static Look Prepare(ParticleEffect fx, TextureResolver files)
    {
        var cells = new Dictionary<ParticleEffect.Emitter, (int, int)>();
        var images = new Dictionary<ParticleEffect.Emitter, DecodedImage>();
        int total = 0;
        foreach (var e in fx.Emitters)
        {
            var img = e.CanPreview ? files.Load(e.Texture) : null;
            int count = img == null ? 0 : Enumerable.Range(0, 6).Where(t => t != 4).All(t => Constant(e.Tracks[t])) ? 1 : LifeSteps;
            cells[e] = (total, count);
            if (img != null) images[e] = img;
            total += count;
        }
        return new Look { Effect = fx, Cells = cells, Images = images, CellCount = total };
    }

    void BuildAtlas(List<Look> looks)
    {
        if (looks.Count == _atlasLooks.Count && looks.All(_atlasLooks.Contains)) return;
        _atlasLooks = looks;
        int total = looks.Sum(l => l.CellCount), size = total <= 200 ? 128 : 64;
        _columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(total)));
        _inset = 0.75 / size;
        int width = _columns * size, start = 0;
        var px = new byte[width * width * 4];
        foreach (var look in looks)
        {
            look.AtlasStart = start;
            if (look.Pixels == null || look.PixelSize != size) BakeCells(look, size);
            for (int k = 0; k < look.CellCount; k++)
                for (int y = 0; y < size; y++)
                    Buffer.BlockCopy(look.Pixels!, (k * size + y) * size * 4, px, (((start + k) / _columns * size + y) * width + (start + k) % _columns * size) * 4, size * 4);
            start += look.CellCount;
        }
        var bmp = BitmapSource.Create(width, width, 96, 96, PixelFormats.Pbgra32, null, px, width * 4);
        bmp.Freeze();
        var material = new DiffuseMaterial(new ImageBrush(bmp) { ViewportUnits = BrushMappingMode.Absolute });
        material.Freeze();
        _mesh.Material = material;
    }

    static void BakeCells(Look look, int size)
    {
        look.PixelSize = size;
        look.Pixels = new byte[look.CellCount * size * size * 4];
        foreach (var (e, img) in look.Images)
        {
            var (first, count) = look.Cells[e];
            Parallel.For(0, count, k => BakeCell(e, img, (k + 0.5f) / count, look.Pixels, (first + k) * size * size * 4, size));
        }
    }

    static bool Constant(ParticleEffect.Track t) => t.Keys.All(k => k.value == t.Keys[0].value);

    /// <summary>
    /// One texture frame in the colour the particle has at that age, as premultiplied pixels:
    /// colour with zero alpha adds light without covering what is behind it.
    /// </summary>
    static void BakeCell(ParticleEffect.Emitter e, DecodedImage img, float age, byte[] px, int start, int size)
    {
        int side = Math.Max(1, (int)Math.Sqrt(e.TextureFrames));
        int frame = Math.Max(0, (int)e.Tracks[5].At(age));
        float fw = img.Width / (float)side, fh = img.Height / (float)side;
        float ox = frame % side * fw, oy = frame / side % side * fh;
        // random colour is an addition between 0 and the limit: use the middle
        var rnd = e.RandomColors / 2;
        if (e.Grayscale) rnd.Y = rnd.Z = rnd.X;
        float r = Math.Clamp(e.Tracks[0].At(age) + rnd.X, 0, 1), g = Math.Clamp(e.Tracks[1].At(age) + rnd.Y, 0, 1);
        float b = Math.Clamp(e.Tracks[2].At(age) + rnd.Z, 0, 1), a = Math.Clamp(e.Tracks[3].At(age) + rnd.W, 0, 1);
        bool additive = IsAdditive(e), darken = e.BlendMode is 3 or 6, opaque = e.BlendMode == 0;
        // average over the covered texels, so big frames do not shimmer when shrunk
        int nx = Math.Clamp((int)MathF.Round(fw / size), 1, 8), ny = Math.Clamp((int)MathF.Round(fh / size), 1, 8);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float sb = 0, sg = 0, sr = 0, sa = 0;
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        int sx = Math.Min(img.Width - 1, (int)(ox + (x + (i + 0.5f) / nx) * fw / size));
                        int sy = Math.Min(img.Height - 1, (int)(oy + (y + (j + 0.5f) / ny) * fh / size));
                        int s = (sy * img.Width + sx) * 4;
                        sb += img.Bgra[s]; sg += img.Bgra[s + 1]; sr += img.Bgra[s + 2]; sa += img.Bgra[s + 3];
                    }
                float n = nx * ny;
                sb = sb / n * b; sg = sg / n * g; sr = sr / n * r; sa = sa / n * a;
                int d = start + (y * size + x) * 4;
                if (darken) { px[d + 3] = (byte)(255 - Math.Min(255, (sr + sg + sb) / 3)); continue; } // multiplies the background: dark texels darken
                float cover = opaque ? 1 : sa / 255, colour = additive ? 1 : cover;
                px[d] = (byte)(sb * colour); px[d + 1] = (byte)(sg * colour); px[d + 2] = (byte)(sr * colour); px[d + 3] = additive ? (byte)0 : (byte)(cover * 255);
            }
    }
}
