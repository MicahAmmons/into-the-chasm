namespace Chasm.Core.World;

/// <summary>
/// A monotone picture: grey (<see cref="V"/>, 0 = black .. 1 = white) plus coverage (<see cref="A"/>).
/// Edge pictures and brush tips are monotone so they can be tinted anywhere. Painting stamps brushes
/// onto it ("over" compositing, or erasing); a run's canvas wraps left-right so it repeats seamlessly.
/// </summary>
public sealed class MonoCanvas
{
    public int Width { get; }
    public int Height { get; }
    public float[] A { get; }
    public float[] V { get; }

    public MonoCanvas(int width, int height)
    {
        Width = width; Height = height;
        A = new float[width * height];
        V = new float[width * height];
    }

    public MonoCanvas(int width, int height, float[] a, float[] v)
    {
        Width = width; Height = height; A = a; V = v;
    }

    public MonoCanvas Clone() => new(Width, Height, (float[])A.Clone(), (float[])V.Clone());

    public void CopyFrom(MonoCanvas o) { Array.Copy(o.A, A, A.Length); Array.Copy(o.V, V, V.Length); }

    public void Clear() { Array.Clear(A); Array.Clear(V); }

    /// <summary>Bilinear sample (u, v in pixels); outside = nothing.</summary>
    public (float a, float v) Sample(float x, float y)
    {
        x -= 0.5f; y -= 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float tx = x - x0, ty = y - y0;
        float a = 0, vv = 0;
        void Take(int px, int py, float w)
        {
            if (w <= 0 || px < 0 || py < 0 || px >= Width || py >= Height) return;
            int i = py * Width + px;
            a += A[i] * w;
            vv += V[i] * A[i] * w;   // premultiplied, so empty pixels don't darken the edge
        }
        Take(x0, y0, (1 - tx) * (1 - ty)); Take(x0 + 1, y0, tx * (1 - ty));
        Take(x0, y0 + 1, (1 - tx) * ty); Take(x0 + 1, y0 + 1, tx * ty);
        return (a, a > 1e-5f ? vv / a : 0);
    }

    /// <summary>
    /// Stamps <paramref name="brush"/> centred on (<paramref name="cx"/>, <paramref name="cy"/>),
    /// <paramref name="scale"/>d and turned by <paramref name="rotation"/> radians. Its grey is
    /// multiplied by <paramref name="tone"/>; its coverage by <paramref name="opacity"/>.
    /// <paramref name="erase"/>: takes coverage away instead. <paramref name="wrapX"/>: off the left /
    /// right side carries on at the other (runs repeat).
    /// </summary>
    public void Stamp(MonoCanvas brush, float cx, float cy, float scale, float rotation, float tone, float opacity, bool erase, bool wrapX)
    {
        scale = Math.Max(0.02f, scale);
        float cos = MathF.Cos(rotation), sin = MathF.Sin(rotation);
        float hw = brush.Width * scale / 2, hh = brush.Height * scale / 2;
        float reach = MathF.Sqrt(hw * hw + hh * hh);
        int x0 = (int)MathF.Floor(cx - reach), x1 = (int)MathF.Ceiling(cx + reach);
        int y0 = Math.Max(0, (int)MathF.Floor(cy - reach)), y1 = Math.Min(Height - 1, (int)MathF.Ceiling(cy + reach));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int px = x;
                if (wrapX) { px %= Width; if (px < 0) px += Width; }
                else if (px < 0 || px >= Width) continue;
                // Into the brush: undo the turn and the scale.
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                float bx = (dx * cos + dy * sin) / scale + brush.Width / 2f, by = (-dx * sin + dy * cos) / scale + brush.Height / 2f;
                var (ba, bv) = brush.Sample(bx, by);
                ba *= opacity;
                if (ba <= 0.001f) continue;
                int i = y * Width + px;
                if (erase) { A[i] *= 1 - Math.Min(1f, ba); continue; }
                float sa = Math.Min(1f, ba), da = A[i];
                float oa = sa + da * (1 - sa);
                V[i] = oa > 1e-5f ? (Math.Clamp(bv * tone, 0, 1) * sa + V[i] * da * (1 - sa)) / oa : 0;
                A[i] = oa;
            }
    }

    /// <summary>RGBA bytes (grey in R, G and B; coverage in A) for a PNG or a texture.</summary>
    public byte[] ToRgba()
    {
        var px = new byte[Width * Height * 4];
        for (int i = 0; i < A.Length; i++)
        {
            byte g = (byte)Math.Clamp((int)MathF.Round(V[i] * 255), 0, 255);
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = g;
            px[i * 4 + 3] = (byte)Math.Clamp((int)MathF.Round(A[i] * 255), 0, 255);
        }
        return px;
    }

    /// <summary>From RGBA bytes (grey taken from the red channel).</summary>
    public static MonoCanvas FromRgba(int width, int height, byte[] px)
    {
        var c = new MonoCanvas(width, height);
        for (int i = 0; i < c.A.Length; i++)
        {
            c.V[i] = (px[i * 4] + px[i * 4 + 1] + px[i * 4 + 2]) / (3f * 255);
            c.A[i] = px[i * 4 + 3] / 255f;
        }
        return c;
    }
}
