using Chasm.Core.Animation;
using Chasm.Core.Combat;
using Chasm.Core.Grid;
using Chasm.Core.World;
using Chasm.Game.Animation;
using Chasm.Game.Rendering;
using Chasm.Game.Scenes;
using Chasm.Game.World;
using Chasm.Tools.ImGuiHost;
using Chasm.Tools.MapEditor;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Num = System.Numerics;

namespace Chasm.Tools.Scenes;

/// <summary>
/// Animation Lab: a test bench for monster animations. Pick a tile (the same list as the Map Editor,
/// but read-only here), pick a monster, spawn it on a cell as a play monster (the out-of-combat
/// version), then play any of its animations from buttons, turn it, slow it down, pause and step.
/// Nothing here is saved.
/// </summary>
public sealed class AnimationLabScene : Scene
{
    private const float PanelW = 380, MenuH = 24;

    /// <summary>A monster standing on the tile out of combat.</summary>
    private sealed class PlayMonster
    {
        public required MonsterDef Def { get; init; }
        public required AnimationPlayer Anim { get; init; }
        public CellCoord Cell { get; set; }
        public Facing Facing { get; set; } = Facing.Right;
        public AnimState State { get; set; } = AnimState.Idle;
    }

    private readonly string? _startTile;
    private TileDef? _tile;
    private string _tileSearch = "", _monsterSearch = "";
    private string? _monsterId;
    private bool _placing;
    private readonly List<PlayMonster> _spawned = new();
    private PlayMonster? _selected;
    private CellCoord? _hover;
    private readonly RenderQueue _queue = new();

    private bool _grid = true, _paused, _backToIdle = true;
    private float _speed = 1f;
    private bool _panning;
    private PlayMonster? _focusPending;   // zoom in once the view has its size (first frame)

    public AnimationLabScene(string? tileId = null) => _startTile = tileId;

    public override void OnEnter()
    {
        ToolContext.EnsureInitialized(Services);
        Services.Canvas.ResetView();
        Services.Canvas.Region = () =>
        {
            var pp = Services.Graphics.PresentationParameters;
            return _tile is null
                ? new Rectangle(0, (int)MenuH, pp.BackBufferWidth, pp.BackBufferHeight - (int)MenuH)
                : new Rectangle((int)PanelW, (int)MenuH, pp.BackBufferWidth - (int)PanelW, pp.BackBufferHeight - (int)MenuH);
        };
        if (_startTile is not null && Services.Defs.TryGet<TileDef>(_startTile, out var t)) _tile = t;
        _monsterId = Services.Defs.All<MonsterDef>().OrderBy(m => m.DisplayName).FirstOrDefault(m => m.Id == "turtle")?.Id
            ?? Services.Defs.All<MonsterDef>().FirstOrDefault()?.Id;

        // Dev convenience for automated checks: CHASM_LAB=<monster>@<q>,<r>[:<State>[:zoom]]
        if (_tile is not null && Environment.GetEnvironmentVariable("CHASM_LAB") is { Length: > 0 } lab)
        {
            var parts = lab.Split('@', ':');
            if (parts.Length >= 2 && parts[1].Split(',') is [var q, var r] && int.TryParse(q, out int qi) && int.TryParse(r, out int ri))
            {
                Spawn(parts[0], new CellCoord(qi, ri));
                if (parts.Length >= 3 && Enum.TryParse<AnimState>(parts[2], true, out var st) && _selected is { } sel) PlayState(sel, st);
                if (parts.Length >= 4 && parts[3] == "zoom" && _selected is { } z) _focusPending = z;
            }
        }
    }

    public override void OnExit()
    {
        Services.Canvas.Region = null;
        Services.Canvas.ResetView();
    }

    // ------------------------------------------------------------------ update

    public override void Update(float dt)
    {
        ToolContext.MenuBar(Services, _tile is null ? "Animation Lab" : $"Animation Lab - {_tile.DisplayName}", () =>
        {
            if (!ImGui.BeginMenu("Lab")) return;
            if (ImGui.MenuItem("Change tile...")) _tile = null;
            if (ImGui.MenuItem("Remove all monsters", null, false, _spawned.Count > 0)) { _spawned.Clear(); _selected = null; }
            ImGui.MenuItem("Grid", "F4", ref _grid);
            if (ImGui.MenuItem("Fit view", "F")) Services.Canvas.ResetView();
            if (_tile is not null && ImGui.MenuItem("Open this tile in the Map Editor")) Services.Scenes.ResetTo(new MapEditorScene(_tile.Id));
            ImGui.EndMenu();
        });

        if (_tile is null) { TilePicker(); ToolContext.Wizards.Draw(); return; }

        Panel();
        ToolContext.Wizards.Draw();
        if (_focusPending is { } fp) { _focusPending = null; FocusOn(fp); }
        if (!IsTop) return;

        var input = Services.Input;
        UpdateView(input);
        bool overMap = input.MouseInCanvas && !input.MouseCapturedByUi && Services.Canvas.Area.Contains(input.MouseWindow);
        _hover = overMap && IsoGrid.CellAt(input.MouseCanvas.ToNumerics()) is var c && IsoGrid.InTile(c) ? c : null;

        if (!input.KeyboardCapturedByUi)
        {
            if (input.KeyPressed(Keys.Escape)) _placing = false;
            if (input.KeyPressed(Keys.F4)) _grid = !_grid;
            if (input.KeyPressed(Keys.F)) Services.Canvas.ResetView();
            if (input.KeyPressed(Keys.Delete) && _selected is not null) Remove(_selected);
        }
        if (input.RightClicked) _placing = false;
        if (input.LeftClicked && !ImGui.IsKeyDown(ImGuiKey.Space) && _hover is { } cell)
        {
            if (_placing && _monsterId is not null) Spawn(_monsterId, cell);
            else _selected = MonsterAt(input.MouseCanvas) ?? _selected;
        }

        if (!_paused) foreach (var m in _spawned) Advance(m, dt);
    }

    private void Advance(PlayMonster m, float dt)
    {
        m.Anim.Update(dt);
        // One-shot animations (attacks...) go back to idle when they've played, like in the game.
        if (_backToIdle && m.State != AnimState.Idle && m.Anim.Finished) PlayState(m, AnimState.Idle);
    }

    /// <summary>Zoom (Ctrl + scroll / pinch, + and -) and pan (scroll, middle drag, Space + drag).</summary>
    private void UpdateView(Game.Input.InputState input)
    {
        var canvas = Services.Canvas;
        bool over = canvas.Area.Contains(input.MouseWindow) && !input.MouseCapturedByUi;
        int wheel = over ? input.ScrollDelta : 0, hwheel = over ? input.HorizontalScrollDelta : 0;
        if (ImGui.GetIO().KeyCtrl) { if (wheel != 0) canvas.ZoomAround(input.MouseWindow, canvas.Zoom * MathF.Pow(1.0018f, wheel)); }
        else if (wheel != 0 || hwheel != 0) { canvas.Pan += new Vector2(-hwheel * 0.6f, wheel * 0.6f); canvas.UpdateDestination(); }
        if (!input.KeyboardCapturedByUi)
        {
            if (input.KeyPressed(Keys.OemPlus) || input.KeyPressed(Keys.Add)) canvas.ZoomAround(canvas.Area.Center, canvas.Zoom * 1.25f);
            if (input.KeyPressed(Keys.OemMinus) || input.KeyPressed(Keys.Subtract)) canvas.ZoomAround(canvas.Area.Center, canvas.Zoom / 1.25f);
        }
        bool spaceDrag = !ImGui.GetIO().WantTextInput && ImGui.IsKeyDown(ImGuiKey.Space) && input.LeftHeld;
        _panning = (spaceDrag || input.MiddleHeld) && (over || _panning);
        if (_panning) { canvas.Pan += input.MouseDelta.ToVector2(); canvas.UpdateDestination(); }
    }

    // ------------------------------------------------------------------ monsters

    private void Spawn(string monsterId, CellCoord cell)
    {
        if (!Services.Defs.TryGet<MonsterDef>(monsterId, out var def)) return;
        Services.Defs.TryGet<AnimationDef>(def.Animation, out var anim);
        // Replace whatever stands on that cell.
        _spawned.RemoveAll(x => x.Cell == cell);
        var m = new PlayMonster { Def = def, Anim = new AnimationPlayer(anim) { PlaceholderSize = new(90, 70), Speed = _speed }, Cell = cell };
        _spawned.Add(m);
        _selected = m;
    }

    private void Remove(PlayMonster m)
    {
        _spawned.Remove(m);
        if (_selected == m) _selected = _spawned.LastOrDefault();
    }

    private PlayMonster? MonsterAt(Vector2 canvasPos)
    {
        var cell = IsoGrid.CellAt(canvasPos.ToNumerics());
        return _spawned.FirstOrDefault(m => m.Cell == cell)
            ?? _spawned.OrderByDescending(m => m.Cell.Q + m.Cell.R)
                .FirstOrDefault(m => Vector2.Distance((Vector2)IsoGrid.CellCenter(m.Cell) - new Vector2(0, 30), canvasPos) < 60);
    }

    /// <summary>Close up (4x) with the monster in the middle of the view.</summary>
    private void FocusOn(PlayMonster m, float zoom = 4f)
    {
        var canvas = Services.Canvas;
        var at = (Vector2)IsoGrid.CellCenter(m.Cell) - new Vector2(0, 30);
        canvas.Zoom = zoom;
        canvas.Pan = Vector2.Zero;
        canvas.UpdateDestination();
        canvas.Pan = canvas.Area.Center.ToVector2() - canvas.CanvasToWindow(at);
        canvas.UpdateDestination();
    }

    private void PlayState(PlayMonster m, AnimState state)
    {
        m.State = state;
        m.Anim.Speed = _speed;
        m.Anim.Play(state, restart: true);
    }

    // ------------------------------------------------------------------ panels

    private void TilePicker()
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(io.DisplaySize / 2, ImGuiCond.Always, new Num.Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(Ui.FitSize(620, 720));
        ImGui.Begin("##labstart", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar);
        Ui.Title("Animation Lab");
        Ui.Hint("Try out monster animations on a real tile. Pick a tile to stand them on (it's only shown here, not edited).");
        Ui.Section("Pick a tile");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "search by name or id...", ref _tileSearch, 80);
        ImGui.BeginChild("list", new Num.Vector2(0, 0), ImGuiChildFlags.Borders);
        TilePickerList.Draw(Services, t => { _tile = t; Services.Canvas.ResetView(); }, _tileSearch);
        ImGui.EndChild();
        ImGui.End();
    }

    private void Panel()
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new Num.Vector2(0, MenuH));
        ImGui.SetNextWindowSize(new Num.Vector2(PanelW, io.DisplaySize.Y - MenuH));
        ImGui.Begin("##labpanel", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);

        Ui.Colored(Ui.Muted, "Tile");
        ImGui.SameLine();
        ImGui.TextUnformatted(_tile!.DisplayName);
        ImGui.SameLine(PanelW - 96);
        if (ImGui.Button("Change...", new Num.Vector2(80, 0))) _tile = null;

        Ui.Section("Monsters");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ms", "search...", ref _monsterSearch, 60);
        ImGui.BeginChild("mlist", new Num.Vector2(0, 150), ImGuiChildFlags.Borders);
        foreach (var m in Services.Defs.All<MonsterDef>().OrderBy(m => m.DisplayName)
                     .Where(m => _monsterSearch.Length == 0 || m.DisplayName.Contains(_monsterSearch, StringComparison.OrdinalIgnoreCase) || m.Id.Contains(_monsterSearch, StringComparison.OrdinalIgnoreCase)))
        {
            bool hasArt = Services.Defs.Exists(typeof(AnimationDef), m.Animation);
            if (ImGui.Selectable($"{m.DisplayName}{(hasArt ? "" : "   (no animation yet)")}##{m.Id}", _monsterId == m.Id)) _monsterId = m.Id;
        }
        ImGui.EndChild();

        if (_monsterId is null) ImGui.BeginDisabled();
        if (_placing ? ImGui.Button("Placing... (click a cell, right-click to stop)", new Num.Vector2(-1, 36))
                     : Ui.AccentButton("Spawn Play Monster", new Num.Vector2(-1, 36)))
            _placing = !_placing;
        if (_monsterId is null) ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("A play monster is the out-of-combat version: the one that stands and wanders on a tile.\nClick cells to put them down (one per cell).");

        if (_spawned.Count > 0)
        {
            Ui.Section("On the tile");
            foreach (var m in _spawned.ToList())
            {
                ImGui.PushID(m.GetHashCode());
                if (ImGui.Selectable($"{m.Def.DisplayName}  ({m.Cell.Q},{m.Cell.R})", m == _selected, ImGuiSelectableFlags.None, new Num.Vector2(PanelW - 70, 0))) _selected = m;
                ImGui.SameLine(PanelW - 46);
                if (ImGui.SmallButton("x")) Remove(m);
                ImGui.PopID();
            }
        }

        if (_selected is { } sel) MonsterControls(sel);

        Ui.Section("View");
        ImGui.Checkbox("Grid (F4)", ref _grid);
        ImGui.SameLine();
        if (ImGui.Button("Fit (F)")) Services.Canvas.ResetView();
        Ui.Hint("Ctrl + scroll (or pinch) zooms, scroll / middle-drag / Space + drag pans.");
        ImGui.End();
    }

    private void MonsterControls(PlayMonster m)
    {
        Ui.Section($"Play monster: {m.Def.DisplayName}");
        var def = m.Anim.Def;
        if (def is null)
        {
            Ui.Hint($"No animation yet ('{m.Def.Animation}' doesn't exist). It shows as a labelled box. Give the monster an animation in the Content Browser.");
            if (ImGui.Button("Edit monster...")) ToolContext.Wizards.OpenEdit(m.Def);
            return;
        }

        // A button for every animation it has.
        ImGui.TextUnformatted("Animations");
        float x = 0, avail = ImGui.GetContentRegionAvail().X;
        foreach (var st in def.States.Where(s => s.Layers.Count > 0))
        {
            string label = st.State.ToString();
            float w = ImGui.CalcTextSize(label).X + 24;
            if (x > 0 && x + w <= avail) ImGui.SameLine(); else x = 0;
            bool on = m.Anim.Playing == st.State;
            if (on) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button(label, new Num.Vector2(w, 30))) PlayState(m, st.State);
            if (on) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{st.Layers.Count} layer(s), {st.Layers[0].FrameCount} frames, {st.Layers[0].FrameDurationMs} ms each{(st.Layers[0].Loop ? ", loops" : ", plays once")}");
            x += w + ImGui.GetStyle().ItemSpacing.X;
        }
        var missing = Enum.GetValues<AnimState>().Where(s => def.Find(s) is not { Layers.Count: > 0 }).ToList();
        if (missing.Count > 0)
        {
            ImGui.TextDisabled("Not made yet (falls back):");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", missing.Select(s => $"{s} -> plays {AnimationRules.Resolve(def, s)}")));
            ImGui.TextWrapped(string.Join(", ", missing));
        }

        ImGui.Spacing();
        ImGui.TextUnformatted($"Playing {m.Anim.Playing}, frame {m.Anim.Position + 1}{(m.Anim.Finished ? "  (finished)" : "")}");

        ImGui.Spacing();
        ImGui.TextUnformatted("Faces"); ImGui.SameLine(80);
        if (ImGui.RadioButton("Left", m.Facing == Facing.Left)) m.Facing = Facing.Left;
        ImGui.SameLine();
        if (ImGui.RadioButton("Right", m.Facing == Facing.Right)) m.Facing = Facing.Right;

        ImGui.TextUnformatted("Speed"); ImGui.SameLine(80);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##speed", ref _speed, 0.1f, 2f, "%.2fx"))
            foreach (var s in _spawned) PlayState(s, s.State);   // the clocks take the speed when they start
        if (ImGui.Button(_paused ? "Play" : "Pause", new Num.Vector2(80, 0))) _paused = !_paused;
        ImGui.SameLine();
        if (ImGui.Button("Step", new Num.Vector2(80, 0)))
        {
            _paused = true;
            var first = def.Find(m.Anim.Playing ?? AnimState.Idle)?.Layers.FirstOrDefault();
            float step = (first?.FrameDurationMs ?? 100) / 1000f / Math.Max(0.01f, _speed);
            foreach (var s in _spawned) Advance(s, step);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("One frame forward (pauses).");
        ImGui.SameLine();
        if (ImGui.Button("Restart", new Num.Vector2(80, 0))) PlayState(m, m.State);
        ImGui.Checkbox("Back to Idle after one-shot animations", ref _backToIdle);

        if (ImGui.CollapsingHeader("Layers"))
        {
            var st = def.Find(m.Anim.Playing ?? AnimState.Idle);
            if (st is not null)
                for (int i = 0; i < st.Layers.Count; i++)
                {
                    var l = st.Layers[i];
                    ImGui.TextWrapped($"{i + 1}. {Path.GetFileName(l.Texture)} row {l.Row}: {l.FrameCount} x {l.FrameWidth}x{l.FrameHeight}, {l.FrameDurationMs} ms"
                        + $"{(l.Loop ? ", loop" : "")}{(l.PingPong ? ", ping-pong" : "")}{(l.Reverse ? ", reversed" : "")}{(l.Crossfade ? ", crossfade" : "")}");
                }
        }
        if (ImGui.Button("Zoom in on it")) FocusOn(m);
        ImGui.SameLine();
        if (ImGui.Button("Edit animation...")) ToolContext.Wizards.OpenEdit(def);
        ImGui.SameLine();
        if (ImGui.Button("Edit monster...")) ToolContext.Wizards.OpenEdit(m.Def);
    }

    // ------------------------------------------------------------------ draw

    public override void Draw(SpriteBatch batch)
    {
        var s = Services;
        if (_tile is null)
        {
            batch.Begin();
            s.Draw.Rect(batch, new Rectangle(0, 0, 1920, 1080), new Color(18, 20, 30));
            batch.End();
            return;
        }
        TileRenderer.QueueLayers(_queue, s, _tile);
        if (_grid) TileRenderer.QueueWalkGrid(_queue, s, _tile, 0.35f);
        if (_hover is { } h)
            TileRenderer.QueueCell(_queue, s, h, _placing ? new Color(120, 230, 140) * 0.55f : Color.White * 0.15f);
        if (_selected is { } sel)
            _queue.Add(RenderLayer.Ground, 0, b => s.Draw.DiamondOutline(b, IsoGrid.CellCenter(sel.Cell), IsoGrid.CellWidth - 8, IsoGrid.CellHeight - 4, new Color(255, 220, 120), 2));
        foreach (var m in _spawned)
            m.Anim.Draw(_queue, s.Textures, s.Draw, IsoGrid.CellCenter(m.Cell), m.Facing, Color.White, m.Def.DisplayName);
        _queue.Flush(batch);
    }
}
