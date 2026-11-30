using Chasm.Core.Content;
using Chasm.Core.Grid;
using Chasm.Core.Serialization;
using Chasm.Core.World;
using Chasm.Game.Rendering;
using Chasm.Game.Scenes;
using Chasm.Tools.Scenes;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// The Map Editor: build tiles cell by cell.
///
/// Left toolbar: tile, floor, map position, floor-wide settings, tools, view.
/// Middle: the tile at true scale (trackpad: two-finger scroll pans, Ctrl+scroll / pinch zooms;
/// also Space+drag or middle-drag to pan).
/// Right panel: whatever the current tool or selection needs.
///
/// Works on copies of the tile and its floor; nothing is written until Save (Ctrl+S).
/// Every change can be undone (Ctrl+Z / Ctrl+Y).
/// </summary>
public sealed partial class MapEditorScene : Scene
{
    private enum Tool { Select, Walkable, PlayerStarts, EnemySpawns, PaintTexture, PlaceProp, Interaction }
    private enum Panel { Selection, FloorProperties, FloorTextures, Walls, Clouds, Reference, TileSettings, Prefab, WallEdit, Ground, GroundEdit, Edges, EdgeEdit }

    private const int LeftW = 310, RightW = 480, MenuH = 24, StatusH = 28;

    private readonly RenderQueue _queue = new();
    private readonly string? _openOnStart;
    private TileDef? _tile;
    private FloorDef? _floor;
    private bool _isNewTile;
    private string _savedTileJson = "", _savedFloorJson = "";
    private Tool _tool = Tool.Select;
    private Panel _panel = Panel.Selection;
    private string? _status;
    private float _statusTime;
    private EditorPrefs _prefs = new();
    private bool _showGrid = true, _showArt = true, _showLabels = true, _showNeighbours, _showMarkers = true;
    private CellCoord? _hoverCell;
    private Num.Vector2 _hoverPx;
    private Action? _pendingAfterSave;   // "unsaved changes" prompt continuation
    private bool _askUnsaved;

    public MapEditorScene(string? tileId = null) => _openOnStart = tileId;

    // ------------------------------------------------------------------ lifecycle

    public override void OnEnter()
    {
        ToolContext.EnsureInitialized(Services);
        _prefs = EditorPrefs.Load();
        _showGrid = _prefs.ShowGrid;
        Services.Canvas.Region = () =>
        {
            var pp = Services.Graphics.PresentationParameters;
            if (_gameView && _tile is not null) return new Rectangle(0, 0, pp.BackBufferWidth, pp.BackBufferHeight);
            return new Rectangle(LeftW, MenuH, Math.Max(100, pp.BackBufferWidth - LeftW - RightW), Math.Max(100, pp.BackBufferHeight - MenuH - StatusH));
        };
        Services.Canvas.ResetView();
        ToolContext.Wizards.Inspector.CellPicker = cb => { _cellPick = cb; Status("Click a cell on the map (Esc cancels)."); };
        Art.ArtLibrary.KeysMoved += OnArtMoved;
        if (_openOnStart is not null && Services.Defs.TryGet<TileDef>(_openOnStart, out var t)) Open(t);
        // Dev convenience for automated screenshots: CHASM_EDITOR=tool[:panel][:neighbours][:mat=<id>][:cut][:dup][:warp][:place=<prefab>][:prefab=<prefab>][:wall=<id>][:step=<n>][:swap][:game]
        if (_tile is not null && Environment.GetEnvironmentVariable("CHASM_EDITOR") is { } dev)
        {
            var parts = dev.Split(':');
            if (Enum.TryParse<Tool>(parts[0], true, out var tool)) SetTool(tool);
            if (parts.Length > 1 && Enum.TryParse<Panel>(parts[1], true, out var panel)) _panel = panel;
            if (parts.Contains("neighbours")) { _showNeighbours = true; Services.Canvas.Zoom = 0.45f; }
            if (parts.FirstOrDefault(x => x.StartsWith("mat=")) is { } mat && _floor?.Materials.FirstOrDefault(m => m.Id == mat[4..]) is { } md)
            {
                _editingMaterial = md.Id;
                if (parts.Contains("cut")) { md.UseForCutOut = true; _cutOutMaterial = md.Id; }
                if (parts.Contains("dup")) AskDuplicateMaterial(md, _floor.Materials, true);
                if (parts.Contains("warp"))
                {
                    var wt = Services.Textures.Get(md.Texture);
                    md.Warp = MaterialWarp.Taper(0.55f, 0.25f, wt.Width, wt.Height);
                    md.Scale = 1.2f;
                    _sheetMaterial = md.Id;
                }
            }
            if (parts.Contains("game")) ToggleGameView();
            if (parts.FirstOrDefault(x => x.StartsWith("place=")) is { } place && Services.Defs.TryGet<PrefabDef>(place[6..], out var pfDev))
            {
                PlacePrefab(pfDev);
                var reg = _tile.PaintRegions[^1];
                for (int q = 3; q <= 9; q++) for (int i = 0; i < 3; i++) reg.Cells.Add(new CellCoord(q + i, 4 + i));
                _placeCellsRegion = null;
            }
            if (parts.FirstOrDefault(x => x.StartsWith("prefab=")) is { } pe && Services.Defs.TryGet<PrefabDef>(pe[7..], out var pfEdit))
                OpenPrefabEditor(pfEdit, isNew: false);
            // nowall=q,r;q,r: paint 'no wall' (walls down) on those cells, in memory only (to get wall ends).
            if (parts.FirstOrDefault(x => x.StartsWith("nowall=")) is { } nw)
            {
                var p = new TileWallPaint { Side = "down", Wall = TileWallPaint.NoWall };
                foreach (var c in nw[7..].Split(';')) if (c.Split(',') is [var q, var r] && int.TryParse(q, out int qi) && int.TryParse(r, out int ri)) p.Cells.Add(new CellCoord(qi, ri));
                _tile.WallPaint.Add(p);
                Services.TileVisuals.Invalidate(_tile);
            }
            // wall=<id>[:step=<n>]: open the wall builder at a step (0 = Picture).
            if (parts.FirstOrDefault(x => x.StartsWith("wall=")) is { } wd && Services.Defs.TryGet<WallDef>(wd[5..], out var wallDev))
            {
                OpenWallEditor(wallDev, isNew: false);
                if (parts.FirstOrDefault(x => x.StartsWith("step=")) is { } sd && int.TryParse(sd[5..], out int si)) GoToStep((WallStep)si);
                if (parts.FirstOrDefault(x => x.StartsWith("variant=")) is { } vd && int.TryParse(vd[8..], out int vi)) { _variantTab = vi; PreviewChanged(); }
                if (parts.Contains("capdraft")) StartCapDraft(_wall!, null);
                // boterase[:botstroke][:botmid][:botsave]: the Bottom step - erase, a scripted stroke, held mid-air or saved.
                if (parts.Contains("boterase") && BottomFade() is { } bfade)
                {
                    GoToStep(WallStep.Bottom);
                    StartBottomErase(bfade);
                    if (parts.Contains("botstroke") && _botPieces.FirstOrDefault(f => f.Kind == WallPieceKind.Face && !f.Up && f.Cells.Count > 6) is { } face)
                    {
                        _botFace = face;
                        _botUndo.Add((float[])_botCells!.Clone());
                        _botStrokeStart = (float[])_botCells.Clone();
                        _botStrokeTop = int.MaxValue; _botStrokeBottom = -1;
                        _botSize = 22; _botIntensity = 1f; _botSoftness = 0.5f;
                        float x0 = face.Cells.Average(c => IsoGrid.CellCenter(c).X) - 60;
                        float depth = (bfade.Start + bfade.Length * 0.3f) * EdgeFade.CellPx;
                        for (float x = x0; x <= x0 + 90; x += 4) BottomStamp(bfade, new Vector2(x, face.EdgeYAt(x) + depth + 18 * MathF.Sin(x / 14f)), restore: false);
                        if (parts.Contains("botmid")) { _botLast = Vector2.Zero; _botOverlayDirty = true; _botHold = true; }
                        else PushBottom(bfade);
                    }
                    if (parts.Contains("botsave")) StopBottomErase(keep: true);
                }
                if (parts.Contains("capredraw") && _wall!.EndCapVariants.Count > 1) StartCapDraft(_wall, _wall.EndCapVariants[^1]);
                if (_capDraft is not null && parts.Contains("capleft")) SetCapSide(true);
                if (_capDraft is not null && parts.FirstOrDefault(x => x.StartsWith("capend=")) is { } ce && int.TryParse(ce[7..], out int cei)) { _capFocus = cei; FocusCapEnd(); }
                // capdraw[:capstroke][:capsave]: draw on the end (a scripted diagonal stroke through every cell), then save.
                if (_capDraft is not null && parts.Contains("capdraw"))
                {
                    StartCapDrawing(_capDraft);
                    _brushSize = 14;
                    if (parts.Contains("capsoft")) { _brushSize = 22; _brushSoftness = 0.8f; }
                    bool midAir = parts.Contains("capmid");
                    if (midAir) _drawUndo.Add(_drawCells!.Select(c => (float[])c.Clone()).ToArray());
                    if (parts.Contains("capstroke") && FocusedEnd()?.Frame is { } fr)
                    {
                        int n = _drawCells!.Length;
                        for (int i = 0; i <= 60; i++)
                        {
                            float tt = i / 60f;
                            var pt = fr.Forward(fr.InnerX + (fr.EndX - fr.InnerX) * (0.15f + 0.85f * tt), tt * n * EndStencil.Size);
                            for (float k = 0; k <= 1; k += 0.5f) Stamp(fr, new Vector2(pt.X + (fr.EndX - fr.InnerX) * k * 0.5f, pt.Y), restore: false);
                        }
                        if (midAir) { _lastStroke = Vector2.Zero; _strokeOverlayDirty = true; _devHoldStroke = true; }
                        else PushDrawToRows();
                    }
                    if (parts.Contains("capcutall") && _drawCells is not null)
                    {
                        foreach (var c in _drawCells) { Array.Fill(c, 0f); c[0] = 1f; } // all cut but one pixel, so the cells stay masks
                        if (parts.Contains("caphalf")) foreach (var c in _drawCells) for (int k = 0; k < c.Length; k++) c[k] = (k % DrawRes) < 20 ? 1f : 0f; // keep the inner third
                        PushDrawToRows();
                    }
                    if (parts.Contains("capsave")) EndCapDraft(keep: true);
                    if (parts.Contains("capbench") && FocusedEnd()?.Frame is { } bf)
                    {
                        var tv = Services.TileVisuals;
                        tv.Get(_previewTile!, _previewFloor);
                        long stampT = 0, pushT = 0, bakeT = 0;
                        BeginStrokeSnapshot();
                        PushDrawToRows(); tv.Get(_previewTile!, _previewFloor); // the first frame of a stroke
                        for (int i = 0; i < 10; i++)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            for (int k = 0; k < 6; k++) Stamp(bf, bf.Forward(bf.InnerX + (bf.EndX - bf.InnerX) * 0.5f, (i * 6 + k) * 4f), restore: false);
                            stampT += sw.ElapsedTicks; sw.Restart();
                            PushDrawToRows();
                            pushT += sw.ElapsedTicks; sw.Restart();
                            tv.Get(_previewTile!, _previewFloor);
                            bakeT += sw.ElapsedTicks;
                        }
                        EndStrokeSnapshot();
                        var swEnd = System.Diagnostics.Stopwatch.StartNew(); PushDrawToRows(); tv.Get(_previewTile!, _previewFloor);
                        Console.WriteLine($"[capbench] letting go (every end catches up): {swEnd.Elapsed.TotalMilliseconds:0.0} ms");
                        tv.WallsTicks = 0; tv.MaskTicks = 0;
                        BeginStrokeSnapshot();
                        long tot = 0; int renders = 0;
                        for (int i = 0; i < 10; i++)
                        {
                            for (int kk = 0; kk < 6; kk++) Stamp(bf, bf.Forward(bf.InnerX + (bf.EndX - bf.InnerX) * 0.3f, (i * 6 + kk) * 4f), restore: false);
                            PushDrawToRows();
                            var sw2 = System.Diagnostics.Stopwatch.StartNew(); tv.Get(_previewTile!, _previewFloor); tot += sw2.ElapsedTicks; renders += tv.RendersThisBake;
                        }
                        EndStrokeSnapshot();
                        Console.WriteLine($"[capbench] bake {Chasm.Game.World.TileVisuals.TicksToMs(tot) / 10:0.0} ms = walls {Chasm.Game.World.TileVisuals.TicksToMs(tv.WallsTicks) / 10:0.0} + masks {Chasm.Game.World.TileVisuals.TicksToMs(tv.MaskTicks) / 10:0.0} ms + rest; {renders / 10.0:0.0} pieces redrawn per bake");
                        double ms(long t) => t * 1000.0 / System.Diagnostics.Stopwatch.Frequency / 10;
                        Console.WriteLine($"[capbench] per update: 6 dabs {ms(stampT):0.0} ms, push {ms(pushT):0.0} ms, bake {ms(bakeT):0.0} ms; ends showing the draft: {CapDraftEnds().Count}");
                    }
                }
                // nowarp / slant=<x> / recede=<k>: try a wall without its warp, or with slant and recede (in memory only).
                if (parts.Contains("nowarp")) { _wall!.Warp = null; PreviewChanged(); }
                if (parts.Contains("testshape")) { _previewOnTile = false; BuildPreview(); }
                if (parts.Contains("helpers")) _previewHelpers = true;
                if (parts.FirstOrDefault(x => x.StartsWith("zoom=")) is { } zm && float.TryParse(zm[5..], System.Globalization.CultureInfo.InvariantCulture, out float zv)) { _wall!.Scale = zv; PreviewChanged(); }
                if (parts.Contains("nofade")) { _showFloorFade = false; BuildPreview(); }
                if (parts.FirstOrDefault(x => x.StartsWith("slant=")) is { } sl && float.TryParse(sl[6..], System.Globalization.CultureInfo.InvariantCulture, out float slv)) { _wall!.Slant = slv; PreviewChanged(); }
                if (parts.FirstOrDefault(x => x.StartsWith("recede=")) is { } rc && float.TryParse(rc[7..], System.Globalization.CultureInfo.InvariantCulture, out float rcv)) { _wall!.Recede = rcv; PreviewChanged(); }
            }
            // cloudprefab=<id>: add a cloud prefab to the floor's bottom clouds (unsaved) and open it.
            if (parts.FirstOrDefault(x => x.StartsWith("cloudprefab=")) is { } cp && _floor is not null && Services.Defs.TryGet<CloudPrefabDef>(cp[12..], out var cpDev))
            {
                AddPrefabEntry(_floor, _floor.Clouds, cpDev);
                _openPrefabLayer = "layer_2";
                if (parts.Contains("cloudedit")) { var en = _floor.Clouds[^1]; en.Layers = cpDev.Layers.Select(l => l.Copy()).ToList(); en.Layers[1].Speed = 80; }
            }
            // noregions: hide the tile's painted textures (in memory only, never saved) to see the ground.
            if (parts.Contains("noregions")) { _tile.PaintRegions.Clear(); Services.TileVisuals.Invalidate(_tile); }
            if (parts.FirstOrDefault(x => x.StartsWith("groundpaint=")) is { } gp)
                foreach (var c in IsoGrid.AllCells.Where(c => _tile.Walkable[c] && IsoGrid.CellCenter(c).X > 1000)) { var e = _tile.GroundPaint.FirstOrDefault(p => p.Ground == gp[12..]) ?? new TileGroundPaint { Side = "walk", Ground = gp[12..] }; if (!_tile.GroundPaint.Contains(e)) _tile.GroundPaint.Add(e); e.Cells.Add(c); }
            // ground=<id>[:gstep=<n>]: open the ground builder at a step (0 = Base).
            if (parts.FirstOrDefault(x => x.StartsWith("ground=")) is { } gd && Services.Defs.TryGet<GroundPrefabDef>(gd[7..], out var gDev))
            {
                OpenGroundEditor(gDev, isNew: false);
                if (parts.FirstOrDefault(x => x.StartsWith("gstep=")) is { } gs && int.TryParse(gs[6..], out int gi)) GoToGroundStep((GroundStep)gi);
                if (parts.FirstOrDefault(x => x.StartsWith("glayer=")) is { } gl) _openGroundLayer = gl[7..];
            }
            if (parts.Contains("swap")) _swapMode = true;
            if (parts.Contains("eyedrop")) Eyedropper.Start("##devtest");
            // Corner looks on the floor's first wall down, in memory only (for comparison screenshots).
            if (_floor?.WallsDown.FirstOrDefault() is { } cw && Services.Defs.TryGet<WallDef>(cw.Wall, out var cwd))
            {
                if (parts.Contains("nowrap")) cwd.WrapCorners = false;
                if (parts.Contains("softseam")) foreach (var o in cwd.OuterCorners) { o.Style = CornerStyle.Seam; o.Blend = 10; o.Highlight = 0.2f; o.HighlightWidth = 3; }
                if (parts.Contains("softnotch")) foreach (var n in cwd.InnerCorners) { n.Blend = 10; n.Shadow = 0.3f; n.ShadowWidth = 48; n.ShadowDepth = 1.5f; }
                if (parts.FirstOrDefault(x => x.StartsWith("wslant=")) is { } wsl && float.TryParse(wsl[7..], System.Globalization.CultureInfo.InvariantCulture, out float wslv)) cwd.Slant = wslv;
                Services.TileVisuals.InvalidateAll();
            }
            if (parts.FirstOrDefault(x => x.StartsWith("gofloor=")) is { } gf && int.TryParse(gf[8..], out int gfn)
                && Services.Defs.All<FloorDef>().FirstOrDefault(f => f.Number == gfn && !f.Archived) is { } gfl) GoToFloor(gfl);
            // edges: the Edges page (first entry open). edge=<id>[:estep=<n>][:edgestroke][:newedge]: the edge builder.
            if (parts.Contains("edges")) { _panel = Panel.Edges; _openEdgeEntry = 0; }
            if (parts.Contains("newedge")) StartNewEdge();
            if (parts.FirstOrDefault(x => x.StartsWith("edge=")) is { } ed && Services.Defs.TryGet<EdgePrefabDef>(ed[5..], out var edDev)) OpenEdgeEditor(edDev, isNew: false);
            if (_edge is not null && parts.FirstOrDefault(x => x.StartsWith("estep=")) is { } es && int.TryParse(es[6..], out int esi)) _edgeStep = (EdgeStep)esi;
            if (_edge is not null && parts.Contains("edgetest")) { _previewOnTile = false; BuildEdgePreview(); }
            if (_edge is not null && parts.Contains("edgestroke") && PartOf(_edgeStep) is { } ept && Brush("brushes/flowers.png") is { } fb)
            {
                // A scripted stroke along the first edge of this kind: flowers.
                var sp = _edgeSpots.First(s => s.Up == ept.up && s.Part == ept.part);
                for (int k = 0; k < 6; k++) EdgeDab(ept, fb, new Vector2(sp.A.X + (sp.B.X - sp.A.X) * k / 6f, sp.A.Y + (sp.B.Y - sp.A.Y) * k / 6f - 6), erase: false);
            }
            if (_edge is not null && parts.Contains("edgesave")) { if (string.IsNullOrWhiteSpace(_edge.Name)) _edge.Name = "Test edge"; SaveEdge(); }
            if (parts.Contains("bench")) _bench = true;
            if (parts.Contains("slider")) { _bench = true; _benchSlider = true; }
            if (parts.Contains("selectall")) foreach (var c in IsoGrid.AllCells.Where(c => _tile.Walkable[c])) _selection.Add(c);
        }
    }

    public override void OnExit()
    {
        Services.Canvas.Region = null;
        Services.Canvas.ResetView();
        Services.TileVisuals.LiveEditing = false;
        Services.CloudsPaused = false;
        ToolContext.Wizards.Inspector.CellPicker = null;
        Art.ArtLibrary.KeysMoved -= OnArtMoved;
        if (_tile is not null && _history.Count > 0) WriteRecovery();
        DisposeNeighbours();
    }

    private int _dirtyFrames;
    private static void DiffLog(string what, string a, string b)
    {
        var la = a.Split('\n'); var lb = b.Split('\n');
        for (int i = 0; i < Math.Min(la.Length, lb.Length); i++)
            if (la[i] != lb[i]) { Console.WriteLine($"[dirty] {what} line {i}: '{la[i].Trim()}' -> '{lb[i].Trim()}'"); return; }
        Console.WriteLine($"[dirty] {what}: lengths {la.Length} vs {lb.Length}");
    }

    private Action<CellCoord>? _cellPick;
    private bool _bench, _benchSlider;
    private int _benchFrames;
    private long _benchTotal, _benchRedrawn;

    // ------------------------------------------------------------------ open / new / save

    private void Open(TileDef saved)
    {
        _tile = ChasmJson.Clone(saved);
        _isNewTile = false;
        LoadFloorFor(_tile);
        ResetHistory();
        _tool = Tool.Select;
        _panel = Panel.Selection;
        ClearSelections();
        Status($"Opened {saved.Id}.");
    }

    private void NewTile()
    {
        _newRecoveryKey = "new_" + Guid.NewGuid().ToString("N")[..8];
        var t = new TileDef { Id = "", Name = "New tile", Floor = null, BackgroundColor = "#ffffff" };
        foreach (var c in IsoGrid.AllCells) t.Walkable[c] = false;
        t.CommitWalkable();
        _tile = t;
        _isNewTile = true;
        _floor = null;
        ResetHistory();
        _savedTileJson = "";
        _tool = Tool.Walkable;
        _panel = Panel.TileSettings;
        ClearSelections();
        Status("New tile. Pick a floor (optional) and start painting.");
    }

    private void LoadFloorFor(TileDef t)
    {
        var f = TileLinks.FloorOf(Services.Defs, t);
        _floor = f is null ? null : ChasmJson.Clone(f);
        _savedFloorJson = _floor is null ? "" : ChasmJson.Serialize(_floor);
    }

    /// <summary>Run <paramref name="then"/> now, or after asking to save if there are unsaved changes.</summary>
    private void Guard(Action then)
    {
        if (!HasUnsaved) { then(); return; }
        _pendingAfterSave = then;
        _askUnsaved = true;
    }

    private bool HasUnsaved =>
        _tile is not null && (_isNewTile ? _history.Count > 1 : TileJson() != _savedTileJson) || FloorDirty;

    private bool FloorDirty => _floor is not null && ChasmJson.Serialize(_floor) != _savedFloorJson;

    private string TileJson() { _tile!.CommitWalkable(); return ChasmJson.Serialize(_tile); }

    private string ProposedId()
    {
        var t = _tile!;
        if (!_isNewTile) return t.Id;
        if (t.OnMap) return TileDef.IdFor(t.Floor!.Value, t.X!.Value, t.Y!.Value);
        return "sketch_" + Services.Defs.SuggestId(typeof(TileDef), string.IsNullOrWhiteSpace(t.Name) ? "tile" : t.Name);
    }

    /// <summary>Why the last Save didn't go through (shown in a popup until dismissed).</summary>
    private string? _saveError;

    private bool Save()
    {
        if (_tile is null) return false;
        string id = ProposedId();
        if (_isNewTile && Services.Defs.Exists(typeof(TileDef), id)) return SaveFailed($"A tile with the id '{id}' already exists.\nChange the tile's name or its X / Y on the floor map, then save again.");
        if (CoordinateClash(_tile.Floor, _tile.X, _tile.Y) is { } clash) return SaveFailed($"'{clash.DisplayName}' ({clash.Id}) already sits at floor {_tile.Floor} ({_tile.X},{_tile.Y}).\nPick another X / Y, then save again.");
        try { SaveNow(id); }
        catch (Exception e) { return SaveFailed($"Couldn't write the file:\n{e.Message}"); }
        return true;
    }

    private bool SaveFailed(string why)
    {
        _saveError = why;
        Status("Not saved - see the message.");
        return false;
    }

    private void SaveNow(string id)
    {
        string oldRecovery = RecoveryKey;
        _tile!.Id = id;
        _tile.CommitWalkable();
        if (_floor is not null && FloorDirty)
        {
            Services.DefReload.IgnoreNextChange(Services.Defs.PathFor(typeof(FloorDef), _floor.Id));
            Services.Defs.Save(ChasmJson.Clone(_floor));
            _savedFloorJson = ChasmJson.Serialize(_floor);
        }
        Services.DefReload.IgnoreNextChange(Services.Defs.PathFor(typeof(TileDef), id));
        Services.Defs.Save(ChasmJson.Clone(_tile));
        _savedTileJson = TileJson();
        _isNewTile = false;
        // Saved: its recovery copies are out of date (it's on the Open list now).
        EditorRecovery.DeleteKey(oldRecovery);
        EditorRecovery.DeleteKey(id);
        _recoveries = null;
        var problems = ContentValidator.Validate(_tile, Services.Defs);
        string where = _floor is null ? "as a sketch" : $"on floor {_floor.Number} ({_floor.DisplayName})";
        Status(problems.Count == 0 ? $"Saved '{_tile.DisplayName}' {where} as {id}." : $"Saved {id} {where} ({problems.Count} warning(s): {problems[0]})");
    }

    /// <summary>Puts the tile on its floor's map at the first free X / Y near 0,0.</summary>
    private void PlaceOnFreeSpot()
    {
        var t = _tile!;
        if (t.Floor is null) return;
        t.X = null; t.Y = null;
        for (int r = 0; r < 50 && t.X is null; r++)
            for (int y = -r; y <= r && t.X is null; y++)
                for (int x = -r; x <= r && t.X is null; x++)
                    if (CoordinateClash(t.Floor, x, y) is null) { t.X = x; t.Y = y; }
        Edited();
    }

    private TileDef? CoordinateClash(int? floor, int? x, int? y)
    {
        if (floor is null || x is null || y is null || _tile is null) return null;
        string myId = _isNewTile ? "" : _tile.Id;
        bool archived = _tile.Archived;
        return Services.Defs.All<TileDef>().FirstOrDefault(t => t.Id != myId && t.Archived == archived && t.Floor == floor && t.X == x && t.Y == y);
    }

    private void Status(string text) { _status = text; _statusTime = 7; }

    // ------------------------------------------------------------------ undo / redo

    private sealed class Snapshot { public TileDef Tile { get; set; } = null!; public FloorDef? Floor { get; set; } public bool New { get; set; } }

    private readonly List<string> _history = new();
    private int _historyIndex = -1;
    private int _editVersion, _snapshotVersion;

    /// <summary>Call after any change to the tile or floor.</summary>
    private void Edited()
    {
        _editVersion++;
        if (_tile is not null) Services.TileVisuals.Invalidate(_tile);
    }

    private string SnapshotJson()
    {
        _tile!.CommitWalkable();
        return ChasmJson.Serialize(new Snapshot { Tile = _tile, Floor = _floor, New = _isNewTile });
    }

    private void ResetHistory()
    {
        _history.Clear();
        _history.Add(SnapshotJson());
        _historyIndex = 0;
        _snapshotVersion = _editVersion;
        if (!_isNewTile) _savedTileJson = TileJson();
    }

    /// <summary>Records an undo step once the user has finished an action (mouse released, no text field active).</summary>
    private void MaybeCommitSnapshot()
    {
        if (_tile is null || _editVersion == _snapshotVersion) return;
        var input = Services.Input;
        if (input.RawMouse.LeftButton == ButtonState.Pressed || input.RawMouse.RightButton == ButtonState.Pressed || ImGui.IsAnyItemActive()) return;
        string json = SnapshotJson();
        _snapshotVersion = _editVersion;
        if (_historyIndex >= 0 && _history[_historyIndex] == json) return;
        _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        _history.Add(json);
        if (_history.Count > 300) _history.RemoveAt(0);
        _historyIndex = _history.Count - 1;
        _recoveryDue = true;
    }

    // ------------------------------------------------------------------ recovery (crash / close safety net)

    private bool _recoveryDue;
    private float _recoveryTimer;

    /// <summary>A new tile's recovery file name: fixed for the session (renaming the tile used to start a new file per keystroke).</summary>
    private string _newRecoveryKey = "new_" + Guid.NewGuid().ToString("N")[..8];

    private string RecoveryKey => _isNewTile ? _newRecoveryKey : _tile!.Id;

    private void UpdateRecovery(float dt)
    {
        _recoveryTimer -= dt;
        if (!_recoveryDue || _recoveryTimer > 0 || _tile is null) return;
        WriteRecovery();
    }

    private void WriteRecovery()
    {
        if (_tile is null || _history.Count == 0) return;
        _recoveryDue = false;
        _recoveryTimer = 2f;
        string where = _floor is null ? "sketch" : $"floor {_floor.Number}";
        string title = $"{(string.IsNullOrWhiteSpace(_tile.Name) ? "Untitled" : _tile.Name)}  [{(_isNewTile ? "new, not saved" : _tile.Id)}, {where}]";
        EditorRecovery.Write(RecoveryKey, title, _history[_historyIndex]);
    }

    private void Recover(EditorRecovery.Entry entry)
    {
        var json = EditorRecovery.Read(entry);
        _newRecoveryKey = Path.GetFileNameWithoutExtension(entry.Path);
        var snap = json is null ? null : ChasmJson.Deserialize<Snapshot>(json);
        if (snap is null) { Status("That recovery file couldn't be read."); return; }
        _tile = snap.Tile;
        _tile.InvalidateCaches();
        _floor = snap.Floor;
        _isNewTile = snap.New || !Services.Defs.Exists(typeof(TileDef), _tile.Id);
        ResetHistory();
        // Compare against what's saved on disk, so unsaved recovered work shows as unsaved.
        _savedTileJson = !_isNewTile && Services.Defs.TryGet<TileDef>(_tile.Id, out var saved) ? ChasmJson.Serialize(saved) : "";
        var savedFloor = _floor is null ? null : Services.Defs.All<FloorDef>().FirstOrDefault(f => f.Id == _floor.Id);
        _savedFloorJson = savedFloor is null ? "" : ChasmJson.Serialize(savedFloor);
        if (_isNewTile) _history.Insert(0, _history[0]); // counts as unsaved
        _historyIndex = _history.Count - 1;
        _tool = Tool.Select;
        _panel = Panel.Selection;
        ClearSelections();
        Services.TileVisuals.Invalidate(_tile);
        Status($"Recovered work from {EditorRecovery.Ago(entry.SavedLocal)}. Save (Ctrl+S) to keep it.");
    }

    /// <summary>Art was moved/renamed in the library: point the open (possibly unsaved) work and its undo history at the new paths.</summary>
    private void OnArtMoved(IReadOnlyDictionary<string, string> map)
    {
        _archiveKeys = null;
        if (_tile is null || _history.Count == 0) return;
        for (int i = 0; i < _history.Count; i++) _history[i] = Art.ArtLibrary.Rewrite(_history[i], map);
        _savedTileJson = Art.ArtLibrary.Rewrite(_savedTileJson, map);
        _savedFloorJson = Art.ArtLibrary.Rewrite(_savedFloorJson, map);
        string current = Art.ArtLibrary.Rewrite(SnapshotJson(), map);
        var snap = ChasmJson.Deserialize<Snapshot>(current)!;
        _tile = snap.Tile;
        _floor = snap.Floor;
        _tile.InvalidateCaches();
        _selectedRegion = _tile.PaintRegions.FirstOrDefault(r => r.Id == _selectedRegion?.Id);
        _selectedProp = _tile.Props.FirstOrDefault(p => p.Id == _selectedProp?.Id);
        _selectedPlacement = _tile.Placements.FirstOrDefault(p => p.Id == _selectedPlacement?.Id);
        Services.TileVisuals.InvalidateAll();
    }

    private void Undo() => Restore(_historyIndex - 1);
    private void Redo() => Restore(_historyIndex + 1);

    private void Restore(int index)
    {
        if (index < 0 || index >= _history.Count) return;
        _historyIndex = index;
        var snap = ChasmJson.Deserialize<Snapshot>(_history[index])!;
        _tile = snap.Tile;
        _floor = snap.Floor;
        _isNewTile = snap.New;
        _tile.InvalidateCaches();
        _snapshotVersion = ++_editVersion;
        Services.TileVisuals.Invalidate(_tile);
        _selectedRegion = _tile.PaintRegions.FirstOrDefault(r => r.Id == _selectedRegion?.Id);
        _selectedProp = _tile.Props.FirstOrDefault(p => p.Id == _selectedProp?.Id);
        _selectedPlacement = _tile.Placements.FirstOrDefault(p => p.Id == _selectedPlacement?.Id);
        Status(index < _history.Count - 1 ? "Undone." : "Redone.");
    }

    // ------------------------------------------------------------------ update

    public override void Update(float dt)
    {
        _statusTime -= dt;
        if (!(_gameView && _tile is not null)) ToolContext.MenuBar(Services, _tile is null ? "Map Editor" : $"Map Editor - {(_isNewTile ? "(new)" : _tile.Id)}{(HasUnsaved ? " *" : "")}", Menus);

        if (_tile is null) { StartDialog(); DeletePopup(); ToolContext.Wizards.Draw(); return; }

        var input = Services.Input;
        // Ctrl from ImGui: the game's keys read as "up" while a panel has keyboard focus, which made
        // a trackpad pinch (Ctrl + scroll) pan instead of zoom after clicking anything in a panel.
        bool ctrl = ImGui.GetIO().KeyCtrl;
        if (_gameView)
        {
            // Art only: no panels, tools or overlays. The toggle stays on screen.
            ZoomBar();
            UpdateView(input, ctrl, dt);
            _hoverCell = null;
            return;
        }

        LeftToolbar();
        RightPanelGui();
        StatusBar();
        ZoomBar();
        ToolContext.Wizards.Draw();
        Popups();

        // Read through ImGui: the game's input ignores keys while a panel has keyboard focus, which
        // swallowed Ctrl+S right after typing a name. Save always works; undo / redo leave a text
        // box's own Ctrl+Z alone.
        var io = ImGui.GetIO();
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.S, false)) Save();
        if (io.KeyCtrl && !io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Y, false) || (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Z, false))) Redo();
            else if (ImGui.IsKeyPressed(ImGuiKey.Z, false)) Undo();
        }

        UpdateView(input, ctrl, dt);
        UpdateHover(input);
        if (_cellPick is not null) UpdateCellPick(input);
        else if (!_panning) UpdateTool(input);

        // Dev benchmark (CHASM_EDITOR=...:bench[:slider]): rebake directly, timed apart from screen drawing.
        if (_bench && _benchFrames < 40)
        {
            if (_benchSlider && _wall is not null) { _wall.OuterCorners[0].BevelWidth = 10 + _benchFrames % 20; PreviewChanged(); }
            var bt = InBuilderPreview ? _previewTile! : _tile!;
            var bf = InBuilderPreview ? _previewFloor : _floor;
            var tv = Services.TileVisuals;
            if (_benchFrames == 10) { tv.WallsTicks = 0; tv.MaskTicks = 0; _benchTotal = 0; _benchRedrawn = 0; }
            tv.Invalidate(bt);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            tv.Get(bt, bf);
            if (++_benchFrames > 10) { _benchTotal += sw.ElapsedTicks; _benchRedrawn += tv.RendersThisBake; }
            if (_benchFrames == 40)
                Console.WriteLine($"[bench] average bake {Chasm.Game.World.TileVisuals.TicksToMs(_benchTotal) / 30:0.0} ms  (walls {Chasm.Game.World.TileVisuals.TicksToMs(tv.WallsTicks) / 30:0.0} ms, masks {Chasm.Game.World.TileVisuals.TicksToMs(tv.MaskTicks) / 30:0.0} ms), {_benchRedrawn / 30.0:0.0} piece(s) redrawn per bake");
        }
        // Sliders / drags in progress: let the tile bake skip frames so the editor stays smooth.
        if (Environment.GetEnvironmentVariable("CHASM_DIRTYLOG") is not null && ++_dirtyFrames % 30 == 0 && _tile is not null)
        {
            string tj = TileJson();
            Console.WriteLine($"[dirty] f{_dirtyFrames} tileChanged={(!_isNewTile && tj != _savedTileJson)} floorDirty={FloorDirty} hasUnsaved={HasUnsaved}");
            if (FloorDirty) DiffLog("floor", _savedFloorJson, ChasmJson.Serialize(_floor!));
            if (!_isNewTile && tj != _savedTileJson) DiffLog("tile", _savedTileJson, tj);
        }
        // Clouds hold still while you draw a wall end (their motion made strokes look stuttery).
        Services.CloudsPaused = CapDrawing;
        Services.TileVisuals.LiveEditing = ImGui.IsAnyItemActive() || (_dragMode is not null) || _nudgeDragging || _sheetHandle >= 0 || _prefabHandle >= 0 || _lastStroke is not null;
        MaybeCommitSnapshot();
        UpdateRecovery(dt);
    }

    private void UpdateHover(Game.Input.InputState input)
    {
        _hoverPx = input.MouseCanvas.ToNumerics();
        bool overCanvas = input.MouseInCanvas && !input.MouseCapturedByUi && Services.Canvas.Area.Contains(input.MouseWindow);
        var c = IsoGrid.CellAt(_hoverPx);
        _hoverCell = overCanvas && IsoGrid.InTile(c) ? c : null;
    }

    private void UpdateCellPick(Game.Input.InputState input)
    {
        if (input.Pressed(Game.Input.InputAction.Cancel)) { _cellPick = null; Status("Pick cancelled."); return; }
        if (_hoverCell is { } c && input.LeftClicked) { _cellPick!(c); _cellPick = null; Edited(); Status($"Picked {c}."); }
    }

    // ------------------------------------------------------------------ start dialog + menus

    private string _openSearch = "";

    private List<EditorRecovery.Entry>? _recoveries;

    private void StartDialog()
    {
        var io = ImGui.GetIO();
        _recoveries ??= EditorRecovery.List();
        ImGui.SetNextWindowPos(io.DisplaySize / 2, ImGuiCond.Always, new Num.Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(Ui.FitSize(620, 720));
        ImGui.Begin("##start", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar);
        Ui.Title("Map Editor");
        Ui.Hint("Build tiles cell by cell: walkable ground, textures, art, interactions.");
        ImGui.Dummy(new Num.Vector2(0, 6));
        if (Ui.AccentButton("+  New tile", new Num.Vector2(-1, 46))) NewTile();

        if (_recoveries.Count > 0)
        {
            Ui.Section("Recover recent work");
            Ui.Hint("Saved automatically while you edit, even if you didn't press Save or the program closed.");
            foreach (var r in _recoveries.Take(5))
            {
                ImGui.PushID(r.Path);
                if (ImGui.Button("Recover", new Num.Vector2(80, 0))) Recover(r);
                ImGui.SameLine();
                ImGui.Text(r.Title);
                ImGui.SameLine();
                ImGui.TextColored(Ui.Muted, EditorRecovery.Ago(r.SavedLocal));
                ImGui.PopID();
            }
        }

        Ui.Section("Open a tile");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "search by name or id...", ref _openSearch, 80);
        ImGui.BeginChild("list", new Num.Vector2(0, 0), ImGuiChildFlags.Borders);
        TileList(t => Open(t), _openSearch, newOnFloor: f => { NewTile(); SetFloor(f); PlaceOnFreeSpot(); Status($"New tile on floor {f.Number} ({f.DisplayName}). Name it, paint it, then Save (Ctrl+S)."); });
        ImGui.EndChild();
        ImGui.End();
    }

    private void StatusBar()
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new Num.Vector2(0, io.DisplaySize.Y - StatusH));
        ImGui.SetNextWindowSize(new Num.Vector2(io.DisplaySize.X, StatusH));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Num.Vector2(12, 5));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Num.Vector4(0.06f, 0.065f, 0.09f, 1));
        ImGui.Begin("##status", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        var tool = ToolList.First(x => x.tool == _tool).label;
        Ui.Colored(Ui.Accent, tool);
        ImGui.SameLine(0, 18);
        Ui.Colored(Ui.Muted, _hoverCell is { } h ? $"cell {h.Q},{h.R}   px {_hoverPx.X:0},{_hoverPx.Y:0}" : "cell -");
        ImGui.SameLine(0, 18);
        Ui.Colored(Ui.Muted, $"zoom {Services.Canvas.Zoom * 100:0}%");
        if (_tool == Tool.PaintTexture) { ImGui.SameLine(0, 18); Ui.Colored(Ui.Muted, $"{_selection.Count} cells selected"); }
        if (_statusTime > 0 && _status is not null) { ImGui.SameLine(0, 24); ImGui.TextUnformatted(_status); }
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    /// <summary>
    /// All tiles grouped by floor (sketches last). Every saved floor is listed, even with no tiles
    /// yet; with <paramref name="newOnFloor"/> each floor offers "+ New tile here".
    /// </summary>
    private void TileList(Action<TileDef> chosen, string search, string? exclude = null, Action<FloorDef>? newOnFloor = null)
    {
        var all = Services.Defs.All<TileDef>().ToList();
        var floors = Services.Defs.All<FloorDef>().ToList();
        TileGroups(all.Where(t => !t.Archived), floors.Where(f => !f.Archived), chosen, search, exclude, newOnFloor);
        var archived = all.Where(t => t.Archived).ToList();
        if (archived.Count == 0) return;
        ImGui.Spacing();
        // The original game's levels live in a folder of their own.
        if (search.Length > 0) ImGui.SetNextItemOpen(true);
        if (ImGui.TreeNode($"Archive (original game)  -  {archived.Count} tile(s)###archive"))
        {
            TileGroups(archived, floors.Where(f => f.Archived), chosen, search, exclude, null);
            ImGui.TreePop();
        }
    }

    private void TileGroups(IEnumerable<TileDef> tiles, IEnumerable<FloorDef> floors, Action<TileDef> chosen, string search, string? exclude, Action<FloorDef>? newOnFloor)
    {
        var tileList = tiles.ToList();
        bool searching = search.Length > 0;
        bool Matches(TileDef t) => !searching || t.Id.Contains(search, StringComparison.OrdinalIgnoreCase) || t.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase);
        var floorList = floors.OrderBy(f => f.Number).ToList();
        var numbers = floorList.Select(f => f.Number).Concat(tileList.Where(t => t.Floor is not null).Select(t => t.Floor!.Value)).Distinct().OrderBy(n => n);
        foreach (int n in numbers)
        {
            var floor = floorList.FirstOrDefault(f => f.Number == n);
            var onIt = tileList.Where(t => t.Floor == n).Where(Matches).OrderBy(t => t.Y).ThenBy(t => t.X).ToList();
            bool floorMatches = searching && floor is not null && floor.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase);
            if (searching && onIt.Count == 0 && !floorMatches) continue;
            ImGui.PushID("floor" + n);
            ImGui.TextDisabled(floor is null ? $"Floor {n}  (floor file missing)" : $"Floor {n}: {floor.DisplayName}");
            if (newOnFloor is not null && floor is not null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("+ New tile here")) newOnFloor(floor);
            }
            if (onIt.Count == 0) ImGui.TextDisabled("     no tiles yet");
            foreach (var t in onIt) TileRow(t, chosen, exclude);
            ImGui.PopID();
        }
        var sketches = tileList.Where(t => t.Floor is null).Where(Matches).OrderBy(t => t.DisplayName).ToList();
        if (sketches.Count == 0) return;
        ImGui.TextDisabled("Sketches (no floor)");
        foreach (var t in sketches) TileRow(t, chosen, exclude);
    }

    private void TileRow(TileDef t, Action<TileDef> chosen, string? exclude)
    {
        if (t.Id == exclude) return;
        string pos = t.X is int x && t.Y is int y ? $"({x},{y})" : "";
        if (ImGui.Selectable($"   {t.DisplayName}  {pos}##{t.Id}")) chosen(t);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{t.Id}\nRight-click for more");
        if (ImGui.BeginPopupContextItem($"ctx_{t.Id}"))
        {
            if (ImGui.MenuItem("Open")) chosen(t);
            if (ImGui.MenuItem("Delete...")) AskDelete(t);
            ImGui.EndPopup();
        }
    }

    private void Menus()
    {
        if (!ImGui.BeginMenu("Tile")) return;
        if (ImGui.MenuItem("New tile")) Guard(NewTile);
        if (ImGui.MenuItem("Open...")) Guard(() => { _tile = null; });
        if (ImGui.MenuItem("Save", "Ctrl+S", false, _tile is not null)) Save();
        // Moving a tile between floors is its own command (the Floor picker goes to a floor).
        if (_tile is not null && !_isNewTile && ImGui.BeginMenu("Move this tile to floor"))
        {
            foreach (var f in Services.Defs.All<FloorDef>().Where(f => !f.Archived).OrderBy(f => f.Number))
                if (ImGui.MenuItem($"Floor {f.Number}: {f.DisplayName}##mv{f.Id}", null, _floor?.Id == f.Id, _floor?.Id != f.Id)) MoveTileToFloor(f);
            ImGui.Separator();
            if (ImGui.MenuItem("No floor (sketch)", null, _floor is null, _floor is not null)) MoveTileToFloor(null);
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem("Undo", "Ctrl+Z", false, _historyIndex > 0)) Undo();
        if (ImGui.MenuItem("Redo", "Ctrl+Y", false, _historyIndex < _history.Count - 1)) Redo();
        if (ImGui.MenuItem("Revert to saved", null, false, _tile is not null && !_isNewTile && HasUnsaved))
            Open(Services.Defs.Get<TileDef>(_tile!.Id));
        if (_tile is not null && _isNewTile)
        {
            if (ImGui.MenuItem("Discard this new tile")) { WriteRecovery(); _tile = null; _history.Clear(); _recoveries = null; }
        }
        else if (ImGui.MenuItem("Delete this tile...", null, false, _tile is not null && Services.Defs.Exists(typeof(TileDef), _tile.Id)))
            AskDelete(Services.Defs.Get<TileDef>(_tile!.Id));
        ImGui.Separator();
        if (ImGui.MenuItem("Play this tile (World Sandbox)", null, false, _tile is not null && !_isNewTile))
        {
            if (HasUnsaved) Save();
            Services.Scenes.ResetTo(new WorldSandboxScene(_tile!.Id, _selectedCell));
        }
        ImGui.EndMenu();
    }

    private void SaveErrorPopup()
    {
        if (_saveError is not null && !ImGui.IsPopupOpen("Not saved")) ImGui.OpenPopup("Not saved");
        CenterNextWindow();
        if (!ImGui.BeginPopupModal("Not saved", ImGuiWindowFlags.AlwaysAutoResize)) return;
        Ui.Colored(Ui.Warn, "The tile was NOT saved.");
        ImGui.TextUnformatted(_saveError ?? "");
        Ui.Hint("Your work is still here (and in Recover recent work), nothing is lost.");
        if (Ui.AccentButton("OK", new Num.Vector2(120, 0))) { _saveError = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private void Popups()
    {
        NewFloorPopup();
        DeletePopup();
        DuplicatePopup();
        DeletePrefabPopup();
        DeleteWallPopup();
        DeleteFloorPopup();
        SaveErrorPopup();
        if (_askUnsaved) { ImGui.OpenPopup("Unsaved changes"); _askUnsaved = false; }
        if (!ImGui.BeginPopupModal("Unsaved changes", ImGuiWindowFlags.AlwaysAutoResize)) return;
        ImGui.Text("This tile (or its floor) has unsaved changes.");
        if (ImGui.Button("Save", new Num.Vector2(110, 0))) { if (Save()) { _pendingAfterSave?.Invoke(); _pendingAfterSave = null; } ImGui.CloseCurrentPopup(); }
        ImGui.SameLine();
        if (ImGui.Button("Discard", new Num.Vector2(110, 0))) { _pendingAfterSave?.Invoke(); _pendingAfterSave = null; ImGui.CloseCurrentPopup(); }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Num.Vector2(110, 0))) { _pendingAfterSave = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
}
