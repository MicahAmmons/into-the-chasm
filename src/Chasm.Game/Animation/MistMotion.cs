using Chasm.Core.Animation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Chasm.Game.Animation;

/// <summary>
/// The moving mist. Its still shape (reach, trail, edge only, density) is worked out once per
/// picture by <see cref="MistShapes"/>; every frame, two layers of the cloud texture drift through
/// it and decide where the mist is thick or thin: thick in the middle, broken into wisps towards
/// the edge of its reach.
///
/// Done two ways from the same numbers: on the graphics card by the Mist shader
/// (content/shaders/game/Mist.fx), or on the CPU here (a stand-in, slower, for when the shader isn't
/// compiled). Keep <see cref="Combine"/> and Mist.fx in step.
/// </summary>
public static class MistMotion
{
    /// <summary>Canvas pixels the cloud texture spans once at puff size 1 (bigger = bigger puffs).</summary>
    public const float BasePuff = 220f;

    /// <summary>One frame's settings, shared by the shader and the CPU stand-in.</summary>
    public readonly record struct Settings(Vector2 Offset1, Vector2 Offset2, float Scale1, float Scale2, Vector2 Dir, float Stretch, bool Trail);

    /// <summary>
    /// Settings at <paramref name="time"/> seconds. Billow: two layers drifting apart (the cloud's own
    /// direction, and 120 degrees round from it), so puffs form and melt. Trail: both stream along the
    /// trail's direction, stretched that way into wisps.
    /// </summary>
    public static Settings For(TrackEffect e, MistLook look, float time)
    {
        float puff = Math.Max(0.05f, e.PuffSize) * Math.Max(0.05f, look.Scale);
        float s1 = 1f / (BasePuff * puff), s2 = 1f / (BasePuff * puff * 0.62f);
        float speed = Math.Max(4f, look.Speed) * e.Boil;
        if (e.Mode == MistMode.Trail)
        {
            float a = MathHelper.ToRadians(e.Direction);
            // Along the trail the pattern streams outward (it moves +along, so we sample further back).
            return new Settings(new Vector2(-speed * time * s1 * 0.35f, 0.13f), new Vector2(-speed * 1.6f * time * s2 * 0.35f, 0.57f),
                s1, s2, new Vector2(MathF.Cos(a), MathF.Sin(a)), 0.35f, true);
        }
        float d = MathHelper.ToRadians(look.Direction);
        var v1 = new Vector2(MathF.Cos(d), MathF.Sin(d)) * speed;
        var v2 = new Vector2(MathF.Cos(d + 2.094f), MathF.Sin(d + 2.094f)) * speed * 0.7f;
        return new Settings(-v1 * time * s1, -v2 * time * s2 + new Vector2(0.31f, 0.77f), s1, s2, Vector2.UnitX, 1f, false);
    }

    /// <summary>Where in the cloud texture (0..1, wrapping) a shape pixel looks, for each of the two layers.</summary>
    public static (Vector2, Vector2) NoiseAt(Vector2 p, in Settings s)
    {
        var r = s.Trail ? new Vector2(Vector2.Dot(p, s.Dir) * s.Stretch, -p.X * s.Dir.Y + p.Y * s.Dir.X) : p;
        return (r * s.Scale1 + s.Offset1, r * s.Scale2 + s.Offset2);
    }

    /// <summary>
    /// The mist's thickness from its still shape and the two cloud samples, each already stretched to
    /// 0..1 by the texture's own range (<see cref="NoiseSource.Low"/>, <see cref="NoiseSource.High"/>).
    /// </summary>
    public static float Combine(float shape, float n1, float n2)
    {
        float n = Math.Clamp((n1 + n2 - 1f) * 1.2f + 0.5f, 0, 1);
        float m = Math.Clamp(shape * 1.3f - 0.3f + (n - 0.5f) * 1.1f, 0, 1);
        return m * m * (3 - 2 * m);   // soft edges to the puffs
    }
}

/// <summary>The CPU stand-in for the Mist shader: one working texture per layer's mist, redrawn each frame.</summary>
public sealed class MistCpu
{
    private Texture2D? _target;
    private Color[] _out = Array.Empty<Color>();
    private float[] _shape = Array.Empty<float>();
    private Texture2D? _shapeTex;

    public Texture2D Draw(Texture2D shape, NoiseSource noise, in MistMotion.Settings s)
    {
        int w = shape.Width, h = shape.Height;
        if (_shapeTex != shape)
        {
            var px = new Color[w * h];
            shape.GetData(px);
            _shape = px.Select(c => c.A / 255f).ToArray();
            _out = new Color[w * h];
            _target?.Dispose();
            _target = new Texture2D(shape.GraphicsDevice, w, h);
            _shapeTex = shape;
        }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float sh = _shape[i];
                if (sh <= 0.001f) { _out[i] = Color.Transparent; continue; }
                var (q1, q2) = MistMotion.NoiseAt(new Vector2(x + 0.5f, y + 0.5f), s);
                float m = MistMotion.Combine(sh, noise.Normalized(q1), noise.Normalized(q2));
                _out[i] = new Color(m, m, m, m);
            }
        _target!.SetData(_out);
        return _target;
    }
}

/// <summary>
/// The noise a mist moves with, made from a cloud texture: shrunk to 128 px wide (averaging away its
/// fine grain, so the mist makes soft puffs rather than static), softened, and wrapping round. Its
/// brightness is sampled by the CPU stand-in, and it's also a small texture the Mist shader uses.
/// </summary>
public sealed class NoiseSource
{
    public const int Size = 128;
    private static readonly Dictionary<Texture2D, NoiseSource> Cache = new();
    private readonly float[] _v;
    private readonly int _w, _h;

    /// <summary>The softened noise as a texture (grey), for the shader.</summary>
    public Texture2D Texture { get; }

    /// <summary>Its darkest and brightest (5% / 95%): brightness is stretched from these to 0..1, so faint clouds still make wisps.</summary>
    public float Low { get; }
    public float High { get; }

    private NoiseSource(Texture2D t)
    {
        var px = new Color[t.Width * t.Height];
        t.GetData(px);
        _w = Size;
        _h = Math.Max(8, (int)MathF.Round(Size * t.Height / (float)t.Width));
        // Average each block of the cloud texture (premultiplied brightness, as the shader would see it).
        var sum = new float[_w * _h];
        var count = new int[_w * _h];
        for (int y = 0; y < t.Height; y++)
        {
            int ty = Math.Min(_h - 1, y * _h / t.Height);
            for (int x = 0; x < t.Width; x++)
            {
                var c = px[y * t.Width + x];
                int i = ty * _w + Math.Min(_w - 1, x * _w / t.Width);
                sum[i] += (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
                count[i]++;
            }
        }
        var v = new float[_w * _h];
        for (int i = 0; i < v.Length; i++) v[i] = count[i] > 0 ? sum[i] / count[i] : 0;
        _v = Blur(Blur(v));
        var sorted = (float[])_v.Clone();
        Array.Sort(sorted);
        Low = sorted[(int)(sorted.Length * 0.05f)];
        High = Math.Max(Low + 0.02f, sorted[(int)(sorted.Length * 0.95f)]);
        Texture = new Texture2D(t.GraphicsDevice, _w, _h);
        Texture.SetData(_v.Select(f => new Color(f, f, f, 1f)).ToArray());
    }

    /// <summary>A small wrapping blur (3x3), to soften the noise.</summary>
    private float[] Blur(float[] v)
    {
        var o = new float[v.Length];
        for (int y = 0; y < _h; y++)
            for (int x = 0; x < _w; x++)
            {
                float t = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        t += v[((y + dy + _h) % _h) * _w + (x + dx + _w) % _w] * (dx == 0 && dy == 0 ? 4 : dx == 0 || dy == 0 ? 2 : 1);
                o[y * _w + x] = t / 16f;
            }
        return o;
    }

    public static NoiseSource Of(Texture2D t)
    {
        if (!Cache.TryGetValue(t, out var n)) Cache[t] = n = new NoiseSource(t);
        return n;
    }

    public float Normalized(Vector2 uv) => Math.Clamp((Sample(uv) - Low) / (High - Low), 0, 1);

    public float Sample(Vector2 uv)
    {
        float x = (uv.X - MathF.Floor(uv.X)) * _w - 0.5f, y = (uv.Y - MathF.Floor(uv.Y)) * _h - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float tx = x - x0, ty = y - y0;
        int X(int v) { v %= _w; return v < 0 ? v + _w : v; }
        int Y(int v) { v %= _h; return v < 0 ? v + _h : v; }
        float a = _v[Y(y0) * _w + X(x0)], b = _v[Y(y0) * _w + X(x0 + 1)], c = _v[Y(y0 + 1) * _w + X(x0)], d = _v[Y(y0 + 1) * _w + X(x0 + 1)];
        return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
    }
}
