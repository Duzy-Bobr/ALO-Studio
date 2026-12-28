using System.Numerics;

namespace AloCore;

/// <summary>
/// Stock Alamo shaders with the parameter lists and vertex formats the shipped models use
/// (defaults are the most common values found in real EaW/FoC models).
/// </summary>
public static class ShaderLibrary
{
    public sealed record ShaderInfo(string Name, string VertexFormat, (ShaderParamType type, string name, object value)[] Params)
    {
        public bool IsSkinned => Name.StartsWith("RSkin", StringComparison.OrdinalIgnoreCase) || Name.StartsWith("Skin", StringComparison.OrdinalIgnoreCase);
    }

    static readonly Vector4 White0 = new(1, 1, 1, 0);

    static (ShaderParamType, string, object)[] Gloss(bool colorize, bool bump, bool glossTex) =>
        new (ShaderParamType, string, object)[]
        {
            (ShaderParamType.Float4, "Emissive", Vector4.Zero),
            (ShaderParamType.Float4, "Diffuse", White0),
            (ShaderParamType.Float4, "Specular", White0),
            (ShaderParamType.Float, "Shininess", 32f),
        }
        .Concat(colorize ? new (ShaderParamType, string, object)[] { (ShaderParamType.Float4, "Colorization", new Vector4(0, 1, 0, 1)) } : Array.Empty<(ShaderParamType, string, object)>())
        .Concat(bump ? new (ShaderParamType, string, object)[] { (ShaderParamType.Float4, "UVOffset", Vector4.Zero) } : Array.Empty<(ShaderParamType, string, object)>())
        .Concat(new (ShaderParamType, string, object)[] { (ShaderParamType.Texture, "BaseTexture", "") })
        .Concat(bump ? new (ShaderParamType, string, object)[] { (ShaderParamType.Texture, "NormalTexture", "") } : Array.Empty<(ShaderParamType, string, object)>())
        .Concat(glossTex ? new (ShaderParamType, string, object)[] { (ShaderParamType.Texture, "GlossTexture", "") } : Array.Empty<(ShaderParamType, string, object)>())
        .ToArray();

    static readonly (ShaderParamType, string, object)[] Additive =
    {
        (ShaderParamType.Texture, "BaseTexture", ""),
        (ShaderParamType.Float4, "UVScrollRate", Vector4.Zero),
        (ShaderParamType.Float4, "Color", White0),
    };

    public static readonly ShaderInfo[] All =
    {
        new("MeshGloss.fx", "alD3dVertNU2", Gloss(false, false, false)),
        new("MeshAlpha.fx", "alD3dVertNU2", Gloss(false, false, false)),
        new("MeshBumpColorize.fx", "alD3dVertNU2U3U3", Gloss(true, true, false)),
        new("MeshGlossColorize.fx", "alD3dVertNU2", Gloss(true, false, true)),
        new("MeshAdditive.fx", "alD3dVertNU2", Additive),
        new("MeshAlphaScroll.fx", "alD3dVertNU2", Gloss(false, false, false).Append((ShaderParamType.Float4, "UVScrollRate", Vector4.Zero)).ToArray()),
        new("MeshShadowVolume.fx", "alD3dVertN", new (ShaderParamType, string, object)[] { (ShaderParamType.Float4, "DebugColor", new Vector4(0, 1, 1, 1)) }),
        new("MeshCollision.fx", "alD3dVertN", new (ShaderParamType, string, object)[] { (ShaderParamType.Float4, "Color", new Vector4(0, 0, 1, 0.5f)) }),
        new("MeshHeat.fx", "alD3dVertNU2", new (ShaderParamType, string, object)[] { (ShaderParamType.Texture, "DistortionTexture", ""), (ShaderParamType.Float4, "UVScrollRate", Vector4.Zero) }),
        new("MeshShield.fx", "alD3dVertNU2C", new (ShaderParamType, string, object)[]
        {
            (ShaderParamType.Float4, "Color", White0), (ShaderParamType.Float, "EdgeBrightness", 1f),
            (ShaderParamType.Float, "BaseUVScale", 1f), (ShaderParamType.Float, "WaveUVScale", 1f), (ShaderParamType.Float, "DistortUVScale", 1f),
            (ShaderParamType.Float, "BaseUVScrollRate", 0f), (ShaderParamType.Float, "WaveUVScrollRate", 0f), (ShaderParamType.Float, "DistortUVScrollRate", 0f),
            (ShaderParamType.Texture, "BaseTexture", ""), (ShaderParamType.Texture, "WaveTexture", ""), (ShaderParamType.Texture, "DistortionTexture", ""),
        }),
        new("alDefault.fx", "alD3dVertNU2", Array.Empty<(ShaderParamType, string, object)>()),
        new("RSkinGloss.fx", "alD3dVertRSkinNU2", Gloss(false, false, false)),
        new("RSkinAlpha.fx", "alD3dVertRSkinNU2", Gloss(false, false, false)),
        new("RSkinBumpColorize.fx", "alD3dVertRSkinNU2U3U3", Gloss(true, true, false)),
        new("RSkinGlossColorize.fx", "alD3dVertRSkinNU2", Gloss(true, false, true)),
        new("RSkinAdditive.fx", "alD3dVertRSkinNU2", Additive),
        new("RSkinShadowVolume.fx", "alD3dVertRSkinNU2", new (ShaderParamType, string, object)[] { (ShaderParamType.Float4, "DebugColor", new Vector4(0, 1, 1, 1)) }),
    };

    public static ShaderInfo? Find(string shader) =>
        All.FirstOrDefault(s => string.Equals(s.Name, shader, StringComparison.OrdinalIgnoreCase));

    public static string VertexFormatFor(string shader) => Find(shader)?.VertexFormat ?? "alD3dVertNU2";

    /// <summary>The shader and vertex format for a skinned sub-mesh that becomes rigid. Parameters are the same in both.</summary>
    public static (string shader, string format) RigidCounterpart(string shader, string format)
    {
        if (!shader.StartsWith("RSkin", StringComparison.OrdinalIgnoreCase)) return (shader, format.Replace("RSkin", ""));
        var rigid = "Mesh" + shader["RSkin".Length..];
        return (rigid, Find(rigid)?.VertexFormat ?? format.Replace("RSkin", ""));
    }

    public static List<ShaderParam> DefaultParams(string shader)
    {
        var info = Find(shader);
        if (info == null) return new();
        return info.Params.Select(p =>
        {
            var sp = new ShaderParam(p.type, p.name);
            switch (p.value)
            {
                case float f: sp.Float = f; break;
                case int i: sp.Int = i; break;
                case Vector3 v3: sp.Float3 = v3; break;
                case Vector4 v4: sp.Float4 = v4; break;
                case string s: sp.Texture = s; break;
            }
            return sp;
        }).ToList();
    }

    /// <summary>
    /// Switches a sub-mesh to another shader, carrying over parameters that exist in both
    /// (textures, colors) and adjusting the vertex format. Skinned/unskinned mismatches are left to validation.
    /// </summary>
    public static void ApplyShader(SubMesh s, string shader)
    {
        var fresh = DefaultParams(shader);
        foreach (var p in fresh)
        {
            var old = s.GetParam(p.Name);
            if (old != null && old.Type == p.Type)
            {
                p.Int = old.Int; p.Float = old.Float; p.Float3 = old.Float3; p.Float4 = old.Float4; p.Texture = old.Texture;
            }
        }
        if (fresh.Count > 0 || Find(shader) != null) s.Params = fresh;
        s.Shader = shader;
        if (Find(shader) is { } info) s.VertexFormat = info.VertexFormat;
        if (s.VertexFormat.Contains("U3U3")) Editing.ComputeTangents(s);
    }
}
