using Chasm.Core.Animation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Chasm.Game.Animation;

/// <summary>
/// The groundwork for mist effects, worked out once per picture and shared by every creature using
/// it: the picture with empty room around it (mist spills past the outline), and its distance map
/// (how far each pixel is from the outline). From those, the mist's shape for an effect's settings:
/// billowing out on every side by its reach, or trailing off in one direction.
/// </summary>
public static class MistShapes
{
    /// <summary>Room around a picture for mist: enough for the reach, in steps of 16 so pictures share it.</summary>
    public static int PadFor(float reach) => Math.Max(16, (int)MathF.Ceiling((reach + 8) / 16f) * 16);

    public sealed class Field
    {
        public required Texture2D Source { get; init; }
        public required int Pad { get; init; }
        public int Width => Source.Width + Pad * 2;
        public int Height => Source.Height + Pad * 2;
        /// <summary>Distance from the outline per padded pixel: negative inside, positive outside.</summary>
        public required float[] Distance { get; init; }
        /// <summary>Coverage per padded pixel (0..1).</summary>
        public required float[] Alpha { get; init; }
    }

    private static readonly Dictionary<(Texture2D, int), Field> Fields = new();
    private static readonly Dictionary<(Field, string), Texture2D> Shapes = new();

    /// <summary>The picture's padded distance map (made the first time it's asked for).</summary>
    public static Field FieldOf(Texture2D source, int pad)
    {
        if (Fields.TryGetValue((source, pad), out var f)) return f;
        var px = new Color[source.Width * source.Height];
        source.GetData(px);
        int w = source.Width + pad * 2, h = source.Height + pad * 2;
        var a = new float[w * h];
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                a[(y + pad) * w + x + pad] = px[y * source.Width + x].A / 255f;
        f = new Field { Source = source, Pad = pad, Distance = DistanceField.Compute(a, w, h), Alpha = a };
        Fields[(source, pad)] = f;
        return f;
    }

    /// <summary>
    /// The mist's shape for <paramref name="e"/> on this picture: white, its coverage the mist's
    /// thickness (premultiplied, so it can be tinted). Rebuilt only when the shape settings change.
    /// </summary>
    public static Texture2D ShapeOf(Field f, TrackEffect e)
    {
        string key = $"{e.Mode}|{e.Reach:0.#}|{e.Direction:0.#}|{e.Density:0.##}|{e.EdgeOnly}";
        if (Shapes.TryGetValue((f, key), out var tex)) return tex;
        var cover = Cover(f, e);
        var px = new Color[cover.Length];
        for (int i = 0; i < px.Length; i++) { float c = cover[i]; px[i] = new Color(c, c, c, c); }
        tex = new Texture2D(f.Source.GraphicsDevice, f.Width, f.Height);
        tex.SetData(px);
        // Settings change while dragging a slider: don't keep every in-between shape.
        foreach (var old in Shapes.Where(kv => kv.Key.Item1 == f).ToList()) { if (Shapes.Count > 64) { old.Value.Dispose(); Shapes.Remove(old.Key); } }
        Shapes[(f, key)] = tex;
        return tex;
    }

    /// <summary>The mist's thickness per padded pixel (0..1).</summary>
    public static float[] Cover(Field f, TrackEffect e)
    {
        int w = f.Width, h = f.Height;
        var d = f.Distance;
        float reach = Math.Max(1f, e.Reach);
        var outp = new float[d.Length];

        // How much mist a distance gives: full at the outline, gone at the reach; inside full
        // (or, edge only, fading out over half the reach going in).
        float Body(float dist)
        {
            if (dist > 0) { float t = Math.Clamp(1 - dist / reach, 0, 1); return t * t * (3 - 2 * t); }
            if (!e.EdgeOnly) return 1;
            float u = Math.Clamp(1 + dist / (reach * 0.5f), 0, 1);
            return u * u * (3 - 2 * u);
        }

        if (e.Mode == MistMode.Billow)
        {
            for (int i = 0; i < d.Length; i++) outp[i] = Body(d[i]) * e.Density;
            return outp;
        }

        // Trail: the shape smeared downwind, fanning out and thinning evenly as it goes (each pixel
        // looks back upwind; the further back, the wider the shape it can catch).
        float rad = MathHelper.ToRadians(e.Direction);
        float dx = MathF.Cos(rad), dy = MathF.Sin(rad);
        int steps = Math.Clamp((int)(reach / 1.5f), 4, 96);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float best = 0;
                for (int s = 0; s <= steps; s++)
                {
                    float t = s / (float)steps, back = t * reach;
                    int sx = (int)MathF.Round(x - dx * back), sy = (int)MathF.Round(y - dy * back);
                    if (sx < 0 || sy < 0 || sx >= w || sy >= h) break;
                    float dist = d[sy * w + sx];
                    float inside = dist <= 0 ? (e.EdgeOnly ? Body(dist) : 1) : Math.Clamp(1 - (dist - back * 0.22f) / 4f, 0, 1);
                    float v = inside * (1 - t * t);   // holds its thickness, then thins towards the reach
                    if (v > best) best = v;
                }
                outp[y * w + x] = best * e.Density;
            }
        return outp;
    }
}
