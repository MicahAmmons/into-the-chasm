using System.Numerics;
using Chasm.Core.Content;
using Chasm.Core.Grid;

namespace Chasm.Core.World;

/// <summary>The kinds of edge picture: a stretch along the edge, where it stops, and corners.</summary>
public enum EdgePart
{
    [Label("Run (along the edge)")] Run,
    [Label("End (where the edge stops)")] End,
    [Label("Outer corner (a point)")] OuterCorner,
    [Label("Inner corner (a notch)")] InnerCorner,
}

/// <summary>
/// One edge picture: monotone (grey + transparency) so floors can tint it. <see cref="Anchor"/>
/// is the row of the picture that sits on the walkway's edge line (0 = top, 1 = bottom): the part
/// above it lies on the ground, the part below hangs over the wall.
/// Runs are repeated along the edge (their width is one repeat); the others are placed once.
/// </summary>
public sealed class EdgePicture
{
    [Texture] public string Texture { get; set; } = "";
    [Range(0, 1)] public float Anchor { get; set; } = 0.5f;
}

/// <summary>One side of an edge prefab: where the ground meets a wall going down, or a wall going up.</summary>
public sealed class EdgeSideDef
{
    public EdgePicture Run { get; set; } = new();
    public EdgePicture End { get; set; } = new();
    public EdgePicture OuterCorner { get; set; } = new();
    public EdgePicture InnerCorner { get; set; } = new();

    public EdgePicture Get(EdgePart part) => part switch
    {
        EdgePart.Run => Run,
        EdgePart.End => End,
        EdgePart.OuterCorner => OuterCorner,
        _ => InnerCorner,
    };
}

/// <summary>
/// An edge look ("Grassy fringe"): what covers the seam where walkable ground meets a wall going
/// down (its lower edges) or a wall going up (its upper edges). Pictures are monotone; each floor
/// that uses it picks the colour, size and so on (see <see cref="FloorEdge"/>).
/// </summary>
[DefFolder("edgeprefabs", "Edge prefabs")]
[Tooltip("Grass, shrubs... along the edges of the walkway, over the seam with the walls.")]
public sealed class EdgePrefabDef : Def
{
    public string Category { get; set; } = "Edges";
    [Tooltip("Where the ground meets a wall going down (the walkway's lower edges).")]
    public EdgeSideDef Down { get; set; } = new();
    [Tooltip("Where the ground meets a wall going up (the walkway's upper edges).")]
    public EdgeSideDef Up { get; set; } = new();
    [Tooltip("Edges facing down-right (or up-right) use the run mirrored, so the light falls the same way.")]
    public bool MirrorRightRuns { get; set; } = true;
    [Tooltip("The colour used while building it (pictures are saved monotone; floors pick the real colour).")]
    public string PreviewTint { get; set; } = "#6fae4a";
    /// <summary>Steps of the edge builder that have been approved.</summary>
    [Hidden] public List<string> Approved { get; set; } = new();

    public EdgeSideDef Side(bool up) => up ? Up : Down;
}

/// <summary>An edge on a floor: which prefab, and how it looks here (all edges on the list are drawn, in order).</summary>
public sealed class FloorEdge
{
    [Ref(typeof(EdgePrefabDef))] public string Prefab { get; set; } = "";
    public bool Enabled { get; set; } = true;
    [Tooltip("Multiplied over the monotone pictures, #RRGGBB.")] public string Tint { get; set; } = "#6fae4a";
    [Range(0.25f, 3)] public float Scale { get; set; } = 1f;
    [Range(0, 1)] public float Opacity { get; set; } = 1f;
    [Range(-48, 48), Tooltip("Moves it down (+) or up (-) from the edge line, pixels.")] public float OffsetY { get; set; }
    [Tooltip("Draw it where the ground meets walls going down.")] public bool Down { get; set; } = true;
    [Tooltip("Draw it where the ground meets walls going up.")] public bool Up { get; set; } = true;
}

/// <summary>
/// One place an edge picture goes on a tile. Runs: the stretch <see cref="A"/> (left end) to
/// <see cref="B"/> (right end) along a cell's edge. Ends and corners: the point <see cref="A"/>.
/// <see cref="Mirror"/>: a run on an edge facing right (when the prefab mirrors those), or an end
/// where the edge stops on its left (pictures are drawn for one stopping on its right).
/// </summary>
public sealed record EdgeSpot(EdgePart Part, bool Up, Vector2 A, Vector2 B, bool Mirror, CellCoord Cell);

/// <summary>
/// Works out a tile's edges from its walkable cells: every edge of a walkable cell whose neighbour
/// (on the tile) isn't walkable. Lower edges meet walls going down, upper edges walls going up.
/// Where two edges of the same side meet: an outer corner (one cell's point) or an inner corner (a
/// notch). Where an edge stops without meeting another of its side: an end. At the tile's border the
/// edge just carries on into the next tile (no end).
/// </summary>
public static class EdgeMap
{
    private enum Kind { DownLeft, DownRight, UpLeft, UpRight }

    private readonly record struct Edge(CellCoord Cell, Kind Kind, Vector2 A, Vector2 B);

    public static List<EdgeSpot> Build(TileDef tile)
    {
        var spots = new List<EdgeSpot>();
        foreach (bool up in new[] { false, true })
        {
            var edges = new List<Edge>();
            foreach (var c in IsoGrid.AllCells)
            {
                if (!tile.IsWalkable(c)) continue;
                var p = IsoGrid.CellCenter(c);
                Vector2 left = new(p.X - IsoGrid.HalfW, p.Y), right = new(p.X + IsoGrid.HalfW, p.Y),
                        top = new(p.X, p.Y - IsoGrid.HalfH), bottom = new(p.X, p.Y + IsoGrid.HalfH);
                if (!up)
                {
                    if (Open(tile, new CellCoord(c.Q, c.R + 1))) edges.Add(new(c, Kind.DownLeft, left, bottom));
                    if (Open(tile, new CellCoord(c.Q + 1, c.R))) edges.Add(new(c, Kind.DownRight, bottom, right));
                }
                else
                {
                    if (Open(tile, new CellCoord(c.Q - 1, c.R))) edges.Add(new(c, Kind.UpLeft, left, top));
                    if (Open(tile, new CellCoord(c.Q, c.R - 1))) edges.Add(new(c, Kind.UpRight, top, right));
                }
            }
            foreach (var e in edges)
                spots.Add(new EdgeSpot(EdgePart.Run, up, e.A, e.B, e.Kind is Kind.DownRight or Kind.UpRight, e.Cell));

            // Points: corners where two edges of this side meet; ends where one stops.
            var at = new Dictionary<(int, int), List<(Edge edge, bool isRightEnd)>>();
            void Add(Vector2 v, Edge e, bool rightEnd)
            {
                var k = ((int)MathF.Round(v.X), (int)MathF.Round(v.Y));
                if (!at.TryGetValue(k, out var l)) at[k] = l = new();
                l.Add((e, rightEnd));
            }
            foreach (var e in edges) { Add(e.A, e, false); Add(e.B, e, true); }
            foreach (var (k, list) in at)
            {
                var point = new Vector2(k.Item1, k.Item2);
                if (list.Count >= 2)
                {
                    // Straight on (the same kind of edge carrying on) is just the run continuing.
                    if (list.Count == 2 && list[0].edge.Kind == list[1].edge.Kind) continue;
                    bool outer = list.Select(x => x.edge.Cell).Distinct().Count() == 1;
                    spots.Add(new EdgeSpot(outer ? EdgePart.OuterCorner : EdgePart.InnerCorner, up, point, point, false, list[0].edge.Cell));
                    continue;
                }
                var (edge, isRight) = list[0];
                // The cell whose edge would carry this one on: off the tile = the next tile continues it.
                if (!IsoGrid.InTile(Continuation(edge, isRight))) continue;
                spots.Add(new EdgeSpot(EdgePart.End, up, point, point, Mirror: !isRight, edge.Cell));
            }
        }
        return spots;
    }

    private static bool Open(TileDef tile, CellCoord n) => IsoGrid.InTile(n) && !tile.IsWalkable(n);

    /// <summary>The cell whose same kind of edge would continue <paramref name="e"/> past its right (or left) end.</summary>
    private static CellCoord Continuation(Edge e, bool right)
    {
        var c = e.Cell;
        int s = right ? 1 : -1;
        return e.Kind switch
        {
            Kind.DownLeft => new(c.Q + s, c.R),
            Kind.DownRight => new(c.Q, c.R - s),
            Kind.UpLeft => new(c.Q, c.R - s),
            _ => new(c.Q + s, c.R),
        };
    }
}
