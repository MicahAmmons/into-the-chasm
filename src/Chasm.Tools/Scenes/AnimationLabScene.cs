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
/// Animation Lab: a test bench for animations. Pick a tile (the same list as the Map Editor, only
/// shown here), pick a monster, spawn it on a cell as a play monster (the out-of-combat version),
/// play its animations, and tune them: size, timing, and for frame art the layers on a timeline
/// (pictures, movement per frame, pivots, effects). Edits show live and are kept until Save writes
/// them to the animation's file (see AnimationLabScene.Editing.cs).
/// </summary>
public sealed partial class AnimationLabScene : Scene
{
    private const float PanelW = 400, MenuH = 24, TimelineH = 250;

    /// <summary>A monster standing on the tile out of combat.</summary>
    private sealed class PlayMonster
    {
        public required MonsterDef Def { get; init; }
        public required AnimationPlayer Anim { get; init; }
        public CellCoord Cell { get; set; }
        public Facing Facing { get; set; } = Facing.Right;
        public AnimState State { get; set; } = AnimState.Idle;
        /// <summary>Walking back and forth (to see trails left behind): how far along, and which way.</summary>
        public bool Pacing { get; set; }
        public float PaceAt { get; set; }
        public int PaceDir { get; set; } = 1;
        public Vector2 Feet => (Vector2)IsoGrid.CellCenter(Cell) + PaceOffset * PaceAt;
        public static readonly Vector2 PaceOffset = new(IsoGrid.HalfW * 3, IsoGrid.HalfH * 3);   // three cells down-right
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
    private bool _showFx = Environment.GetEnvironmentVariable("CHASM_SHOWFX") == "1";
    private float _speed = 1f;
    private bool _panning;
    private PlayMonster? _focusPending;   // zoom in once the view has its size (first frame)

    public AnimationLabScene(string? tileId = null) => _startTile = tileId;

    /// <summary>The timeline shows under the map while the selected monster plays frame art.</summary>
    private bool TimelineShown => _tile is not null && _selected?.Anim.State is { Tracks.Count: > 0 };

    public override void OnEnter()
    {
        ToolContext.EnsureInitialized(Services);
        Services.Canvas.ResetView();
        Services.Canvas.Region = () =>
        {
            var pp = Services.Graphics.PresentationParameters;
            if (_tile is null) return new Rectangle(0, (int)MenuH, pp.BackBufferWidth, pp.BackBufferHeight - (int)MenuH);
            int bottom = TimelineShown ? (int)TimelineH : 0;
            return new Rectangle((int)PanelW, (int)MenuH, pp.BackBufferWidth - (int)PanelW, pp.BackBufferHeight - (int)MenuH - bottom);
        };
        if (_startTile is not null && Services.Defs.TryGet<TileDef>(_startTile, out var t)) _tile = t;
        _monsterId = Services.Defs.All<MonsterDef>().FirstOrDefault(m => m.Id == "turtle")?.Id ?? Services.Defs.All<MonsterDef>().FirstOrDefault()?.Id;

        // Dev convenience for automated checks: CHASM_LAB=<monster>@<q>,<r>[:<State>[:zoom[:<frame>[:<layer index>]]]]
        if (_tile is not null && Environment.GetEnvironmentVariable("CHASM_LAB") is { Length: > 0 } lab)
        {
            var parts = lab.Split('@', ':');
            if (parts.Length >= 2 && parts[1].Split(',') is [var q, var r] && int.TryParse(q, out int qi) && int.TryParse(r, out int ri))
            {
                Spawn(parts[0], new CellCoord(qi, ri));
                _monsterId = parts[0];
                if (parts.Length >= 3 && Enum.TryParse<AnimState>(parts[2], true, out var st) && _selected is { } sel) PlayState(sel, st);
                if (parts.Length >= 4 && parts[3] == "zoom" && _selected is { } z) _focusPending = z;
                if (parts.Length >= 4 && parts[3] == "pace" && _selected is { } pm) { pm.Pacing = true; PlayState(pm, AnimState.Walk); }
                if (parts.Length >= 5 && int.TryParse(parts[4], out int fr) && _selected is { } h) { HoldAt(h, fr); _selTrack = parts.Length >= 6 && int.TryParse(parts[5], out int tr) ? tr : 2; }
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
            if (ImGui.MenuItem("Save", "Ctrl+S", false, AnyUnsaved)) SaveAll();
            if (ImGui.MenuItem("Undo", "Ctrl+Z", false, CanUndo)) Undo();
            if (ImGui.MenuItem("Redo", "Ctrl+Y", false, CanRedo)) Redo();
            ImGui.Separator();
            if (ImGui.MenuItem("Change tile...")) _tile = null;
            if (ImGui.MenuItem("Remove all monsters", null, false, _spawned.Count > 0)) { foreach (var x in _spawned) x.Anim.Puffs.Clear(); _spawned.Clear(); _selected = null; }
            ImGui.MenuItem("Grid", "F4", ref _grid);
            if (ImGui.MenuItem("Fit view", "F")) Services.Canvas.ResetView();
            if (_tile is not null && ImGui.MenuItem("Open this tile in the Map Editor")) Services.Scenes.ResetTo(new MapEditorScene(_tile.Id));
            ImGui.EndMenu();
        });

        if (_tile is null) { TilePicker(); ToolContext.Wizards.Draw(); return; }

        Panel();
        if (TimelineShown) Timeline(_selected!);
        ToolContext.Wizards.Draw();
        if (_focusPending is { } fp) { _focusPending = null; FocusOn(fp); }
        EndOfFrameEdits();
        if (!IsTop) return;

        var input = Services.Input;
        var io = ImGui.GetIO();
        if (io.KeyCtrl && !io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.S)) SaveAll();
            if (ImGui.IsKeyPressed(ImGuiKey.Z)) { if (io.KeyShift) Redo(); else Undo(); }
            if (ImGui.IsKeyPressed(ImGuiKey.Y)) Redo();
        }
        UpdateView(input);
        bool overMap = input.MouseInCanvas && !input.MouseCapturedByUi && Services.Canvas.Area.Contains(input.MouseWindow);
        _hover = overMap && IsoGrid.CellAt(input.MouseCanvas.ToNumerics()) is var c && IsoGrid.InTile(c) ? c : null;

        if (!input.KeyboardCapturedByUi)
        {
            if (input.KeyPressed(Keys.Escape)) { _placing = false; _pick = Pick.None; }
            if (input.KeyPressed(Keys.F4)) _grid = !_grid;
            if (input.KeyPressed(Keys.F) && !io.KeyCtrl) Services.Canvas.ResetView();
            if (input.KeyPressed(Keys.Delete) && _selected is not null) Remove(_selected);
        }
        if (input.RightClicked) { _placing = false; _pick = Pick.None; }
        if (input.LeftClicked && overMap && !ImGui.IsKeyDown(ImGuiKey.Space))
        {
            if (_pick != Pick.None && _selected is not null) PickOnMap(_selected, input.MouseCanvas);
            else if (_hover is { } cell)
            {
                if (_placing && _monsterId is not null) Spawn(_monsterId, cell);
                else _selected = MonsterAt(input.MouseCanvas) ?? _selected;
            }
        }

        if (!_paused) foreach (var m in _spawned) Advance(m, dt);
    }

    private void Advance(PlayMonster m, float dt)
    {
        if (m.Pacing)
        {
            const float speed = 70f;   // world pixels per second
            m.PaceAt += m.PaceDir * speed * dt / PlayMonster.PaceOffset.Length();
            if (m.PaceAt >= 1) { m.PaceAt = 1; m.PaceDir = -1; }
            if (m.PaceAt <= 0) { m.PaceAt = 0; m.PaceDir = 1; }
            m.Facing = m.PaceDir > 0 ? Facing.Right : Facing.Left;
        }
        m.Anim.Update(dt);
        // One-shot animations (attacks...) go back to idle when they've played, like in the game.
        if (_backToIdle && !m.Pacing && m.Anim.HoldFrame is null && m.State != AnimState.Idle && m.Anim.Finished) PlayState(m, AnimState.Idle);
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
        var anim = WorkingFor(def.Animation);
        _spawned.RemoveAll(x => x.Cell == cell);   // one per cell
        var m = new PlayMonster { Def = def, Anim = new AnimationPlayer(anim) { PlaceholderSize = new(90, 70), Speed = _speed, ShowEffectLayers = _showFx }, Cell = cell };
        // Mist looks: the monster's home floor (or the floor of the tile it's on), the current floor, or a fixed preset.
        m.Anim.MistLooks = e => MistMaterials.Resolve(e, def.HomeFloor, _tile?.Floor, Services.Defs);
        _spawned.Add(m);
        _selected = m;
        _selTrack = -1;
    }

    private void Remove(PlayMonster m)
    {
        m.Anim.Puffs.Clear();
        _spawned.Remove(m);
        if (_selected == m) _selected = _spawned.LastOrDefault();
    }

    private PlayMonster? MonsterAt(Vector2 canvasPos)
    {
        var cell = IsoGrid.CellAt(canvasPos.ToNumerics());
        return _spawned.FirstOrDefault(m => m.Cell == cell)
            ?? _spawned.OrderByDescending(m => m.Cell.Q + m.Cell.R)
                .FirstOrDefault(m => Vector2.Distance(m.Feet - new Vector2(0, 30), canvasPos) < 60);
    }

    /// <summary>Close up (4x) with the monster in the middle of the view.</summary>
    private void FocusOn(PlayMonster m, float zoom = 4f)
    {
        var canvas = Services.Canvas;
        var at = m.Feet - new Vector2(0, 40);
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
        m.Anim.HoldFrame = null;
        m.Anim.Play(state, restart: true);
    }

    /// <summary>Starts every monster using <paramref name="def"/> again (after timing / frame changes).</summary>
    private void Restart(AnimationDef def)
    {
        foreach (var m in _spawned.Where(m => m.Anim.Def == def))
        {
            int? hold = m.Anim.HoldFrame;
            m.Anim.Speed = _speed;
            m.Anim.Play(m.State, restart: true);
            if (hold is int h) m.Anim.HoldFrame = Math.Clamp(h, 0, Math.Max(0, (m.Anim.State?.FrameCount ?? 1) - 1));
        }
    }

    // ------------------------------------------------------------------ panels

    private void TilePicker()
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(io.DisplaySize / 2, ImGuiCond.Always, new Num.Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(Ui.FitSize(620, 720));
        ImGui.Begin("##labstart", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar);
        Ui.Title("Animation Lab");
        Ui.Hint("Try out and tune animations on a real tile. Pick a tile to stand them on (it's only shown here, not edited).");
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
        ImGui.Begin("##labpanel", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);

        SaveBar();

        Ui.Colored(Ui.Muted, "Tile");
        ImGui.SameLine();
        ImGui.TextUnformatted(_tile!.DisplayName);
        ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 80);
        if (ImGui.Button("Change...", new Num.Vector2(80, 0))) _tile = null;

        Ui.Section("Monsters");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ms", "search...", ref _monsterSearch, 60);
        ImGui.BeginChild("mlist", new Num.Vector2(0, 120), ImGuiChildFlags.Borders);
        foreach (var m in Services.Defs.All<MonsterDef>().OrderBy(m => m.DisplayName)
                     .Where(m => _monsterSearch.Length == 0 || m.DisplayName.Contains(_monsterSearch, StringComparison.OrdinalIgnoreCase) || m.Id.Contains(_monsterSearch, StringComparison.OrdinalIgnoreCase)))
        {
            bool hasArt = Services.Defs.Exists(typeof(AnimationDef), m.Animation);
            if (ImGui.Selectable($"{m.DisplayName}{(hasArt ? "" : "   (no animation yet)")}##{m.Id}", _monsterId == m.Id)) _monsterId = m.Id;
        }
        ImGui.EndChild();

        if (_monsterId is null) ImGui.BeginDisabled();
        if (_placing ? ImGui.Button("Placing... (click a cell, right-click to stop)", new Num.Vector2(-1, 34))
                     : Ui.AccentButton("Spawn Play Monster", new Num.Vector2(-1, 34)))
            _placing = !_placing;
        if (_monsterId is null) ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("A play monster is the out-of-combat version: the one that stands and wanders on a tile.\nClick cells to put them down (one per cell).");

        if (_spawned.Count > 0)
        {
            Ui.Section("On the tile");
            foreach (var m in _spawned.ToList())
            {
                ImGui.PushID(m.GetHashCode());
                float w = ImGui.GetContentRegionAvail().X;
                if (ImGui.Selectable($"{m.Def.DisplayName}  ({m.Cell.Q},{m.Cell.R})", m == _selected, ImGuiSelectableFlags.None, new Num.Vector2(w - 34, 0))) { _selected = m; _selTrack = -1; }
                ImGui.SameLine(w - 22);
                if (ImGui.SmallButton("x")) Remove(m);
                ImGui.PopID();
            }
        }

        if (_selected is { } sel) MonsterControls(sel);

        Ui.Section("View");
        ShaderTestRow();
        MistDrawRow();
        Ui.Colored(Ui.Muted, $"Puffs alive: {Chasm.Game.Animation.Puffs.Alive} (at most {Chasm.Game.Animation.Puffs.MaxAlive})");
        if (ImGui.Checkbox("Show effect layers", ref _showFx)) foreach (var sp in _spawned) sp.Anim.ShowEffectLayers = _showFx;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Draw the fx_ layers (where smoke, trails and puffs come from) in see-through red.");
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
        const float label = 70;
        Ui.Colored(Ui.Muted, m.Def.HomeFloor is int hf0 ? $"Home floor {hf0} (its mist comes from there)" : "No home floor set: its mist comes from the floor it's on");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Set the home floor on the monster (Edit monster...).");

        // Preview only (not saved): facing and playback speed.
        ImGui.TextUnformatted("Faces"); ImGui.SameLine(label);
        if (ImGui.RadioButton("Left", m.Facing == Facing.Left)) m.Facing = Facing.Left;
        ImGui.SameLine();
        if (ImGui.RadioButton("Right", m.Facing == Facing.Right)) m.Facing = Facing.Right;
        ImGui.TextUnformatted("Speed"); ImGui.SameLine(label);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##speed", ref _speed, 0.1f, 2f, "%.2fx  (preview)"))
            foreach (var s in _spawned) { s.Anim.Speed = _speed; s.Anim.Play(s.State, restart: true); }
        // Saved with the animation.
        ImGui.TextUnformatted("Size"); ImGui.SameLine(label);
        float size = def.Scale;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##size", ref size, 0.05f, 4f, "%.2fx", ImGuiSliderFlags.Logarithmic)) { def.Scale = size; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Draw size of every animation of this monster. Saved with the animation.");

        AnimationButtons(m, def);

        ImGui.Spacing();
        string where = m.Anim.HoldFrame is int hf ? $"holding frame {hf + 1}" : $"frame {m.Anim.Position + 1}";
        ImGui.TextUnformatted($"Playing {m.Anim.Playing}, {where}{(m.Anim.Finished ? "  (finished)" : "")}");
        if (ImGui.Button(_paused || m.Anim.HoldFrame is not null ? "Play" : "Pause", new Num.Vector2(70, 0)))
        {
            if (m.Anim.HoldFrame is not null) { m.Anim.HoldFrame = null; _paused = false; }
            else _paused = !_paused;
        }
        ImGui.SameLine();
        if (ImGui.Button("Step", new Num.Vector2(70, 0)))
        {
            if (m.Anim.HoldFrame is int h2) HoldAt(m, (h2 + 1) % Math.Max(1, m.Anim.State?.FrameCount ?? 1));
            else
            {
                _paused = true;
                var st = m.Anim.State;
                int ms = st is { Tracks.Count: > 0 } ? st.FrameDurationMs : st?.Layers.FirstOrDefault()?.FrameDurationMs ?? 100;
                foreach (var s in _spawned) Advance(s, ms / 1000f / Math.Max(0.01f, _speed));
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("One frame forward.");
        ImGui.SameLine();
        if (ImGui.Button("Restart", new Num.Vector2(70, 0))) PlayState(m, m.State);
        ImGui.SameLine();
        if (ImGui.Button("Zoom in")) FocusOn(m);
        ImGui.Checkbox("Back to Idle after one-shot animations", ref _backToIdle);
        bool pace = m.Pacing;
        if (ImGui.Checkbox("Walk back and forth", ref pace))
        {
            m.Pacing = pace;
            m.PaceAt = 0; m.PaceDir = 1;
            PlayState(m, pace ? AnimState.Walk : AnimState.Idle);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Walks three cells and back, playing Walk: to see puffs and trails left behind.");

        if (m.Anim.State is { } state)
        {
            if (state.Tracks.Count > 0) FrameArtInspector(m, def, state);
            if (state.Layers.Count > 0) SheetLayers(m, def, state);
        }
        FeetAndKind(m, def);
        ImGui.Spacing();
        if (ImGui.Button("Edit monster...")) ToolContext.Wizards.OpenEdit(m.Def);
    }

    // ------------------------------------------------------------------ shader test

    private const string TestShader = "ShaderTest";
    private bool _shaderTest = Environment.GetEnvironmentVariable("CHASM_SHADERTEST") == "1";   // dev: start with it on

    /// <summary>Draws the monsters through the test shader (a cyan ripple) to prove shaders compile and load.</summary>
    private void ShaderTestRow()
    {
        ImGui.Checkbox("Shader test", ref _shaderTest);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Draws the monsters through a test shader: a sideways ripple and a pulsing cyan glow.\nIf you see that, shaders work.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reload shaders")) Services.Shaders.Reload();
        if (!_shaderTest) return;
        bool ok = Services.Shaders.Get(TestShader) is not null;
        if (ok) Ui.Colored(new Num.Vector4(0.55f, 0.95f, 0.6f, 1), "Shader loaded: the monsters should ripple and glow cyan.");
        else Ui.ColoredWrapped(new Num.Vector4(1f, 0.6f, 0.4f, 1), Services.Shaders.Problem(TestShader) ?? "Shader missing.");
    }

    private bool _mistOnGpu = Environment.GetEnvironmentVariable("CHASM_MISTCPU") != "1";   // dev: CHASM_MISTCPU=1 starts on the CPU stand-in

    /// <summary>Which way the mist is drawn: the Mist shader (fast) or the CPU stand-in (same look, slower).</summary>
    private void MistDrawRow()
    {
        var shader = Services.Shaders.Get("Mist");
        if (shader is null) ImGui.BeginDisabled();
        bool gpu = _mistOnGpu && shader is not null;
        if (ImGui.Checkbox("Mist on the graphics card", ref gpu)) _mistOnGpu = gpu;
        if (shader is null) ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(shader is null
                ? "The Mist shader isn't compiled yet (" + Services.Shaders.Problem("Mist") + ")\nThe CPU stand-in draws it meanwhile: same look, slower."
                : "Off: the CPU stand-in draws the mist instead (same look, slower). For comparing.");
        if (shader is null) { ImGui.SameLine(); Ui.Colored(Ui.Muted, "(CPU stand-in)"); }
        foreach (var m in _spawned) m.Anim.MistShader = gpu ? shader : null;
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
        if (_hover is { } h && _pick == Pick.None)
            TileRenderer.QueueCell(_queue, s, h, _placing ? new Color(120, 230, 140) * 0.55f : Color.White * 0.15f);
        if (_selected is { } sel)
            _queue.Add(RenderLayer.Ground, 0, b => s.Draw.DiamondOutline(b, sel.Feet, IsoGrid.CellWidth - 8, IsoGrid.CellHeight - 4, new Color(255, 220, 120), 2));
        var test = _shaderTest ? s.Shaders.Get(TestShader) : null;
        test?.Parameters["Time"]?.SetValue((float)s.TotalTime);
        foreach (var m in _spawned)
            m.Anim.Draw(_queue, s.Textures, s.Draw, m.Feet, m.Facing, Color.White, m.Def.DisplayName, effect: test);
        if (_selected is { } se) QueueMarkers(se);
        _queue.Flush(batch);
    }
}
