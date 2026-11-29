using Chasm.Core.Serialization;
using Chasm.Tools.ImGuiHost;
using Chasm.Core.Grid;
using Chasm.Core.World;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// Wall builder, step 6 (wall ends): draw them, or skip and keep the straight cut. End 1 is always
/// the plain straight edge (the default everywhere). Each drawn end is saved as a prefab named
/// &lt;floor number&gt;_&lt;cell depth&gt; (e.g. 1_5), so later floors can reuse it, and as one PNG per cell
/// in content/art/stencils/end caps/&lt;name&gt;/. Drawing happens on the tile being edited when it has
/// ends of this wall (every end shows the drawing; right-hand ones first, else left-hand), otherwise
/// on a test block. One drawing serves every end: ends on the other side get its mirror image.
/// </summary>
public sealed partial class MapEditorScene
{
    /// <summary>The end being drawn (already in the wall's list while it's edited).</summary>
    private EndCapVariant? _capDraft;
    /// <summary>Redrawing an existing end: how it was, to put back on Cancel. Null = a new end.</summary>
    private EndCapVariant? _capDraftBefore;
    private bool _openReuseCap;

    private bool EndCapStep(WallDef w)
    {
        bool changed = false;
        var list = w.EndCapVariants;
        if (list.Count == 0 || !list[0].IsStraight)
        {
            list.Insert(0, EndCapVariant.Straight());
            changed = true;
        }
        _variantTab = Math.Clamp(_variantTab, 0, list.Count - 1);
        ReuseCapPopup(w);

        if (list.Count == 1)
        {
            // Nothing drawn yet: draw one, or skip.
            Ui.Hint($"How does this wall look where it stops (next to a cell painted 'No wall here...')? Draw the end with the mouse, or skip and keep a straight cut. A drawn end is saved as a prefab ({NextEndName(w)}) that later floors can reuse.");
            if (Ui.AccentButton("Draw an end", new Num.Vector2(200, 44))) StartCapDraft(w, null);
            ImGui.SameLine();
            if (ImGui.Button("Skip: keep the straight cut", new Num.Vector2(220, 44)))
            {
                if (!w.Approved.Contains(WallStep.EndCaps.ToString())) w.Approved.Add(WallStep.EndCaps.ToString());
                int at = Array.FindIndex(WallSteps, x => x.step == WallStep.EndCaps);
                GoToStep(WallSteps[at + 1].step);
                Status("Wall ends: straight cut. You can come back and draw some any time.");
                return true;
            }
            if (Services.Defs.All<EndCapComboDef>().Any() && ImGui.Button("Reuse a saved end...")) _openReuseCap = true;
            return changed;
        }

        Ui.Hint("End 1, the straight cut, is used everywhere. Drawn ends can be swapped in on specific spots (Walls page > Swap corners & ends).");
        if (_capTempGap is not null)
            Ui.ColoredWrapped(Ui.Blue, "Your tile has no ends of this wall (a wall ends next to cells painted 'No wall here...'), so the preview opens a one-cell gap to show them. Only in the preview.");
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, 4);
            if (Ui.ToggleButton($"{i + 1}. {list[i].Name}##ct{i}", _variantTab == i, new Num.Vector2(0, 0), i == 0 ? "The default everywhere" : "Swap in on tiles"))
            { _variantTab = i; changed = true; }
            if (ImGui.GetContentRegionAvail().X < 120) ImGui.NewLine();
        }
        if (Ui.AccentButton("+ Draw another end")) StartCapDraft(w, null);
        ImGui.SameLine();
        if (Services.Defs.All<EndCapComboDef>().Any() && ImGui.Button("Reuse a saved end...")) _openReuseCap = true;
        if (ImGui.Checkbox("Compare side by side", ref _compareVariants)) changed = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: the ends in the preview show 1, 2, 3... left to right.\nOff: every end shows the one selected.");
        ImGui.Separator();

        if (_variantTab == 0)
        {
            Ui.Colored(Ui.Accent, "Straight cut");
            Ui.Hint("The wall is simply cut straight where it stops. Nothing to set.");
            return changed;
        }
        var v = list[_variantTab];
        var combo = string.IsNullOrEmpty(v.Combo) ? null : Services.Defs.TryGet<EndCapComboDef>(v.Combo, out var c) ? c : null;
        Ui.Colored(Ui.Accent, v.Name);
        Ui.Hint(combo is null ? "Drawn for this wall only." : $"Prefab '{combo.DisplayName}' ({combo.Rows.Count} cells). Redrawing it updates every wall that uses it.");
        if (Ui.AccentButton("Redraw this end")) StartCapDraft(w, v);
        ImGui.SameLine();
        if (ImGui.Button("Delete from this wall")) { list.RemoveAt(_variantTab); _variantTab = Math.Max(0, _variantTab - 1); changed = true; }
        Ui.Hint("The prefab stays saved for other walls. Spots that swapped to a removed end fall back to the nearest one.");
        return changed;
    }

    /// <summary>A new drawn end's prefab name: floor number _ cell depth (e.g. 1_5), then 1_5_2, 1_5_3...</summary>
    private string NextEndName(WallDef w, int? depth = null)
    {
        string root = $"{(_floor is null ? "sketch" : _floor.Number.ToString())}_{Math.Max(1, depth ?? w.Depth)}";
        bool Taken(string n) =>
            Services.Defs.All<EndCapComboDef>().Any(c => c.Id == n || c.DisplayName == n) || w.EndCapVariants.Any(v => v.Name == n)
            || Directory.Exists(Path.Combine(Services.Paths.Art, "stencils", "end caps", n));
        if (!Taken(root)) return root;
        for (int k = 2; ; k++) if (!Taken($"{root}_{k}")) return $"{root}_{k}";
    }

    /// <summary>Saved ends (prefabs), ones as deep as this wall first.</summary>
    private void ReuseCapPopup(WallDef w)
    {
        if (_openReuseCap) { ImGui.OpenPopup("Reuse a saved end"); _openReuseCap = false; }
        CenterNextWindow();
        if (!ImGui.BeginPopupModal("Reuse a saved end", ImGuiWindowFlags.AlwaysAutoResize)) return;
        var combos = Services.Defs.All<EndCapComboDef>().OrderByDescending(c => c.Rows.Count == w.Depth).ThenBy(c => c.DisplayName).ToList();
        Ui.Hint("Pick one. It stays linked: redraw it and every wall using it updates.");
        ImGui.BeginChild("combos", new Num.Vector2(420, Math.Min(280, combos.Count * 26 + 12)), ImGuiChildFlags.Borders);
        foreach (var c in combos)
            if (ImGui.Selectable($"{c.DisplayName}    ({c.Rows.Count} cells{(c.Rows.Count == w.Depth ? ", same depth" : "")})##{c.Id}"))
            {
                w.EndCapVariants.Add(new EndCapVariant { Name = c.DisplayName, Style = EndCapStyle.Stencil, Combo = c.Id });
                _variantTab = w.EndCapVariants.Count - 1;
                PreviewChanged();
                Status($"Added '{c.DisplayName}' to this wall's ends. Save the wall to keep it.");
                ImGui.CloseCurrentPopup();
            }
        ImGui.EndChild();
        if (ImGui.Button("Cancel", new Num.Vector2(100, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// <summary>Draws a new end (<paramref name="existing"/> null) or redraws one: straight into drawing on the end.</summary>
    private void StartCapDraft(WallDef w, EndCapVariant? existing)
    {
        if (w.EndCapVariants.Count == 0 || !w.EndCapVariants[0].IsStraight) w.EndCapVariants.Insert(0, EndCapVariant.Straight());
        if (existing is null)
        {
            _capDraft = new EndCapVariant { Name = "", Style = EndCapStyle.Stencil };
            w.EndCapVariants.Add(_capDraft);
            _capDraftBefore = null;
        }
        else
        {
            _capDraftBefore = ChasmJson.Clone(existing);
            // Draw on its cells as they are now (a linked prefab's cells are copied in to draw on).
            existing.Rows = existing.RowsFrom(id => Services.Defs.TryGet<EndCapComboDef>(id, out var c) ? c : null).Select(ChasmJson.Clone).ToList();
            existing.Style = EndCapStyle.Stencil;
            _capDraft = existing;
            // Draw against its own rows while editing (the prefab updates on save).
            _capDraftCombo = existing.Combo;
            existing.Combo = "";
        }
        _variantTab = w.EndCapVariants.IndexOf(_capDraft);
        _compareVariants = false;
        _capFocus = 0;
        _capFromLeft = false;      // right-hand ends first; if the tile only has left-hand ones, it switches
        _capSideChosen = false;
        BuildPreview();
        // A new end is as deep as the end it's drawn on (a step may show only one cell), and named for it.
        if (existing is null) _capDraft.Name = NextEndName(w, FocusedEnd()?.Slices);
        if (FocusedEnd()?.Frame is not null) StartCapDrawing(_capDraft);
    }

    /// <summary>The prefab an end being redrawn belongs to ("" = none yet).</summary>
    private string _capDraftCombo = "";

    /// <summary>The cell painted 'no wall' in the preview copy only, so a tile without ends still shows some.</summary>
    private CellCoord? _capTempGap;

    /// <summary>
    /// Paints one cell 'no wall' in the preview copy (never the real tile) where it splits a face of
    /// this wall in two: that gives an end where the wall stops on the right and one on the left.
    /// Tries the spots nearest the middle of the screen first.
    /// </summary>
    private void TryTemporaryGap()
    {
        var t = _previewTile!;
        bool up = _wall!.Kind == MaterialKind.WallUp;
        string side = up ? "up" : "down";
        bool Void(CellCoord c) => IsoGrid.InTile(c) && !t.IsWalkable(c);
        // Faces hang from a walkable cell into the empty cell beside it; the line of faces runs along 'step'.
        var lines = up
            ? new[] { (from: new CellCoord(1, 0), step: new CellCoord(0, 1)), (from: new CellCoord(0, 1), step: new CellCoord(1, 0)) }
            : new[] { (from: new CellCoord(0, -1), step: new CellCoord(1, 0)), (from: new CellCoord(-1, 0), step: new CellCoord(0, 1)) };
        var candidates = new List<CellCoord>();
        foreach (var c in IsoGrid.AllCells)
        {
            if (!Void(c) || t.WallPaint.Any(p => p.Side == side && p.Cells.Contains(c))) continue;
            foreach (var (from, step) in lines)
            {
                CellCoord W(int k) => new(c.Q + from.Q + k * step.Q, c.R + from.R + k * step.R);
                CellCoord G(int k) => new(c.Q + k * step.Q, c.R + k * step.R);
                // A face both sides of this cell: walkway above, empty below, one cell either way.
                if (t.IsWalkable(W(0)) && t.IsWalkable(W(-1)) && t.IsWalkable(W(1)) && Void(G(-1)) && Void(G(1))) { candidates.Add(c); break; }
            }
        }
        var centre = new Vector2(960, 540);
        // Best: a gap that gives an end on the side you're working from; else any end at all.
        CellCoord? fallback = null;
        foreach (var c in candidates.OrderBy(c => Vector2.Distance(IsoGrid.CellCenter(c), centre)).Take(40))
        {
            var paint = new TileWallPaint { Side = side, Wall = TileWallPaint.NoWall, Cells = { c } };
            t.WallPaint.Add(paint);
            t.InvalidateCaches();
            PreviewChanged();
            var ends = CapDraftEnds();
            if (ends.Any(e => e.EndOnRight != _capFromLeft)) { _capTempGap = c; return; }
            if (ends.Count > 0) fallback ??= c;
            t.WallPaint.Remove(paint);
        }
        if (fallback is { } f) { t.WallPaint.Add(new TileWallPaint { Side = side, Wall = TileWallPaint.NoWall, Cells = { f } }); _capTempGap = f; }
        t.InvalidateCaches();
        PreviewChanged();
    }

    /// <summary>Shaping wall ends from a left-hand end (the controls show it mirrored; it's stored for right-hand ends).</summary>
    private bool _capFromLeft;

    /// <summary>The side was picked by hand (so the preview may open a gap to show it), not just defaulted.</summary>
    private bool _capSideChosen;

    private void SetCapSide(bool fromLeft)
    {
        _capSideChosen = true;
        if (_capFromLeft == fromLeft) return;
        _capFromLeft = fromLeft;
        _capFocus = 0;
        if (_capDraft is null) return;
        // Look at an end on that side: reopen the preview (a temporary gap aims for that side too).
        if (CapDraftEnds().FirstOrDefault() is { } first && first.EndOnRight != fromLeft) FocusCapEnd();
        else BuildPreview();
    }

    /// <summary>Which of the tile's ends the from-scratch view is zoomed to.</summary>
    private int _capFocus;

    /// <summary>The ends of this wall in the preview: ones on the side you're working from first, deepest first, then left to right.</summary>
    private List<WallJunction> CapDraftEnds() => _previewJunctions
        .Where(j => j.Part == WallPart.EndCap && j.Wall == _wall)
        .OrderByDescending(j => j.EndOnRight != _capFromLeft).ThenByDescending(j => j.Slices).ThenBy(j => j.Point.X).ToList();

    private void FocusCapEnd()
    {
        var ends = CapDraftEnds();
        if (ends.Count == 0) return;
        _capFocus = ((_capFocus % ends.Count) + ends.Count) % ends.Count;
        var end = ends[_capFocus];
        int depth = Math.Max(1, _wall!.Depth);
        // A new end with nothing drawn yet takes the depth (and name) of the end you're looking at.
        if (_capDraft is { } d && _capDraftBefore is null && _drawCells is { } cells && end.Slices > 0 && cells.Length != end.Slices && cells.All(c => c.Min() >= 0.999f))
        {
            StopCapDrawing();
            d.Rows.Clear();
            d.Name = "";
            d.Name = NextEndName(_wall, end.Slices);
            StartCapDrawing(d);
        }
        // The whole column, top to bottom, with a little of the wall beside it.
        float toWall = end.EndOnRight ? -40 : 40;
        FocusOn(new Vector2(end.Point.X + toWall, end.Point.Y + (end.Up ? -1 : 1) * (depth - 1) * IsoGrid.HalfH), Math.Min(2.4f, 18f / depth));
    }

    private bool CapDraftPanel(WallDef w)
    {
        var d = _capDraft!;
        Ui.Colored(Ui.Accent, _capDraftBefore is null ? $"Draw a new end: prefab '{d.Name}'" : $"Redraw '{d.Name}'");
        var ends = CapDraftEnds();
        bool onTile = _previewOnTile && _tile is not null && ends.Count > 0 && _previewTile?.Id == "__wall_builder_tile";
        if (onTile)
        {
            int rights = ends.Count(e => e.EndOnRight);
            Ui.Hint($"On your tile: every end of this wall shows the drawing ({rights} where it stops on the right, {ends.Count - rights} on the left; one side is the mirror image).");
            if (_capTempGap is not null)
                Ui.ColoredWrapped(Ui.Blue, "Your tile has no ends of this wall on that side, so the preview opens a one-cell gap in it to show some. Only in the preview: your tile isn't changed. (Real ends come from painting cells with 'No wall here...' on the Walls page.)");
            var cur = ends[Math.Clamp(_capFocus, 0, ends.Count - 1)];
            ImGui.TextUnformatted($"End {Math.Clamp(_capFocus, 0, ends.Count - 1) + 1} of {ends.Count}: ");
            ImGui.SameLine(0, 0);
            bool mine = cur.EndOnRight != _capFromLeft;
            Ui.Colored(mine ? Ui.Good : Ui.Blue, (cur.EndOnRight ? "wall stops on the right" : "wall stops on the left") + (mine ? " (the side you're working from)" : " (mirror image)"));
            if (ImGui.Button("< Previous end")) { _capFocus--; FocusCapEnd(); }
            ImGui.SameLine();
            if (ImGui.Button("Next end >")) { _capFocus++; FocusCapEnd(); }
        }
        else Ui.Hint("A test block: one wall stopping on the right, in this wall's own picture and settings." + (_previewOnTile ? " (This wall has no straight stretch on your tile to open a gap in.)" : ""));
        ImGui.TextUnformatted("Work from");
        ImGui.SameLine(120);
        if (Ui.ToggleButton("Right-hand ends", !_capFromLeft, new Num.Vector2(0, 0), "Draw on an end where the wall stops on its right.")) SetCapSide(false);
        ImGui.SameLine(0, 4);
        if (Ui.ToggleButton("Left-hand ends", _capFromLeft, new Num.Vector2(0, 0), "Draw on an end where the wall stops on its left.\nThe other side gets the mirror image.")) SetCapSide(true);
        if (!CapDrawing && FocusedEnd()?.Frame is not null) StartCapDrawing(d);
        if (CapDrawing) CapDrawPanel();
        return false;
    }

    private void CapDraftFooter(WallDef w)
    {
        if (_capDraft is not { } d) return;
        // Read everything first: saving or cancelling ends the draft (it's null afterwards).
        bool save = Ui.AccentButton(_capDraftBefore is null ? "Save end" : "Save changes", new Num.Vector2(180, 0));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Saves prefab '{d.Name}' (one mask per cell, plus the whole end) and adds it to this wall.");
        ImGui.SameLine();
        bool cancel = ImGui.Button("Cancel", new Num.Vector2(100, 0));
        if (save) EndCapDraft(keep: true);
        else if (cancel) EndCapDraft(keep: false);
    }

    /// <summary>Leaves drawing: saves the end as a prefab and adds it to the wall, or throws it away (a redraw goes back to how it was).</summary>
    private void EndCapDraft(bool keep)
    {
        var w = _wall;
        var d = _capDraft;
        var before = _capDraftBefore;
        string comboId = _capDraftCombo;
        StopCapDrawing();
        _capDraft = null;
        _capDraftBefore = null;
        _capDraftCombo = "";
        if (w is not null && d is not null)
        {
            if (!keep)
            {
                if (before is null) { w.EndCapVariants.Remove(d); _variantTab = 0; }
                else { d.Rows = before.Rows; d.Combo = before.Combo; d.Style = before.Style; d.Name = before.Name; }
                foreach (var k in _drawKeys) Services.TileVisuals.DropStencil(k);
                _drawKeys.Clear();
            }
            else
            {
                // Each drawn cell becomes a PNG of its own; the whole end becomes the prefab.
                var existing = string.IsNullOrEmpty(comboId) ? null : Services.Defs.TryGet<EndCapComboDef>(comboId, out var c0) ? c0 : null;
                WriteDrawnMasks(d, existing?.DisplayName);
                var combo = existing ?? new EndCapComboDef { Name = d.Name, Id = Services.Defs.SuggestId(typeof(EndCapComboDef), d.Name) };
                combo.Rows = d.Rows.Select(ChasmJson.Clone).ToList();
                Services.Defs.Save(combo);
                d.Combo = combo.Id;
                d.Rows = new();
                _variantTab = w.EndCapVariants.IndexOf(d);
            }
        }
        BuildPreview();
        FitView();
        if (!keep || w is null || d is null) return;
        if (!_wallIsNew && !string.IsNullOrWhiteSpace(w.Name) && !string.IsNullOrEmpty(w.Texture))
        {
            SaveWall();
            Status($"Saved end '{d.Name}' (prefab, one mask per cell) and the wall.");
        }
        else Status($"Saved end '{d.Name}' as a prefab. Save the wall to keep it on this wall.");
    }

    /// <summary>
    /// The from-scratch view: a short straight wall that stops on the right next to a 'no wall'
    /// gap (masks are drawn for a right-hand end), zoomed in on the end.
    /// </summary>
    private void BuildCapDraftPreview()
    {
        // On the tile being edited, when it has ends of this wall.
        _capTempGap = null;
        if (_previewOnTile && _tile is not null && _floor is not null)
        {
            BuildWallPreviewOnTile();
            // Right-hand ends by default; if the tile only has left-hand ones, work from the left instead.
            var have = CapDraftEnds();
            if (!_capSideChosen && have.Count > 0 && !have.Any(e => e.EndOnRight != _capFromLeft))
            {
                _capFromLeft = !_capFromLeft;
                Status($"This tile only has {(_capFromLeft ? "left" : "right")}-hand ends of this wall, so you're working from the {(_capFromLeft ? "left" : "right")}.");
            }
            // No ends of this wall on that side at all: open a one-cell gap in it, in the preview only.
            if (!CapDraftEnds().Any(e => e.EndOnRight != _capFromLeft)) TryTemporaryGap();
            if (CapDraftEnds().Count > 0) { FocusCapEnd(); return; }
        }
        var w = _wall!;
        bool up = w.Kind == MaterialKind.WallUp;
        var walk = new List<CellCoord>();
        var gaps = new List<CellCoord>();
        for (int q = 9; q <= 15; q++) for (int r = -2; r <= 0; r++) walk.Add(new(q, r));
        for (int q = 13; q <= 15; q++) gaps.Add(new(q, 1));      // the wall stops here...
        for (int r = -2; r <= 0; r++) gaps.Add(new(16, r));      // ...and no right faces
        int depth = Math.Max(1, w.Depth);
        // Walls up: the same shape mirrored upward. Then slide it to sit in the middle of the tile.
        CellCoord Map(CellCoord c, int k) => up ? new(-c.R + k, -c.Q + k) : new(c.Q + k, c.R + k);
        int best = 0;
        float bestD = float.MaxValue;
        for (int k = -40; k <= 40; k++)
        {
            var all = walk.Concat(gaps).Select(c => Map(c, k)).ToList();
            var column = Enumerable.Range(0, depth).Select(i => Map(new CellCoord(12 + i, 1 + i), k));
            if (!all.Concat(column).All(IsoGrid.InTile)) continue;
            float y = all.Average(c => IsoGrid.CellCenter(c).Y) + (up ? -1 : 1) * depth * IsoGrid.HalfH;
            float dist = Math.Abs(y - 540);
            if (dist < bestD) { bestD = dist; best = k; }
        }
        var t = new TileDef { Id = "__wall_builder", Name = "Wall end" };
        foreach (var c in IsoGrid.AllCells) t.SetWalkable(c, false);
        var cells = walk.Select(c => Map(c, best)).ToList();
        foreach (var c in cells) t.SetWalkable(c, true);
        var paint = new TileWallPaint { Side = up ? "up" : "down", Wall = TileWallPaint.NoWall };
        paint.Cells.AddRange(gaps.Select(c => Map(c, best)));
        t.WallPaint.Add(paint);
        FinishPreview(t, cells);
        if (_previewJunctions.FirstOrDefault(j => j.Part == WallPart.EndCap) is { } end)
            // The whole column, top to bottom (no fade in this view).
            FocusOn(new Vector2(end.Point.X - 40, end.Point.Y + (up ? -1 : 1) * (depth - 1) * IsoGrid.HalfH), Math.Min(2.4f, 18f / depth));
    }

    /// <summary>Zooms to a canvas point and puts it in the middle of the map area.</summary>
    private void FocusOn(Vector2 canvasPoint, float zoom)
    {
        var c = Services.Canvas;
        _zoomTarget = null;
        _panTarget = null;
        c.Zoom = zoom;
        c.Pan = Vector2.Zero;
        c.UpdateDestination();
        c.Pan = c.Area.Center.ToVector2() - c.CanvasToWindow(canvasPoint);
        c.UpdateDestination();
    }
}
