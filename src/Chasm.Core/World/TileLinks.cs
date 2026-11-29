using Chasm.Core.Content;
using Chasm.Core.Grid;

namespace Chasm.Core.World;

/// <summary>
/// How tiles connect. Tiles with a floor and X/Y link to the tile next to them automatically
/// (east = X+1, west = X-1, north = Y-1, south = Y+1). A manual exit on the same edge wins.
///
/// Archived content (the original game) lives apart: archived tiles only meet archived floors and
/// tiles, so a new floor 1 and the archived floor 1 never get in each other's way.
/// </summary>
public static class TileLinks
{
    public static (int dx, int dy) Offset(Edge e) => e switch
    {
        Edge.East => (1, 0), Edge.West => (-1, 0), Edge.North => (0, -1), Edge.South => (0, 1), _ => (0, 0),
    };

    public static TileDef? At(DefRegistry defs, int floor, int x, int y, bool archived = false) =>
        defs.All<TileDef>().FirstOrDefault(t => t.Archived == archived && t.Floor == floor && t.X == x && t.Y == y);

    /// <summary>The tile is on this floor (same number, and both archived or both not).</summary>
    public static bool OnFloor(TileDef tile, FloorDef floor) => tile.Floor == floor.Number && tile.Archived == floor.Archived;

    /// <summary>Floor <paramref name="number"/> on the archived side or not (falls back to either).</summary>
    public static FloorDef? Floor(DefRegistry defs, int? number, bool archived)
    {
        if (number is not int n) return null;
        var all = defs.All<FloorDef>().Where(x => x.Number == n).ToList();
        return all.FirstOrDefault(x => x.Archived == archived) ?? all.FirstOrDefault();
    }

    public static TileDef? Neighbour(DefRegistry defs, TileDef tile, Edge edge)
    {
        if (!tile.OnMap) return null;
        var (dx, dy) = Offset(edge);
        return At(defs, tile.Floor!.Value, tile.X!.Value + dx, tile.Y!.Value + dy, tile.Archived);
    }

    /// <summary>All exits that work for this tile: manual ones, plus automatic neighbour links.</summary>
    public static List<TileExitDef> ExitsFor(DefRegistry defs, TileDef tile)
    {
        var list = new List<TileExitDef>(tile.Exits);
        foreach (var edge in new[] { Edge.North, Edge.East, Edge.South, Edge.West })
        {
            if (list.Any(e => e.Edge == edge)) continue;
            if (Neighbour(defs, tile, edge) is { } n)
                list.Add(new TileExitDef { Edge = edge, TargetTile = n.Id });
        }
        return list;
    }

    public static FloorDef? FloorOf(DefRegistry defs, TileDef tile) => Floor(defs, tile.Floor, tile.Archived);
}
