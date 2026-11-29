using Chasm.Core.Grid;
using Chasm.Core.World;
using Chasm.Game.Input;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// Wall builder, Bottom step: erase the bottom of the walls by hand. The fade (start / length)
/// stays; on top of it you rub the walls away with an eraser of any size, intensity and softness.
/// What you erase is a pattern two cells (128 px) wide that repeats along every wall using this
/// floor's fade, measured from the fade line (it starts one cell above the fade's start), so every
/// cliff on the floor ends at the same height and the repeats join up: a stroke that runs off one
/// side of the two cells carries on at the other.
///
/// The pattern belongs to the floor's fade (the one this wall uses on this floor), so it's saved
/// with the floor (Ctrl+S), and as a PNG in content/art/stencils/bottoms/ that other floors can pick.
/// While a stroke is going on, what it changes is shown as an overlay on every repeat; the walls
/// themselves update when you let go.
/// </summary>
public sealed partial class MapEditorScene
{
    private const int BottomRes = 64;                // pattern pixels across (half-res: 128 px on screen)
    private float[]? _botCells;                      // keep (1) / erased (0), BottomRes x _botH
    private int _botH;
    private string _botBefore = "";                  // the fade's pattern before erasing (Cancel puts it back)
    private float _botSize = 14f, _botIntensity = 0.6f, _botSoftness = 0.6f;
    private bool _botRestore;
    private Vector2? _botLast;
    private WallPiece? _botFace;
    private float[]? _botStrokeStart;
    private readonly List<float[]> _botUndo = new();
    private int _botVersion;
    private string? _botKey;
    private Texture2D? _botTex;
    private Color[]? _botPx;
    private bool _botOverlayDirty;
    private List<WallPiece> _botPieces = new();
    private bool _botHold; // dev screenshots: a scripted stroke held mid-air
    private int _botStrokeTop = int.MaxValue, _botStrokeBottom = -1;  // the pattern rows the current stroke reached

    private bool BottomErasing => _botCells is not null;

    /// <summary>The fade this wall uses on this floor (its own, or the floor's default); null = no fade.</summary>
    private WallFade? BottomFade()
    {
        if (_floor is null || _wall is null) return null;
        bool up = _wall.Kind == MaterialKind.WallUp;
        var entry = (up ? _floor.WallsUp : _floor.WallsDown).FirstOrDefault(e => e.Wall == _wall.Id);
        if (entry is not null)
        {
            if (entry.FadeMode == WallFadeMode.None) return null;
            if (entry.FadeMode == WallFadeMode.Own) return entry.Fade;
        }
        return up ? _floor.WallUpFade : _floor.WallDownFade;
    }

    private bool BottomStep(WallDef w)
    {
        var fade = BottomFade();
        if (fade is null)
        {
            Ui.Hint(_floor is null ? "This tile has no floor: the bottom belongs to a floor's fade." : "This wall has no fade on this floor (Walls page: its fade is set to 'No fade'), so there's no bottom to shape.");
            return false;
        }
        Ui.Hint($"The fade stays (starts {fade.Start:0.##} cells down, gone after {fade.Length:0.##} more). On top of it, rub the bottom away with the eraser. What you erase is two cells wide and repeats along every wall on this floor, at the same depth, so the pieces join up.");
        if (BottomErasing) { BottomErasePanel(fade); return false; }

        Ui.Colored(Ui.Muted, string.IsNullOrEmpty(fade.BottomPattern) ? "Bottom: just the fade." : $"Bottom: {Path.GetFileNameWithoutExtension(fade.BottomPattern)}");
        if (Ui.AccentButton(string.IsNullOrEmpty(fade.BottomPattern) ? "Erase the bottom" : "Keep erasing", new Num.Vector2(200, 40))) StartBottomErase(fade);
        if (!string.IsNullOrEmpty(fade.BottomPattern))
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove it (just the fade)", new Num.Vector2(200, 40))) { fade.BottomPattern = ""; Edited(); BuildPreview(); }
        }
        Ui.Section("Or use a saved bottom");
        string key = fade.BottomPattern;
        if (StencilGrid("stencils/bottoms", ref key, 64, 40)) { fade.BottomPattern = key; Edited(); BuildPreview(); }
        Ui.Hint("Bottoms are saved per floor (they're part of its fade): Save the tile (Ctrl+S) to keep the floor's change.");
        return false;
    }

    private void StartBottomErase(WallFade fade)
    {
        _botBefore = fade.BottomPattern;
        _botH = Math.Max(8, (int)MathF.Round((EdgeFade.PatternLeadCells + fade.Length + 1f) * EdgeFade.CellPx / 2));
        _botCells = new float[BottomRes * _botH];
        Array.Fill(_botCells, 1f);
        // Carry on from the bottom it has now (stretched to this size if the fade changed).
        if (!string.IsNullOrEmpty(fade.BottomPattern) && Services.TileVisuals.LoadStencil(fade.BottomPattern) is { } old)
            for (int y = 0; y < _botH; y++)
                for (int x = 0; x < BottomRes; x++)
                    _botCells[y * BottomRes + x] = old.Sample((x + 0.5f) / BottomRes, Math.Min(1f, (y + 0.5f) * 1f / old.Height));
        _botUndo.Clear();
        PushBottom(fade);
        Status("Erasing the bottom: left mouse erases, right mouse paints back. Space+drag pans, scroll zooms.");
    }

    /// <summary>The pattern into the fade (an in-memory picture under a fresh name) and the preview rebuilt.</summary>
    private void PushBottom(WallFade fade)
    {
        var old = _botKey;
        _botKey = $"__bottom/{++_botVersion}";
        Services.TileVisuals.PutStencil(_botKey, new StencilImage(BottomRes, _botH, (float[])_botCells!.Clone()));
        fade.BottomPattern = _botKey;
        BuildPreview();
        _botPieces = Services.TileVisuals.WallsFor(_previewTile!, _previewFloor);
        if (old is not null) Services.TileVisuals.DropStencil(old);
    }

    private void StopBottomErase(bool keep)
    {
        var fade = BottomFade();
        if (fade is not null)
        {
            if (keep && _botCells is not null)
            {
                fade.BottomPattern = WriteBottomPng();
                Edited();
                Status($"Saved the bottom as {Path.GetFileName(fade.BottomPattern)}. Save the tile (Ctrl+S) to keep it on the floor.");
            }
            else fade.BottomPattern = _botBefore;
        }
        if (_botKey is not null) Services.TileVisuals.DropStencil(_botKey);
        _botKey = null;
        _botCells = null;
        _botLast = null;
        _botUndo.Clear();
        BuildPreview();
    }

    /// <summary>Writes the pattern to content/art/stencils/bottoms/&lt;floor&gt;_bottom[_n].png and returns its key.</summary>
    private string WriteBottomPng()
    {
        string root = $"{(_floor is null ? "sketch" : _floor.Number.ToString())}_bottom";
        string dir = Path.Combine(Services.Paths.Art, "stencils", "bottoms");
        Directory.CreateDirectory(dir);
        string name = root;
        for (int n = 2; File.Exists(Path.Combine(dir, name + ".png")); n++) name = $"{root}_{n}";
        var px = new byte[BottomRes * _botH * 4];
        for (int k = 0; k < _botCells!.Length; k++)
        {
            px[k * 4] = px[k * 4 + 1] = px[k * 4 + 2] = 235;
            px[k * 4 + 3] = (byte)Math.Clamp((int)MathF.Round(_botCells[k] * 255), 0, 255);
        }
        Art.PngWriter.Write(Path.Combine(dir, name + ".png"), BottomRes, _botH, px, alpha: true);
        return $"stencils/bottoms/{name}.png";
    }

    private void BottomErasePanel(WallFade fade)
    {
        Ui.Section("Erase the bottom");
        Ui.Hint("Rub on any wall in the view. Left mouse uses the brush, right mouse does the opposite. Every two-cell stretch shows the same thing; a stroke off one side carries on at the other, so the repeats join.");
        ImGui.TextUnformatted("Brush");
        ImGui.SameLine(120);
        if (Ui.ToggleButton("Erase", !_botRestore, new Num.Vector2(0, 0), "Left mouse rubs the wall away.")) _botRestore = false;
        ImGui.SameLine(0, 4);
        if (Ui.ToggleButton("Paint back", _botRestore, new Num.Vector2(0, 0), "Left mouse puts wall back.")) _botRestore = true;
        SliderRow("Size", 120, () => _botSize, v => _botSize = v, 2, 64, "%.0f px");
        SliderRow("Intensity", 120, () => _botIntensity, v => _botIntensity = v, 0.05f, 1f, "%.2f");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much one stroke takes away (1 = all of it). Go over it again with another stroke for more.");
        SliderRow("Softness", 120, () => _botSoftness, v => _botSoftness = v, 0f, 1f, "%.2f");
        ImGui.BeginDisabled(_botUndo.Count == 0);
        if (ImGui.Button("Undo stroke") && _botUndo.Count > 0) { _botCells = _botUndo[^1]; _botUndo.RemoveAt(_botUndo.Count - 1); PushBottom(fade); }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Clear (just the fade)")) { _botUndo.Add((float[])_botCells!.Clone()); Array.Fill(_botCells, 1f); PushBottom(fade); }
        ImGui.Spacing();
        if (Ui.AccentButton("Save bottom", new Num.Vector2(160, 0))) StopBottomErase(keep: true);
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Num.Vector2(100, 0))) StopBottomErase(keep: false);
    }

    /// <summary>The face under the pointer: its cells contain the spot and the spot is below its edge (nearest edge wins).</summary>
    private WallPiece? FaceAt(Vector2 p)
    {
        bool up = _wall!.Kind == MaterialKind.WallUp;
        var cell = IsoGrid.CellAt(new System.Numerics.Vector2(p.X, p.Y));
        WallPiece? best = null;
        float bestDepth = float.MaxValue;
        foreach (var f in _botPieces)
        {
            if (f.Kind != WallPieceKind.Face || f.Up != up || !f.Cells.Contains(cell)) continue;
            float depth = (up ? -1 : 1) * (p.Y - f.EdgeYAt(p.X));
            if (depth >= -8 && depth < bestDepth) { bestDepth = depth; best = f; }
        }
        return best;
    }

    private void BottomEraseInput(InputState input)
    {
        var fade = BottomFade();
        if (_botCells is null || fade is null || _botHold) return;
        bool left = input.LeftHeld, right = input.RightHeld;
        if ((left || right) && input.MouseInCanvas)
        {
            var p = input.MouseCanvas;
            if (_botLast is null)
            {
                _botFace = FaceAt(p);
                if (_botFace is null) return;
                _botUndo.Add((float[])_botCells.Clone());
                if (_botUndo.Count > 40) _botUndo.RemoveAt(0);
                _botStrokeStart = (float[])_botCells.Clone();
                _botStrokeTop = int.MaxValue;
                _botStrokeBottom = -1;
            }
            bool restore = _botRestore ^ right;
            var from = _botLast ?? p;
            float dist = Vector2.Distance(from, p);
            int steps = Math.Max(1, (int)MathF.Ceiling(dist / Math.Max(1f, _botSize * 0.3f)));
            for (int i = 1; i <= steps; i++) BottomStamp(fade, Vector2.Lerp(from, p, i / (float)steps), restore);
            _botLast = p;
            _botOverlayDirty = true;
        }
        else if (_botLast is not null) { _botLast = null; PushBottom(fade); }
    }

    /// <summary>Screen point to pattern pixel (x wraps every two cells), on the face the stroke started on.</summary>
    private (int x, int y)? BottomPixel(WallFade fade, Vector2 p)
    {
        var f = _botFace!;
        float sign = f.Up ? -1 : 1;
        float depth = sign * (p.Y - f.EdgeYAt(p.X));                       // full px below the edge
        float ux = p.X - f.ScreenLean * depth * sign;   // up the wall's slant, as the renderer does
        float u = ux / EdgeFade.PatternWidth;
        u -= MathF.Floor(u);
        float top = (fade.Start - EdgeFade.PatternLeadCells) * EdgeFade.CellPx;
        int y = (int)MathF.Floor((depth - top) / 2);
        if (y < 0 || y >= _botH) return null;
        return (Math.Clamp((int)(u * BottomRes), 0, BottomRes - 1), y);
    }

    private void BottomStamp(WallFade fade, Vector2 c, bool restore)
    {
        var a = _botCells!;
        var start = _botStrokeStart!;
        float r = _botSize, core = r * (1 - _botSoftness);
        for (float dy = -r; dy <= r; dy += 1f)
            for (float dx = -r; dx <= r; dx += 1f)
            {
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > r) continue;
                float t = d <= core ? 1f : 1f - (d - core) / Math.Max(0.001f, r - core);
                t = t * t * (3 - 2 * t);
                if (BottomPixel(fade, c + new Vector2(dx, dy)) is not { } px) continue;
                int k = px.y * BottomRes + px.x;
                _botStrokeTop = Math.Min(_botStrokeTop, px.y);
                _botStrokeBottom = Math.Max(_botStrokeBottom, px.y);
                // One stroke takes away (or puts back) at most 'intensity': go over it again for more.
                float amount = _botIntensity * t;
                a[k] = restore ? Math.Max(a[k], Math.Min(1f, start[k] + amount)) : Math.Min(a[k], Math.Max(0f, start[k] - amount));
            }
    }

    /// <summary>Mid-stroke: the stroke's change on every repeat of every face (red = erased, green = back); the pattern band's lines.</summary>
    private void DrawBottomOverlay(SpriteBatch batch)
    {
        var fade = BottomFade();
        if (!BottomErasing || fade is null) return;
        bool up = _wall!.Kind == MaterialKind.WallUp;
        float sign = up ? -1 : 1;
        float top = (fade.Start - EdgeFade.PatternLeadCells) * EdgeFade.CellPx, bottom = top + _botH * 2;
        // Only faces that reach down that far: short ones (a step at the back) are hidden there behind the walkway.
        float Reach(WallPiece f) => f.Cells.Max(c => { var cc = IsoGrid.CellCenter(c); return sign * (cc.Y + sign * IsoGrid.HalfH - f.EdgeYAt(cc.X)); });
        float needed = _botLast is not null && _botStrokeBottom >= 0 ? top + _botStrokeBottom * 2 : fade.Start * EdgeFade.CellPx;
        var faces = _botPieces.Where(f => f.Kind == WallPieceKind.Face && f.Up == up && f.Cells.Count > 0 && Reach(f) > needed).ToList();
        System.Numerics.Vector2 At(WallPiece f, float ux, float depth)
        {
            float x = ux + f.ScreenLean * depth * sign;
            return new System.Numerics.Vector2(x, f.EdgeYAt(x) + sign * depth);
        }
        (float min, float max) Span(WallPiece f) => (f.SpanMinX, f.SpanMaxX);

        if (_botLast is not null && _botStrokeStart is not null)
        {
            if (_botTex is null || _botTex.Height != _botH) { _botTex?.Dispose(); _botTex = new Texture2D(Services.Graphics, BottomRes, _botH); _botOverlayDirty = true; }
            if (_botOverlayDirty)
            {
                _botPx = _botPx is { Length: var len } && len == _botCells!.Length ? _botPx : new Color[_botCells!.Length];
                for (int k = 0; k < _botPx.Length; k++)
                {
                    float delta = _botCells[k] - _botStrokeStart[k];
                    _botPx[k] = delta < 0 ? new Color(255, 70, 50) * (-delta * 0.75f) : delta > 0 ? new Color(90, 255, 120) * (delta * 0.6f) : Color.Transparent;
                }
                _botTex.SetData(_botPx);
                _botOverlayDirty = false;
            }
            foreach (var f in faces)
            {
                var (min, max) = Span(f);
                for (float x0 = MathF.Floor(min / EdgeFade.PatternWidth) * EdgeFade.PatternWidth; x0 < max; x0 += EdgeFade.PatternWidth)
                {
                    // This repeat, cut to the face's own span (the texture's matching part).
                    float a0 = Math.Max(x0, min), a1 = Math.Min(x0 + EdgeFade.PatternWidth, max);
                    if (a1 <= a0) continue;
                    float u0 = (a0 - x0) / EdgeFade.PatternWidth, u1 = (a1 - x0) / EdgeFade.PatternWidth;
                    var face = f;
                    Services.TileVisuals.DrawMesh(_botTex, (u, v) => At(face, a0 + u * (a1 - a0), top + v * (bottom - top)), "#ffffff", false, false, texU0: u0, texU1: u1);
                }
            }
        }

        // Guides: where the pattern starts and ends, and the two-cell repeats.
        var d = Services.Draw;
        float px = 1f / CanvasScale();
        var col = new Color(255, 200, 80) * 0.55f;
        batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
        if (_botLast is null)
            foreach (var f in faces)
            {
                var (min, max) = Span(f);
                d.Line(batch, V(At(f, min, top)), V(At(f, max, top)), col, 1.5f * px);
                d.Line(batch, V(At(f, min, bottom)), V(At(f, max, bottom)), col, 1.5f * px);
                for (float x0 = MathF.Ceiling(min / EdgeFade.PatternWidth) * EdgeFade.PatternWidth; x0 < max; x0 += EdgeFade.PatternWidth)
                    d.Line(batch, V(At(f, x0, top)), V(At(f, x0, bottom)), col * 0.6f, 1.5f * px);
            }
        if (Services.Input.MouseInCanvas)
        {
            var m = Services.Input.MouseCanvas;
            var bc = _botRestore ? new Color(120, 255, 140) : new Color(255, 110, 90);
            const int n = 28;
            for (int i = 0; i < n; i++)
            {
                float t0 = i * MathF.Tau / n, t1 = (i + 1) * MathF.Tau / n;
                d.Line(batch, m + new Vector2(MathF.Cos(t0), MathF.Sin(t0)) * _botSize, m + new Vector2(MathF.Cos(t1), MathF.Sin(t1)) * _botSize, bc, 1.2f * px);
            }
        }
        batch.End();
        static Vector2 V(System.Numerics.Vector2 p) => new(p.X, p.Y);
    }
}
