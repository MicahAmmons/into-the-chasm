using Chasm.Core.Grid;

namespace Chasm.Core.World;

/// <summary>A rectangle of the half-resolution mask grid (960x540) that a mask is worked out in.</summary>
public readonly record struct MaskArea(int X, int Y, int W, int H)
{
    public static readonly MaskArea Full = new(0, 0, RegionMask.Width, RegionMask.Height);
    public int Length => W * H;
    public bool IsEmpty => W <= 0 || H <= 0;
}

/// <summary>
/// The alpha mask for a paint region / wall piece at half resolution (960x540): 1 inside the cells,
/// softened by the feather (two box-blur passes, close to a gaussian), cut by clip lines (corner
/// seams, trims, end caps), times the edge fade. Pure maths, so it's unit-tested.
///
/// Speed: masks are worked out only in the rectangle around their cells (plus room for the soft
/// edge) - usually a small fraction of the screen - and the game uploads just that rectangle.
///
/// Edge fade (cliffs into the lower clouds): for every column the region's top edge is found, then
/// straightened along the fade angle (the iso cell-edge angle, so the diamond points don't make a
/// zig-zag). The fade is measured downward from that line: solid until FadeStart cells, gone
/// FadeLength cells later, as one gradient across all the region's cells. Upper clouds mirror it.
/// </summary>
public static class RegionMask
{
    public const int Width = 960, Height = 540;
    private const float Slope = 0.5f;   // iso cell edges: 1 down per 2 across (same at half resolution)
    private const int Window = 32;      // straightening window each side, half-res px (one cell wide in total)

    // ------------------------------------------------------------------ full-screen helpers (tests, overlays)

    public static float[] Build(IReadOnlyCollection<CellCoord> cells, int featherPx, EdgeFade? fade,
        IReadOnlyList<CellStencil>? stencils = null, Func<string, StencilImage?>? loadStencil = null)
    {
        var (inside, a) = BuildBase(cells, featherPx, stencils, loadStencil);
        if (fade is { } f) ApplyFade(a, Edge(inside, f), f);
        return a;
    }

    /// <summary>The fade-independent part of a mask, as full-screen arrays (built in a small area, then placed).</summary>
    public static (float[] inside, float[] shape) BuildBase(IReadOnlyCollection<CellCoord> cells, int featherPx,
        IReadOnlyList<CellStencil>? stencils = null, Func<string, StencilImage?>? loadStencil = null, IReadOnlyList<ClipZone>? clips = null)
    {
        var area = AreaFor(cells, featherPx);
        var (inside, shape) = BuildBaseIn(area, cells, featherPx, stencils, loadStencil, clips);
        return (Expand(inside, area), Expand(shape, area));
    }

    public static float[] Inside(IReadOnlyCollection<CellCoord> cells) => InsideIn(MaskArea.Full, cells);
    public static float[] Edge(float[] inside, EdgeFade fade) => EdgeIn(MaskArea.Full, inside, fade);
    public static void ApplyFade(float[] a, float[] edge, EdgeFade f) => ApplyFadeIn(MaskArea.Full, a, edge, f);
    public static void ApplyClips(float[] a, IReadOnlyList<ClipZone> clips) => ApplyClipsIn(MaskArea.Full, a, clips);

    /// <summary>Copies an area's values into a full-screen array (zeros elsewhere).</summary>
    public static float[] Expand(float[] data, MaskArea area)
    {
        var full = new float[Width * Height];
        for (int y = 0; y < area.H; y++) Array.Copy(data, y * area.W, full, (area.Y + y) * Width + area.X, area.W);
        return full;
    }

    // ------------------------------------------------------------------ area versions (what the game uses)

    /// <summary>The rectangle around the cells, with room for the soft edge to spread.</summary>
    public static MaskArea AreaFor(IReadOnlyCollection<CellCoord> cells, int featherPx)
    {
        if (cells.Count == 0) return new MaskArea(0, 0, 0, 0);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var c in cells)
        {
            var p = IsoGrid.CellCenter(c);
            minX = Math.Min(minX, p.X - IsoGrid.HalfW); maxX = Math.Max(maxX, p.X + IsoGrid.HalfW);
            minY = Math.Min(minY, p.Y - IsoGrid.HalfH); maxY = Math.Max(maxY, p.Y + IsoGrid.HalfH);
        }
        int r = Math.Max(0, featherPx / 2);
        int pass = r > 0 ? Math.Max(1, (int)MathF.Ceiling(r / 1.7f)) : 0;
        int margin = 2 * pass + 2;
        int x0 = Math.Max(0, (int)(minX / 2) - margin), y0 = Math.Max(0, (int)(minY / 2) - margin);
        int x1 = Math.Min(Width, (int)MathF.Ceiling(maxX / 2) + margin), y1 = Math.Min(Height, (int)MathF.Ceiling(maxY / 2) + margin);
        return x1 <= x0 || y1 <= y0 ? new MaskArea(0, 0, 0, 0) : new MaskArea(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// The part of a mask that doesn't depend on the fade, in an area: which pixels are in the cells
    /// (for the edge), and the carved + softened + clipped shape. Cached by the game so fade
    /// sliders only redo the cheap last step.
    /// </summary>
    public static (float[] inside, float[] shape) BuildBaseIn(MaskArea area, IReadOnlyCollection<CellCoord> cells, int featherPx,
        IReadOnlyList<CellStencil>? stencils = null, Func<string, StencilImage?>? loadStencil = null, IReadOnlyList<ClipZone>? clips = null)
    {
        var inside = InsideIn(area, cells);
        var a = (float[])inside.Clone();
        // Carve first, so the soft edge and fade apply to the carved shape. The fade itself is
        // still measured from the uncarved edge, so carving a lip doesn't move the fade.
        if (stencils is { Count: > 0 } && loadStencil is not null) CarveIn(area, a, cells, stencils, loadStencil);
        int r = Math.Max(0, featherPx / 2);
        if (r > 0)
        {
            int pass = Math.Max(1, (int)MathF.Ceiling(r / 1.7f));
            var tmp = new float[a.Length];
            for (int i = 0; i < 2; i++) { BoxBlur(area, a, tmp, pass, horizontal: true); BoxBlur(area, tmp, a, pass, horizontal: false); }
        }
        // Corner seams / trims / end caps: after the blur, so pieces sharing cells stay exactly complementary.
        if (clips is { Count: > 0 }) ApplyClipsIn(area, a, clips);
        return (inside, a);
    }

    /// <summary>Multiplies the mask by each clip's left/right factor (inside its cells, or everywhere).</summary>
    public static void ApplyClipsIn(MaskArea area, float[] a, IReadOnlyList<ClipZone> clips)
    {
        foreach (var clip in clips)
        {
            if (clip.Cells is null)
            {
                if (clip.Lean == 0)
                {
                    // Straight line: one factor per pixel column.
                    for (int x = 0; x < area.W; x++)
                    {
                        float f = clip.Factor((area.X + x) * 2 + 1);
                        if (f >= 1f) continue;
                        for (int y = 0; y < area.H; y++) a[y * area.W + x] *= f;
                    }
                }
                else
                    for (int y = 0; y < area.H; y++)
                        for (int x = 0; x < area.W; x++)
                            a[y * area.W + x] *= clip.Factor((area.X + x) * 2 + 1, (area.Y + y) * 2 + 1);
                continue;
            }
            foreach (var c in clip.Cells)
                ForEachPixelOf(area, c, (i, px, py) => a[i] *= clip.Factor(px, py));
        }
    }

    /// <summary>
    /// Multiplies a mask by the edge fade, measured from <paramref name="edge"/> (see <see cref="EdgeIn"/>):
    /// solid down to the fade's start, then thinning (shaped by its <see cref="EdgeFade.Curve"/>) to gone.
    ///
    /// Where a bottom shape runs (<paramref name="bottom"/>), the shape decides how far down the fade
    /// reaches: soft (hardness 0) = the fade simply ends lower under the shape's tips and higher between
    /// them, a misty, ragged bottom; hard (1) = the fade ends at the shape's bottom and the shape cuts
    /// the outline. Hardness mixes the two.
    ///
    /// <paramref name="haze"/> (optional, same size as the mask) receives how far through the fade each
    /// pixel is, times the fade's haze amount: how much it should take on the haze colour.
    /// </summary>
    public static void ApplyFadeIn(MaskArea area, float[] a, float[] edge, EdgeFade f, IReadOnlyList<BottomSegment>? bottom = null,
        Func<string, StencilImage?>? loadStencil = null, float[]? haze = null)
    {
        float start = f.StartCells * EdgeFade.CellPx / 2, len = Math.Max(0.5f, f.LengthCells * EdgeFade.CellPx / 2);
        float curve = Math.Clamp(f.Curve, 0.1f, 10f);
        float Thin(float t) => t <= 0 ? 1f : t >= 1 ? 0f : 1f - MathF.Pow(t, curve);
        for (int x = 0; x < area.W; x++)
        {
            float e = edge[x];
            if (float.IsNaN(e)) continue;
            float sx = (area.X + x) * 2 + 1;
            if (f.Lean != 0 && bottom is { Count: > 0 } && loadStencil is not null)
            {
                // A slanted wall: each pixel takes the bottom shape of the spot up its lean, on the edge.
                for (int y = 0; y < area.H; y++)
                {
                    float depth = Depth(y);
                    float ux = sx - f.Lean * (f.Lower ? depth : -depth) * 2;
                    BottomSegment? ls = null;
                    float near = float.MaxValue;
                    foreach (var sg in bottom)
                    {
                        if (ux >= sg.MinX && ux <= sg.MaxX) { ls = sg; break; }
                        // Just past every shape (a slanted end): the nearest one, so the bottom doesn't jump.
                        float d = Math.Min(Math.Abs(ux - sg.MinX), Math.Abs(ux - sg.MaxX));
                        if (d < near && d < 160) { near = d; ls = sg; }
                    }
                    var limg = ls is null ? null : loadStencil(ls.Stencil);
                    float alpha, ht;
                    if (ls is null || limg is null) { float t = (depth - start) / len; alpha = depth <= start ? 1f : Thin(t); ht = Math.Min(1f, Math.Max(0, t)); }
                    else
                    {
                        float lBot = BottomOf(f, ls), lH = Math.Max(1, ls.Height / 2), lTop = lBot - lH;
                        float lu = ux / Math.Max(8, ls.Repeat);
                        lu -= MathF.Floor(lu);
                        if (ls.FlipX) lu = 1 - lu;
                        float ls1 = Math.Max(0.5f, lTop + limg.ReachAt(lu) * lH - start), ls2 = Math.Max(0.5f, lBot - start);
                        float lk = Math.Clamp(ls.Hardness, 0f, 1f);
                        float tS = (depth - start) / ls1, tH = (depth - start) / ls2;
                        float cut = depth <= lTop ? 1f : depth >= lBot ? 0f : limg.Sample(lu, (depth - lTop) / lH);
                        alpha = (1 - lk) * Thin(tS) + lk * Thin(tH) * cut;
                        ht = depth > start ? Math.Min(1f, (1 - lk) * tS + lk * tH) : 0;
                    }
                    if (alpha >= 1f) continue;
                    a[y * area.W + x] *= alpha;
                    if (haze is not null) haze[y * area.W + x] = ht * f.Haze;
                }
                continue;
            }
            BottomSegment? seg = null;
            StencilImage? img = null;
            if (bottom is { Count: > 0 } && loadStencil is not null)
                foreach (var sg in bottom)
                    if (sx >= sg.MinX && sx <= sg.MaxX) { seg = sg; img = loadStencil(sg.Stencil); break; }
            if (seg is null || img is null)
            {
                for (int y = 0; y < area.H; y++)
                {
                    float depth = Depth(y);
                    if (depth <= start) continue;
                    float t = (depth - start) / len;
                    a[y * area.W + x] *= Thin(t);
                    if (haze is not null) haze[y * area.W + x] = Math.Min(1f, t) * f.Haze;
                }
                continue;
            }
            // The shape: a strip ending at 'bottom', 'h' tall, repeating along the wall.
            float bot = BottomOf(f, seg), h = Math.Max(1, seg.Height / 2), top = bot - h;
            float u = sx / Math.Max(8, seg.Repeat);
            u -= MathF.Floor(u);
            if (seg.FlipX) u = 1 - u;
            float lSoft = Math.Max(0.5f, top + img.ReachAt(u) * h - start);   // soft: the fade ends where the shape reaches
            float lHard = Math.Max(0.5f, bot - start);                        // hard: ends at the strip's bottom, then cut
            float k = Math.Clamp(seg.Hardness, 0f, 1f);
            for (int y = 0; y < area.H; y++)
            {
                float depth = Depth(y);
                float tS = (depth - start) / lSoft, tH = (depth - start) / lHard;
                float cut = depth <= top ? 1f : depth >= bot ? 0f : img.Sample(u, (depth - top) / h);
                float alpha = (1 - k) * Thin(tS) + k * Thin(tH) * cut;
                if (alpha >= 1f) continue;
                a[y * area.W + x] *= alpha;
                if (haze is not null && depth > start) haze[y * area.W + x] = Math.Min(1f, (1 - k) * tS + k * tH) * f.Haze;
            }

            float Depth(int y) { float gy = area.Y + y + 0.5f; return f.Lower ? gy - e : e - gy; }
        }
        if (!string.IsNullOrEmpty(f.Pattern) && loadStencil?.Invoke(f.Pattern) is { } pat) ApplyPatternIn(area, a, edge, f, pat);
    }

    /// <summary>
    /// The hand-erased bottom: its picture repeats every <see cref="EdgeFade.PatternWidth"/> px along
    /// the wall (fixed to the world, so walls line up) and hangs from one cell above the fade's
    /// start; below the picture its last row carries on. A slanted wall's pixels take the pattern
    /// from up their lean, like the fade's bottom shapes.
    /// </summary>
    public static void ApplyPatternIn(MaskArea area, float[] a, float[] edge, EdgeFade f, StencilImage pat)
    {
        float top = (f.StartCells - EdgeFade.PatternLeadCells) * EdgeFade.CellPx / 2;   // half-res px below the edge
        float height = pat.Height;                                                   // the picture is half-res too
        for (int x = 0; x < area.W; x++)
        {
            float e = edge[x];
            if (float.IsNaN(e)) continue;
            float sx = (area.X + x) * 2 + 1;
            for (int y = 0; y < area.H; y++)
            {
                int i = y * area.W + x;
                if (a[i] <= 0) continue;
                float gy = area.Y + y + 0.5f;
                float depth = f.Lower ? gy - e : e - gy;
                float v = (depth - top) / height;
                if (v < 0) continue;
                float ux = sx - f.Lean * (f.Lower ? depth : -depth) * 2;
                float u = ux / EdgeFade.PatternWidth;
                u -= MathF.Floor(u);
                a[i] *= pat.Sample(u, Math.Min(v, 1f));
            }
        }
    }

    /// <summary>Where a bottom shape's strip ends, measured from the wall's edge (half-res px).</summary>
    public static float BottomOf(EdgeFade f, BottomSegment seg) => (f.StartCells + f.LengthCells * 0.5f + seg.Offset) * EdgeFade.CellPx / 2;

    /// <summary>Multiplies each stencilled cell's pixels by its stencil (stretched over the cell's box).</summary>
    public static void Carve(float[] a, IReadOnlyCollection<CellCoord> cells, IReadOnlyList<CellStencil> stencils, Func<string, StencilImage?> loadStencil) =>
        CarveIn(MaskArea.Full, a, cells, stencils, loadStencil);

    public static void CarveIn(MaskArea area, float[] a, IReadOnlyCollection<CellCoord> cells, IReadOnlyList<CellStencil> stencils, Func<string, StencilImage?> loadStencil)
    {
        var set = cells as HashSet<CellCoord> ?? cells.ToHashSet();
        foreach (var s in stencils)
        {
            if (!set.Contains(s.Cell)) continue;
            if (s.Hide) { ForEachPixelOf(area, s.Cell, (i, _, _) => a[i] = 0f); continue; }
            if (loadStencil(s.Stencil) is not { } img) continue;
            var centre = IsoGrid.CellCenter(s.Cell);
            float rad = -s.Rotation * MathF.PI / 180f, cos = MathF.Cos(rad), sin = MathF.Sin(rad);
            float scale = Math.Max(0.05f, s.Scale);
            ForEachPixelOf(area, s.Cell, (i, px, py) =>
            {
                // Into the cell's own frame (mirrored first, so offsets and turns mirror too),
                // then undo the mask's move / turn / size to find where to read it.
                float lx = px - centre.X, ly = py - centre.Y;
                if (s.FlipX) lx = -lx;
                lx -= s.OffsetX; ly -= s.OffsetY;
                float rx = (lx * cos - ly * sin) / scale, ry = (lx * sin + ly * cos) / scale;
                float u = rx / IsoGrid.CellWidth + 0.5f, v = ry / IsoGrid.CellHeight + 0.5f;
                if (s.FlipY) v = 1 - v;
                if (u < 0 || u > 1 || v < 0 || v > 1) return; // outside the mask: keep
                a[i] *= img.Sample(u, v);
            });
        }
    }

    /// <summary>
    /// Wall-end masks (see <see cref="EndStencil"/>): each one shapes one 64 px slice of the end.
    /// Applied after the blur, like the cut lines.
    /// </summary>
    public static void ApplyEndsIn(MaskArea area, float[] a, IReadOnlyList<EndStencil> ends, Func<string, StencilImage?> loadStencil)
    {
        foreach (var e in ends)
        {
            var img = e.Hide ? null : loadStencil(e.Stencil);
            if (!e.Hide && img is null) continue;
            float w = e.EndX - e.InnerX, size = EndStencil.Size, aw = Math.Abs(w);
            float rad = -e.Rotation * MathF.PI / 180f, cos = MathF.Cos(rad), sin = MathF.Sin(rad);
            float scale = Math.Max(0.05f, e.Scale);
            // Reach one slice inward too, so a mask moved or grown toward the wall still shows.
            float xa = Math.Min(e.InnerX - w, e.EndX + 0.25f * w), xb = Math.Max(e.InnerX - w, e.EndX + 0.25f * w);
            // A leaning end (the wall's slant) drifts sideways the deeper the slice.
            float drift = e.Lean * (e.Row + 1.5f) * size * (e.Up ? -1 : 1);
            if (drift < 0) xa += drift; else xb += drift;
            int x0 = Math.Max(area.X, (int)(xa / 2) - 1), x1 = Math.Min(area.X + area.W - 1, (int)(xb / 2) + 1);
            for (int x = x0; x <= x1; x++)
            {
                float px = x * 2 + 1;
                for (int y = 0; y < area.H; y++)
                {
                    float py = (area.Y + y) * 2 + 1;
                    var (depth, ux) = e.Unlean(px, py);
                    float u = (ux - e.InnerX) / w;               // 0 inner side, 1 at the end
                    float v = depth / size - e.Row;             // 0..1 inside this slice
                    if (v < 0 || (v >= 1 && !(e.Hide && e.Last))) continue;
                    int i = y * area.W + (x - area.X);
                    // Past where the wall stops (u > 1) the mask carries on as its last column: the
                    // straight trim sits a hair further out, and the sliver between them used to show
                    // as a dotted line along the end.
                    if (e.Hide) { if (u >= 0) a[i] = 0f; continue; }
                    float uc = Math.Min(u, 1f);
                    float lx = (uc - 0.5f) * aw - e.OffsetX, ly = (v - 0.5f) * size - e.OffsetY;
                    float rx = (lx * cos - ly * sin) / scale, ry = (lx * sin + ly * cos) / scale;
                    float su = rx / aw + 0.5f, sv = ry / size + 0.5f;
                    if (e.FlipY) sv = 1 - sv;
                    if (e.FlipX) su = 1 - su;
                    if (su < 0 || su > 1 || sv < 0 || sv > 1) continue; // outside the mask: keep
                    a[i] *= img!.Sample(su, sv);
                }
            }
        }
    }

    /// <summary>1 where a pixel's centre is in one of the cells.</summary>
    public static float[] InsideIn(MaskArea area, IReadOnlyCollection<CellCoord> cells)
    {
        var a = new float[area.Length];
        foreach (var c in cells as HashSet<CellCoord> ?? cells.ToHashSet())
            ForEachPixelOf(area, c, (i, _, _) => a[i] = 1f);
        return a;
    }

    /// <summary>Calls back for each pixel of the area whose centre lies in the cell (index, full-res x, y).</summary>
    private static void ForEachPixelOf(MaskArea area, CellCoord c, Action<int, float, float> each)
    {
        var centre = IsoGrid.CellCenter(c);
        int x0 = Math.Max(area.X, (int)((centre.X - IsoGrid.HalfW) / 2) - 1), x1 = Math.Min(area.X + area.W - 1, (int)((centre.X + IsoGrid.HalfW) / 2) + 1);
        int y0 = Math.Max(area.Y, (int)((centre.Y - IsoGrid.HalfH) / 2) - 1), y1 = Math.Min(area.Y + area.H - 1, (int)((centre.Y + IsoGrid.HalfH) / 2) + 1);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var p = new System.Numerics.Vector2(x * 2 + 1, y * 2 + 1);
                if (IsoGrid.CellAt(p) != c) continue;
                each((y - area.Y) * area.W + (x - area.X), p.X, p.Y);
            }
    }

    /// <summary>
    /// The straightened edge the fade is measured from, per column of the area (half-res screen y;
    /// NaN = no cells in that column). Lower: the top edge. Upper: the bottom edge.
    /// </summary>
    public static float[] EdgeIn(MaskArea area, float[] inside, EdgeFade fade)
    {
        var raw = new float[area.W];
        if (fade.HasLine)
        {
            // A fixed line (a slanted wall's edge): the cells' outline doesn't matter.
            for (int x = 0; x < area.W; x++)
            {
                float px = (area.X + x) * 2 + 1;
                raw[x] = (fade.LineY + fade.LineSlope * (px - fade.LineX)) / 2f;
            }
            return raw;
        }
        for (int x = 0; x < area.W; x++)
        {
            raw[x] = float.NaN;
            if (fade.Lower) { for (int y = 0; y < area.H; y++) if (inside[y * area.W + x] > 0) { raw[x] = area.Y + y; break; } }
            else { for (int y = area.H - 1; y >= 0; y--) if (inside[y * area.W + x] > 0) { raw[x] = area.Y + y + 1; break; } }
        }
        if (fade.Angle != FadeAngle.Auto) return Straighten(raw, area.X, SlopeOf(fade.Angle), fade.Lower, out _);
        // Auto: whichever cell-edge angle leaves the least zig-zag (ties go level).
        var right = Straighten(raw, area.X, Slope, fade.Lower, out float rightError);
        var left = Straighten(raw, area.X, -Slope, fade.Lower, out float leftError);
        var level = Straighten(raw, area.X, 0, fade.Lower, out float levelError);
        float best = Math.Min(rightError, leftError);
        if (levelError <= best * 1.05f) return level;
        return rightError <= leftError ? right : left;
    }

    public static float SlopeOf(FadeAngle angle) => angle switch
    {
        FadeAngle.DownRight => Slope,
        FadeAngle.DownLeft => -Slope,
        _ => 0f,
    };

    /// <summary>
    /// Lines the edge up with the given slope: in each neighbourhood the outermost point wins
    /// (highest for a top edge, lowest for a bottom edge), so a row of diamond points becomes
    /// one straight line along the cells' edge.
    /// </summary>
    private static float[] Straighten(float[] raw, int x0, float slope, bool top, out float error)
    {
        int n = raw.Length;
        var k = new float[n];
        for (int x = 0; x < n; x++) k[x] = raw[x] - slope * (x0 + x);
        var result = new float[n];
        error = 0;
        for (int x = 0; x < n; x++)
        {
            if (float.IsNaN(raw[x])) { result[x] = float.NaN; continue; }
            float best = k[x];
            for (int i = Math.Max(0, x - Window); i <= Math.Min(n - 1, x + Window); i++)
            {
                if (float.IsNaN(k[i])) continue;
                best = top ? Math.Min(best, k[i]) : Math.Max(best, k[i]);
            }
            result[x] = best + slope * (x0 + x);
            error += Math.Abs(k[x] - best);
        }
        return result;
    }

    private static void BoxBlur(MaskArea area, float[] src, float[] dst, int r, bool horizontal)
    {
        int w = area.W, lines = horizontal ? area.H : area.W, len = horizontal ? area.W : area.H;
        float inv = 1f / (2 * r + 1);
        for (int l = 0; l < lines; l++)
        {
            int Idx(int i) => horizontal ? l * w + i : i * w + l;
            float sum = 0;
            for (int i = -r; i <= r; i++) sum += src[Idx(Math.Clamp(i, 0, len - 1))];
            for (int i = 0; i < len; i++)
            {
                dst[Idx(i)] = sum * inv;
                sum += src[Idx(Math.Min(len - 1, i + r + 1))] - src[Idx(Math.Max(0, i - r))];
            }
        }
    }
}
