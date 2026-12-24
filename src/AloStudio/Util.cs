using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AloCore;
using Quaternion = System.Numerics.Quaternion;

namespace AloStudio;

/// <summary>Transform helpers. Rotation is Euler XYZ in degrees: R = Rx * Ry * Rz (row-vector convention).</summary>
public static class TransformUtil
{
    public static Matrix4x4 Compose(Vector3 translation, Vector3 eulerDeg, Vector3 scale)
    {
        var r = Matrix4x4.CreateRotationX(Rad(eulerDeg.X)) * Matrix4x4.CreateRotationY(Rad(eulerDeg.Y)) * Matrix4x4.CreateRotationZ(Rad(eulerDeg.Z));
        var m = Matrix4x4.CreateScale(scale) * r;
        m.Translation = translation;
        return m;
    }

    public static void Decompose(Matrix4x4 m, out Vector3 translation, out Vector3 eulerDeg, out Vector3 scale)
    {
        translation = m.Translation;
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        scale = new Vector3(x.Length(), y.Length(), z.Length());
        if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) scale.X = -scale.X;
        if (scale.X != 0) x /= scale.X;
        if (scale.Y != 0) y /= scale.Y;
        if (scale.Z != 0) z /= scale.Z;
        float sy = Math.Clamp(-x.Z, -1f, 1f);
        float ry = MathF.Asin(sy), rx, rz;
        if (MathF.Abs(sy) < 0.99999f)
        {
            rx = MathF.Atan2(y.Z, z.Z);
            rz = MathF.Atan2(x.Y, x.X);
        }
        else
        {
            rx = 0;
            rz = MathF.Atan2(-y.X, y.Y);
        }
        eulerDeg = new Vector3(Deg(rx), Deg(ry), Deg(rz));
    }

    /// <summary>Rotates <paramref name="world"/> about <paramref name="pivot"/> by <paramref name="angle"/> radians around <paramref name="axis"/>.</summary>
    public static Matrix4x4 RotateAbout(Matrix4x4 world, Vector3 pivot, Vector3 axis, float angle)
        => world * Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), angle) * Matrix4x4.CreateTranslation(pivot);

    public static float Rad(float d) => d * MathF.PI / 180f;
    public static float Deg(float r) => r * 180f / MathF.PI;

    public static Matrix3D ToMedia(Matrix4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
    public static Point3D P(Vector3 v) => new(v.X, v.Y, v.Z);
    public static Vector3D V(Vector3 v) => new(v.X, v.Y, v.Z);
    public static Vector3 N(Point3D p) => new((float)p.X, (float)p.Y, (float)p.Z);
    public static Vector3 N(Vector3D p) => new((float)p.X, (float)p.Y, (float)p.Z);
}

public static class Fmt
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string F(float v) => Math.Abs(v) < 1e-6f ? "0" : v.ToString("0.#####", Inv);
    public static bool TryF(string s, out float v) => float.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, Inv, out v);

    public static bool TryVec(string s, int n, out float[] v)
    {
        var parts = s.Split(new[] { ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != n && s.Contains(',') && !s.Contains('.')) parts = s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != n) parts = s.Split(new[] { ',', ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        v = new float[n];
        if (parts.Length != n) return false;
        for (int i = 0; i < n; i++) if (!TryF(parts[i], out v[i])) return false;
        return true;
    }
}

public static class ImageUtil
{
    /// <summary>
    /// Converts a decoded texture into a WPF bitmap. Opaque shaders ignore alpha; colorize shaders
    /// use the alpha channel as the team-color mask, like the game does.
    /// </summary>
    public static BitmapSource ToBitmap(DecodedImage img, bool keepAlpha, Color? teamColor)
    {
        var px = img.Bgra;
        if (teamColor is { } tc || !keepAlpha)
        {
            px = (byte[])px.Clone();
            for (int i = 0; i < px.Length; i += 4)
            {
                if (teamColor is { } t)
                {
                    float a = px[i + 3] / 255f;
                    px[i] = (byte)(px[i] * (1 - a) + px[i] * t.B / 255f * a);
                    px[i + 1] = (byte)(px[i + 1] * (1 - a) + px[i + 1] * t.G / 255f * a);
                    px[i + 2] = (byte)(px[i + 2] * (1 - a) + px[i + 2] * t.R / 255f * a);
                }
                if (!keepAlpha) px[i + 3] = 255;
            }
        }
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, keepAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, px, img.Width * 4);
        bmp.Freeze();
        return bmp;
    }
}
