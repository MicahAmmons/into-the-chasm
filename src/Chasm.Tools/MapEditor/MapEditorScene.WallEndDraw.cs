using Chasm.Core.World;
using Chasm.Game.Input;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// Wall ends, drawn by hand: in the from-scratch view, paint straight onto the end of the wall in
/// the preview (left mouse cuts away, right mouse paints back). Every 64 px slice of the end is its
/// own 64x64 mask, so one stroke can run from one cell into the next. Strokes are stored the way
/// round they look on a right-hand end, whichever end you draw on (left-hand ends mirror).
///
/// While drawing, the masks live in memory only. "Save &amp; add to wall" writes each slice as its own
/// PNG in content/art/stencils/end caps/&lt;name&gt;/ (so it also shows in the mask grid to use alone)
/// and, as before, the whole column as a combo other walls can use.
/// </summary>
public sealed partial class MapEditorScene
{
    private const int DrawRes = 64;
    /// <summary>One keep (1) / cut (0) grid per slice of the end, top slice first. Null = not drawing.</summary>
    private float[][]? _drawCells;
    private bool CapDrawing => _drawCells is not null;
    private float _brushSize = 8f;
    /// <summary>Outline the end's column and its cells while drawing (L toggles).</summary>
    private bool _showCellLines = true;
    /// <summary>0 = hard edge; 1 = fades from the centre all the way out.</summary>
    private float _brushSoftness;
    private bool _brushRestore;
    private Vector2? _lastStroke;
    private int _drawVersion;
    private readonly List<string> _drawKeys = new();
    private readonly List<float[][]> _drawUndo = new();
    private bool _drawDirty;
    private long _drawSyncedAt;

    private const string DrawKeyPrefix = "__draw/";

    /// <summary>
    /// During a stroke: the drawing as it was when the stroke began, shown on every end but the one
    /// being drawn on (a temporary entry in the wall's list, removed when the stroke ends).
    /// </summary>
    private EndCapVariant? _capSnapshot;
    private readonly HashSet<string> _snapshotKeys = new();

    private void BeginStrokeSnapshot()
    {
        if (_wall is null || _capDraft is null || _capSnapshot is not null) return;
        _capSnapshot = new EndCapVariant { Name = "__snapshot", Style = EndCapStyle.Stencil, Rows = _capDraft.Rows.Select(Chasm.Core.Serialization.ChasmJson.Clone).ToList() };
        _snapshotKeys.Clear();
        foreach (var r in _capSnapshot.Rows) if (r.Stencil.StartsWith(DrawKeyPrefix, StringComparison.Ordinal)) _snapshotKeys.Add(r.Stencil);
        _wall.EndCapVariants.Add(_capSnapshot);
    }

    private void EndStrokeSnapshot()
    {
        if (_capSnapshot is null) return;
        _wall?.EndCapVariants.Remove(_capSnapshot);
        _capSnapshot = null;
        foreach (var k in _snapshotKeys) if (!_drawKeys.Contains(k)) Services.TileVisuals.DropStencil(k);
        _snapshotKeys.Clear();
    }

    /// <summary>Starts drawing on the draft: the grids start from what its cells show now.</summary>
    private void StartCapDrawing(EndCapVariant d)
    {
        // As many cells as the end being drawn on shows (a redraw keeps the end's own count).
        int depth = d.Rows.Count > 0 ? d.Rows.Count : Math.Max(1, FocusedEnd() is { Slices: > 0 } fe ? fe.Slices : _wall!.Depth);
        while (d.Rows.Count < depth) d.Rows.Add(new EndCapRow());
        _drawCells = d.Rows.Take(depth).Select(SampleRowGrid).ToArray();
        _drawUndo.Clear();
        _lastStroke = null;
        PushDrawToRows();
        Status("Drawing: left mouse cuts the end away, right mouse paints it back. Space+drag pans, scroll zooms.");
    }

    private void StopCapDrawing()
    {
        if (_drawCells is null) return;
        EndStrokeSnapshot();
        if (_drawDirty) PushDrawToRows();
        _drawCells = null;
        _lastStroke = null;
        _drawUndo.Clear();
    }

    /// <summary>What a cell row shows now, as a keep / cut grid (the mask's own placement included).</summary>
    private float[] SampleRowGrid(EndCapRow row)
    {
        var a = new float[DrawRes * DrawRes];
        if (row.Mode == EndCapRowMode.Hide) return a;
        Array.Fill(a, 1f);
        if (row.Mode != EndCapRowMode.Stencil || Services.TileVisuals.LoadStencil(row.Stencil) is not { } img) return a;
        // The same placement maths as the renderer (RegionMask.ApplyEndsIn), for a right-hand end.
        const float size = EndStencil.Size;
        float rad = -row.Rotation * MathF.PI / 180f, cos = MathF.Cos(rad), sin = MathF.Sin(rad);
        float scale = Math.Max(0.05f, row.Scale);
        for (int y = 0; y < DrawRes; y++)
            for (int x = 0; x < DrawRes; x++)
            {
                float u = (x + 0.5f) / DrawRes, v = (y + 0.5f) / DrawRes;
                float lx = (u - 0.5f) * size - row.OffsetX, ly = (v - 0.5f) * size - row.OffsetY;
                float rx = (lx * cos - ly * sin) / scale, ry = (lx * sin + ly * cos) / scale;
                float su = rx / size + 0.5f, sv = ry / size + 0.5f;
                if (row.FlipY) sv = 1 - sv;
                if (row.FlipX) su = 1 - su;
                if (su < 0 || su > 1 || sv < 0 || sv > 1) continue;
                a[y * DrawRes + x] = img.Sample(su, sv);
            }
        return a;
    }

    /// <summary>Puts the grids into the draft's rows (in-memory masks under fresh names) and redraws.</summary>
    private void PushDrawToRows()
    {
        if (_drawCells is null || _capDraft is null) return;
        var old = _drawKeys.ToList();
        _drawKeys.Clear();
        _drawVersion++;
        for (int i = 0; i < _drawCells.Length && i < _capDraft.Rows.Count; i++)
        {
            var a = _drawCells[i];
            var row = _capDraft.Rows[i];
            row.Rotation = 0; row.OffsetX = 0; row.OffsetY = 0; row.Scale = 1; row.FlipX = false; row.FlipY = false;
            float min = a.Min(), max = a.Max();
            if (min >= 0.999f) { row.Mode = EndCapRowMode.Keep; row.Stencil = ""; continue; }
            if (max <= 0.001f) { row.Mode = EndCapRowMode.Hide; row.Stencil = ""; continue; }
            string key = $"{DrawKeyPrefix}{_drawVersion}/cell{i + 1}";
            Services.TileVisuals.PutStencil(key, new StencilImage(DrawRes, DrawRes, (float[])a.Clone()));
            _drawKeys.Add(key);
            row.Mode = EndCapRowMode.Stencil;
            row.Stencil = key;
        }
        foreach (var k in old) if (!_snapshotKeys.Contains(k)) Services.TileVisuals.DropStencil(k);
        _drawDirty = false;
        _drawSyncedAt = Environment.TickCount64;
        PreviewChanged();
    }

    private WallJunction? FocusedEnd()
    {
        var ends = CapDraftEnds();
        return ends.Count == 0 ? null : ends[Math.Clamp(_capFocus, 0, ends.Count - 1)];
    }

    /// <summary>Mouse on the map while drawing. Strokes paint every slice they cross.</summary>
    private void CapDrawInput(InputState input)
    {
        if (_drawCells is null || FocusedEnd()?.Frame is not { } frame) return;
        if (_devHoldStroke) return; // dev screenshots: keep a scripted stroke "mid-air"
        if (input.KeyPressed(Microsoft.Xna.Framework.Input.Keys.L) && !input.KeyboardCapturedByUi) _showCellLines = !_showCellLines;
        bool left = input.LeftHeld, right = input.RightHeld;
        if ((left || right) && input.MouseInCanvas)
        {
            var p = input.MouseCanvas;
            if (_lastStroke is null)
            {
                _drawUndo.Add(_drawCells.Select(c => (float[])c.Clone()).ToArray());
                if (_drawUndo.Count > 40) _drawUndo.RemoveAt(0);
            }
            bool restore = _brushRestore ^ right;
            var from = _lastStroke ?? p;
            float dist = Vector2.Distance(from, p);
            int steps = Math.Max(1, (int)MathF.Ceiling(dist / Math.Max(1f, _brushSize * 0.35f)));
            for (int i = 1; i <= steps || (i == 1 && dist == 0); i++) Stamp(frame, Vector2.Lerp(from, p, i / (float)steps), restore);
            _lastStroke = p;
            _drawDirty = true;
            _strokeOverlayDirty = true;
        }
        // The wall itself is only redrawn when you let go: mid-stroke, the stroke shows as a cheap
        // overlay (DrawStrokeOverlay). Rebuilding the wall's masks while drawing was the lag.
        else if (_lastStroke is not null) { _lastStroke = null; PushDrawToRows(); }
    }

    /// <summary>One brush dab: every mask pixel whose spot on screen is under the brush, in whichever slice it is.</summary>
    private void Stamp(EndStencil frame, Vector2 c, bool restore)
    {
        var cells = _drawCells!;
        float r = _brushSize, r2 = r * r;
        // Soft brush: full strength inside the hard core, easing to nothing at the rim. Each pixel
        // only ever moves toward the brush's goal (cut: never lighter, paint back: never darker), so
        // going over the same spot again doesn't pile up past what one pass gives at that distance.
        float core = r * (1 - Math.Clamp(_brushSoftness, 0f, 1f));
        // Only the slices near the brush (going from mask pixels to the screen leaves no gaps).
        var (centreRow, _, _) = frame.Locate(c.X, c.Y);
        int reach = (int)MathF.Ceiling(r / EndStencil.Size) + 1;
        float w = frame.EndX - frame.InnerX;
        for (int row = Math.Max(0, centreRow - reach); row <= Math.Min(cells.Length - 1, centreRow + reach); row++)
        {
            var a = cells[row];
            for (int iy = 0; iy < DrawRes; iy++)
                for (int ix = 0; ix < DrawRes; ix++)
                {
                    var p = frame.Forward(frame.InnerX + (ix + 0.5f) / DrawRes * w, (row + (iy + 0.5f) / DrawRes) * EndStencil.Size);
                    float dx = p.X - c.X, dy = p.Y - c.Y;
                    float d2 = dx * dx + dy * dy;
                    if (d2 > r2) continue;
                    float dist = MathF.Sqrt(d2);
                    float t = dist <= core ? 1f : 1f - (dist - core) / Math.Max(0.001f, r - core);
                    t = t * t * (3 - 2 * t);   // smoothstep
                    int k = iy * DrawRes + ix;
                    a[k] = restore ? Math.Max(a[k], t) : Math.Min(a[k], 1 - t);
                }
        }
    }

    /// <summary>The drawing tools, shown in place of the cell-by-cell editor.</summary>
    private void CapDrawPanel()
    {
        Ui.Section("Draw the end");
        Ui.Hint("Draw straight on the end in the view (outlined cell by cell). Left mouse uses the brush, right mouse does the opposite. A stroke can run from one cell into the next. Space+drag pans, scroll zooms.");
        ImGui.TextUnformatted("Brush");
        ImGui.SameLine(120);
        if (Ui.ToggleButton("Cut away", !_brushRestore, new Num.Vector2(0, 0), "Left mouse removes wall.")) _brushRestore = false;
        ImGui.SameLine(0, 4);
        if (Ui.ToggleButton("Paint back", _brushRestore, new Num.Vector2(0, 0), "Left mouse puts wall back.")) _brushRestore = true;
        SliderRow("Size", 120, () => _brushSize, v => _brushSize = v, 1, 48, "%.0f px");
        ImGui.Checkbox("Show cell lines (L)", ref _showCellLines);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The outline of the end and the lines between its cells. They're only a guide on top of the view (hidden while you draw a stroke).");
        ImGui.TextUnformatted("Edge");
        ImGui.SameLine(120);
        if (Ui.ToggleButton("Hard", _brushSoftness <= 0, new Num.Vector2(0, 0), "A crisp edge.")) _brushSoftness = 0;
        ImGui.SameLine(0, 4);
        if (Ui.ToggleButton("Soft", _brushSoftness > 0, new Num.Vector2(0, 0), "Fades out toward the rim: crumbly, misty edges.")) { if (_brushSoftness <= 0) _brushSoftness = 0.6f; }
        if (_brushSoftness > 0) SliderRow("Softness", 120, () => _brushSoftness, v => _brushSoftness = Math.Max(0.05f, v), 0.05f, 1f, "%.2f");
        ImGui.BeginDisabled(_drawUndo.Count == 0);
        if (ImGui.Button("Undo stroke") && _drawUndo.Count > 0) { _drawCells = _drawUndo[^1]; _drawUndo.RemoveAt(_drawUndo.Count - 1); PushDrawToRows(); }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Clear (keep every cell)") && _drawCells is not null)
        {
            _drawUndo.Add(_drawCells.Select(c => (float[])c.Clone()).ToArray());
            foreach (var c in _drawCells) Array.Fill(c, 1f);
            PushDrawToRows();
            if (_capDraftBefore is null) FocusCapEnd(); // a cleared new end takes this end's depth again
        }
        if (_drawCells is not null && FocusedEnd() is { Slices: > 0 } here && here.Slices != _drawCells.Length)
            Ui.ColoredWrapped(Ui.Warn, $"This drawing is {_drawCells.Length} cell{(_drawCells.Length == 1 ? "" : "s")} deep; the end you're looking at shows {here.Slices}. Clear it to start again at this end's depth.");
        if (_drawCells is not null)
        {
            var tags = _drawCells.Select((c, i) => $"{i + 1}: {(c.Min() >= 0.999f ? "keep" : c.Max() <= 0.001f ? "hidden" : "drawn")}");
            Ui.Colored(Ui.Muted, "Cells  " + string.Join("   ", tags));
        }
    }

    /// <summary>The end's slices outlined (and numbered), plus the brush, over the preview.</summary>
    private Texture2D[]? _strokeTex;
    private Color[]? _strokePx;
    private bool _strokeOverlayDirty;
    private bool _devHoldStroke;

    /// <summary>
    /// Mid-stroke: what this stroke changed, laid over the end (red = cut away, green = painted
    /// back), one small texture per cell, warped onto the end like its masks. Nearly free to update.
    /// </summary>
    private void DrawStrokeOverlay(EndStencil frame)
    {
        if (_lastStroke is null || _drawCells is null || _drawUndo.Count == 0) return;
        var start = _drawUndo[^1];
        int n = _drawCells.Length;
        if (_strokeTex is null || _strokeTex.Length != n)
        {
            if (_strokeTex is not null) foreach (var t in _strokeTex) t.Dispose();
            _strokeTex = Enumerable.Range(0, n).Select(_ => new Texture2D(Services.Graphics, DrawRes, DrawRes)).ToArray();
            _strokeOverlayDirty = true;
        }
        _strokePx ??= new Color[DrawRes * DrawRes];
        if (_strokeOverlayDirty)
        {
            for (int r = 0; r < n; r++)
            {
                var now = _drawCells[r];
                var was = r < start.Length ? start[r] : now;
                for (int k = 0; k < _strokePx.Length; k++)
                {
                    float delta = now[k] - was[k];
                    // Premultiplied colour: cut = red, painted back = green.
                    _strokePx[k] = delta < 0 ? new Color(255, 70, 50) * (-delta * 0.7f) : delta > 0 ? new Color(90, 255, 120) * (delta * 0.6f) : Color.Transparent;
                }
                _strokeTex[r].SetData(_strokePx);
            }
            _strokeOverlayDirty = false;
        }
        for (int r = 0; r < n; r++)
        {
            var c = new[]
            {
                frame.Forward(frame.InnerX, r * EndStencil.Size), frame.Forward(frame.EndX, r * EndStencil.Size),
                frame.Forward(frame.EndX, (r + 1) * EndStencil.Size), frame.Forward(frame.InnerX, (r + 1) * EndStencil.Size),
            };
            Services.TileVisuals.DrawQuad(_strokeTex[r], c, "#ffffff", false, false);
        }
    }

    private void DrawCapOverlay(SpriteBatch batch)
    {
        if (_capDraft is null || FocusedEnd() is not { Frame: { } frame } end) return;
        DrawStrokeOverlay(frame);
        var d = Services.Draw;
        float px = 1f / CanvasScale();
        int slices = Math.Max(1, _drawCells?.Length ?? Math.Min(end.Slices, Math.Max(1, _wall!.Depth)));
        var col = CapDrawing ? new Color(255, 200, 80) : new Color(255, 255, 255, 120);
        batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
        // The column's outline (and faint lines between its cells), hidden mid-stroke so it never
        // sits on top of what you're drawing. Thin slanted lines break up into dots on screen.
        if (_showCellLines && _lastStroke is null)
        {
            float total = slices * EndStencil.Size;
            var top0 = frame.Forward(frame.InnerX, 0); var top1 = frame.Forward(frame.EndX, 0);
            var bot1 = frame.Forward(frame.EndX, total); var bot0 = frame.Forward(frame.InnerX, total);
            d.Line(batch, V(top0), V(top1), col, 2f * px);
            d.Line(batch, V(top1), V(bot1), col, 2f * px);
            d.Line(batch, V(bot1), V(bot0), col, 2f * px);
            d.Line(batch, V(bot0), V(top0), col, 2f * px);
            for (int i = 0; i < slices; i++)
            {
                if (i > 0) d.Line(batch, V(frame.Forward(frame.InnerX, i * EndStencil.Size)), V(frame.Forward(frame.EndX, i * EndStencil.Size)), col * 0.35f, 2f * px);
                var mid = frame.Forward(frame.InnerX + (frame.EndX - frame.InnerX) * 0.15f, (i + 0.5f) * EndStencil.Size);
                d.TextShadowed(batch, $"{i + 1}", V(mid) - new Vector2(4, 8) * px, col * 0.8f, 12 * px, bold: true);
            }
        }
        if (CapDrawing && Services.Input.MouseInCanvas)
        {
            var m = Services.Input.MouseCanvas;
            var bc = _brushRestore ? new Color(120, 255, 140) : new Color(255, 110, 90);
            Circle(m, _brushSize, bc);
            // Soft brush: the inner ring is where it's at full strength.
            if (_brushSoftness > 0) Circle(m, _brushSize * (1 - _brushSoftness), bc * 0.5f);
        }
        batch.End();
        static Vector2 V(System.Numerics.Vector2 p) => new(p.X, p.Y);
        void Circle(Vector2 m, float radius, Color c)
        {
            if (radius < 0.5f) return;
            const int n = 28;
            for (int i = 0; i < n; i++)
            {
                float t0 = i * MathF.Tau / n, t1 = (i + 1) * MathF.Tau / n;
                d.Line(batch, m + new Vector2(MathF.Cos(t0), MathF.Sin(t0)) * radius, m + new Vector2(MathF.Cos(t1), MathF.Sin(t1)) * radius, c, 1.2f * px);
            }
        }
    }

    /// <summary>
    /// Saving: each drawn slice becomes its own PNG in content/art/stencils/end caps/&lt;name&gt;/
    /// ("cell 1.png"...), and the rows point at those files. <paramref name="overwrite"/>: redrawing
    /// a saved prefab, whose folder is rewritten in place (so every wall using it updates).
    /// </summary>
    private void WriteDrawnMasks(EndCapVariant d, string? overwrite = null)
    {
        string Safe(string n) => string.Concat(n.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '_' : c));
        string folderKey;
        if (overwrite is not null) folderKey = $"stencils/end caps/{Safe(overwrite)}";
        else
        {
            string safe = Safe(string.IsNullOrWhiteSpace(d.Name) ? "drawn end" : d.Name);
            folderKey = $"stencils/end caps/{safe}";
            for (int n = 2; Directory.Exists(Path.Combine(Services.Paths.Art, folderKey)); n++) folderKey = $"stencils/end caps/{safe} {n}";
        }
        string dir = Path.Combine(Services.Paths.Art, folderKey);
        Directory.CreateDirectory(dir);
        // A redraw: cells that are now plain keep / hide lose their old picture.
        if (overwrite is not null)
            for (int i = 0; i < Math.Max(d.Rows.Count, 16); i++)
                if (i >= d.Rows.Count || !d.Rows[i].Stencil.StartsWith(DrawKeyPrefix, StringComparison.Ordinal))
                {
                    string stale = Path.Combine(dir, $"cell {i + 1}.png");
                    if (File.Exists(stale) && !(i < d.Rows.Count && d.Rows[i].Stencil == $"{folderKey}/cell {i + 1}.png")) File.Delete(stale);
                }
        for (int i = 0; i < d.Rows.Count; i++)
        {
            var row = d.Rows[i];
            if (!row.Stencil.StartsWith(DrawKeyPrefix, StringComparison.Ordinal) || Services.TileVisuals.LoadStencil(row.Stencil) is not { } img) continue;
            var px = new byte[img.Width * img.Height * 4];
            for (int k = 0; k < img.Alpha.Length; k++)
            {
                px[k * 4] = px[k * 4 + 1] = px[k * 4 + 2] = 235;
                px[k * 4 + 3] = (byte)Math.Clamp((int)MathF.Round(img.Alpha[k] * 255), 0, 255);
            }
            string file = $"cell {i + 1}.png";
            Art.PngWriter.Write(Path.Combine(dir, file), img.Width, img.Height, px, alpha: true);
            row.Stencil = $"{folderKey}/{file}";
        }
        foreach (var k in _drawKeys) Services.TileVisuals.DropStencil(k);
        _drawKeys.Clear();
    }
}
