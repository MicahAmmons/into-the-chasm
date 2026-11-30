using Chasm.Core.Grid;
using Chasm.Core.Serialization;
using Chasm.Core.World;
using Chasm.Game.Input;
using Chasm.Game.World;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// The edge builder: make an edge prefab by painting it with brushes, straight onto the tile.
/// Step by step - for where the ground meets walls going down, then up: the run (two cells wide,
/// repeated along every edge; strokes wrap at its sides), the end (where an edge stops; drawn for one
/// stopping on its right, the other side mirrored), the outer corner (a point) and the inner corner
/// (a notch). Every repeat on the preview updates as you paint (the pictures are small textures
/// drawn over the preview, so nothing heavy is redrawn). You see it in a preview colour; the saved
/// pictures are monotone (grey + transparency) so every floor can colour it its own way.
/// </summary>
public sealed partial class MapEditorScene
{
    private enum EdgeStep { Look, DownRun, DownEnd, DownOuter, DownInner, UpRun, UpEnd, UpOuter, UpInner, Review }

    private static readonly (EdgeStep step, string title, string help)[] EdgeSteps =
    {
        (EdgeStep.Look, "Look", "Name it, and pick the colour to see it in while you paint (the saved pictures stay monotone: each floor picks its own colour)."),
        (EdgeStep.DownRun, "Down: along the edge", "Where the ground meets a wall going down. Two cells wide, repeated along every lower edge; a stroke off one side carries on at the other. The yellow line is the edge: above it is ground, below it the wall."),
        (EdgeStep.DownEnd, "Down: end", "Where a lower edge stops (the walkway's side tips, a step...). Painted on an end where the edge stops on its right; ends the other way get the mirror image."),
        (EdgeStep.DownOuter, "Down: outer corner", "Where two lower edges meet in a point (the walkway's front corners)."),
        (EdgeStep.DownInner, "Down: inner corner", "Where two lower edges meet in a notch."),
        (EdgeStep.UpRun, "Up: along the edge", "Where the ground meets a wall going up (the walkway's upper edges). Two cells wide, repeated; strokes wrap."),
        (EdgeStep.UpEnd, "Up: end", "Where an upper edge stops. Painted for one stopping on its right; the other way is mirrored."),
        (EdgeStep.UpOuter, "Up: outer corner", "Where two upper edges meet in a point (the walkway's back corners)."),
        (EdgeStep.UpInner, "Up: inner corner", "Where two upper edges meet in a notch."),
        (EdgeStep.Review, "Review & save", "Everything together. Empty parts simply aren't drawn. Save to use it on floors."),
    };

    private static (bool up, EdgePart part)? PartOf(EdgeStep s) => s switch
    {
        EdgeStep.DownRun => (false, EdgePart.Run), EdgeStep.DownEnd => (false, EdgePart.End),
        EdgeStep.DownOuter => (false, EdgePart.OuterCorner), EdgeStep.DownInner => (false, EdgePart.InnerCorner),
        EdgeStep.UpRun => (true, EdgePart.Run), EdgeStep.UpEnd => (true, EdgePart.End),
        EdgeStep.UpOuter => (true, EdgePart.OuterCorner), EdgeStep.UpInner => (true, EdgePart.InnerCorner),
        _ => null,
    };

    private const int EdgeRunW = 128, EdgeRunH = 64, EdgePieceW = 128, EdgePieceH = 96;

    private EdgePrefabDef? _edge;
    private bool _edgeIsNew;
    private EdgeStep _edgeStep;
    private readonly Dictionary<(bool up, EdgePart part), MonoCanvas> _edgeCanvas = new();
    private readonly Dictionary<(bool up, EdgePart part), Texture2D> _edgeTex = new();
    private readonly HashSet<(bool up, EdgePart part)> _edgeDirty = new();
    private readonly Dictionary<(bool up, EdgePart part), string> _edgeSavedKeys = new();
    private List<EdgeSpot> _edgeSpots = new();
    private bool _edgeShowOthers;

    // Brush
    private string _brushKey = "brushes/grass tuft.png";
    private readonly Dictionary<string, MonoCanvas> _brushCache = new();
    private float _ebSize = 0.45f, _ebTone = 1f, _ebOpacity = 1f, _ebSpacing = 0.35f, _ebScatter = 0.1f;
    private float _ebSizeJitter = 0.2f, _ebRotJitter = 8f, _ebToneJitter = 0.12f;
    private bool _ebErase;
    private Vector2? _ebLast;
    private float _ebCarry;
    private readonly List<((bool up, EdgePart part) part, MonoCanvas before)> _edgeUndo = new();
    private readonly Random _ebRng = new(7);

    private static string LiveKey((bool up, EdgePart part) p) => $"__edge/{(p.up ? "up" : "down")}_{p.part}";

    private void StartNewEdge()
    {
        OpenEdgeEditor(new EdgePrefabDef { Name = "", Category = "Edges" }, isNew: true);
    }

    private void OpenEdgeEditor(EdgePrefabDef e, bool isNew)
    {
        _edge = isNew ? e : ChasmJson.Clone(e);
        _edgeIsNew = isNew;
        ClearMapModes();
        _panel = Panel.EdgeEdit;
        _edgeUndo.Clear();
        _edgeCanvas.Clear();
        _edgeSavedKeys.Clear();
        foreach (var t in _edgeTex.Values) t.Dispose();
        _edgeTex.Clear();
        // Each picture into a canvas to paint on; the prefab draws the live canvases while editing.
        foreach (bool up in new[] { false, true })
            foreach (var part in Enum.GetValues<EdgePart>())
            {
                var pic = _edge.Side(up).Get(part);
                _edgeSavedKeys[(up, part)] = pic.Texture;
                var canvas = LoadMono(pic.Texture) ?? (part == EdgePart.Run ? new MonoCanvas(EdgeRunW, EdgeRunH) : new MonoCanvas(EdgePieceW, EdgePieceH));
                _edgeCanvas[(up, part)] = canvas;
                pic.Texture = LiveKey((up, part));
                _edgeDirty.Add((up, part));
            }
        var live = _edgeTex;
        Services.TileVisuals.EdgeTextureOverride = key =>
        {
            foreach (var (k, tex) in live) if (LiveKey(k) == key) return tex;
            return null;
        };
        _edgeStep = EdgeSteps.Select(x => x.step).FirstOrDefault(st => !_edge.Approved.Contains(st.ToString()), EdgeStep.Review);
        BuildEdgePreview();
    }

    /// <summary>A texture as a monotone canvas (textures are premultiplied: grey = colour / coverage).</summary>
    private MonoCanvas? LoadMono(string key)
    {
        if (string.IsNullOrEmpty(key) || !Services.Textures.Exists(key)) return null;
        var tex = Services.Textures.Get(key);
        var px = new Color[tex.Width * tex.Height];
        tex.GetData(px);
        var c = new MonoCanvas(tex.Width, tex.Height);
        for (int i = 0; i < px.Length; i++)
        {
            float a = px[i].A / 255f;
            c.A[i] = a;
            c.V[i] = a > 0.004f ? Math.Clamp((px[i].R + px[i].G + px[i].B) / (3f * 255f) / a, 0, 1) : 0;
        }
        return c;
    }

    private MonoCanvas? Brush(string key)
    {
        if (_brushCache.TryGetValue(key, out var hit)) return hit;
        var c = LoadMono(key);
        if (c is not null) _brushCache[key] = c;
        return c;
    }

    /// <summary>The preview: the tile being edited (or a test shape with every kind of corner), this edge drawn over it live.</summary>
    private void BuildEdgePreview()
    {
        TileDef t;
        if (_previewOnTile && _tile is not null)
        {
            t = ChasmJson.Clone(_tile);
            t.Id = "__edge_builder_tile";
        }
        else
        {
            t = new TileDef { Id = "__edge_builder", Name = "Edge builder" };
            foreach (var c in IsoGrid.AllCells) t.SetWalkable(c, false);
            // A plus-shaped walkway: points, notches and side tips, on both the lower and upper edges.
            foreach (var c in IsoGrid.AllCells)
                if (Math.Abs(c.Q - 14) + Math.Abs(c.R) <= 3 || (Math.Abs(c.Q - 14) <= 1 && Math.Abs(c.R) <= 4) || (Math.Abs(c.R) <= 1 && Math.Abs(c.Q - 14) <= 4))
                    t.SetWalkable(c, true);
            t.CommitWalkable();
        }
        t.InvalidateCaches();
        var f = _floor is null ? new FloorDef { Id = "__builder_floor" } : ChasmJson.Clone(_floor);
        f.Id = "__builder_floor";
        // This edge is drawn live over the preview; the floor's other edges only if asked.
        f.Edges = _edgeShowOthers ? f.Edges.Where(x => _edge is null || x.Prefab != _edge.Id).ToList() : new();
        _previewTile = t;
        _previewFloor = f;
        _edgeSpots = EdgeMap.Build(t);
        Services.TileVisuals.Invalidate(t);
    }

    /// <summary>Unsaved: new, painted since the last save, or its settings changed.</summary>
    private bool EdgeDirty => _edge is not null && (_edgeIsNew || _edgeUndo.Count > 0
        || !Services.Defs.TryGet<EdgePrefabDef>(_edge.Id, out var saved) || saved.Name != _edge.Name || saved.PreviewTint != _edge.PreviewTint
        || saved.Category != _edge.Category || saved.MirrorRightRuns != _edge.MirrorRightRuns
        || Enum.GetValues<EdgePart>().Any(p => saved.Down.Get(p).Anchor != _edge.Down.Get(p).Anchor || saved.Up.Get(p).Anchor != _edge.Up.Get(p).Anchor));

    private void EdgeEditPanel()
    {
        if (_edge is not { } e) { _panel = Panel.Edges; return; }
        int idx = Array.FindIndex(EdgeSteps, x => x.step == _edgeStep);
        var (step, title, help) = EdgeSteps[idx];
        Ui.Colored(_edgeIsNew ? Ui.Warn : Ui.Muted, _edgeIsNew ? "New edge (not saved yet)" : $"content/defs/edgeprefabs/{e.Id}.json");
        int done = EdgeSteps.Count(x => e.Approved.Contains(x.step.ToString()));
        ImGui.ProgressBar(done / (float)EdgeSteps.Length, new Num.Vector2(-1, 6), "");
        ImGui.BeginChild("esteps", new Num.Vector2(0, (EdgeSteps.Length + 1) / 2 * ImGui.GetTextLineHeightWithSpacing() + 18), ImGuiChildFlags.Borders);
        for (int i = 0; i < EdgeSteps.Length; i++)
        {
            var s = EdgeSteps[i];
            bool ok = e.Approved.Contains(s.step.ToString());
            if (i % 2 == 1) ImGui.SameLine(ImGui.GetContentRegionAvail().X / 2 + 8);
            ImGui.PushStyleColor(ImGuiCol.Text, ok ? Ui.Good : s.step == step ? Ui.Accent : Ui.Muted);
            if (ImGui.Selectable($"{(ok ? "v" : " ")} {i + 1}. {s.title}##est{i}", s.step == step, ImGuiSelectableFlags.None, new Num.Vector2(ImGui.GetContentRegionAvail().X / (i % 2 == 0 ? 2 : 1) - 8, 0)))
                _edgeStep = s.step;
            ImGui.PopStyleColor();
        }
        ImGui.EndChild();
        Ui.Title($"{idx + 1}. {title}");
        Ui.Hint(help);
        if (ImGui.Checkbox("Preview on this tile", ref _previewOnTile)) BuildEdgePreview();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: on the tile you're editing. Off: a test shape with every kind of point, notch and tip.");
        ImGui.SameLine();
        if (ImGui.Checkbox("Floor's other edges", ref _edgeShowOthers)) BuildEdgePreview();
        if (PartOf(step) is { } pt && !_edgeSpots.Any(s => s.Up == pt.up && s.Part == pt.part))
            Ui.Colored(Ui.Warn, "None of these on this tile: untick 'Preview on this tile' to paint on the test shape.");

        ImGui.BeginChild("estepbody", new Num.Vector2(0, -78));
        if (step == EdgeStep.Look) EdgeLookStep(e);
        else if (PartOf(step) is { } part) EdgePaintStep(e, part);
        else EdgeReviewStep(e);
        ImGui.EndChild();

        bool approved = e.Approved.Contains(step.ToString());
        ImGui.BeginDisabled(idx == 0);
        if (ImGui.Button("< Back", new Num.Vector2(80, 0))) _edgeStep = EdgeSteps[idx - 1].step;
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (step != EdgeStep.Review && Ui.AccentButton(approved ? "Approved - next >" : "Approve & next >", new Num.Vector2(170, 0)))
        {
            if (!approved) e.Approved.Add(step.ToString());
            _edgeStep = EdgeSteps[idx + 1].step;
        }
        ImGui.Spacing();
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(e.Name));
        if (Ui.AccentButton(EdgeDirty ? "Save edge *" : "Save edge", new Num.Vector2(130, 0))) SaveEdge();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(string.IsNullOrWhiteSpace(e.Name) ? "Give it a name first (step 1)." : "Saves the pictures (monotone) and the edge; a new one is added to this floor.");
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Close")) CloseEdgeEditor();
    }

    private void EdgeLookStep(EdgePrefabDef e)
    {
        const float label = 120;
        ImGui.TextUnformatted("Name"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        string name = e.Name;
        if (ImGui.InputTextWithHint("##ename", "e.g. Grassy fringe", ref name, 80)) e.Name = name;
        ImGui.TextUnformatted("Category"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        string cat = e.Category;
        if (ImGui.InputTextWithHint("##ecat", "e.g. Grass", ref cat, 60)) e.Category = cat;
        ImGui.TextUnformatted("Preview colour"); ImGui.SameLine(label);
        var col = HexToColor(e.PreviewTint);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - Ui.PickWidth);
        if (Ui.ColorEdit3("##eptint", ref col, ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.DisplayHex)) e.PreviewTint = ColorToHex(col);
        Ui.Hint("Only for seeing it while you paint, and the starting colour when it's added to a floor. The pictures are saved in grey.");
        bool mirror = e.MirrorRightRuns;
        if (ImGui.Checkbox("Mirror the run on edges facing right", ref mirror)) e.MirrorRightRuns = mirror;
        Ui.Hint("On: the run is painted for edges facing left; edges facing right show it mirrored, so light and lean match on both sides.");
        if (_edgeIsNew && Services.Defs.All<EdgePrefabDef>().Any())
        {
            Ui.Section("Start from a saved edge");
            foreach (var other in Services.Defs.All<EdgePrefabDef>().OrderBy(x => x.DisplayName))
                if (ImGui.Button(other.DisplayName + "##from" + other.Id)) CopyEdgePictures(other);
            Ui.Hint("Copies its pictures in to change (the saved one isn't touched).");
        }
    }

    private void CopyEdgePictures(EdgePrefabDef from)
    {
        foreach (bool up in new[] { false, true })
            foreach (var part in Enum.GetValues<EdgePart>())
            {
                var src = from.Side(up).Get(part);
                if (LoadMono(src.Texture) is not { } c) continue;
                _edgeUndo.Add(((up, part), _edgeCanvas[(up, part)].Clone()));
                _edgeCanvas[(up, part)] = c;
                _edge!.Side(up).Get(part).Anchor = src.Anchor;
                _edgeDirty.Add((up, part));
            }
        if (string.IsNullOrWhiteSpace(_edge!.Name)) _edge.Name = from.Name + " 2";
        _edge.PreviewTint = from.PreviewTint;
        _edge.MirrorRightRuns = from.MirrorRightRuns;
        Status($"Copied the pictures of '{from.DisplayName}'.");
    }

    private void EdgePaintStep(EdgePrefabDef e, (bool up, EdgePart part) part)
    {
        const float label = 120;
        var canvas = _edgeCanvas[part];
        var pic = e.Side(part.up).Get(part.part);
        Ui.Section("Brush");
        // The brush tips (content/art/brushes), shown in the preview colour.
        var keys = Services.Textures.AllKeys().Where(k => k.StartsWith("brushes/", StringComparison.OrdinalIgnoreCase)).ToList();
        float cell = 50;
        int perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + 4) / (cell + ImGui.GetStyle().FramePadding.X * 2 + 4)));
        var tint = new Num.Vector4(HexToColor(e.PreviewTint), 1);
        for (int i = 0; i < keys.Count; i++)
        {
            if (i % perRow != 0) ImGui.SameLine(0, 4);
            bool sel = string.Equals(keys[i], _brushKey, StringComparison.OrdinalIgnoreCase);
            ImGui.PushStyleColor(ImGuiCol.Button, sel ? Ui.AccentDark : new Num.Vector4(0.12f, 0.13f, 0.17f, 1));
            var tex = Services.Textures.Get(keys[i]);
            float s = cell / Math.Max(tex.Width, tex.Height);
            if (ImGui.ImageButton("b" + i, ImGuiExtension.Instance!.Renderer.BindTexture(tex), new Num.Vector2(tex.Width * s, tex.Height * s), Num.Vector2.Zero, Num.Vector2.One, Num.Vector4.Zero, tint))
                _brushKey = keys[i];
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Path.GetFileNameWithoutExtension(keys[i]));
        }
        ImGui.TextUnformatted("Mode"); ImGui.SameLine(label);
        if (Ui.ToggleButton("Paint", !_ebErase, new Num.Vector2(0, 0), "Left mouse paints with the brush.")) _ebErase = false;
        ImGui.SameLine(0, 4);
        if (Ui.ToggleButton("Erase", _ebErase, new Num.Vector2(0, 0), "Left mouse rubs out with the brush's shape.")) _ebErase = true;
        ImGui.SameLine(0, 10);
        Ui.Colored(Ui.Muted, "right mouse: the other");
        SliderRow("Size", label, () => _ebSize, v => _ebSize = v, 0.08f, 1.5f, "%.2fx", log: true);
        SliderRow("Tone", label, () => _ebTone, v => _ebTone = v, 0.2f, 1.3f, "%.2f");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Darker (shade at the back) or lighter (highlights) than the brush as drawn.");
        SliderRow("Opacity", label, () => _ebOpacity, v => _ebOpacity = v, 0.05f, 1f, "%.2f");
        SliderRow("Spacing", label, () => _ebSpacing, v => _ebSpacing = v, 0.05f, 2f, "%.2f");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far apart the dabs are along a stroke (in brush widths).");
        if (ImGui.CollapsingHeader("Variety"))
        {
            SliderRow("Scatter", label, () => _ebScatter, v => _ebScatter = v, 0f, 1f, "%.2f");
            SliderRow("Size jitter", label, () => _ebSizeJitter, v => _ebSizeJitter = v, 0f, 0.8f, "%.2f");
            SliderRow("Turn jitter", label, () => _ebRotJitter, v => _ebRotJitter = v, 0f, 60f, "%.0f deg");
            SliderRow("Tone jitter", label, () => _ebToneJitter, v => _ebToneJitter = v, 0f, 0.5f, "%.2f");
        }
        Ui.Section("This picture");
        if (SliderRow("Edge line", label, () => pic.Anchor, v => pic.Anchor = v, 0f, 1f, "%.2f")) { }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where the walkway's edge sits in the picture (0 = top, 1 = bottom): above it lies on the ground, below it over the wall.");
        ImGui.BeginDisabled(!_edgeUndo.Any(u => u.part == part));
        if (ImGui.Button("Undo stroke"))
        {
            var last = _edgeUndo.Last(u => u.part == part);
            _edgeUndo.Remove(last);
            _edgeCanvas[part] = last.before;
            _edgeDirty.Add(part);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            _edgeUndo.Add((part, canvas.Clone()));
            canvas.Clear();
            _edgeDirty.Add(part);
        }
        ImGui.SameLine();
        if (ImGui.BeginCombo("##copyfrom", "Copy from...", ImGuiComboFlags.NoArrowButton | ImGuiComboFlags.WidthFitPreview))
        {
            foreach (var (st, t, _) in EdgeSteps)
                if (PartOf(st) is { } other && other != part && ImGui.Selectable(t))
                {
                    _edgeUndo.Add((part, canvas.Clone()));
                    var src = _edgeCanvas[other];
                    // Same size: a straight copy; otherwise stretched to fit.
                    if (src.Width == canvas.Width && src.Height == canvas.Height) canvas.CopyFrom(src);
                    else
                    {
                        canvas.Clear();
                        canvas.Stamp(src, canvas.Width / 2f, canvas.Height / 2f, Math.Min(canvas.Width / (float)src.Width, canvas.Height / (float)src.Height), 0, 1, 1, false, false);
                    }
                    _edgeDirty.Add(part);
                }
            ImGui.EndCombo();
        }
        Ui.Hint(part.part == EdgePart.Run
            ? "Paint on any edge of this kind on the map: every repeat shows it. Strokes off one side of the two cells carry on at the other."
            : "Paint on any of the outlined spots on the map: they all show it.");
    }

    private void EdgeReviewStep(EdgePrefabDef e)
    {
        foreach (var (step, title, _) in EdgeSteps.Where(x => x.step != EdgeStep.Review))
        {
            bool ok = e.Approved.Contains(step.ToString());
            string empty = PartOf(step) is { } p && _edgeCanvas[p].A.All(a => a < 0.01f) ? "  (empty: not drawn)" : "";
            Ui.Colored(ok ? Ui.Good : Ui.Warn, $"{(ok ? "Approved" : "Not approved yet")}:  {title}{empty}");
        }
    }

    // ---- painting on the map

    private (EdgeSpot spot, float x, float y)? EdgeCanvasPoint(Vector2 p, (bool up, EdgePart part) part)
    {
        var canvas = _edgeCanvas[part];
        float anchor = _edge!.Side(part.up).Get(part.part).Anchor;
        (EdgeSpot, float, float)? best = null;
        float bestD = float.MaxValue;
        foreach (var s in _edgeSpots)
        {
            if (s.Up != part.up || s.Part != part.part) continue;
            if (part.part == EdgePart.Run)
            {
                if (p.X < s.A.X - 2 || p.X > s.B.X + 2) continue;
                float slope = (s.B.Y - s.A.Y) / Math.Max(0.001f, s.B.X - s.A.X);
                float dy = p.Y - (s.A.Y + slope * (p.X - s.A.X));
                if (MathF.Abs(dy) > canvas.Height || MathF.Abs(dy) >= bestD) continue;
                float u = p.X / canvas.Width - MathF.Floor(p.X / canvas.Width);
                if (s.Mirror && _edge.MirrorRightRuns) u = 1 - u;
                bestD = MathF.Abs(dy);
                best = (s, u * canvas.Width, dy + anchor * canvas.Height);
            }
            else
            {
                float d = Vector2.Distance(p, new Vector2(s.A.X, s.A.Y));
                if (d > canvas.Width || d >= bestD) continue;
                bestD = d;
                best = (s, canvas.Width / 2f + (p.X - s.A.X) * (s.Mirror ? -1 : 1), anchor * canvas.Height + (p.Y - s.A.Y));
            }
        }
        return best;
    }

    private bool UpdateEdgeBuilderInput(InputState input)
    {
        if (!(_panel == Panel.EdgeEdit && _edge is not null && _previewTile is not null)) return false;
        if (input.KeyPressed(Microsoft.Xna.Framework.Input.Keys.H) && !input.KeyboardCapturedByUi) _previewHelpers = !_previewHelpers;
        if (PartOf(_edgeStep) is not { } part || Brush(_brushKey) is not { } brush) return true;
        bool left = input.LeftHeld, right = input.RightHeld;
        if ((left || right) && input.MouseInCanvas)
        {
            var p = input.MouseCanvas;
            if (_ebLast is null)
            {
                if (EdgeCanvasPoint(p, part) is null) return true;   // strokes start on an edge of this kind
                _edgeUndo.Add((part, _edgeCanvas[part].Clone()));
                if (_edgeUndo.Count > 60) _edgeUndo.RemoveAt(0);
                _ebCarry = float.MaxValue;   // dab right away
            }
            bool erase = _ebErase ^ right;
            var from = _ebLast ?? p;
            float step = Math.Max(1f, _ebSpacing * brush.Width * _ebSize);
            float dist = Vector2.Distance(from, p);
            // Dabs every 'spacing' along the stroke (carrying the remainder between frames).
            if (_ebCarry == float.MaxValue) { EdgeDab(part, brush, p, erase); _ebCarry = 0; }
            else
            {
                float t = step - _ebCarry;
                while (t <= dist) { EdgeDab(part, brush, Vector2.Lerp(from, p, t / Math.Max(0.001f, dist)), erase); t += step; }
                _ebCarry = dist - (t - step);
            }
            _ebLast = p;
        }
        else _ebLast = null;
        return true;
    }

    private float J(float amount) => ((float)_ebRng.NextDouble() * 2 - 1) * amount;

    private void EdgeDab((bool up, EdgePart part) part, MonoCanvas brush, Vector2 at, bool erase)
    {
        float reach = brush.Width * _ebSize * _ebScatter;
        var p = at + new Vector2(J(reach), J(reach) * 0.5f);
        if (EdgeCanvasPoint(p, part) is not { } hit) return;
        float size = _ebSize * (1 + J(_ebSizeJitter));
        float rot = J(_ebRotJitter) * MathF.PI / 180f;
        float tone = _ebTone * (1 + J(_ebToneJitter));
        _edgeCanvas[part].Stamp(brush, hit.x, hit.y, size, rot, tone, _ebOpacity, erase, wrapX: part.part == EdgePart.Run);
        _edgeDirty.Add(part);
    }

    /// <summary>Canvases that changed, into their textures (small: cheap to do every frame).</summary>
    private void UploadEdgeTextures()
    {
        foreach (var k in _edgeDirty)
        {
            var c = _edgeCanvas[k];
            if (!_edgeTex.TryGetValue(k, out var tex) || tex.Width != c.Width || tex.Height != c.Height)
            {
                tex?.Dispose();
                _edgeTex[k] = tex = new Texture2D(Services.Graphics, c.Width, c.Height);
            }
            // Premultiplied, like every other texture.
            var px = new Color[c.A.Length];
            for (int i = 0; i < px.Length; i++)
            {
                float a = c.A[i], g = c.V[i] * a;
                px[i] = new Color(g, g, g, a);
            }
            tex.SetData(px);
        }
        _edgeDirty.Clear();
    }

    /// <summary>The edge builder's preview: the tile, then this edge drawn live over it, then guides.</summary>
    private void DrawEdgePreview(SpriteBatch batch)
    {
        TileRenderer.QueueLayers(_queue, Services, _previewTile!, _previewFloor, includeProps: false);
        _queue.Flush(batch);
        UploadEdgeTextures();
        var e = _edge!;
        Services.TileVisuals.DrawEdgeSpots(_edgeSpots, e, new FloorEdge { Prefab = e.Id, Tint = e.PreviewTint });

        var d = Services.Draw;
        float px = 1f / CanvasScale();
        batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
        if (_previewHelpers)
            foreach (var c in IsoGrid.AllCells) d.DiamondOutline(batch, IsoGrid.CellCenter(c), IsoGrid.CellWidth, IsoGrid.CellHeight, EditorPrefs.ToColor(_prefs.GridColor));
        if (PartOf(_edgeStep) is { } part)
        {
            var canvas = _edgeCanvas[part];
            float anchor = e.Side(part.up).Get(part.part).Anchor;
            var guide = new Color(255, 220, 90);
            foreach (var s in _edgeSpots.Where(s => s.Up == part.up && s.Part == part.part))
            {
                if (part.part == EdgePart.Run)
                {
                    // The edge line, and the picture's top and bottom.
                    var a = new Vector2(s.A.X, s.A.Y); var b = new Vector2(s.B.X, s.B.Y);
                    d.Line(batch, a, b, guide, 2f * px);
                    var top = new Vector2(0, -anchor * canvas.Height); var bottom = new Vector2(0, (1 - anchor) * canvas.Height);
                    d.Line(batch, a + top, b + top, guide * 0.3f, 1.5f * px);
                    d.Line(batch, a + bottom, b + bottom, guide * 0.3f, 1.5f * px);
                }
                else
                {
                    var c = new Vector2(s.A.X, s.A.Y);
                    var tl = c + new Vector2(-canvas.Width / 2f, -anchor * canvas.Height);
                    var br = tl + new Vector2(canvas.Width, canvas.Height);
                    d.Line(batch, tl, new Vector2(br.X, tl.Y), guide * 0.5f, 1.5f * px);
                    d.Line(batch, new Vector2(br.X, tl.Y), br, guide * 0.5f, 1.5f * px);
                    d.Line(batch, br, new Vector2(tl.X, br.Y), guide * 0.5f, 1.5f * px);
                    d.Line(batch, new Vector2(tl.X, br.Y), tl, guide * 0.5f, 1.5f * px);
                    d.Line(batch, c - new Vector2(6, 0), c + new Vector2(6, 0), guide, 2f * px);
                    if (s.Part == EdgePart.End) d.TextShadowed(batch, s.Mirror ? "mirror" : "as painted", tl + new Vector2(4, 2), guide, 12 * px);
                }
            }
            // The brush, at its size.
            if (Services.Input.MouseInCanvas && Brush(_brushKey) is { } brush)
            {
                var m = Services.Input.MouseCanvas;
                float r = brush.Width * _ebSize / 2;
                var bc = _ebErase ? new Color(255, 110, 90) : new Color(160, 255, 170);
                const int n = 28;
                for (int i = 0; i < n; i++)
                {
                    float t0 = i * MathF.Tau / n, t1 = (i + 1) * MathF.Tau / n;
                    d.Line(batch, m + new Vector2(MathF.Cos(t0), MathF.Sin(t0)) * r, m + new Vector2(MathF.Cos(t1), MathF.Sin(t1)) * r, bc * 0.8f, 1.2f * px);
                }
            }
        }
        batch.End();
    }

    private void SaveEdge()
    {
        var e = _edge!;
        if (string.IsNullOrWhiteSpace(e.Id)) e.Id = Services.Defs.SuggestId(typeof(EdgePrefabDef), e.Name);
        string dir = Path.Combine(Services.Paths.Art, "edges", e.Id);
        Directory.CreateDirectory(dir);
        var saved = ChasmJson.Clone(e);
        foreach (var (k, canvas) in _edgeCanvas)
        {
            var pic = saved.Side(k.up).Get(k.part);
            string file = $"{(k.up ? "up" : "down")}_{k.part.ToString().ToLowerInvariant()}.png";
            string path = Path.Combine(dir, file);
            if (canvas.A.All(a => a < 0.004f))
            {
                // Empty: not drawn (and no stale picture left behind).
                pic.Texture = "";
                if (File.Exists(path)) File.Delete(path);
                continue;
            }
            Art.PngWriter.Write(path, canvas.Width, canvas.Height, canvas.ToRgba(), alpha: true);
            pic.Texture = $"edges/{e.Id}/{file}";
            _edgeSavedKeys[k] = pic.Texture;
        }
        Services.Defs.Save(saved);
        if (_edgeIsNew && _floor is not null && _floor.Edges.All(x => x.Prefab != e.Id))
        {
            _floor.Edges.Add(new FloorEdge { Prefab = e.Id, Tint = e.PreviewTint });
            Edited();
        }
        _edgeIsNew = false;
        _edgeUndo.Clear();
        Services.TileVisuals.InvalidateAll();
        Status($"Saved edge '{e.DisplayName}' (monotone pictures in content/art/edges/{e.Id}/).{(_floor is not null ? " Save the tile (Ctrl+S) to keep it on the floor." : "")}");
    }

    private void CloseEdgeEditor()
    {
        _edge = null;
        _previewTile = null;
        Services.TileVisuals.EdgeTextureOverride = null;
        foreach (var t in _edgeTex.Values) t.Dispose();
        _edgeTex.Clear();
        _edgeCanvas.Clear();
        _edgeUndo.Clear();
        Services.TileVisuals.InvalidateAll();
        _panel = Panel.Edges;
    }
}
