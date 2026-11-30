using Chasm.Core.World;

namespace Chasm.Tools.Art;

/// <summary>
/// Premade brush tips for painting edges (content/art/brushes): grass, shrubs, leaves, moss,
/// flowers, roots... Monotone - grey for light and shade (darker at the base, lighter at the
/// tips), transparency for the shape - so whatever they paint can be tinted per floor.
/// Grass-like brushes grow up from a little below their middle, so a stroke along the edge line
/// puts the blades' roots on the line. Built from simple shapes with a fixed random seed each, so
/// they come out the same every time (--generate-brushes).
/// </summary>
public static class BrushArt
{
    public static IEnumerable<string> Generate(string artRoot)
    {
        string dir = Path.Combine(artRoot, "brushes");
        Directory.CreateDirectory(dir);
        foreach (var (name, w, h, draw) in All())
        {
            var p = new Painter(new MonoCanvas(w, h), new Random(Seed(name)));
            draw(p);
            string path = Path.Combine(dir, name + ".png");
            PngWriter.Write(path, w, h, p.C.ToRgba(), alpha: true);
            yield return path;
        }
    }

    private static (string name, int w, int h, Action<Painter> draw)[] All() => new (string, int, int, Action<Painter>)[]
        {
            ("grass blades", 128, 128, p => Blades(p, 64, 92, count: 9, spread: 26, len: 58, lenJit: 18, lean: 0.35f, width: 2.6f)),
            ("grass tuft", 128, 128, p => Blades(p, 64, 88, count: 18, spread: 30, len: 34, lenJit: 12, lean: 0.55f, width: 2.4f)),
            ("tall grass", 128, 192, p => Blades(p, 64, 150, count: 11, spread: 22, len: 110, lenJit: 30, lean: 0.25f, width: 2.8f)),
            ("single blade", 64, 128, p => Blades(p, 32, 110, count: 1, spread: 0, len: 92, lenJit: 0, lean: 0.2f, width: 3.4f)),
            ("wispy grass", 128, 128, p => Blades(p, 64, 92, count: 24, spread: 40, len: 50, lenJit: 22, lean: 0.6f, width: 1.4f)),
            ("fern", 128, 128, Fern),
            ("leaf cluster", 128, 128, p => Leaves(p, 64, 64, count: 16, radius: 30, leafLen: 24, leafW: 10)),
            ("small leaves", 128, 128, p => Leaves(p, 64, 64, count: 16, radius: 34, leafLen: 12, leafW: 5)),
            ("shrub", 128, 128, p => Shrub(p, 64, 70, 46, lumps: 16)),
            ("round bush", 128, 128, p => Shrub(p, 64, 66, 36, lumps: 9)),
            ("moss", 128, 64, Moss),
            ("clover", 128, 128, Clover),
            ("flowers", 128, 128, Flowers),
            ("pebbles", 128, 96, Pebbles),
            ("hanging vine", 96, 192, Vine),
            ("roots", 128, 160, Roots),
            ("hanging moss", 128, 160, HangingMoss),
            ("dirt crumbs", 128, 96, Crumbs),
            ("soft round", 96, 96, p => p.Circle(48, 48, 26, 0.75f, soft: 34)),
            ("hard round", 96, 96, p => p.Circle(48, 48, 44, 0.75f, soft: 1.2f)),
            ("spatter", 128, 128, Spatter),
            // Grassy and floral
            ("daisies", 128, 128, Daisies),
            ("tulips", 128, 160, Tulips),
            ("bluebells", 128, 160, Bluebells),
            ("dandelion puffs", 128, 160, DandelionPuffs),
            ("reeds", 128, 192, Reeds),
            ("meadow", 160, 128, Meadow),
            ("lavender", 128, 160, Lavender),
            ("seed grass", 128, 160, SeedGrass),
            ("curly sprouts", 128, 128, CurlySprouts),
            ("blossom bush", 128, 128, BlossomBush),
        };

    /// <summary>One brush tip, drawn in memory (the same as its PNG).</summary>
    public static MonoCanvas Make(string name)
    {
        foreach (var (n, w, h, draw) in All())
            if (n == name) { var p = new Painter(new MonoCanvas(w, h), new Random(Seed(n))); draw(p); return p.C; }
        throw new ArgumentException($"No brush '{name}'.");
    }

    private static int Seed(string s) { int h = 17; foreach (char c in s) h = h * 31 + c; return h & 0x7fffffff; }

    /// <summary>Simple anti-aliased shapes onto a monotone canvas ("over").</summary>
    public sealed class Painter
    {
        public MonoCanvas C { get; }
        public Random Rng { get; set; }
        public Painter(MonoCanvas c, Random rng) { C = c; Rng = rng; }
        public float R(float a, float b) => a + (float)Rng.NextDouble() * (b - a);

        public void Over(int x, int y, float cover, float value)
        {
            if (x < 0 || y < 0 || x >= C.Width || y >= C.Height || cover <= 0) return;
            int i = y * C.Width + x;
            float sa = Math.Min(1f, cover), da = C.A[i], oa = sa + da * (1 - sa);
            C.V[i] = (Math.Clamp(value, 0, 1) * sa + C.V[i] * da * (1 - sa)) / oa;
            C.A[i] = oa;
        }

        /// <summary>A segment with round ends, radius r0 at the start to r1 at the end, grey v0 to v1.</summary>
        public void Capsule(float x0, float y0, float x1, float y1, float r0, float r1, float v0, float v1, float alpha = 1f)
        {
            float rm = Math.Max(r0, r1) + 1.5f;
            int minx = (int)MathF.Floor(Math.Min(x0, x1) - rm), maxx = (int)MathF.Ceiling(Math.Max(x0, x1) + rm);
            int miny = (int)MathF.Floor(Math.Min(y0, y1) - rm), maxy = (int)MathF.Ceiling(Math.Max(y0, y1) + rm);
            float dx = x1 - x0, dy = y1 - y0, len2 = Math.Max(1e-4f, dx * dx + dy * dy);
            for (int y = miny; y <= maxy; y++)
                for (int x = minx; x <= maxx; x++)
                {
                    float px = x + 0.5f - x0, py = y + 0.5f - y0;
                    float t = Math.Clamp((px * dx + py * dy) / len2, 0, 1);
                    float ex = px - t * dx, ey = py - t * dy;
                    float d = MathF.Sqrt(ex * ex + ey * ey), r = r0 + (r1 - r0) * t;
                    float cover = Math.Clamp(r + 0.5f - d, 0, 1) * alpha;
                    if (cover > 0) Over(x, y, cover, v0 + (v1 - v0) * t);
                }
        }

        public void Ellipse(float cx, float cy, float rx, float ry, float angle, float v, float vEdge = -1, float alpha = 1f)
        {
            float cos = MathF.Cos(angle), sin = MathF.Sin(angle), rm = Math.Max(rx, ry) + 1.5f;
            for (int y = (int)(cy - rm); y <= (int)(cy + rm); y++)
                for (int x = (int)(cx - rm); x <= (int)(cx + rm); x++)
                {
                    float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                    float ux = (dx * cos + dy * sin) / rx, uy = (-dx * sin + dy * cos) / ry;
                    float d = MathF.Sqrt(ux * ux + uy * uy);
                    float cover = Math.Clamp((1 - d) * Math.Min(rx, ry) + 0.5f, 0, 1) * alpha;
                    if (cover > 0) Over(x, y, cover, vEdge < 0 ? v : v + (vEdge - v) * Math.Clamp(d, 0, 1));
                }
        }

        public void Circle(float cx, float cy, float r, float v, float soft = 1f)
        {
            float reach = r + Math.Max(0.5f, soft) + 2;   // a soft edge reaches past the radius
            for (int y = (int)(cy - reach); y <= (int)(cy + reach); y++)
                for (int x = (int)(cx - reach); x <= (int)(cx + reach); x++)
                {
                    float d = MathF.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                    float cover = Math.Clamp((r - d) / Math.Max(0.5f, soft) + 0.5f, 0, 1);
                    if (soft > 2) cover = cover * cover * (3 - 2 * cover);
                    if (cover > 0) Over(x, y, cover, v);
                }
        }

        /// <summary>A curved, tapering stroke (grass blade, stem, root) from (x, y) along direction ang with a bend.</summary>
        public void Stroke(float x, float y, float ang, float len, float bend, float w0, float w1, float v0, float v1, int steps = 10)
        {
            float px = x, py = y;
            for (int i = 1; i <= steps; i++)
            {
                float t = i / (float)steps;
                float a = ang + bend * t;
                float nx = px + MathF.Cos(a) * len / steps, ny = py + MathF.Sin(a) * len / steps;
                float tp = (i - 1) / (float)steps;
                Capsule(px, py, nx, ny, w0 + (w1 - w0) * tp, w0 + (w1 - w0) * t, v0 + (v1 - v0) * tp, v0 + (v1 - v0) * t);
                px = nx; py = ny;
            }
        }
    }

    // ---- the brushes

    private static void Blades(Painter p, float bx, float by, int count, float spread, float len, float lenJit, float lean, float width)
    {
        // Back blades darker and drawn first, front ones lighter.
        for (int i = 0; i < count; i++)
        {
            float x = bx + p.R(-spread, spread) * 0.5f;
            float l = len + p.R(-lenJit, lenJit);
            float ang = -MathF.PI / 2 + p.R(-lean, lean);
            float bend = p.R(-0.5f, 0.5f);
            float depth = i / (float)Math.Max(1, count - 1);
            p.Stroke(x, by + p.R(-2, 3), ang, l, bend, width * p.R(0.8f, 1.2f), 0.35f, 0.32f + 0.2f * depth, 0.78f + 0.2f * depth);
        }
    }

    private static void Fern(Painter p)
    {
        for (int f = 0; f < 3; f++)
        {
            float ang = -MathF.PI / 2 + (f - 1) * 0.55f, len = 70 - Math.Abs(f - 1) * 14;
            float x = 64, y = 108, bend = (f - 1) * 0.35f;
            p.Stroke(x, y, ang, len, bend, 2.2f, 0.8f, 0.4f, 0.75f);
            for (int i = 2; i < 12; i++)
            {
                float t = i / 12f, a = ang + bend * t;
                float sx = x + MathF.Cos(ang + bend * t * 0.5f) * len * t, sy = y + MathF.Sin(ang + bend * t * 0.5f) * len * t;
                float ll = (1 - t) * 18 + 4;
                foreach (int side in new[] { -1, 1 })
                    p.Ellipse(sx + MathF.Cos(a + side * 1.15f) * ll * 0.5f, sy + MathF.Sin(a + side * 1.15f) * ll * 0.5f, ll * 0.55f, 2.6f, a + side * 1.15f, 0.5f + 0.35f * t, 0.85f);
            }
        }
    }

    private static void Leaves(Painter p, float cx, float cy, int count, float radius, float leafLen, float leafW)
    {
        for (int i = 0; i < count; i++)
        {
            float a = p.R(0, MathF.Tau), r = p.R(0.15f, 1f) * radius;
            float x = cx + MathF.Cos(a) * r, y = cy + MathF.Sin(a) * r * 0.8f;
            float la = a + p.R(-0.6f, 0.6f), l = leafLen * p.R(0.7f, 1.2f);
            float light = 0.5f + 0.35f * (1 - (y - (cy - radius)) / (2 * radius));   // lighter toward the top
            p.Ellipse(x, y, l * 0.5f, leafW * 0.5f * p.R(0.8f, 1.2f), la, light, light * 0.7f);
            p.Capsule(x - MathF.Cos(la) * l * 0.4f, y - MathF.Sin(la) * l * 0.4f, x + MathF.Cos(la) * l * 0.4f, y + MathF.Sin(la) * l * 0.4f, 0.5f, 0.3f, light * 0.75f, light * 0.75f, 0.6f);
        }
    }

    private static void Shrub(Painter p, float cx, float cy, float radius, int lumps)
    {
        // Lumps of foliage, lit from the top: dark ones at the back and bottom, light ones in front and on top.
        for (int i = 0; i < lumps; i++)
        {
            float a = p.R(0, MathF.Tau), r = p.R(0, 0.75f) * radius;
            float x = cx + MathF.Cos(a) * r, y = cy + MathF.Sin(a) * r * 0.75f;
            float rr = radius * p.R(0.25f, 0.42f);
            float light = 0.35f + 0.45f * (1 - (y - (cy - radius)) / (2 * radius)) + i * 0.01f;
            p.Ellipse(x, y, rr, rr * 0.9f, 0, light + 0.12f, light - 0.12f);
        }
        // A ragged fringe of little leaves round the outside.
        for (int i = 0; i < lumps * 5; i++)
        {
            float a = p.R(0, MathF.Tau), r = radius * p.R(0.55f, 0.95f);
            float x = cx + MathF.Cos(a) * r, y = cy + MathF.Sin(a) * r * 0.75f;
            if (y > cy + radius * 0.6f) continue;
            p.Ellipse(x, y, p.R(3, 6), p.R(1.5f, 3), a, 0.45f + 0.4f * (1 - (y - (cy - radius)) / (2 * radius)));
        }
    }

    private static void Moss(Painter p)
    {
        for (int i = 0; i < 320; i++)
        {
            float x = p.R(8, 120), y = 40 + p.R(-14, 14) * (1 - MathF.Abs(x - 64) / 70);
            p.Circle(x, y, p.R(1.2f, 3.2f), p.R(0.35f, 0.8f) + (40 - y) * 0.01f);
        }
    }

    private static void Clover(Painter p)
    {
        for (int i = 0; i < 7; i++)
        {
            float x = p.R(24, 104), y = p.R(40, 92);
            p.Stroke(x, y + 14, -MathF.PI / 2 + p.R(-0.3f, 0.3f), 14, 0, 1, 0.8f, 0.4f, 0.55f, 4);
            float light = p.R(0.55f, 0.85f);
            for (int k = 0; k < 3; k++)
            {
                float a = -MathF.PI / 2 + k * MathF.Tau / 3 + p.R(-0.2f, 0.2f);
                p.Ellipse(x + MathF.Cos(a) * 5.5f, y + MathF.Sin(a) * 5.5f, 6, 5, a, light, light * 0.75f);
            }
        }
    }

    private static void Flowers(Painter p)
    {
        Blades(p, 64, 100, 8, 40, 30, 10, 0.4f, 1.6f);
        for (int i = 0; i < 6; i++)
        {
            float x = p.R(28, 100), y = p.R(36, 72);
            p.Stroke(x, y + 22, -MathF.PI / 2, 22, p.R(-0.2f, 0.2f), 1f, 0.7f, 0.45f, 0.6f, 5);
            for (int k = 0; k < 5; k++)
            {
                float a = k * MathF.Tau / 5 + i;
                p.Ellipse(x + MathF.Cos(a) * 4, y + MathF.Sin(a) * 4, 4, 2.6f, a, 0.95f, 0.8f);
            }
            p.Circle(x, y, 2.2f, 0.55f);
        }
    }

    private static void Pebbles(Painter p)
    {
        for (int i = 0; i < 11; i++)
        {
            float x = p.R(16, 112), y = p.R(30, 76), rx = p.R(5, 12);
            p.Ellipse(x, y, rx, rx * p.R(0.55f, 0.8f), p.R(-0.4f, 0.4f), 0.85f, 0.45f);
        }
    }

    private static void Vine(Painter p)
    {
        // Hangs down from the top middle: for edges hanging over a cliff.
        float x = 48, y = 4;
        p.Stroke(x, y, MathF.PI / 2, 180, 0.25f, 2, 1, 0.45f, 0.6f, 18);
        for (int i = 1; i < 14; i++)
        {
            float t = i / 14f, a = MathF.PI / 2 + 0.25f * t;
            float sx = x + MathF.Cos(MathF.PI / 2 + 0.12f * t) * 180 * t, sy = y + 180 * t;
            int side = i % 2 == 0 ? 1 : -1;
            p.Ellipse(sx + side * 7, sy, 8, 4, side * 0.6f, 0.75f - 0.25f * t, 0.5f - 0.2f * t);
        }
    }

    private static void Roots(Painter p)
    {
        void Root(float x, float y, float ang, float len, float w, int depth)
        {
            float bend = p.R(-0.4f, 0.4f);
            p.Stroke(x, y, ang, len, bend, w, w * 0.45f, 0.55f, 0.35f, 8);
            if (depth == 0) return;
            for (int k = 0; k < 2; k++)
            {
                float t = p.R(0.35f, 0.8f), a = ang + bend * t;
                Root(x + MathF.Cos(ang + bend * t * 0.5f) * len * t, y + MathF.Sin(ang + bend * t * 0.5f) * len * t, a + p.R(-0.7f, 0.7f), len * 0.5f, w * 0.55f, depth - 1);
            }
        }
        for (int i = 0; i < 4; i++) Root(p.R(30, 98), 6, MathF.PI / 2 + p.R(-0.35f, 0.35f), p.R(90, 140), p.R(2.2f, 3.4f), 2);
    }

    private static void HangingMoss(Painter p)
    {
        for (int i = 0; i < 30; i++)
        {
            float x = p.R(10, 118), len = p.R(40, 150) * (1 - MathF.Abs(x - 64) / 90);
            p.Stroke(x, 4, MathF.PI / 2 + p.R(-0.08f, 0.08f), len, p.R(-0.15f, 0.15f), p.R(1.2f, 2.4f), 0.4f, 0.75f, 0.45f, 12);
        }
    }

    private static void Crumbs(Painter p)
    {
        for (int i = 0; i < 26; i++)
        {
            float x = p.R(10, 118), y = p.R(30, 80), r = p.R(2, 7);
            p.Ellipse(x, y, r, r * p.R(0.6f, 1f), p.R(0, 3), 0.7f, 0.35f);
        }
    }

    private static void Spatter(Painter p)
    {
        for (int i = 0; i < 70; i++)
        {
            float a = p.R(0, MathF.Tau), r = MathF.Pow(p.R(0, 1), 0.7f) * 56;
            p.Circle(64 + MathF.Cos(a) * r, 64 + MathF.Sin(a) * r, p.R(0.8f, 3.5f) * (1 - r / 80), 0.75f);
        }
    }

    // ---- grassy and floral

    /// <summary>A flower head: n petals round (x, y), a darker middle.</summary>
    private static void Bloom(Painter p, float x, float y, int petals, float petalLen, float petalW, float v, float centreR, float centreV, float turn = 0)
    {
        for (int k = 0; k < petals; k++)
        {
            float a = turn + k * MathF.Tau / petals;
            p.Ellipse(x + MathF.Cos(a) * petalLen * 0.55f, y + MathF.Sin(a) * petalLen * 0.55f * 0.8f, petalLen * 0.55f, petalW, a, v, v * 0.82f);
        }
        if (centreR > 0) p.Circle(x, y, centreR, centreV);
    }

    /// <summary>A stem from the ground (x, by) up to (tx, ty), bending a little; returns nothing, just draws.</summary>
    private static void Stem(Painter p, float x, float by, float tx, float ty, float w = 1.3f, float v0 = 0.32f, float v1 = 0.55f)
    {
        float dx = tx - x, dy = ty - by, len = MathF.Sqrt(dx * dx + dy * dy);
        float ang = MathF.Atan2(dy, dx), bend = p.R(-0.25f, 0.25f);
        p.Stroke(x, by, ang - bend / 2, len, bend, w, w * 0.7f, v0, v1, 8);
    }

    private static void Daisies(Painter p)
    {
        Blades(p, 64, 104, 10, 50, 26, 8, 0.5f, 1.6f);
        for (int i = 0; i < 7; i++)
        {
            float x = p.R(24, 104), y = p.R(40, 78);
            Stem(p, x + p.R(-4, 4), 104, x, y);
            Bloom(p, x, y, 12, p.R(9, 12), 1.8f, 0.97f, 2.6f, 0.62f, p.R(0, 1));
        }
    }

    private static void Tulips(Painter p)
    {
        for (int i = 0; i < 5; i++)
        {
            float x = 26 + i * 19 + p.R(-5, 5), y = p.R(52, 88), by = 140;
            Stem(p, x + p.R(-3, 3), by, x, y + 8, 1.8f);
            // Two long leaves from the base.
            foreach (int side in new[] { -1, 1 })
                p.Stroke(x, by, -MathF.PI / 2 + side * p.R(0.25f, 0.45f), p.R(28, 44), -side * 0.3f, 3.6f, 0.4f, 0.34f, 0.62f, 8);
            // The cup: three overlapping petals, the middle one in front and lightest.
            p.Ellipse(x - 5, y, 6, 11, -0.25f, 0.7f, 0.55f);
            p.Ellipse(x + 5, y, 6, 11, 0.25f, 0.7f, 0.55f);
            p.Ellipse(x, y + 1, 6.5f, 11.5f, 0, 0.92f, 0.74f);
        }
    }

    private static void Bluebells(Painter p)
    {
        for (int i = 0; i < 5; i++)
        {
            // An arching stem: up, then over to one side, with bells hanging off it.
            // Arch away from the near side so the bells stay on the canvas.
            float side = i % 2 == 0 ? 1 : -1, x = side > 0 ? p.R(28, 58) : p.R(70, 100), by = 148;
            float len = p.R(70, 95), bend = side * p.R(1.1f, 1.4f);
            float ang = -MathF.PI / 2 - side * 0.15f;
            p.Stroke(x, by, ang, len, bend, 1.6f, 0.8f, 0.32f, 0.55f, 14);
            for (int k = 0; k < 6; k++)
            {
                float t = 0.45f + k * 0.09f;
                // Point along the stem (same maths as Stroke, sampled).
                float sx = x, sy = by;
                for (int j = 1; j <= (int)(t * 14); j++) { float a = ang + bend * j / 14f; sx += MathF.Cos(a) * len / 14; sy += MathF.Sin(a) * len / 14; }
                float s = 1 - k * 0.09f;
                p.Capsule(sx, sy, sx, sy + 5, 0.6f, 0.6f, 0.45f, 0.5f);
                p.Ellipse(sx, sy + 9, 4.2f * s, 5.5f * s, 0, 0.9f, 0.6f);
                p.Ellipse(sx, sy + 13.5f * s, 5f * s, 1.8f * s, 0, 0.7f);
            }
        }
        Blades(p, 64, 150, 10, 60, 24, 8, 0.5f, 2f);
    }

    private static void DandelionPuffs(Painter p)
    {
        Blades(p, 64, 148, 8, 50, 22, 8, 0.6f, 2.4f);
        for (int i = 0; i < 4; i++)
        {
            float x = p.R(28, 100), y = p.R(36, 80);
            Stem(p, x + p.R(-6, 6), 148, x, y, 1.2f, 0.4f, 0.6f);
            // The seed head: fine rays, each with a soft tuft, round a little core.
            float r = p.R(13, 17);
            for (int k = 0; k < 40; k++)
            {
                float a = p.R(0, MathF.Tau), rr = r * p.R(0.75f, 1f);
                p.Capsule(x, y, x + MathF.Cos(a) * rr, y + MathF.Sin(a) * rr, 0.35f, 0.3f, 0.85f, 0.95f, 0.55f);
                p.Circle(x + MathF.Cos(a) * rr, y + MathF.Sin(a) * rr, 1.3f, 0.98f, soft: 2.5f);
            }
            p.Circle(x, y, 2.4f, 0.6f);
        }
    }

    private static void Reeds(Painter p)
    {
        Blades(p, 64, 178, 10, 50, 90, 30, 0.2f, 3f);   // long flat leaves
        for (int i = 0; i < 4; i++)
        {
            float x = p.R(36, 92), top = p.R(24, 56);
            float lean = p.R(-0.12f, 0.12f), tx = x + (178 - top) * lean;
            p.Capsule(x, 178, tx, top, 1.3f, 1f, 0.35f, 0.55f);
            // The brown head a little below the tip.
            float hx = x + (178 - (top + 14)) * lean;
            float hy = top + 26;
            p.Capsule(hx, hy - 12, x + (178 - (top + 40)) * lean, hy + 14, 4.2f, 4.2f, 0.4f, 0.3f);
        }
    }

    private static void Meadow(Painter p)
    {
        Blades(p, 80, 104, 26, 140, 34, 14, 0.55f, 1.8f);
        // Lots of tiny flowers scattered through the grass, some on little stems.
        for (int i = 0; i < 22; i++)
        {
            float x = p.R(14, 146), y = p.R(52, 90);
            if (p.R(0, 1) < 0.6f) Stem(p, x, y + 16, x, y, 0.9f, 0.4f, 0.55f);
            if (p.R(0, 1) < 0.5f) Bloom(p, x, y, 5, 5, 1.8f, 0.95f, 1.2f, 0.6f, p.R(0, 1));
            else p.Circle(x, y, p.R(1.8f, 2.8f), 0.95f);
        }
    }

    private static void Lavender(Painter p)
    {
        for (int i = 0; i < 7; i++)
        {
            float x = p.R(30, 98), by = 150, len = p.R(80, 120);
            float ang = -MathF.PI / 2 + p.R(-0.3f, 0.3f), bend = p.R(-0.15f, 0.15f);
            p.Stroke(x, by, ang, len, bend, 1.2f, 0.8f, 0.35f, 0.55f, 10);
            // Buds in pairs along the top 40% of the stem.
            for (int k = 0; k < 11; k++)
            {
                float t = 0.6f + k * 0.04f;
                float a = ang + bend * t * 0.5f;
                float sx = x + MathF.Cos(a) * len * t, sy = by + MathF.Sin(a) * len * t;
                float s = 1 - (t - 0.6f) * 1.2f;
                foreach (int side in new[] { -1, 1 })
                    p.Ellipse(sx + side * 2.2f * s, sy, 2.4f * s, 3.2f * s, side * 0.4f, 0.8f + k * 0.015f, 0.55f);
            }
        }
        Blades(p, 64, 152, 10, 50, 30, 10, 0.6f, 1.4f);
    }

    private static void SeedGrass(Painter p)
    {
        Blades(p, 64, 148, 14, 50, 50, 18, 0.45f, 2.2f);
        for (int i = 0; i < 6; i++)
        {
            float x = p.R(30, 98), by = 148, len = p.R(90, 130);
            float ang = -MathF.PI / 2 + p.R(-0.35f, 0.35f), bend = p.R(-0.5f, 0.5f);
            p.Stroke(x, by, ang, len, bend, 1f, 0.6f, 0.4f, 0.65f, 12);
            // A nodding head of grains along the last 30%.
            for (int k = 0; k < 9; k++)
            {
                float t = 0.72f + k * 0.032f;
                float sx = x, sy = by;
                for (int j = 1; j <= (int)(t * 12); j++) { float a = ang + bend * j / 12f; sx += MathF.Cos(a) * len / 12; sy += MathF.Sin(a) * len / 12; }
                float a2 = ang + bend * t;
                foreach (int side in new[] { -1, 1 })
                    p.Ellipse(sx + MathF.Cos(a2 + side * 0.5f) * 3, sy + MathF.Sin(a2 + side * 0.5f) * 3, 3.2f, 1.5f, a2 + side * 0.5f, 0.88f, 0.7f);
            }
        }
    }

    private static void CurlySprouts(Painter p)
    {
        for (int i = 0; i < 6; i++)
        {
            float x = p.R(26, 102), by = 112, side = i % 2 == 0 ? 1 : -1;
            // Up the stem, then a curl that tightens at the tip (like a fiddlehead or a vine tendril).
            float px = x, py = by, a = -MathF.PI / 2 + p.R(-0.2f, 0.2f), w = 2.2f;
            float stemLen = p.R(30, 60);
            int steps = 40;
            for (int k = 0; k < steps; k++)
            {
                float t = k / (float)steps;
                float seg = t < 0.5f ? stemLen / (steps / 2f) : 3.2f * (1 - (t - 0.5f) * 1.3f);
                float turn = t < 0.5f ? 0.005f * side : side * (0.22f + (t - 0.5f) * 0.5f);
                float nx = px + MathF.Cos(a) * seg, ny = py + MathF.Sin(a) * seg;
                float nw = w * (1 - t * 0.6f);
                p.Capsule(px, py, nx, ny, nw, nw, 0.4f + 0.4f * t, 0.4f + 0.4f * t);
                px = nx; py = ny; a += turn;
            }
            // A little leaf partway up.
            float ly = by - stemLen * p.R(0.3f, 0.6f);
            p.Ellipse(x - side * 6, ly, 7, 3, -side * 0.6f, 0.65f, 0.45f);
        }
    }

    private static void BlossomBush(Painter p)
    {
        Shrub(p, 64, 72, 42, 14);
        // Blooms dotted over the top and front of the bush.
        for (int i = 0; i < 12; i++)
        {
            float a = p.R(MathF.PI * 1.05f, MathF.PI * 1.95f), r = p.R(0.2f, 0.85f) * 42;
            if (p.R(0, 1) < 0.35f) a = p.R(0, MathF.Tau);
            float x = 64 + MathF.Cos(a) * r, y = 72 + MathF.Sin(a) * r * 0.7f;
            Bloom(p, x, y, 5, p.R(6, 8), 2.4f, 0.97f, 1.6f, 0.7f, p.R(0, 1));
        }
    }
}
