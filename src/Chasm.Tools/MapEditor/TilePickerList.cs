using Chasm.Core.World;
using Chasm.Game.Hosting;
using ImGuiNET;

namespace Chasm.Tools.MapEditor;

/// <summary>The "open a tile" list shared by the Map Editor and the Animation Lab: tiles grouped by floor, sketches, the archive.</summary>
public static class TilePickerList
{
    /// <summary>
    /// All tiles grouped by floor (sketches last). Every saved floor is listed, even with no tiles
    /// yet; with <paramref name="newOnFloor"/> each floor offers "+ New tile here".
    /// </summary>
    public static void Draw(GameServices services, Action<TileDef> chosen, string search, string? exclude = null, Action<FloorDef>? newOnFloor = null, Action<TileDef>? rowMenu = null)
    {
        var all = services.Defs.All<TileDef>().ToList();
        var floors = services.Defs.All<FloorDef>().ToList();
        TileGroups(all.Where(t => !t.Archived), floors.Where(f => !f.Archived), chosen, search, exclude, newOnFloor, rowMenu);
        var archived = all.Where(t => t.Archived).ToList();
        if (archived.Count == 0) return;
        ImGui.Spacing();
        // The original game's levels live in a folder of their own.
        if (search.Length > 0) ImGui.SetNextItemOpen(true);
        if (ImGui.TreeNode($"Archive (original game)  -  {archived.Count} tile(s)###archive"))
        {
            TileGroups(archived, floors.Where(f => f.Archived), chosen, search, exclude, null, rowMenu);
            ImGui.TreePop();
        }
    }

    private static void TileGroups(IEnumerable<TileDef> tiles, IEnumerable<FloorDef> floors, Action<TileDef> chosen, string search, string? exclude, Action<FloorDef>? newOnFloor, Action<TileDef>? rowMenu)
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
            foreach (var t in onIt) TileRow(t, chosen, exclude, rowMenu);
            ImGui.PopID();
        }
        var sketches = tileList.Where(t => t.Floor is null).Where(Matches).OrderBy(t => t.DisplayName).ToList();
        if (sketches.Count == 0) return;
        ImGui.TextDisabled("Sketches (no floor)");
        foreach (var t in sketches) TileRow(t, chosen, exclude, rowMenu);
    }

    private static void TileRow(TileDef t, Action<TileDef> chosen, string? exclude, Action<TileDef>? rowMenu)
    {
        if (t.Id == exclude) return;
        string pos = t.X is int x && t.Y is int y ? $"({x},{y})" : "";
        if (ImGui.Selectable($"   {t.DisplayName}  {pos}##{t.Id}")) chosen(t);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(rowMenu is null ? t.Id : $"{t.Id}\nRight-click for more");
        if (ImGui.BeginPopupContextItem($"ctx_{t.Id}"))
        {
            if (ImGui.MenuItem("Open")) chosen(t);
            rowMenu?.Invoke(t);
            ImGui.EndPopup();
        }
    }
}
