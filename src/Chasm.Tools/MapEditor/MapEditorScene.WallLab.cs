using Chasm.Core.Grid;
using Chasm.Core.Serialization;
using Chasm.Core.World;
using Chasm.Tools.ImGuiHost;
using ImGuiNET;
using Num = System.Numerics;

namespace Chasm.Tools.MapEditor;

/// <summary>
/// Wall Lab: the Map Editor opened on a throwaway test tile, for trying out wall-builder ideas
/// before they go into the main editor. The tile and floor are never saved (no recovery copies
/// either); walls you build here save to the library as usual with "Save wall".
///
/// Lab-only controls (so far: Slant and Recede on the Picture step) are behind <see cref="_lab"/>.
/// Moving one into the main editor = taking away its <c>if (_lab)</c>. The drawing code is shared,
/// so a wall made here looks the same everywhere.
/// </summary>
public sealed partial class MapEditorScene
{
    private readonly bool _lab;

    /// <summary>The Wall Lab (true) or the normal Map Editor.</summary>
    public MapEditorScene(bool lab) => _lab = lab;

    private const string LabTileId = "__wall_lab";

    /// <summary>Opens the lab's test tile: a copy of the demo tile (f2_0_0) if there is one, else a built-in shape.</summary>
    private void OpenLab()
    {
        TileDef t;
        if (Services.Defs.TryGet<TileDef>("f2_0_0", out var demo)) t = ChasmJson.Clone(demo);
        else
        {
            t = new TileDef { Name = "Wall Lab" };
            foreach (var c in IsoGrid.AllCells) t.SetWalkable(c, false);
            var walk = new HashSet<CellCoord>();
            foreach (var c in IsoGrid.AllCells) if (Math.Abs(c.Q - 14) + Math.Abs(c.R) <= 3) walk.Add(c);
            for (int q = 17; q <= 23; q++) { walk.Add(new(q, 0)); walk.Add(new(q, -1)); }
            for (int r = 3; r <= 7; r++) walk.Add(new(13, r));
            walk.Remove(new(15, 2));
            foreach (var c in walk.Where(IsoGrid.InTile)) t.SetWalkable(c, true);
            t.CommitWalkable();
        }
        t.Id = LabTileId;
        t.Name = "Wall Lab";
        _tile = t;
        _isNewTile = false;
        LoadFloorFor(t);
        _floor ??= new FloorDef { Id = "__wall_lab_floor", Name = "Wall Lab floor" };
        ResetHistory();
        _savedFloorJson = ChasmJson.Serialize(_floor);
        _tool = Tool.Select;
        _panel = Panel.Walls;
        ClearSelections();
        Status("Wall Lab: a test tile (never saved). Build or edit a wall; walls save to the library with 'Save wall'.");
    }

    /// <summary>Lab-only: slant and recede for the whole picture (Picture step).</summary>
    private bool LabSlantControls(WallDef w, float label)
    {
        Ui.Section("Slant & recede (Wall Lab)");
        Ui.Hint("Slant leans every vertical line by the same amount, pivoting on the lip, so the whole face runs off on a diagonal (right faces mirror it). Recede makes the bands shorter the further they are from the walkway edge, as if the wall falls away from you. The width never pinches.");
        bool changed = SliderRow("Slant", label, () => w.Slant, v => w.Slant = v, -1.5f, 1.5f, w.Slant >= 0 ? "%.2f  (down-right)" : "%.2f  (down-left)");
        changed |= SliderRow("Recede", label, () => w.Recede, v => w.Recede = v, 0f, 4f, w.Recede <= 0 ? "off" : "%.2f");
        if (w.Recede > 0)
        {
            float ratio = (1 + w.Recede) * (1 + w.Recede);
            Ui.Colored(Ui.Muted, $"Bands nearest the edge are {ratio:0.#}x as tall as the farthest.");
        }
        if (ImGui.Button("Reset slant & recede")) { w.Slant = 0; w.Recede = 0; changed = true; }
        return changed;
    }
}
