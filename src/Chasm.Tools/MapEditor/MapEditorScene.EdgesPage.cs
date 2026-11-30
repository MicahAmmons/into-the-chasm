using Chasm.Core.World;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// Edges page: what covers the seam where the walkway meets the walls (grass, shrubs...). Every
/// edge on the floor's list is drawn along every walkway edge on every tile, in order, each with
/// its own look here: tint, size, opacity, offset, and whether it goes where the ground meets walls
/// going down and / or up. Edge prefabs themselves are monotone and made in the edge builder.
/// </summary>
public sealed partial class MapEditorScene
{
    private int _openEdgeEntry = -1;
    private bool _openAddEdge;
    private string _edgeSearch = "";

    private EdgePrefabDef? EdgeOf(string id) =>
        _edge is not null && _edge.Id == id && id.Length > 0 ? _edge : Services.Defs.TryGet<EdgePrefabDef>(id, out var e) ? e : null;

    private void EdgesPanel()
    {
        if (_floor is null) { ImGui.TextDisabled("This tile has no floor, so it has no edges."); return; }
        ImGui.BeginChild("edges");
        Ui.Hint("Edges cover the seam where the walkway meets the walls: grass, shrubs, moss... Each one on the list is drawn along every walkway edge on every tile of this floor, in order (later ones on top). Pictures are monotone; the colour is picked here.");
        Ui.Section("Edges on this floor");
        var list = _floor.Edges;
        int up = -1, down = -1, remove = -1;
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            var p = EdgeOf(e.Prefab);
            ImGui.PushID("fe" + i);
            float rowRight = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            if (ImGui.ArrowButton("up", ImGuiDir.Up)) up = i;
            ImGui.SameLine(0, 2);
            if (ImGui.ArrowButton("down", ImGuiDir.Down)) down = i;
            ImGui.SameLine();
            bool on = e.Enabled;
            if (ImGui.Checkbox("##on", ref on)) { e.Enabled = on; Edited(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Draw this edge (untick to hide it without taking it off).");
            ImGui.SameLine();
            if (p?.Down.Run.Texture is { Length: > 0 } t) { Thumb(t, 26, HexToColor(e.Tint)); ImGui.SameLine(); }
            bool open = _openEdgeEntry == i;
            if (ImGui.Selectable((p?.DisplayName ?? $"missing '{e.Prefab}'") + "##sel", open, ImGuiSelectableFlags.None, new Num.Vector2(rowRight - ImGui.GetCursorPosX() - 92, 26)))
                _openEdgeEntry = open ? -1 : i;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click to set its look on this floor: colour, size, opacity...");
            ImGui.SameLine(Math.Max(ImGui.GetCursorPosX(), rowRight - 86));
            if (ImGui.Button("Edit", new Num.Vector2(50, 0)) && p is not null) OpenEdgeEditor(p, isNew: false);
            ImGui.SameLine(0, 4);
            if (ImGui.Button("x", new Num.Vector2(28, 0))) remove = i;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Take off this floor (the edge stays in the library).");
            if (open) { ImGui.Indent(); EdgeLookFields(e, p); ImGui.Unindent(); ImGui.Spacing(); }
            ImGui.PopID();
        }
        if (list.Count == 0) ImGui.TextDisabled("No edges yet: add one below.");
        if (up > 0) { (list[up - 1], list[up]) = (list[up], list[up - 1]); Edited(); }
        if (down >= 0 && down < list.Count - 1) { (list[down + 1], list[down]) = (list[down], list[down + 1]); Edited(); }
        if (remove >= 0) { list.RemoveAt(remove); _openEdgeEntry = -1; Edited(); }

        if (Ui.AccentButton("+ New edge")) StartNewEdge();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Make one: paint it with brushes, step by step (along the edge, ends, corners; walls down and up).");
        ImGui.SameLine();
        if (ImGui.Button("+ Add from library...")) { _openAddEdge = true; _edgeSearch = ""; }
        AddEdgePopup();
        ImGui.EndChild();
    }

    /// <summary>An edge's look on this floor.</summary>
    private void EdgeLookFields(FloorEdge e, EdgePrefabDef? p)
    {
        const float label = 110;
        bool changed = false;
        ImGui.TextUnformatted("Colour"); ImGui.SameLine(label);
        var col = HexToColor(e.Tint);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 64 - Ui.PickWidth);
        if (Ui.ColorEdit3("##etint", ref col, ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.DisplayHex)) { e.Tint = ColorToHex(col); changed = true; }
        ImGui.SameLine(0, 4);
        if (ImGui.Button("Reset##et") && p is not null) { e.Tint = p.PreviewTint; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Back to the colour it was made with.");
        changed |= SliderRow("Size", label, () => e.Scale, v => e.Scale = v, 0.25f, 3f, "%.2fx", log: true);
        changed |= SliderRow("Opacity", label, () => e.Opacity, v => e.Opacity = v, 0f, 1f, "%.2f");
        changed |= SliderRow("Offset", label, () => e.OffsetY, v => e.OffsetY = v, -48, 48, "%.0f px");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moves it down (+) or up (-) from the edge line.");
        ImGui.TextUnformatted("Where"); ImGui.SameLine(label);
        bool dn = e.Down, upw = e.Up;
        if (ImGui.Checkbox("Walls down##ed", ref dn)) { e.Down = dn; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where the ground meets a wall going down (the walkway's lower edges).");
        ImGui.SameLine();
        if (ImGui.Checkbox("Walls up##eu", ref upw)) { e.Up = upw; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where the ground meets a wall going up (the walkway's upper edges).");
        if (changed) Edited();
    }

    private void AddEdgePopup()
    {
        if (_openAddEdge) { ImGui.OpenPopup("Add an edge to the floor"); _openAddEdge = false; }
        CenterNextWindow();
        ImGui.SetNextWindowSize(new Num.Vector2(540, 520), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Add an edge to the floor")) return;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##es", "search...", ref _edgeSearch, 60);
        ImGui.BeginChild("elib", new Num.Vector2(0, -36), ImGuiChildFlags.Borders);
        var have = _floor!.Edges.Select(x => x.Prefab).ToHashSet();
        var all = Services.Defs.All<EdgePrefabDef>().Where(x => !have.Contains(x.Id))
            .Where(x => _edgeSearch.Length == 0 || x.DisplayName.Contains(_edgeSearch, StringComparison.OrdinalIgnoreCase) || x.Category.Contains(_edgeSearch, StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.Count == 0) ImGui.TextDisabled("No other edges. Use + New edge.");
        foreach (var grp in all.GroupBy(x => string.IsNullOrWhiteSpace(x.Category) ? "(no category)" : x.Category).OrderBy(x => x.Key))
        {
            Ui.Section(grp.Key);
            foreach (var x in grp.OrderBy(x => x.DisplayName))
            {
                ImGui.PushID(x.Id);
                if (x.Down.Run.Texture.Length > 0) { Thumb(x.Down.Run.Texture, 40, HexToColor(x.PreviewTint)); ImGui.SameLine(); }
                if (ImGui.Selectable($"{x.DisplayName}  [{x.Id}]", false, ImGuiSelectableFlags.None, new Num.Vector2(0, 40)))
                {
                    _floor.Edges.Add(new FloorEdge { Prefab = x.Id, Tint = x.PreviewTint });
                    _openEdgeEntry = _floor.Edges.Count - 1;
                    Edited();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        if (ImGui.Button("Close", new Num.Vector2(120, 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
