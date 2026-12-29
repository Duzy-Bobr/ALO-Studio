using System.Buffers.Binary;

namespace AloCore;

/// <summary>A decoded texture: 32-bit BGRA pixels, top row first.</summary>
public sealed record DecodedImage(int Width, int Height, byte[] Bgra, bool HasAlpha);

/// <summary>Decoders for the texture formats Alamo models use (DDS: DXT1/3/5 + common uncompressed; TGA).</summary>
public static class TextureDecoder
{
    public static DecodedImage? Decode(byte[] data, string nameHint)
    {
        try
        {
            if (data.Length > 128 && data[0] == 'D' && data[1] == 'D' && data[2] == 'S' && data[3] == ' ') return DecodeDds(data);
            if (nameHint.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)) return DecodeTga(data);
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------- DDS

    static DecodedImage? DecodeDds(byte[] d)
    {
        int height = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(12));
        int width = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(16));
        uint pfFlags = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(80));
        uint fourCC = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(84));
        int bpp = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(88));
        uint rMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(92));
        uint gMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(96));
        uint bMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(100));
        uint aMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(104));
        int o = 128;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;
        var outp = new byte[width * height * 4];

        if ((pfFlags & 0x4) != 0)
        {
            string cc = new(new[] { (char)(fourCC & 0xFF), (char)((fourCC >> 8) & 0xFF), (char)((fourCC >> 16) & 0xFF), (char)(fourCC >> 24) });
            int mode = cc switch { "DXT1" => 1, "DXT2" or "DXT3" => 3, "DXT4" or "DXT5" => 5, _ => 0 };
            if (mode == 0) return null;
            int blockSize = mode == 1 ? 8 : 16;
            bool alpha = mode != 1;
            for (int by = 0; by < (height + 3) / 4; by++)
                for (int bx = 0; bx < (width + 3) / 4; bx++)
                {
                    if (o + blockSize > d.Length) return new DecodedImage(width, height, outp, alpha);
                    DecodeBlock(d, o, mode, outp, bx * 4, by * 4, width, height, ref alpha);
                    o += blockSize;
                }
            return new DecodedImage(width, height, outp, alpha);
        }

        if ((pfFlags & 0x40) != 0 || (pfFlags & 0x20000) != 0 || (pfFlags & 0x2) != 0)
        {
            int bytes = bpp / 8;
            if (bytes is < 1 or > 4) return null;
            bool hasAlpha = (pfFlags & 0x1) != 0 && aMask != 0;
            for (int i = 0; i < width * height && o + bytes <= d.Length; i++, o += bytes)
            {
                uint px = 0;
                for (int k = 0; k < bytes; k++) px |= (uint)d[o + k] << (8 * k);
                byte r = Channel(px, rMask), g = (pfFlags & 0x20000) != 0 ? r : Channel(px, gMask), b = (pfFlags & 0x20000) != 0 ? r : Channel(px, bMask);
                byte a = hasAlpha ? Channel(px, aMask) : (byte)255;
                if ((pfFlags & 0x2) != 0 && (pfFlags & 0x40) == 0 && (pfFlags & 0x20000) == 0) { r = g = b = 255; a = Channel(px, aMask); hasAlpha = true; }
                outp[i * 4] = b; outp[i * 4 + 1] = g; outp[i * 4 + 2] = r; outp[i * 4 + 3] = a;
            }
            return new DecodedImage(width, height, outp, hasAlpha);
        }
        return null;
    }

    static byte Channel(uint px, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return (byte)(((px & mask) >> shift) * 255 / max);
    }

    static void DecodeBlock(byte[] d, int o, int mode, byte[] outp, int x0, int y0, int w, int h, ref bool alpha)
    {
        Span<byte> alphas = stackalloc byte[16];
        alphas.Fill(255);
        int c = o;
        if (mode == 3)
        {
            for (int i = 0; i < 16; i++) alphas[i] = (byte)(((d[o + i / 2] >> (4 * (i & 1))) & 0xF) * 17);
            c = o + 8;
        }
        else if (mode == 5)
        {
            byte a0 = d[o], a1 = d[o + 1];
            Span<byte> pal = stackalloc byte[8];
            pal[0] = a0; pal[1] = a1;
            if (a0 > a1) for (int i = 1; i < 7; i++) pal[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
            else { for (int i = 1; i < 5; i++) pal[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); pal[6] = 0; pal[7] = 255; }
            ulong bits = 0;
            for (int i = 0; i < 6; i++) bits |= (ulong)d[o + 2 + i] << (8 * i);
            for (int i = 0; i < 16; i++) alphas[i] = pal[(int)((bits >> (3 * i)) & 7)];
            c = o + 8;
        }

        ushort c0 = (ushort)(d[c] | d[c + 1] << 8), c1 = (ushort)(d[c + 2] | d[c + 3] << 8);
        Span<byte> col = stackalloc byte[16];
        Expand(c0, col[..4]); Expand(c1, col.Slice(4, 4));
        bool fourColor = mode != 1 || c0 > c1;
        for (int k = 0; k < 3; k++)
        {
            if (fourColor)
            {
                col[8 + k] = (byte)((2 * col[k] + col[4 + k]) / 3);
                col[12 + k] = (byte)((col[k] + 2 * col[4 + k]) / 3);
            }
            else
            {
                col[8 + k] = (byte)((col[k] + col[4 + k]) / 2);
                col[12 + k] = 0;
            }
        }
        col[3] = col[7] = col[11] = 255;
        col[15] = (byte)(fourColor ? 255 : 0);
        uint idx = (uint)(d[c + 4] | d[c + 5] << 8 | d[c + 6] << 16 | d[c + 7] << 24);
        for (int i = 0; i < 16; i++)
        {
            int x = x0 + (i & 3), y = y0 + (i >> 2);
            if (x >= w || y >= h) continue;
            int ci = (int)((idx >> (2 * i)) & 3) * 4;
            int p = (y * w + x) * 4;
            outp[p] = col[ci + 2]; outp[p + 1] = col[ci + 1]; outp[p + 2] = col[ci];
            byte a = mode == 1 ? col[ci + 3] : alphas[i];
            if (a < 255) alpha = true;
            outp[p + 3] = a;
        }
    }

    static void Expand(ushort c, Span<byte> rgb)
    {
        int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
        rgb[0] = (byte)(r << 3 | r >> 2); rgb[1] = (byte)(g << 2 | g >> 4); rgb[2] = (byte)(b << 3 | b >> 2);
    }

    // ---------------------------------------------------------------- TGA

    static DecodedImage? DecodeTga(byte[] d)
    {
        int idLen = d[0], cmapType = d[1], type = d[2];
        int cmapLen = d[5] | d[6] << 8, cmapBits = d[7];
        int w = d[12] | d[13] << 8, h = d[14] | d[15] << 8, bpp = d[16], desc = d[17];
        if (cmapType != 0 || (type != 2 && type != 10 && type != 3 && type != 11) || w == 0 || h == 0) return null;
        int bytes = bpp / 8;
        int o = 18 + idLen + cmapLen * ((cmapBits + 7) / 8);
        var px = new byte[w * h * 4];
        bool rle = type >= 9, gray = type == 3 || type == 11;
        int n = 0;

        void Put(int at)
        {
            int p = n * 4;
            if (gray) { px[p] = px[p + 1] = px[p + 2] = d[at]; px[p + 3] = 255; }
            else if (bytes == 2)
            {
                int v = d[at] | d[at + 1] << 8;
                px[p] = (byte)((v & 31) << 3); px[p + 1] = (byte)(((v >> 5) & 31) << 3); px[p + 2] = (byte)(((v >> 10) & 31) << 3); px[p + 3] = 255;
            }
            else { px[p] = d[at]; px[p + 1] = d[at + 1]; px[p + 2] = d[at + 2]; px[p + 3] = bytes == 4 ? d[at + 3] : (byte)255; }
            n++;
        }

        while (n < w * h && o < d.Length)
        {
            if (!rle) { Put(o); o += bytes; continue; }
            int hdr = d[o++], count = (hdr & 127) + 1;
            if ((hdr & 128) != 0) { for (int i = 0; i < count && n < w * h; i++) Put(o); o += bytes; }
            else for (int i = 0; i < count && n < w * h; i++) { Put(o); o += bytes; }
        }

        if ((desc & 0x20) == 0) // bottom-up: flip
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h / 2; y++)
            {
                Buffer.BlockCopy(px, y * w * 4, row, 0, w * 4);
                Buffer.BlockCopy(px, (h - 1 - y) * w * 4, px, y * w * 4, w * 4);
                Buffer.BlockCopy(row, 0, px, (h - 1 - y) * w * 4, w * 4);
            }
        }
        return new DecodedImage(w, h, px, bytes == 4);
    }
}

/// <summary>
/// Finds textures the way the game does. The search goes through layers in priority order: the model's own folder,
/// then each Data folder (the model's mod, its parent mods, the game and any plain texture folders the user added). Inside a layer, loose files in Art\Textures
/// come first, then the layer's MEG archives (later entries of megafiles.xml win).
/// Texture names in ALOs usually say .tga while the files on disk are .dds, so both are tried.
/// </summary>
public sealed class TextureResolver
{
    public sealed class Layer
    {
        public required string Label { get; init; }
        public string? DataFolder { get; init; }
        public List<string> Folders { get; } = new();
        public List<MegArchive> Megs { get; } = new();   // highest priority first
    }

    readonly List<Layer> _layers = new();
    readonly Dictionary<string, (DecodedImage? img, string? source)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Layer> Layers => _layers;
    public IReadOnlyList<string> Folders => _layers.SelectMany(l => l.Folders).ToList();
    public IReadOnlyList<MegArchive> Megs => _layers.SelectMany(l => l.Megs).ToList();

    public void Clear() { _layers.Clear(); _cache.Clear(); }

    /// <summary>Sets up search paths for a model file: its folder, its mod, the mod's parents, then the game installs.</summary>
    public void ConfigureFor(string? modelPath, IReadOnlyList<string> gameDataFolders, Func<string, IEnumerable<string>>? userParents = null)
    {
        Clear();
        string? modData = ModLayout.FindDataFolder(modelPath);
        if (modelPath != null)
        {
            var own = new Layer { Label = "model folder" };
            own.Folders.Add(Path.GetDirectoryName(Path.GetFullPath(modelPath))!);
            // loose models outside a Data folder: still try the usual ..\Textures next to ..\Models
            if (modData == null && Directory.GetParent(own.Folders[0])?.FullName is { } art && Directory.Exists(Path.Combine(art, "Textures")))
                own.Folders.Add(Path.Combine(art, "Textures"));
            _layers.Add(own);
        }
        userParents ??= _ => Array.Empty<string>();
        var start = new List<string>();
        if (modData != null) start.Add(modData);
        else if (ModLayout.ParentKeyFor(modelPath) is { } key) // loose model: the user's parents for its folder
            start.AddRange(userParents(key).Select(r => ModLayout.Resolve(r, gameDataFolders)).OfType<string>());
        foreach (var data in ModLayout.SearchOrder(start, userParents, gameDataFolders))
            AddDataFolder(data);
    }

    /// <summary>Adds a Data folder as the next (lowest priority) layer.</summary>
    public Layer AddDataFolder(string data, string? label = null)
    {
        var layer = CreateLayer(data, label);
        _layers.Add(layer);
        _cache.Clear();
        return layer;
    }

    public static Layer CreateLayer(string data, string? label = null)
    {
        var layer = new Layer { Label = label ?? ModLayout.DisplayName(data), DataFolder = data };
        var tex = Path.Combine(data, "Art", "Textures");
        if (Directory.Exists(tex)) layer.Folders.Add(tex);
        if (ModLayout.ModRootOf(data) == null) // a plain folder: textures lie in it or in its Textures folder
        {
            layer.Folders.Add(data);
            if (Directory.Exists(Path.Combine(data, "Textures"))) layer.Folders.Add(Path.Combine(data, "Textures"));
        }
        foreach (var meg in MegsIn(data))
            try { layer.Megs.Add(new MegArchive(meg)); } catch { }
        return layer;
    }

    static readonly string[] SkipMegs = { "speech", "music", "movie", "cinematic", "sfx", "audio", "maps", "voice" };

    /// <summary>The MEG archives of a Data folder that can hold art, highest priority first.</summary>
    public static List<string> MegsIn(string data)
    {
        var list = new List<string>();
        if (!Directory.Exists(data)) return list;
        var root = Directory.GetParent(data)?.FullName ?? data;
        var xml = Directory.EnumerateFiles(data, "megafiles.xml").FirstOrDefault();
        if (xml != null)
        {
            try
            {
                foreach (var e in System.Xml.Linq.XDocument.Load(xml).Descendants().Where(x => x.Name.LocalName.Equals("File", StringComparison.OrdinalIgnoreCase)))
                {
                    var rel = e.Value.Trim();
                    if (rel.Length == 0) continue;
                    var p = Path.Combine(root, rel);
                    if (!File.Exists(p)) p = Path.Combine(data, Path.GetFileName(rel));
                    if (File.Exists(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
                }
            }
            catch { list.Clear(); }
        }
        // older mods ship without megafiles.xml: take every MEG, patches last so they win
        if (list.Count == 0)
            list.AddRange(Directory.EnumerateFiles(data, "*.meg")
                .OrderBy(f => Path.GetFileName(f).Contains("patch", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase));
        list.RemoveAll(m => SkipMegs.Any(k => Path.GetFileName(m).Contains(k, StringComparison.OrdinalIgnoreCase)));
        list.Reverse(); // later entries override earlier ones
        return list;
    }

    public DecodedImage? Load(string textureName) => Locate(textureName).img;

    /// <summary>Where a texture comes from, e.g. "Thrawn's Revenge: Textures.meg", or null when it is missing.</summary>
    public string? SourceOf(string textureName) => Locate(textureName).source;

    (DecodedImage? img, string? source) Locate(string textureName)
    {
        if (string.IsNullOrWhiteSpace(textureName)) return (null, null);
        if (_cache.TryGetValue(textureName, out var hit)) return hit;
        var result = Find(textureName, _layers);
        _cache[textureName] = result;
        return result;
    }

    static string[] Candidates(string textureName)
    {
        var file = Path.GetFileName(textureName.Replace('/', '\\'));
        return new[] { Path.ChangeExtension(file, ".dds"), file, Path.ChangeExtension(file, ".tga") }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static (DecodedImage? img, string? source) Find(string textureName, IEnumerable<Layer> layers)
    {
        var candidates = Candidates(textureName);
        foreach (var layer in layers)
        {
            foreach (var folder in layer.Folders)
                foreach (var c in candidates)
                {
                    var p = Path.Combine(folder, c);
                    if (File.Exists(p) && TextureDecoder.Decode(File.ReadAllBytes(p), c) is { } img)
                        return (img, ModLayout.ModRootOf(layer.DataFolder) == null ? layer.Label : $"{layer.Label}: Art\\Textures");
                }
            foreach (var meg in layer.Megs)
                foreach (var c in candidates)
                    if (meg.Find(@"DATA\ART\TEXTURES\" + c.ToUpperInvariant()) is { } e && TextureDecoder.Decode(meg.Read(e), c) is { } img)
                        return (img, $"{layer.Label}: {Path.GetFileName(meg.Path)}");
        }
        return (null, null);
    }

    /// <summary>True when a layer has the texture (loose or in one of its MEGs), without decoding it.</summary>
    public static bool LayerHas(Layer layer, string textureName)
    {
        var candidates = Candidates(textureName);
        foreach (var folder in layer.Folders)
            if (candidates.Any(c => File.Exists(Path.Combine(folder, c)))) return true;
        foreach (var meg in layer.Megs)
            if (candidates.Any(c => meg.Find(@"DATA\ART\TEXTURES\" + c.ToUpperInvariant()) != null)) return true;
        return false;
    }

    /// <summary>Loads an ALO by file name from Art\Models or the MEGs, in the same order as textures.</summary>
    public (byte[] data, string source, string? path)? LoadModelFile(string fileName)
    {
        foreach (var layer in _layers)
        {
            var folder = layer.DataFolder == null ? layer.Folders.FirstOrDefault() : Path.Combine(layer.DataFolder, "Art", "Models");
            if (folder != null && File.Exists(Path.Combine(folder, fileName)))
                return (File.ReadAllBytes(Path.Combine(folder, fileName)), layer.DataFolder == null ? layer.Label : $"{layer.Label}: Art\\Models", Path.Combine(folder, fileName));
            foreach (var meg in layer.Megs)
                if (meg.Find(@"DATA\ART\MODELS\" + fileName.ToUpperInvariant()) is { } e)
                    return (meg.Read(e), $"{layer.Label}: {Path.GetFileName(meg.Path)}", null);
        }
        return null;
    }

    /// <summary>Finds a model inside the configured MEG archives (for "open from MEG").</summary>
    public IEnumerable<(MegArchive meg, MegArchive.Entry entry)> ModelsInMegs() =>
        Megs.SelectMany(m => m.Entries.Where(e => e.Name.EndsWith(".ALO", StringComparison.OrdinalIgnoreCase)).Select(e => (m, e)));
}
