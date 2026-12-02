using Chasm.Core.Animation;
using Chasm.Core.Serialization;
using Chasm.Game.Animation;
using Chasm.Game.Rendering;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Microsoft.Xna.Framework;
using Num = System.Numerics;

namespace Chasm.Tools.Scenes;

/// <summary>
/// Animation Lab, editing: every animation shown in the lab is a working copy. Edits change it (and
/// what's on screen) straight away; Save writes it to content/defs/animations/&lt;id&gt;.json, which is
/// what the game draws from. Undo / redo per animation. Working copies are kept while the tools run,
/// so leaving the lab doesn't lose unsaved edits.
///
/// Frame art is edited on the timeline (layers down, frames across) plus the inspector on the left:
/// the selected layer (name, follows, opacity, pivot, effects, order) and the selected frame
/// (picture, move, turn, size).
/// </summary>
public sealed partial class AnimationLabScene
{
    private static readonly Dictionary<string, AnimationDef> Working = new();
    private static readonly Dictionary<string, string> SavedJson = new();      // as on disk
    private static readonly Dictionary<string, string> CommittedJson = new();  // last undo point
    private static readonly Dictionary<string, Stack<string>> UndoStacks = new(), RedoStacks = new();

    private readonly HashSet<AnimationDef> _edited = new();
    private string? _savedNote;
    private float _savedNoteTime;

    private int _selTrack = -1, _selFrame;
    private enum Pick { None, Pivot, Feet }
    private Pick _pick;

    private static string Json(AnimationDef d) => ChasmJson.Serialize(d, typeof(AnimationDef));

    /// <summary>The lab's working copy of an animation (made from the saved one the first time).</summary>
    private AnimationDef? WorkingFor(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (Working.TryGetValue(id, out var w)) return w;
        if (!Services.Defs.TryGet<AnimationDef>(id, out var saved)) return null;
        w = ChasmJson.Clone(saved);
        Working[id] = w;
        SavedJson[id] = CommittedJson[id] = Json(w);
        UndoStacks[id] = new(); RedoStacks[id] = new();
        return w;
    }

    /// <summary>Marks an edit. <paramref name="restart"/>: timing or frames changed, so the players start over.</summary>
    private void Edited(AnimationDef def, bool restart = false)
    {
        _edited.Add(def);
        if (restart) Restart(def);
    }

    /// <summary>Once nothing is being dragged or typed, each edited animation becomes an undo point.</summary>
    private void EndOfFrameEdits(bool force = false)
    {
        if (_edited.Count == 0 || (!force && ImGui.IsAnyItemActive())) return;
        foreach (var def in _edited)
        {
            if (!CommittedJson.TryGetValue(def.Id, out var before)) continue;
            string now = Json(def);
            if (now == before) continue;
            UndoStacks[def.Id].Push(before);
            RedoStacks[def.Id].Clear();
            CommittedJson[def.Id] = now;
        }
        _edited.Clear();
    }

    private bool IsUnsaved(string id) => CommittedJson.TryGetValue(id, out var c) && SavedJson.TryGetValue(id, out var s) && c != s;
    private bool AnyUnsaved => _edited.Count > 0 || Working.Keys.Any(IsUnsaved);
    private AnimationDef? CurrentDef => _selected?.Anim.Def;
    private bool CanUndo => CurrentDef is { } d && UndoStacks.TryGetValue(d.Id, out var u) && u.Count > 0;
    private bool CanRedo => CurrentDef is { } d && RedoStacks.TryGetValue(d.Id, out var r) && r.Count > 0;

    private void SaveAll()
    {
        EndOfFrameEdits(force: true);
        var names = new List<string>();
        foreach (var (id, def) in Working)
        {
            if (!IsUnsaved(id)) continue;
            Services.Defs.Save(ChasmJson.Clone(def));
            SavedJson[id] = CommittedJson[id];
            names.Add(def.DisplayName);
        }
        _savedNote = names.Count == 0 ? "Nothing to save." : $"Saved {string.Join(", ", names)}.";
        _savedNoteTime = 4;
    }

    private void Undo() => Step(UndoStacks, RedoStacks);
    private void Redo() => Step(RedoStacks, UndoStacks);

    private void Step(Dictionary<string, Stack<string>> from, Dictionary<string, Stack<string>> to)
    {
        EndOfFrameEdits(force: true);
        if (CurrentDef is not { } def || !from.TryGetValue(def.Id, out var stack) || stack.Count == 0) return;
        to[def.Id].Push(CommittedJson[def.Id]);
        CommittedJson[def.Id] = stack.Pop();
        Replace(def, ChasmJson.Deserialize<AnimationDef>(CommittedJson[def.Id])!);
    }

    /// <summary>Swaps a working copy for another version (undo, revert), keeping what each monster is doing.</summary>
    private void Replace(AnimationDef old, AnimationDef now)
    {
        Working[old.Id] = now;
        foreach (var m in _spawned.Where(m => m.Anim.Def == old))
        {
            int? hold = m.Anim.HoldFrame;
            m.Anim.SetDef(now);
            m.Anim.Play(m.State, restart: true);
            if (hold is int h) m.Anim.HoldFrame = Math.Clamp(h, 0, Math.Max(0, (m.Anim.State?.FrameCount ?? 1) - 1));
        }
        _selTrack = Math.Min(_selTrack, (_selected?.Anim.State?.Tracks.Count ?? 0) - 1);
    }

    private void Revert(AnimationDef def)
    {
        EndOfFrameEdits(force: true);
        UndoStacks[def.Id].Push(CommittedJson[def.Id]);
        RedoStacks[def.Id].Clear();
        CommittedJson[def.Id] = SavedJson[def.Id];
        Replace(def, ChasmJson.Deserialize<AnimationDef>(SavedJson[def.Id])!);
    }

    // ------------------------------------------------------------------ save bar

    private void SaveBar()
    {
        bool unsaved = AnyUnsaved;
        if (!unsaved) ImGui.BeginDisabled();
        if (Ui.AccentButton(unsaved ? "Save  (Ctrl+S)" : "Saved", new Num.Vector2(ImGui.GetContentRegionAvail().X - 116, 30))) SaveAll();
        if (!unsaved) ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Writes the animations you changed to their files (content/defs/animations). The game draws from those.");
        ImGui.SameLine(0, 4);
        if (!CanUndo) ImGui.BeginDisabled();
        if (ImGui.Button("Undo", new Num.Vector2(54, 30))) Undo();
        if (!CanUndo) ImGui.EndDisabled();
        ImGui.SameLine(0, 4);
        if (!CanRedo) ImGui.BeginDisabled();
        if (ImGui.Button("Redo", new Num.Vector2(54, 30))) Redo();
        if (!CanRedo) ImGui.EndDisabled();
        var dirty = Working.Where(kv => IsUnsaved(kv.Key)).Select(kv => kv.Value).ToList();
        if (dirty.Count > 0)
        {
            Ui.Colored(new Num.Vector4(1f, 0.75f, 0.35f, 1), "Unsaved: " + string.Join(", ", dirty.Select(d => d.DisplayName)));
            if (CurrentDef is { } cur && IsUnsaved(cur.Id))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Revert")) Revert(cur);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Throw away the unsaved changes to {cur.DisplayName} (Undo brings them back).");
            }
        }
        if (_savedNoteTime > 0 && _savedNote is not null)
        {
            _savedNoteTime -= ImGui.GetIO().DeltaTime;
            Ui.Colored(new Num.Vector4(0.55f, 0.95f, 0.6f, 1), _savedNote);
        }
        ImGui.Spacing();
    }

    // ------------------------------------------------------------------ animations

    private void AnimationButtons(PlayMonster m, AnimationDef def)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Animations");
        float x = 0, avail = ImGui.GetContentRegionAvail().X;
        var required = AnimationKinds.Required(def.Kind);
        var shown = def.States.Where(s => s.HasArt).Select(s => s.State).ToList();
        foreach (var r in required) if (!shown.Contains(r)) shown.Add(r);
        foreach (var st in shown.OrderBy(s => (int)s))
        {
            var sd = def.Find(st);
            bool has = sd is { HasArt: true };
            string label = has ? st.ToString() : $"{st} (= Idle)";
            float w = ImGui.CalcTextSize(label).X + 22;
            if (x > 0 && x + w <= avail) ImGui.SameLine(); else x = 0;
            bool on = m.State == st;
            if (on) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (!has) ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
            if (ImGui.Button($"{label}##st{st}", new Num.Vector2(w, 28))) { PlayState(m, st); _selTrack = Math.Min(_selTrack, (m.Anim.State?.Tracks.Count ?? 0) - 1); }
            if (!has) ImGui.PopStyleColor();
            if (on) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(has ? DescribeState(sd!) + "\nRight-click for more." : $"Not made yet: plays {AnimationRules.Resolve(def, st)} for now.\nUse + Animation to make it.");
            if (has && ImGui.BeginPopupContextItem($"ctx{st}"))
            {
                if (ImGui.MenuItem("Delete this animation", null, false, st != AnimState.Idle))
                {
                    def.States.Remove(sd!);
                    Edited(def, restart: true);
                    if (m.State == st) PlayState(m, AnimState.Idle);
                }
                ImGui.EndPopup();
            }
            x += w + ImGui.GetStyle().ItemSpacing.X;
        }
        if (x > 0 && x + 110 <= avail) ImGui.SameLine();
        if (ImGui.Button("+ Animation", new Num.Vector2(104, 28))) ImGui.OpenPopup("newanim");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Make another animation. It starts as a copy of Idle; then change it on the timeline.");
        if (ImGui.BeginPopup("newanim"))
        {
            ImGui.TextDisabled("Starts as a copy of Idle");
            foreach (var st in Enum.GetValues<AnimState>().Where(s => def.Find(s) is not { HasArt: true }))
            {
                bool req = required.Contains(st);
                if (ImGui.MenuItem(req ? $"{st}   (monsters should have it)" : st.ToString()))
                {
                    var idle = def.Find(AnimState.Idle);
                    var made = idle is null ? new AnimationStateDef() : ChasmJson.Clone(idle);
                    made.State = st;
                    def.States.RemoveAll(s => s.State == st);
                    def.States.Add(made);
                    Edited(def, restart: true);
                    PlayState(m, st);
                }
            }
            ImGui.EndPopup();
        }
    }

    private static string DescribeState(AnimationStateDef s) => s.Tracks.Count > 0
        ? $"Frame art: {s.Tracks.Count} layer(s), {s.FrameCount} frame(s), {s.FrameDurationMs} ms each{(s.Loop ? ", loops" : ", plays once")}{(s.PingPong ? ", ping-pong" : "")}"
        : $"Sprite sheet: {s.Layers.Count} layer(s), {s.Layers[0].FrameCount} frames, {s.Layers[0].FrameDurationMs} ms each{(s.Layers[0].Loop ? ", loops" : ", plays once")}";

    // ------------------------------------------------------------------ the set: kind, feet, facing

    private void FeetAndKind(PlayMonster m, AnimationDef def)
    {
        Ui.Section("Whole animation set");
        const float label = 110;
        ImGui.TextUnformatted("Kind"); ImGui.SameLine(label);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##kind", def.Kind.ToString()))
        {
            foreach (var k in Enum.GetValues<AnimationKind>())
                if (ImGui.Selectable(k.ToString(), def.Kind == k)) { def.Kind = k; Edited(def); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Decides which animations it should have: " + string.Join(", ", AnimationKinds.Required(def.Kind)) + ".\nMissing ones play Idle; nothing is blocked.");
        if (!def.States.Any(s => s.Tracks.Count > 0)) return;

        ImGui.TextUnformatted("Art faces"); ImGui.SameLine(label);
        if (ImGui.RadioButton("Left##af", def.ArtFaces == Facing.Left)) { def.ArtFaces = Facing.Left; Edited(def); }
        ImGui.SameLine();
        if (ImGui.RadioButton("Right##af", def.ArtFaces == Facing.Right)) { def.ArtFaces = Facing.Right; Edited(def); }

        ImGui.TextUnformatted("Feet point"); ImGui.SameLine(label);
        var anchor = m.Anim.Anchor(Services.Textures);
        var a = new Num.Vector2(anchor.X, anchor.Y);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 90);
        if (ImGui.DragFloat2("##feet", ref a, 0.5f, -2000, 4000, "%.0f")) { def.AnchorX = a.X; def.AnchorY = a.Y; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The point of the art (canvas pixels) that stands on the cell.");
        ImGui.SameLine(0, 4);
        if (PickButton("Pick##feet", Pick.Feet)) { }
        if (_pick == Pick.Feet) Ui.Hint("Click the feet on the map (Esc to cancel).");
    }

    private bool PickButton(string label, Pick mode)
    {
        bool on = _pick == mode;
        if (on) ImGui.PushStyleColor(ImGuiCol.Button, Ui.Accent);
        bool clicked = ImGui.Button(label, new Num.Vector2(86, 0));
        if (on) ImGui.PopStyleColor();
        if (clicked) _pick = on ? Pick.None : mode;
        return clicked;
    }

    private void PickOnMap(PlayMonster m, Vector2 mouse)
    {
        if (m.Anim.Def is not { } def) return;
        var art = m.Anim.WorldToArt(mouse, m.Feet, m.Facing, Services.Textures);
        art = new Vector2(MathF.Round(art.X), MathF.Round(art.Y));
        if (_pick == Pick.Feet) { def.AnchorX = art.X; def.AnchorY = art.Y; Edited(def); }
        else if (_pick == Pick.Pivot && m.Anim.State is { } st && _selTrack >= 0 && _selTrack < st.Tracks.Count)
        {
            var t = st.Tracks[_selTrack];
            t.PivotX = art.X; t.PivotY = art.Y;
            Edited(def);
        }
        _pick = Pick.None;
    }

    // ------------------------------------------------------------------ sprite-sheet layers (turtle...)

    private void SheetLayers(PlayMonster m, AnimationDef def, AnimationStateDef state)
    {
        Ui.Section($"{state.State}: sheet layers");
        for (int i = 0; i < state.Layers.Count; i++)
        {
            var l = state.Layers[i];
            ImGui.PushID("sl" + i);
            if (ImGui.TreeNode($"{i + 1}. {Path.GetFileNameWithoutExtension(l.Texture)}  row {l.Row}, {l.FrameCount} frames###sl"))
            {
                bool timing = false, look = false;
                int ms = l.FrameDurationMs;
                ImGui.SetNextItemWidth(120);
                if (ImGui.InputInt("ms per frame", ref ms, 10)) { l.FrameDurationMs = Math.Clamp(ms, 1, 10000); timing = true; }
                bool loop = l.Loop, pp = l.PingPong, rev = l.Reverse;
                if (ImGui.Checkbox("Loop", ref loop)) { l.Loop = loop; timing = true; }
                ImGui.SameLine();
                if (ImGui.Checkbox("Ping-pong", ref pp)) { l.PingPong = pp; timing = true; }
                ImGui.SameLine();
                if (ImGui.Checkbox("Reverse", ref rev)) { l.Reverse = rev; timing = true; }
                int yo = l.YOffset;
                ImGui.SetNextItemWidth(120);
                if (ImGui.InputInt("Raise (px)", ref yo)) { l.YOffset = yo; look = true; }
                if (timing || look) Edited(def, restart: timing);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    // ------------------------------------------------------------------ frame art: inspector

    private void HoldAt(PlayMonster m, int frame)
    {
        int n = Math.Max(1, m.Anim.State?.FrameCount ?? 1);
        _selFrame = Math.Clamp(frame, 0, n - 1);
        m.Anim.HoldFrame = _selFrame;
    }

    private void FrameArtInspector(PlayMonster m, AnimationDef def, AnimationStateDef state)
    {
        if (_selTrack < 0 || _selTrack >= state.Tracks.Count)
        {
            Ui.Section($"{state.State}: frame art");
            Ui.Hint("Click a layer (or a cell) on the timeline below to change it: picture, movement per frame, pivot, effects.");
            return;
        }
        var track = state.Tracks[_selTrack];
        int frame = Math.Clamp(m.Anim.HoldFrame ?? _selFrame, 0, Math.Max(0, state.FrameCount - 1));
        const float label = 90;

        Ui.Section($"Layer: {track}");
        string name = track.Name;
        ImGui.TextUnformatted("Name"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##tname", ref name, 60))
        {
            foreach (var t in state.Tracks.Where(t => t.Follows == track.Name)) t.Follows = name;   // keep links
            track.Name = name; Edited(def);
        }
        ImGui.TextUnformatted("Follows"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##follows", track.Follows.Length == 0 ? "(nothing)" : track.Follows))
        {
            if (ImGui.Selectable("(nothing)", track.Follows.Length == 0)) { track.Follows = ""; Edited(def); }
            foreach (var t in state.Tracks.Where(t => t != track && t.Name.Length > 0 && t.Follows != track.Name))
                if (ImGui.Selectable(t.Name, track.Follows == t.Name)) { track.Follows = t.Name; Edited(def); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moves with that layer (like a beak on a head); its own movement adds on top.");
        float op = track.Opacity;
        ImGui.TextUnformatted("Opacity"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##op", ref op, 0, 1, "%.2f")) { track.Opacity = op; Edited(def); }
        ImGui.TextUnformatted("Pivot"); ImGui.SameLine(label);
        var pv = new Num.Vector2(track.PivotX, track.PivotY);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 90);
        if (ImGui.DragFloat2("##pivot", ref pv, 0.5f, -2000, 4000, "%.0f")) { track.PivotX = pv.X; track.PivotY = pv.Y; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Turns and size changes happen around this point (a hip, a neck...). Shown as a yellow cross.");
        ImGui.SameLine(0, 4);
        PickButton("Pick##pivot", Pick.Pivot);
        if (_pick == Pick.Pivot) Ui.Hint("Click the pivot point on the map (Esc to cancel).");
        bool hidden = track.Hidden;
        if (ImGui.Checkbox("Hidden", ref hidden)) { track.Hidden = hidden; Edited(def); }
        ImGui.SameLine();
        if (ImGui.Button("Further back") && _selTrack > 0)
        {
            (state.Tracks[_selTrack - 1], state.Tracks[_selTrack]) = (state.Tracks[_selTrack], state.Tracks[_selTrack - 1]);
            _selTrack--; Edited(def);
        }
        ImGui.SameLine();
        if (ImGui.Button("Further forward") && _selTrack < state.Tracks.Count - 1)
        {
            (state.Tracks[_selTrack + 1], state.Tracks[_selTrack]) = (state.Tracks[_selTrack], state.Tracks[_selTrack + 1]);
            _selTrack++; Edited(def);
        }

        // Effects
        ImGui.Spacing();
        ImGui.TextUnformatted(track.Role == TrackRole.Art ? "Effects" : $"Effects  ({track.Role} layer: not drawn, only shapes its effects)");
        int removeFx = -1;
        for (int i = 0; i < track.Effects.Count; i++)
        {
            var e = track.Effects[i];
            ImGui.PushID("fx" + i);
            bool en = e.Enabled;
            if (ImGui.Checkbox($"{e.Kind}##en", ref en)) { e.Enabled = en; Edited(def); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(e.Kind == TrackEffectKind.Scroll
                ? "Scroll (placeholder): the art slides across itself and wraps round, inside the layer's own shape."
                : e.Kind == TrackEffectKind.Mist ? "Mist: smoke from this layer's shape, spilling past its outline. Its look comes from the clouds (see Look)."
                : "Puffs: puffs of cloud come out of this layer's shape and drift off. Once out they stay in the world, so a walking creature leaves a trail.");
            ImGui.SameLine(ImGui.GetContentRegionAvail().X - 150);
            if (ImGui.SmallButton("Same in all animations"))
            {
                int copied = 0;
                foreach (var other in def.States.Where(st => st != state))
                    foreach (var t in other.Tracks.Where(t => t.Name == track.Name))
                    {
                        int at = t.Effects.FindIndex(x => x.Kind == e.Kind);
                        var copy = ChasmJson.Clone(e);
                        if (at >= 0) t.Effects[at] = copy; else t.Effects.Add(copy);
                        copied++;
                    }
                Edited(def);
                _savedNote = copied == 0 ? $"No other animation has a layer called {track.Name}." : $"Copied to {track} in {copied} other animation(s).";
                _savedNoteTime = 4;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Put this effect, as it is now, on the layer called '{track.Name}' in every other animation (replacing its {e.Kind} effect).");
            ImGui.SameLine();
            if (ImGui.Button("x", new Num.Vector2(26, 0))) removeFx = i;
            if (e.Kind == TrackEffectKind.Scroll)
            {
                var sp = new Num.Vector2(e.SpeedX, e.SpeedY);
                ImGui.TextUnformatted("Speed"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat2("##speed", ref sp, 0.5f, -2000, 2000, "%.0f px/s")) { e.SpeedX = sp.X; e.SpeedY = sp.Y; Edited(def); }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Speed across (+ right) and down (+ down), canvas pixels per second.");
            }
            else if (e.Kind == TrackEffectKind.Mist) MistControls(m, def, e, label);
            else PuffControls(m, def, e, label);
            ImGui.PopID();
            ImGui.Separator();
        }
        if (removeFx >= 0) { track.Effects.RemoveAt(removeFx); Edited(def); }
        if (ImGui.Button("+ Mist")) { track.Effects.Add(TrackEffect.MistFor(track.Role)); Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Smoke from this layer's shape: puffs drifting through it, made from the clouds (Look).");
        ImGui.SameLine();
        if (ImGui.Button("+ Puffs")) { track.Effects.Add(TrackEffect.ForRole(TrackRole.Emitter)); Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puffs of cloud let out from this layer's shape (usually a small fx_emit_ dot).");
        ImGui.SameLine();
        if (track.Role == TrackRole.Art && ImGui.Button("+ Scroll")) { track.Effects.Add(new TrackEffect()); Edited(def); }

        // The selected frame of this layer
        Ui.Section($"Frame {frame + 1} of {track}");
        while (track.Frames.Count <= frame) track.Frames.Add(new TrackFrame());
        var f = track.Frames[frame];
        ImGui.TextUnformatted("Picture"); ImGui.SameLine(label);
        string current = string.IsNullOrEmpty(f.Image) ? $"(same as before: {Path.GetFileNameWithoutExtension(track.ImageAt(frame))})" : Path.GetFileNameWithoutExtension(f.Image);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 90);
        if (ImGui.BeginCombo("##pic", current))
        {
            if (frame > 0 && ImGui.Selectable("(same as the frame before)", string.IsNullOrEmpty(f.Image))) { f.Image = ""; Edited(def); }
            foreach (var key in track.Frames.Select(x => x.Image).Where(k => !string.IsNullOrEmpty(k)).Distinct())
                if (ImGui.Selectable($"{Path.GetFileNameWithoutExtension(key)}   ({Path.GetDirectoryName(key)?.Replace('\\', '/')})##{key}", f.Image == key)) { f.Image = key; Edited(def); }
            ImGui.EndCombo();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.Button("Choose...", new Num.Vector2(86, 0)))
            Chasm.Tools.Art.ArtBrowser.OpenPick(track.ImageAt(frame), key => { f.Image = key; Edited(def); });
        var mv = new Num.Vector2(f.X, f.Y);
        ImGui.TextUnformatted("Move"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat2("##move", ref mv, 0.25f, -2000, 2000, "%.1f px")) { f.X = mv.X; f.Y = mv.Y; Edited(def); }
        float rot = f.Rotation;
        ImGui.TextUnformatted("Turn"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat("##rot", ref rot, 0.2f, -360, 360, "%.1f deg")) { f.Rotation = rot; Edited(def); }
        float sc = f.Scale;
        ImGui.TextUnformatted("Size"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat("##fsc", ref sc, 0.005f, 0.05f, 4f, "%.3fx")) { f.Scale = Math.Max(0.05f, sc); Edited(def); }
        if (ImGui.Button("Reset move")) { f.X = f.Y = f.Rotation = 0; f.Scale = 1; Edited(def); }
        ImGui.SameLine();
        if (frame > 0 && ImGui.Button("Same as frame before"))
        {
            var p = track.Frames[frame - 1];
            f.X = p.X; f.Y = p.Y; f.Rotation = p.Rotation; f.Scale = p.Scale; Edited(def);
        }
        Ui.Hint("Drag the numbers (or double-click to type). Movement is around the layer's pivot, and adds to whatever it follows.");
    }

    private static readonly string[] Sources = { "Home", "Current", "Fixed" };

    /// <summary>A mist effect's settings: its shape (mode, reach, direction...) and its look (which clouds).</summary>
    private void MistControls(PlayMonster m, AnimationDef def, TrackEffect e, float label)
    {
        int mode = (int)e.Mode;
        ImGui.TextUnformatted("Mode"); ImGui.SameLine(label);
        if (ImGui.RadioButton("Billow", ref mode, 0)) { e.Mode = MistMode.Billow; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Churns in place and spills past the outline on every side.");
        ImGui.SameLine();
        if (ImGui.RadioButton("Trail", ref mode, 1)) { e.Mode = MistMode.Trail; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Streams off in one direction.");
        float reach = e.Reach, dens = e.Density, dir = e.Direction, puff = e.PuffSize, boil = e.Boil;
        ImGui.TextUnformatted("Reach"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##reach", ref reach, 0, 160, "%.0f px")) { e.Reach = reach; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far it spills past the outline (canvas pixels).");
        if (e.Mode == MistMode.Trail)
        {
            ImGui.TextUnformatted("Direction"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##dir", ref dir, 0, 360, "%.0f deg")) { e.Direction = dir; Edited(def); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Which way the wisps stream: 0 right, 90 down, 180 left, 270 up (as the art faces; it mirrors with the creature).");
        }
        ImGui.TextUnformatted("Density"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##dens", ref dens, 0, 1, "%.2f")) { e.Density = dens; Edited(def); }
        bool edge = e.EdgeOnly;
        if (ImGui.Checkbox("Edge only", ref edge)) { e.EdgeOnly = edge; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only near the outline: the middle of the shape stays clear.");
        ImGui.TextUnformatted("Puff size"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##puff", ref puff, 0.1f, 8, "%.2fx", ImGuiSliderFlags.Logarithmic)) { e.PuffSize = puff; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Size of the puffs (1 = about the clouds' own size).");
        ImGui.TextUnformatted("Boil"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##boil", ref boil, 0, 8, "%.2fx")) { e.Boil = boil; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How fast it churns / streams (1 = the clouds' own speed).");

        LookControls(m, def, e, label);
    }

    /// <summary>A Puffs effect's settings: how many, how long, how big, which way, and its look.</summary>
    private void PuffControls(PlayMonster m, AnimationDef def, TrackEffect e, float label)
    {
        bool changed = false;
        void Slider(string name, string id, Func<float> get, Action<float> set, float min, float max, string fmt, string tip, bool log = false)
        {
            float v = get();
            ImGui.TextUnformatted(name); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat(id, ref v, min, max, fmt, log ? ImGuiSliderFlags.Logarithmic : ImGuiSliderFlags.None)) { set(v); changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
        Slider("Rate", "##rate", () => e.Rate, v => e.Rate = v, 0, 120, "%.1f / s", "Puffs per second.");
        Slider("Life", "##life", () => e.Life, v => e.Life = v, 0.1f, 8, "%.2f s", "How long each puff lasts.");
        Slider("Size", "##s0", () => e.StartSize, v => e.StartSize = v, 1, 256, "%.0f px at first", "Size when it comes out (canvas pixels).", log: true);
        Slider("", "##s1", () => e.EndSize, v => e.EndSize = v, 1, 512, "%.0f px at the end", "Size when it fades out (canvas pixels).", log: true);
        Slider("Speed", "##spd", () => e.Speed, v => e.Speed = v, 0, 300, "%.0f px/s", "How fast they leave, in Direction (canvas pixels per second).");
        Slider("Direction", "##pdir", () => e.Direction, v => e.Direction = v, 0, 360, "%.0f deg", "Which way they leave: 0 right, 90 down, 180 left, 270 up (as the art faces; it mirrors with the creature).");
        Slider("Spread", "##spr", () => e.Spread, v => e.Spread = v, 0, 360, "%.0f deg", "How far either side of Direction they can go.");
        Slider("Rise", "##rise", () => e.Rise, v => e.Rise = v, -100, 200, "%.0f px/s", "Drifting up like smoke (negative sinks).");
        Slider("Wind", "##wind", () => e.Wind, v => e.Wind = v, 0, 2, "%.2f", "How much the clouds' own drift carries them (0 = not at all, 1 = with the clouds).");
        Slider("Density", "##pden", () => e.Density, v => e.Density = v, 0, 1, "%.2f", "How thick each puff is.");
        if (changed) Edited(def);
        LookControls(m, def, e, label);
    }

    /// <summary>Where a mist or puffs effect gets its look: Home / Current / Fixed clouds, and an optional own colour.</summary>
    private void LookControls(PlayMonster m, AnimationDef def, TrackEffect e, float label)
    {
        int src = (int)e.Source;
        ImGui.TextUnformatted("Look"); ImGui.SameLine(label);
        for (int k = 0; k < Sources.Length; k++)
        {
            if (k > 0) ImGui.SameLine();
            if (ImGui.RadioButton(Sources[k] + "##src", ref src, k)) { e.Source = (MistSource)k; Edited(def); }
        }
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) { }
        if (e.Source == MistSource.Fixed)
        {
            ImGui.TextUnformatted("Preset"); ImGui.SameLine(label); ImGui.SetNextItemWidth(-1);
            var presets = Services.Defs.All<Chasm.Core.World.CloudPrefabDef>().OrderBy(p => p.DisplayName).ToList();
            string cur = presets.FirstOrDefault(p => p.Id == e.Preset)?.DisplayName ?? "(just a colour)";
            if (ImGui.BeginCombo("##preset", cur))
            {
                if (ImGui.Selectable("(just a colour)", e.Preset.Length == 0)) { e.Preset = ""; Edited(def); }
                foreach (var p in presets) if (ImGui.Selectable(p.DisplayName + "##" + p.Id, e.Preset == p.Id)) { e.Preset = p.Id; Edited(def); }
                ImGui.EndCombo();
            }
        }
        bool own = e.Tint is not null;
        if (ImGui.Checkbox("Own colour", ref own)) { e.Tint = own ? (m.Anim.MistLooks?.Invoke(e).Tint ?? "#ffffff") : null; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: the clouds' own colour. On: this colour instead.");
        if (e.Tint is not null)
        {
            ImGui.SameLine();
            var col = Chasm.Tools.MapEditor.MapEditorScene.HexToColorPublic(e.Tint);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - Ui.PickWidth);
            if (Ui.ColorEdit3("##mtint", ref col, ImGuiColorEditFlags.DisplayHex)) { e.Tint = Chasm.Tools.MapEditor.MapEditorScene.ColorToHexPublic(col); Edited(def); }
        }
        var look = m.Anim.MistLooks?.Invoke(e) ?? MistLook.Plain;
        var swatch = Chasm.Tools.MapEditor.MapEditorScene.HexToColorPublic(look.Tint);
        ImGui.ColorButton("##sw", new Num.Vector4(swatch, 1), ImGuiColorEditFlags.NoTooltip, new Num.Vector2(16, 16));
        ImGui.SameLine();
        Ui.ColoredWrapped(Ui.Muted, "From " + look.From);
    }

    // ------------------------------------------------------------------ frame art: timeline

    private static void Normalize(AnimationStateDef state) => state.NormalizeFrames();

    private void Timeline(PlayMonster m)
    {
        var def = m.Anim.Def!;
        var state = m.Anim.State!;
        Normalize(state);
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new Num.Vector2(PanelW, io.DisplaySize.Y - TimelineH));
        ImGui.SetNextWindowSize(new Num.Vector2(io.DisplaySize.X - PanelW, TimelineH));
        ImGui.Begin("##timeline", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);

        int n = state.FrameCount;
        int shown = m.Anim.TrackFrame;
        Ui.Colored(Ui.Accent, $"{state.State}");
        ImGui.SameLine();
        Ui.Colored(Ui.Muted, $"{state.Tracks.Count} layers x {n} frame{(n == 1 ? "" : "s")}");
        ImGui.SameLine(0, 24);
        int ms = state.FrameDurationMs;
        ImGui.SetNextItemWidth(110);
        if (ImGui.InputInt("ms / frame", ref ms, 10)) { state.FrameDurationMs = Math.Clamp(ms, 1, 10000); Edited(def, restart: true); }
        ImGui.SameLine();
        bool loop = state.Loop, pp = state.PingPong, tw = state.Tween;
        if (ImGui.Checkbox("Loop", ref loop)) { state.Loop = loop; Edited(def, restart: true); }
        ImGui.SameLine();
        if (ImGui.Checkbox("Ping-pong", ref pp)) { state.PingPong = pp; Edited(def, restart: true); }
        ImGui.SameLine();
        if (ImGui.Checkbox("Smooth", ref tw)) { state.Tween = tw; Edited(def); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Glide between frames (movement only; pictures still swap).");
        ImGui.SameLine(0, 24);
        int sel = Math.Clamp(m.Anim.HoldFrame ?? _selFrame, 0, n - 1);
        if (ImGui.Button("+ Frame"))
        {
            foreach (var t in state.Tracks) { var c = t.Frames[sel].Copy(); c.Image = ""; t.Frames.Insert(sel + 1, c); }
            Edited(def, restart: true);
            HoldAt(m, sel + 1);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Add a frame after frame {sel + 1}: same pictures, same movement. Then change it.");
        ImGui.SameLine();
        if (n <= 1) ImGui.BeginDisabled();
        if (ImGui.Button("Delete frame"))
        {
            foreach (var t in state.Tracks)
            {
                if (sel >= t.Frames.Count) continue;
                // A picture that later frames rely on moves to the next frame.
                if (!string.IsNullOrEmpty(t.Frames[sel].Image) && sel + 1 < t.Frames.Count && string.IsNullOrEmpty(t.Frames[sel + 1].Image))
                    t.Frames[sel + 1].Image = t.Frames[sel].Image;
                t.Frames.RemoveAt(sel);
            }
            Edited(def, restart: true);
            HoldAt(m, Math.Min(sel, state.FrameCount - 1));
        }
        if (n <= 1) ImGui.EndDisabled();
        ImGui.SameLine(0, 24);
        if (ImGui.ArrowButton("prev", ImGuiDir.Left)) HoldAt(m, (sel - 1 + n) % n);
        ImGui.SameLine(0, 2);
        if (ImGui.ArrowButton("next", ImGuiDir.Right)) HoldAt(m, (sel + 1) % n);
        ImGui.SameLine();
        if (ImGui.Button(m.Anim.HoldFrame is null ? "Playing" : "Play")) { m.Anim.HoldFrame = null; _paused = false; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Clicking a frame holds it so you can change it; Play carries on.");

        const float nameW = 200, cellW = 34;
        var flags = ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
        if (ImGui.BeginTable("tl", n + 1, flags, new Num.Vector2(0, 0)))
        {
            ImGui.TableSetupScrollFreeze(1, 1);
            ImGui.TableSetupColumn("Layer", ImGuiTableColumnFlags.WidthFixed, nameW);
            for (int i = 0; i < n; i++) ImGui.TableSetupColumn((i + 1).ToString(), ImGuiTableColumnFlags.WidthFixed, cellW);

            // Header: frame numbers (click to hold that frame).
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            ImGui.TableSetColumnIndex(0);
            ImGui.TextDisabled("Layer  (back to front)");
            for (int i = 0; i < n; i++)
            {
                ImGui.TableSetColumnIndex(i + 1);
                bool cur = i == shown;
                if (cur) ImGui.PushStyleColor(ImGuiCol.Text, Ui.Accent);
                if (ImGui.Selectable($"{i + 1}##h{i}", m.Anim.HoldFrame == i, ImGuiSelectableFlags.None, new Num.Vector2(cellW - 6, 0))) HoldAt(m, i);
                if (cur) ImGui.PopStyleColor();
            }

            for (int r = 0; r < state.Tracks.Count; r++)
            {
                var t = state.Tracks[r];
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.PushID("tr" + r);
                string label = (t.Follows.Length > 0 ? "   " : "") + (t.Role != TrackRole.Art ? $"[{t.Role}] " : "") + t + (t.Hidden ? "  (hidden)" : "") + (t.Effects.Any(e => e.Enabled) ? "  +fx" : "");
                if (t.Hidden) ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
                if (ImGui.Selectable(label, _selTrack == r, ImGuiSelectableFlags.None, new Num.Vector2(nameW - 8, 0))) { _selTrack = r; _pick = Pick.None; }
                if (t.Hidden) ImGui.PopStyleColor();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(t.Follows.Length > 0 ? $"Follows {t.Follows}" : "Click to change this layer");
                for (int i = 0; i < n; i++)
                {
                    ImGui.TableSetColumnIndex(i + 1);
                    var f = t.At(i);
                    bool pic = i < t.Frames.Count && !string.IsNullOrEmpty(t.Frames[i].Image);
                    bool moved = f.X != 0 || f.Y != 0 || f.Rotation != 0 || f.Scale != 1;
                    string cell = (pic ? "*" : ".") + (moved ? "o" : "");   // * new picture, . keeps the one before, o moved
                    if (ImGui.Selectable($"{cell}##c{i}", _selTrack == r && sel == i && m.Anim.HoldFrame is not null, ImGuiSelectableFlags.None, new Num.Vector2(cellW - 6, 0)))
                    {
                        _selTrack = r;
                        HoldAt(m, i);
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{t}, frame {i + 1}\n{(pic ? "New picture: " + Path.GetFileNameWithoutExtension(t.Frames[i].Image) : "Keeps the picture before")}" +
                                         (moved ? $"\nMoved {f.X:0.#}, {f.Y:0.#}  turned {f.Rotation:0.#} deg  size {f.Scale:0.##}x" : ""));
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ map markers

    private void QueueMarkers(PlayMonster m)
    {
        var s = Services;
        float z = Math.Max(0.5f, s.Canvas.Zoom);
        if (m.Anim.State is { Tracks.Count: > 0 } st)
        {
            // The feet point and (for the selected layer) its pivot.
            var feet = m.Feet;
            _queue.Add(RenderLayer.WorldUi, 0, b => Cross(b, feet, new Color(110, 220, 255), 7 / z, 2 / z));
            if (_selTrack >= 0 && _selTrack < st.Tracks.Count)
            {
                var pose = m.Anim.PoseOf(st, st.Tracks[_selTrack]);
                var at = m.Anim.ArtToWorld(pose.PivotAt, m.Feet, m.Facing, s.Textures);
                _queue.Add(RenderLayer.WorldUi, 0, b => Cross(b, at, new Color(255, 215, 90), 8 / z, 2 / z));
            }
        }
        if (_pick != Pick.None && s.Input.MouseInCanvas)
        {
            var mp = s.Input.MouseCanvas;
            var col = _pick == Pick.Feet ? new Color(110, 220, 255) : new Color(255, 215, 90);
            _queue.Add(RenderLayer.WorldUi, 0, b => Cross(b, mp, col * 0.8f, 10 / z, 1.5f / z));
        }
    }

    private void Cross(Microsoft.Xna.Framework.Graphics.SpriteBatch b, Vector2 p, Color c, float r, float w)
    {
        Services.Draw.Line(b, p - new Vector2(r, 0), p + new Vector2(r, 0), Color.Black * 0.6f, w + 2 / Math.Max(0.5f, Services.Canvas.Zoom));
        Services.Draw.Line(b, p - new Vector2(0, r), p + new Vector2(0, r), Color.Black * 0.6f, w + 2 / Math.Max(0.5f, Services.Canvas.Zoom));
        Services.Draw.Line(b, p - new Vector2(r, 0), p + new Vector2(r, 0), c, w);
        Services.Draw.Line(b, p - new Vector2(0, r), p + new Vector2(0, r), c, w);
    }
}
