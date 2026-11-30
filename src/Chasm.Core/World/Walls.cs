using System.Numerics;
using System.Text.Json.Serialization;
using Chasm.Core.Content;
using Chasm.Core.Grid;

namespace Chasm.Core.World;

public enum EndCapStyle
{
    [Label("None (hard cut)")] None,
    [Label("Soft (fades out)")] Soft,
    [Label("Stencil (carved shape)")] Stencil,
}

public enum CornerStyle
{
    [Label("Seam (the faces meet on a line)")] Seam,
    [Label("Bevel (a narrow cut face across the corner)")] Bevel,
}

/// <summary>One look for the outer corners (where a wall sticks out to a point).</summary>
public sealed class OuterCornerVariant
{
    public string Name { get; set; } = "Corner";
    public CornerStyle Style { get; set; } = CornerStyle.Seam;
    [Range(-60, 60), Tooltip("Tilts the corner line (degrees). 0 = straight down.")] public float Lean { get; set; }
    [Range(0, 80), Tooltip("Softness where the pieces meet (pixels).")] public float Blend { get; set; } = 10f;
    [Range(2, 60), Tooltip("Bevel: width of the cut face (pixels).")] public float BevelWidth { get; set; } = 14f;
    [Range(0.2f, 1.5f), Tooltip("Bevel: brightness of the cut face. Empty = halfway between the left and right shades.")]
    public float? BevelShade { get; set; }
    [Range(0, 1), Tooltip("A thin light line down the corner edge.")] public float Highlight { get; set; } = 0.2f;
    [Range(1, 20)] public float HighlightWidth { get; set; } = 3f;
}

/// <summary>One look for the inner corners (a notch where two walls meet going in).</summary>
public sealed class InnerCornerVariant
{
    public string Name { get; set; } = "Notch";
    [Range(-60, 60)] public float Lean { get; set; }
    [Range(0, 80)] public float Blend { get; set; } = 10f;
    [Range(0, 1), Tooltip("Darkening in the notch, which reads as depth.")] public float Shadow { get; set; } = 0.3f;
    [Range(2, 80)] public float ShadowWidth { get; set; } = 48f;
    [Range(0, 8), Tooltip("How far down the shadow reaches before it fades away (cells). 0 = all the way down the wall.")]
    public float ShadowDepth { get; set; } = 1.5f;
}

/// <summary>One look for where a wall ends (next to cells painted 'no wall').</summary>
public sealed class EndCapVariant
{
    public string Name { get; set; } = "End";
    public EndCapStyle Style { get; set; } = EndCapStyle.Soft;
    [Range(4, 128)] public float Softness { get; set; } = 48f;
    /// <summary>Stencil style: what happens in each cell of the end's column, top first.</summary>
    public List<EndCapRow> Rows { get; set; } = new();
    /// <summary>Stencil style: use a saved combo's rows instead (stays linked to it).</summary>
    [Ref(typeof(EndCapComboDef))] public string Combo { get; set; } = "";

    // Older files had one stencil: it becomes the top row.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Stencil { get => null; set { if (!string.IsNullOrEmpty(value) && Rows.Count == 0) Rows.Add(new EndCapRow { Mode = EndCapRowMode.Stencil, Stencil = value }); } }

    /// <summary>The default end: cut straight, nothing else.</summary>
    public static EndCapVariant Straight() => new() { Name = "Straight edge", Style = EndCapStyle.None };
    public bool IsStraight => Style == EndCapStyle.None;

    /// <summary>The rows in use: the linked combo's, else its own.</summary>
    public List<EndCapRow> RowsFrom(Func<string, EndCapComboDef?>? combos) =>
        !string.IsNullOrEmpty(Combo) && combos?.Invoke(Combo) is { } c ? c.Rows : Rows;
}

public enum EndCapRowMode
{
    [Label("Keep (draw as normal)")] Keep,
    [Label("Stencil (shape it)")] Stencil,
    [Label("Hide (draw nothing)")] Hide,
}

/// <summary>One cell of a wall end's column (row 1 = the top cell, under the walkway).</summary>
public sealed class EndCapRow
{
    public EndCapRowMode Mode { get; set; } = EndCapRowMode.Keep;
    [Texture] public string Stencil { get; set; } = "";
    [Range(-180, 180)] public float Rotation { get; set; }
    [Range(-64, 64)] public float OffsetX { get; set; }
    [Range(-32, 32)] public float OffsetY { get; set; }
    [Range(0.25f, 3)] public float Scale { get; set; } = 1f;
    public bool FlipY { get; set; }
    /// <summary>The mask mirrored left-right (set when an end is shaped while looking at a left-hand end).</summary>
    public bool FlipX { get; set; }
}

/// <summary>
/// A saved set of end-cap rows (e.g. "Taper, 4 cells"), reusable by any wall. Walls that use it
/// stay linked, so improving the combo improves every wall using it.
/// </summary>
[DefFolder("endcaps", "End cap combos")]
[Tooltip("A reusable column of end-cap masks.")]
public sealed class EndCapComboDef : Def
{
    public List<EndCapRow> Rows { get; set; } = new();
}

/// <summary>
/// One look for a wall's bottom edge on a floor: a strip mask laid along the wall where it fades
/// into the clouds, giving the bottom a shape (rock tips, crumbling...). It's anchored to the fade,
/// so it moves with the cloud level.
/// </summary>
public sealed class BottomEdgeVariant
{
    public string Name { get; set; } = "Bottom";
    [Texture, Tooltip("A strip: opaque = keep, transparent = cut. Repeats along the wall.")]
    public string Stencil { get; set; } = "";
    [Range(-4, 4), Tooltip("Moves the strip up (-) or down (+) from the middle of the fade, in cells.")]
    public float Offset { get; set; }
    [Range(8, 256), Tooltip("How tall the strip is (pixels).")] public float Height { get; set; } = 64f;
    [Range(32, 1024), Tooltip("How wide one repeat of the strip is (pixels).")] public float Repeat { get; set; } = 256f;
    public bool FlipX { get; set; }
    [Range(0, 1), Tooltip("0 = the shape only steers how far the fade reaches (misty, fades into the clouds). 1 = the shape cuts the outline.")]
    public float Hardness { get; set; } = 0.25f;
}

/// <summary>A stretch of a wall piece (screen x range) that uses one bottom edge.</summary>
public sealed record BottomSegment(float MinX, float MaxX, string Stencil, float Offset, float Height, float Repeat, bool FlipX, float Hardness = 1f)
{
    public string Key => $"{MinX:0},{MaxX:0}:{Stencil}/{Offset:0.##}/{Height:0}/{Repeat:0}{(FlipX ? "x" : "")}/h{Hardness:0.##}";
}

/// <summary>
/// One wall / cliff look ("Grey wall"), made from a single left-facing picture. Every variation is
/// worked out when a tile is drawn: right face (mirrored, or your own art), outer and inner corners,
/// end caps and an optional rim. Corners and caps can have several variants: tiles use the first
/// unless a specific spot is swapped to another.
/// </summary>
[DefFolder("walls", "Walls")]
[Tooltip("A wall / cliff look made from one left-facing picture.")]
public sealed class WallDef : Def
{
    [Tooltip("Grouping in lists.")] public string Category { get; set; } = "Cliffs";
    [Tooltip("Wall down = cliffs under walkway edges. Wall up = walls rising above them.")]
    public MaterialKind Kind { get; set; } = MaterialKind.WallDown;

    // ---- the picture (global: every part uses these)
    [Texture, Required, Tooltip("The left face: a long strip of wall, facing down-left. Seamless left-right is best.")]
    public string Texture { get; set; } = "";
    [Range(0.1f, 4)] public float Scale { get; set; } = 1f;
    [Range(0, 1), Tooltip("Where the top edge (wall down) or foot (wall up) is in the picture: 0 = top, 1 = bottom.")]
    public float LipLine { get; set; }
    public string Tint { get; set; } = "#ffffff";
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public MaterialWarp? Warp { get; set; }
    [Range(-1.5f, 1.5f), Tooltip("Leans every vertical line of the picture by the same amount (sideways per down, on screen), pivoting on the lip. Every face and wall end leans the same way; corners fold straight down (their own Lean slider tilts them). Negative leans left.")]
    public float Slant { get; set; }
    [Range(0, 4), Tooltip("Recede: the picture's bands get shorter the further they are from the walkway edge, as if the wall falls away from you. 0 = off.")]
    public float Recede { get; set; }
    [Range(1, 10)] public int Depth { get; set; } = 4;
    [Range(1, 24)] public int MaxRun { get; set; } = 12;

    // ---- faces
    [Range(0.2f, 1.5f)] public float LeftShade { get; set; } = 1f;
    [Range(0.2f, 1.5f)] public float RightShade { get; set; } = 0.72f;
    [Texture] public string RightTexture { get; set; } = "";
    public bool SkewFaces { get; set; } = true;
    [Tooltip("At corners the right face lines its picture up with the left face's (mirrored at the corner), so the rock carries on round the corner instead of jumping.")]
    public bool WrapCorners { get; set; } = true;

    // ---- parts with variants (the first is the default everywhere)
    public List<OuterCornerVariant> OuterCorners { get; set; } = new() { new() };
    public List<InnerCornerVariant> InnerCorners { get; set; } = new() { new() };
    /// <summary>Wall ends. The first is always the plain straight edge (the default everywhere); the rest are variations.</summary>
    public List<EndCapVariant> EndCapVariants { get; set; } = new() { EndCapVariant.Straight() };

    // ---- rim
    public bool Rim { get; set; }
    [Range(2, 64)] public float RimHeight { get; set; } = 14f;

    /// <summary>Steps of the wall builder that have been approved.</summary>
    [Hidden] public List<string> Approved { get; set; } = new();

    /// <summary>
    /// <see cref="Recede"/> applied to a distance <paramref name="y"/> from the lip (either sign),
    /// where the picture's edge on that side is <paramref name="span"/> away. The edge stays put;
    /// bands near the lip get taller and far ones shorter: the nearest band is (1 + k)^2 times the
    /// height of the farthest.
    /// </summary>
    public static float Receded(float y, float span, float k)
    {
        if (k <= 0 || span < 1) return y;
        return y * (1 + k) / (1 + k * MathF.Abs(y) / span);
    }

    // ---- older files (one corner / cap setting): folded into the first variant when loaded
    [Hidden, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? CornerBlend { get => null; set { if (value is { } v) { OuterCorners[0].Blend = v; InnerCorners[0].Blend = v; } } }
    [Hidden, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EndCapStyle? EndCaps { get => null; set { if (value is { } v) EndCapVariants[0].Style = v; } }
    [Hidden, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? EndCapSoftness { get => null; set { if (value is { } v) EndCapVariants[0].Softness = v; } }
    [Hidden, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EndCapStencil { get => null; set { if (value is { } v) EndCapVariants[0].Stencil = v; } }

    public OuterCornerVariant Outer(int i) => OuterCorners.Count == 0 ? new() : OuterCorners[Math.Clamp(i, 0, OuterCorners.Count - 1)];
    public InnerCornerVariant Inner(int i) => InnerCorners.Count == 0 ? new() : InnerCorners[Math.Clamp(i, 0, InnerCorners.Count - 1)];
    public EndCapVariant Cap(int i) => EndCapVariants.Count == 0 ? new() : EndCapVariants[Math.Clamp(i, 0, EndCapVariants.Count - 1)];
}

/// <summary>How a wall on a floor fades into the clouds.</summary>
public enum WallFadeMode
{
    [Label("Floor default")] Default,
    [Label("Own numbers")] Own,
    [Label("No fade")] None,
}

/// <summary>A wall in a floor's Walls down / Walls up list, with its optional own fade.</summary>
public sealed class FloorWall
{
    [Ref(typeof(WallDef))] public string Wall { get; set; } = "";
    public WallFadeMode FadeMode { get; set; } = WallFadeMode.Default;
    public WallFade Fade { get; set; } = new();

    /// <summary>Older files kept bottom shapes here; they move into the fade when the floor loads.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<BottomEdgeVariant>? BottomEdges { get; set; }

    /// <summary>The fade this wall uses on a floor (null = no fade): its own, or the floor's default.</summary>
    public WallFade? EffectiveFade(FloorDef? floor, bool up) => FadeMode switch
    {
        WallFadeMode.None => null,
        WallFadeMode.Own => Fade,
        _ => (up ? floor?.WallUpFade : floor?.WallDownFade) ?? new WallFade(),
    };
}

/// <summary>Cells on a tile painted with a wall other than the floor's default ("-" = no wall).</summary>
public sealed class TileWallPaint
{
    public const string NoWall = "-";
    [Tooltip("\"down\" or \"up\".")] public string Side { get; set; } = "down";
    [Tooltip("A wall id from the floor's list, or '-' for no wall.")] public string Wall { get; set; } = "";
    public List<CellCoord> Cells { get; set; } = new();
}

/// <summary>Which part of a wall a variant choice is for.</summary>
public enum WallPart { OuterCorner, InnerCorner, EndCap, BottomEdge }

/// <summary>A tile's choice of variant for one specific corner / end (default = the first).</summary>
public sealed class TileWallVariant
{
    public string Side { get; set; } = "down";
    public WallPart Part { get; set; }
    [Tooltip("The cell that identifies the spot: the walkway cell above an outer corner, the notch cell, or the end's top cell.")]
    public CellCoord Cell { get; set; }
    public int Index { get; set; }
    /// <summary>
    /// Wall ends: which end at that cell (the wall stops on its right, or its left) - a one-cell
    /// face can end both ways at the same cell. Null (older files): every end at the cell.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EndOnRight { get; set; }
}

/// <summary>A spot on a tile where a variant applies (for the editor's swap markers).</summary>
/// <param name="EndOnRight">Wall ends: the wall stops on its right (as end masks are drawn) or its left (they're mirrored).</param>
public sealed record WallJunction(WallPart Part, CellCoord Cell, Vector2 Point, WallDef Wall, int Index, bool Up, int Count, bool EndOnRight = true)
{
    /// <summary>Wall ends: where the end's masks sit (row 0, no mask), for drawing on it.</summary>
    public EndStencil? Frame { get; init; }
    /// <summary>Wall ends: how many 64 px slices the end column has here.</summary>
    public int Slices { get; init; }

    /// <summary>The name of the variant in use (bottom shapes come from the fade the wall uses).</summary>
    public string VariantName(WallFade? fade) => Part switch
    {
        WallPart.OuterCorner => Wall.Outer(Index).Name,
        WallPart.InnerCorner => Wall.Inner(Index).Name,
        WallPart.EndCap => Wall.Cap(Index).Name,
        _ => fade is { BottomEdges.Count: > 0 } f ? f.BottomEdges[Math.Clamp(Index, 0, f.BottomEdges.Count - 1)].Name : "",
    };
}

/// <summary>
/// Part of a mask kept on one side of a line, inside some cells (or the whole mask when Cells is
/// null). The line goes through (X, Y0) and leans by Lean degrees. The piece drawn first keeps a
/// hard edge just past the line; the piece drawn second fades in across it, so together they cover
/// shared cells exactly once.
/// </summary>
public sealed record ClipZone(IReadOnlyCollection<CellCoord>? Cells, float X, bool KeepLeft, bool Ramp, float Blend, float Lean = 0, float Y0 = 0)
{
    private float Tan => MathF.Tan(Lean * MathF.PI / 180f);

    public float Factor(float x, float y = 0)
    {
        if (Lean != 0) x -= Tan * (y - Y0);
        float half = Blend / 2f;
        if (!Ramp) return KeepLeft ? (x <= X + half ? 1f : 0f) : (x >= X - half ? 1f : 0f);
        float t = Blend <= 0.5f ? (x >= X ? 1f : 0f) : Math.Clamp((x - (X - half)) / Blend, 0f, 1f);
        t = t * t * (3 - 2 * t); // smoothstep
        return KeepLeft ? 1f - t : t;
    }

    public string Key => $"{X:0.#}{(KeepLeft ? "L" : "R")}{(Ramp ? "r" : "h")}{Blend:0.#}/{Lean:0.#}@{Y0:0.#}:{(Cells is null ? "all" : string.Join(' ', Cells.OrderBy(c => c.Q).ThenBy(c => c.R)))}";
}

public enum WallPieceKind { Face, Bevel, Highlight, Shadow, Rim }

/// <summary>
/// A mask on one slice of a wall end. The end is the last edge's width of the face (64 px), hanging
/// from the edge line; slice <see cref="Row"/> is the 64 px band at that depth, slanted like the edge.
/// In the mask picture, left is toward the wall and right is the end (left-hand ends mirror), top is
/// toward the walkway. Pixels outside the picture are kept.
/// </summary>
public sealed record EndStencil(float InnerX, float EndX, float EdgeY, float Slope, int Row, bool Up, bool Hide, string Stencil,
    float Rotation = 0, float OffsetX = 0, float OffsetY = 0, float Scale = 1, bool FlipY = false, bool Last = false, float Lean = 0, bool FlipX = false)
{
    /// <summary><see cref="Last"/>: the bottom slice of the wall; hiding it also hides the soft spill below.</summary>
    public const float Size = 64f;
    public string Key => $"{InnerX:0.#},{EndX:0.#},{EdgeY:0.#},{Slope},{Row},{Up}:{(Hide ? "H" : Stencil)}{(FlipY ? "y" : "")}{(FlipX ? "x" : "")}{(Last ? "L" : "")}/{Rotation:0.#},{OffsetX:0.#},{OffsetY:0.#},{Scale:0.##}/l{Lean:0.###}";

    /// <summary>Depth below (or above, for walls up) the edge line at screen x.</summary>
    public float Depth(float x, float y) => (Up ? -1 : 1) * (y - (EdgeY + Slope * (x - InnerX)));

    /// <summary>
    /// <see cref="Lean"/> (sideways per down, on screen; the wall's slant): the depth of a pixel and
    /// its x moved back up the lean to the edge line, so the slices lean with the picture.
    /// </summary>
    /// <summary>The screen point at depth <paramref name="depth"/> below (above, walls up) the edge, at end-frame x <paramref name="ux"/> (the inverse of <see cref="Unlean"/>).</summary>
    public Vector2 Forward(float ux, float depth)
    {
        float sign = Up ? -1 : 1;
        float x = ux + Lean * sign * depth;
        float y = EdgeY + Slope * (x - InnerX) + sign * depth * (1 - Slope * Lean);
        return new Vector2(x, y);
    }

    /// <summary>Where a screen point falls in the end: which slice, and (u, v) inside it (0..1; u from the inner side to the end).</summary>
    public (int row, float u, float v) Locate(float x, float y)
    {
        var (d, ux) = Unlean(x, y);
        float u = (ux - InnerX) / (EndX - InnerX);
        float rows = d / Size;
        int row = (int)MathF.Floor(rows);
        return (row, u, rows - row);
    }

    public (float depth, float x) Unlean(float x, float y)
    {
        float d = Depth(x, y);
        if (Lean == 0) return (d, x);
        float k = 1 - Slope * Lean;
        if (MathF.Abs(k) > 0.05f) d /= k;
        return (d, x - Lean * (Up ? -d : d));
    }
}

/// <summary>One drawn piece of a wall on a tile.</summary>
public sealed class WallPiece
{
    public required WallDef Wall { get; init; }
    public WallPieceKind Kind { get; init; } = WallPieceKind.Face;
    public bool RightFace { get; init; }
    public bool Up { get; init; }
    public List<CellCoord> Cells { get; } = new();
    /// <summary>Where the picture's lip sits.</summary>
    public Vector2 Lip { get; set; }
    /// <summary>Slope (down per across) of the edge line the lip runs along; copies of the picture follow it.</summary>
    public float EdgeSlope { get; set; }
    public float Skew { get; set; }
    public bool Mirror { get; set; }
    public List<ClipZone> Clips { get; } = new();
    /// <summary>
    /// Mirrored faces: the x of a corner to wrap the picture round (its copies are lined up so they're
    /// the left face's picture mirrored there). Null = copies on the world grid.
    /// </summary>
    public float? WrapAt { get; set; }

    /// <summary>Faces: the screen x span of their edge (where the walkway edge they hang from runs).</summary>
    public float SpanMinX { get; set; }
    public float SpanMaxX { get; set; }
    public List<CellStencil> Stencils { get; } = new();
    /// <summary>Wall-end masks, each on one 64 px slice of the end (see <see cref="EndStencil"/>).</summary>
    public List<EndStencil> Ends { get; } = new();
    public EdgeFade? Fade { get; set; }
    /// <summary>Bottom-edge shapes along the piece (need a fade to anchor to).</summary>
    public List<BottomSegment> Bottom { get; } = new();
    /// <summary>Bevel faces: their own brightness.</summary>
    public float Shade { get; set; } = 1f;
    /// <summary>Highlight / shadow strips: how strong.</summary>
    public float Opacity { get; set; } = 1f;

    public bool Rim => Kind == WallPieceKind.Rim;

    /// <summary>How far the picture's vertical lines lean on screen (sideways per down): the wall's slant, the same on every face.</summary>
    public float ScreenLean => Rim ? 0 : Wall.Slant;

    /// <summary><see cref="ScreenLean"/> as an angle (for <see cref="ClipZone.Lean"/>).</summary>
    public float ScreenLeanDegrees => MathF.Atan(ScreenLean) * 180f / MathF.PI;

    /// <summary>Screen y of the edge line (the lip runs along it) at x.</summary>
    public float EdgeYAt(float x) => Lip.Y + EdgeSlope * (x - Lip.X);
    public bool IsOverlay => Kind is WallPieceKind.Highlight or WallPieceKind.Shadow;
    public string Texture => RightFace && !string.IsNullOrEmpty(Wall.RightTexture) ? Wall.RightTexture : Wall.Texture;
    public string Tint => Kind switch
    {
        WallPieceKind.Highlight => "#ffffff",
        WallPieceKind.Shadow => "#000000",
        WallPieceKind.Bevel => ArtMath.Shaded(Wall.Tint, Shade),
        _ => ArtMath.Shaded(Wall.Tint, RightFace ? Wall.RightShade : Wall.LeftShade),
    };

    /// <summary>Screen corners (TL, TR, BR, BL) of the piece's picture.</summary>
    public Vector2[] Corners(int texW, int texH)
    {
        var map = Mapper(texW, texH);
        return new[] { map(0, 0), map(1, 0), map(1, 1), map(0, 1) };
    }

    /// <summary>
    /// Where the point (u, v) of the picture (0..1 across and down) lands on screen. On top of the
    /// corner warp: <see cref="WallDef.Recede"/> shortens the picture's bands the further they are
    /// from the lip (the edges stay put), and <see cref="WallDef.Slant"/> leans every vertical line
    /// by the same amount on screen, pivoting on the lip (left and right faces lean the same way, so
    /// corners stay closed). Rims stay flat.
    /// </summary>
    public Func<float, float, Vector2> Mapper(int texW, int texH)
    {
        float w = texW * Wall.Scale, h = texH * Wall.Scale;
        float top = -Wall.LipLine * h, bottom = (1 - Wall.LipLine) * h;
        var local = new[] { new Vector2(-w / 2, top), new Vector2(w / 2, top), new Vector2(w / 2, bottom), new Vector2(-w / 2, bottom) };
        var warp = Wall.Warp;
        if (warp is not null && RightFace && !string.IsNullOrEmpty(Wall.RightTexture)) warp = ArtMath.Mirrored(warp);
        if (warp is not null) for (int i = 0; i < 4; i++) local[i] += warp.Get(i);
        var hom = Homography.SquareToQuad(local[0], local[1], local[2], local[3]);
        float recede = Rim ? 0 : Math.Max(0, Wall.Recede), skew = Skew;
        // Slant is a lean on screen, the same for every face (applied last, so the picture keeps its height).
        float slant = Rim ? 0 : Wall.Slant;
        float below = bottom, above = -top;
        var anchor = Lip;
        if (Rim) anchor += new Vector2(0, Up ? Wall.RimHeight : -Wall.RimHeight);
        bool mirror = Mirror;
        return (u, v) =>
        {
            var p = hom.Map(mirror ? 1 - u : u, v);
            float y = p.Y;                                   // straight down from the edge line
            if (recede > 0) y = WallDef.Receded(y, y >= 0 ? below : above, recede);
            float x = p.X;
            float sy = y + skew * x;
            float sx = (mirror ? -x : x) + slant * y;
            return new Vector2(anchor.X + sx, anchor.Y + sy);
        };
    }

    /// <summary>
    /// Faces and rims: the picture repeated along the edge so it covers <paramref name="minX"/> to
    /// <paramref name="maxX"/> however long the wall is. The copies sit on a grid fixed in the world
    /// (one picture width apart), so making a path longer never slides the art already there.
    /// Other pieces: the one picture.
    /// </summary>
    public List<Vector2[]> Copies(int texW, int texH, float minX, float maxX) => CopyOffsets(texW, texH, minX, maxX).Select(x => x.corners).ToList();

    /// <summary><see cref="Copies"/>, with how far each copy is moved from the first (add it to <see cref="Mapper"/>).</summary>
    public List<(Vector2[] corners, Vector2 offset)> CopyOffsets(int texW, int texH, float minX, float maxX)
    {
        var one = Corners(texW, texH);
        float w = texW * Wall.Scale;
        if (Kind is not (WallPieceKind.Face or WallPieceKind.Rim) || w < 8) return new() { (one, Vector2.Zero) };
        var list = new List<(Vector2[], Vector2)>();
        // Slant / warp can push a copy's corners well past its own width: look that much further out.
        int reach = (int)MathF.Ceiling(one.Max(p => MathF.Abs(p.X - Lip.X)) / w);
        // Wrapping round a corner at x = wc: copies shifted by 2wc (mod the picture's width) are the
        // mirror image of the left face's copies about wc.
        float phase = WrapAt is float wc && Mirror ? 2 * wc - MathF.Floor(2 * wc / w) * w : 0;
        int k0 = (int)MathF.Floor((minX - w / 2) / w) - reach, k1 = (int)MathF.Ceiling((maxX + w / 2) / w) + reach;
        if (k1 - k0 > 80) return new() { (one, Vector2.Zero) };
        for (int k = k0; k <= k1; k++)
        {
            float dx = k * w + phase - Lip.X;
            var d = new Vector2(dx, EdgeSlope * dx);
            var c = one.Select(p => p + d).ToArray();
            // Only copies that reach into the span.
            if (c.Max(p => p.X) < minX || c.Min(p => p.X) > maxX) continue;
            list.Add((c, d));
        }
        return list.Count > 0 ? list : new() { (one, Vector2.Zero) };
    }
}

/// <summary>
/// Works out a tile's walls from its walkable cells, live.
///
/// Iso directions: (q+1, r) is down-right, (q, r+1) down-left, (q+1, r+1) straight down. A walkable
/// cell whose down-left neighbour isn't walkable has an open lower-left edge: a left face hangs from
/// it. Same on the right. Each face is trimmed to the width of its edges. Outer corners: the faces
/// continue into the cells under the point and meet along a (possibly leaning) line, or a narrow
/// bevel face, with an optional highlight. Inner corners (notches) split the same way, with an
/// optional shadow. Faces next to 'no wall' cells get end caps. Walls up mirror all of this upward.
/// Draw order: left faces, bevels, right faces, highlights / shadows, rims.
/// </summary>
public static class AutoWalls
{
    private const float Slope = 0.5f;

    public static List<WallPiece> Build(TileDef tile, FloorDef? floor, bool up, Func<string, WallDef?> walls, List<WallJunction>? junctions = null,
        Func<string, EndCapComboDef?>? combos = null)
    {
        var lefts = new List<WallPiece>();
        var bevels = new List<WallPiece>();
        var rights = new List<WallPiece>();
        var overlays = new List<WallPiece>();
        var rims = new List<WallPiece>();
        var entries = floor is null ? new List<FloorWall>() : up ? floor.WallsUp : floor.WallsDown;
        var resolved = entries.Select(e => (e, w: walls(e.Wall))).Where(x => x.w is not null).ToList();
        if (resolved.Count == 0) return new();
        var (defEntry, defWall) = (resolved[0].e, resolved[0].w!);
        string side = up ? "up" : "down";
        var paint = new Dictionary<CellCoord, string>();
        foreach (var p in tile.WallPaint.Where(p => p.Side == side))
            foreach (var c in p.Cells) paint[c] = p.Wall;
        var chosen = tile.WallVariants.Where(v => v.Side == side).GroupBy(v => (v.Part, v.Cell, v.EndOnRight)).ToDictionary(g => g.Key, g => g.Last().Index);
        int VariantAt(WallPart part, CellCoord cell, bool? endOnRight = null) =>
            endOnRight is { } r && chosen.TryGetValue((part, cell, r), out var exact) ? exact
            : chosen.TryGetValue((part, cell, null), out var i) ? i : 0;

        int s = up ? -1 : 1;
        bool Walk(CellCoord c) => tile.IsWalkable(c);
        bool Void(CellCoord c) => IsoGrid.InTile(c) && !tile.Walkable[c];
        CellCoord LeftN(CellCoord c) => up ? new(c.Q - 1, c.R) : new(c.Q, c.R + 1);
        CellCoord RightN(CellCoord c) => up ? new(c.Q, c.R - 1) : new(c.Q + 1, c.R);
        CellCoord Down(CellCoord c) => new(c.Q + s, c.R + s);
        List<CellCoord> Column(CellCoord start, int depth)
        {
            var cells = new List<CellCoord>();
            var c = start;
            for (int i = 0; i < depth && Void(c); i++, c = Down(c)) cells.Add(c);
            return cells;
        }
        (WallDef wall, FloorWall entry)? WallFor(CellCoord columnTop)
        {
            var c = columnTop;
            for (int i = 0; i < 10 && Void(c); i++, c = Down(c))
                if (paint.TryGetValue(c, out var id))
                {
                    if (id == TileWallPaint.NoWall) return null;
                    var hit = resolved.FirstOrDefault(x => x.e.Wall == id);
                    if (hit.w is not null) return (hit.w, hit.e);
                }
            return (defWall, defEntry);
        }

        var walk = IsoGrid.AllCells.Where(Walk).ToList();
        var leftOpen = walk.Where(c => Void(LeftN(c))).ToHashSet();
        var rightOpen = walk.Where(c => Void(RightN(c))).ToHashSet();
        var outer = walk.Where(c => leftOpen.Contains(c) && rightOpen.Contains(c)).ToHashSet();
        // Notches: the walkway up-left of a notch gives it a right face, the one up-right a left face.
        var notchRight = new Dictionary<CellCoord, CellCoord>(); // walkable cell -> notch its RIGHT face meets
        var notchLeft = new Dictionary<CellCoord, CellCoord>();  // walkable cell -> notch its LEFT face meets
        foreach (var v in IsoGrid.AllCells.Where(Void))
        {
            var a = up ? new CellCoord(v.Q, v.R + 1) : new CellCoord(v.Q - 1, v.R);   // right face comes from here
            var b = up ? new CellCoord(v.Q + 1, v.R) : new CellCoord(v.Q, v.R - 1);   // left face comes from here
            if (Walk(a) && Walk(b) && rightOpen.Contains(a) && leftOpen.Contains(b)) { notchRight[a] = v; notchLeft[b] = v; }
        }
        var reportedInner = new HashSet<CellCoord>();
        var facesAtCorner = new Dictionary<(int, int), List<WallPiece>>();
        var slantedEnds = new Dictionary<WallPiece, List<ClipZone>>();
        var cornerExtras = new Dictionary<CellCoord, List<WallPiece>>();

        foreach (bool isLeft in new[] { true, false })
        {
            var open = isLeft ? leftOpen : rightOpen;
            // Cells whose open edges lie on one straight line, and their order along it:
            //   down: lower-left edges of (q, r), (q+1, r)...   lower-right edges of (q, r), (q, r+1)...
            //   up:   upper-left edges of (q, r), (q, r-1)...   upper-right edges of (q, r), (q+1, r)...
            Func<CellCoord, int> key = (isLeft ^ up) ? (c => c.R) : (c => c.Q);
            Func<CellCoord, int> pos = !up ? (isLeft ? (c => c.Q) : (c => c.R)) : (isLeft ? (c => -c.R) : (c => c.Q));
            foreach (var line in open.GroupBy(key))
            {
                var sorted = line.OrderBy(pos).ToList();
                var run = new List<CellCoord>();
                (WallDef wall, FloorWall entry)? runWall = null;
                // Where a run stops: next to a cell painted 'no wall' (a cap), or because the walkway
                // does (a step or a turn: 'natural'). Both are wall ends. A run split only because the
                // wall changes or the piece is long enough is not.
                bool startCap = false, startNatural = true;
                void Flush(bool endCap, bool endNatural)
                {
                    if (run.Count > 0 && runWall is { } rw) MakeFace(rw.wall, rw.entry, run.ToList(), isLeft, startCap, endCap, startNatural, endNatural);
                    run.Clear();
                    startCap = false;
                }
                CellCoord? prev = null;
                foreach (var w in sorted)
                {
                    var choice = WallFor(isLeft ? LeftN(w) : RightN(w));
                    bool adjacent = prev is { } p && pos(w) == pos(p) + 1;
                    if (!adjacent) { Flush(false, true); startCap = false; startNatural = true; }
                    if (choice is null) { Flush(true, true); startCap = true; startNatural = true; prev = w; continue; }
                    if (run.Count > 0 && (choice.Value.wall != runWall?.wall || run.Count >= runWall!.Value.wall.MaxRun)) { Flush(false, false); startNatural = false; }
                    if (run.Count == 0) runWall = choice;
                    run.Add(w);
                    prev = w;
                }
                Flush(false, true);
            }
        }
        // Slanted walls: corners fold straight down but ends lean, so on a short face the slanted end
        // can cross the fold. The face round the corner then takes over the slanted outline: it gets
        // the end's cut too (it keeps the side toward the corner, so the rest of that face is untouched).
        foreach (var faces in facesAtCorner.Values)
            foreach (var f in faces)
                foreach (var g in faces)
                    if (g != f && slantedEnds.TryGetValue(f, out var cuts)) g.Clips.AddRange(cuts);
        return lefts.Concat(bevels).Concat(rights).Concat(overlays).Concat(rims).ToList();

        void MakeFace(WallDef wall, FloorWall entry, List<CellCoord> run, bool isLeft, bool capStart, bool capEnd, bool naturalStart, bool naturalEnd)
        {
            bool customRight = !isLeft && !string.IsNullOrEmpty(wall.RightTexture);
            bool mirror = !isLeft && !customRight;
            float desired = !wall.SkewFaces ? 0 : (isLeft ^ up ? Slope : -Slope);
            var fade = FadeFor(entry);
            var piece = new WallPiece
            {
                Wall = wall, RightFace = !isLeft, Up = up,
                Skew = mirror ? -desired : desired, Mirror = mirror,
                Lip = run.Select(w => EdgeMid(w, isLeft, up)).Aggregate(Vector2.Zero, (a, b) => a + b) / run.Count,
                EdgeSlope = (isLeft ^ up) ? Slope : -Slope,
                Fade = fade,
            };
            // A slanted face reaches past its own cells' outline, so its fade is measured from its edge line.
            if (wall.Slant != 0 && fade is { } ff) { piece.Fade = ff.WithLine(piece.Lip, piece.EdgeSlope, wall.Slant); fade = piece.Fade; }
            // The columns under both ends of each edge: one column alone stops in a zig-zag of half
            // diamonds where the wall ends, so the picture wouldn't reach the end. The trims below
            // then cut the face straight.
            foreach (var w in run)
            {
                piece.Cells.AddRange(Column(isLeft ? LeftN(w) : RightN(w), wall.Depth));
                piece.Cells.AddRange(Column(Down(w), wall.Depth));
            }

            // The face's own width: from its edges' leftmost to rightmost point (trimmed below,
            // except on a side that meets a corner, which its seam handles).
            float minX = float.MaxValue, maxX = float.MinValue;
                foreach (var w in run)
            {
                float cx = IsoGrid.CellCenter(w).X;
                float a = isLeft ? cx - IsoGrid.HalfW : cx, b = isLeft ? cx : cx + IsoGrid.HalfW;
                minX = Math.Min(minX, a); maxX = Math.Max(maxX, b);
            }
            bool cornerAtMin = false, cornerAtMax = false;
            float? wrapOuter = null, wrapNotch = null;
            piece.SpanMinX = minX; piece.SpanMaxX = maxX;

            foreach (var w in run)
            {
                // Outer corner under this cell's point.
                if (outer.Contains(w))
                {
                    var col = Column(Down(w), wall.Depth);
                    if (col.Count > 0)
                    {
                        var v = wall.Outer(VariantAt(WallPart.OuterCorner, w));
                        var point = IsoGrid.CellCenter(w) + new Vector2(0, s * IsoGrid.HalfH);
                        float x = point.X, bw = v.Style == CornerStyle.Bevel ? v.BevelWidth : 0;
                        piece.Cells.AddRange(col);
                        // Left face keeps the left side (drawn first, hard); right face fades in.
                        // Along the whole line (not just inside the corner column): the cells either side
                        // interlock like teeth, and cutting only one column left a zig-zag down the corner.
                        float seam = SeamLean(wall, v.Lean);
                        piece.Clips.Add(isLeft
                            ? new ClipZone(null, x - bw / 2, KeepLeft: true, Ramp: false, v.Blend, seam, point.Y)
                            : new ClipZone(null, x + bw / 2, KeepLeft: false, Ramp: true, v.Blend, seam, point.Y));
                        // The point is on the left face's right-hand end and the right face's left-hand end.
                        if (isLeft) cornerAtMax = true; else cornerAtMin = true;
                        wrapOuter ??= point.X;
                        if (isLeft) cornerExtras[w] = AddOuterCornerExtras(wall, v, col, point, fade, w);
                        var key = ((int)MathF.Round(point.X), (int)MathF.Round(point.Y));
                        if (!facesAtCorner.TryGetValue(key, out var atCorner)) facesAtCorner[key] = atCorner = new();
                        atCorner.Add(piece);
                        slantedEnds.TryAdd(piece, new());
                    }
                }
                // Inner corner (notch) this cell shares.
                if ((isLeft ? notchLeft : notchRight).TryGetValue(w, out var notch))
                {
                    var col = Column(notch, wall.Depth);
                    if (col.Count > 0)
                    {
                        var v = wall.Inner(VariantAt(WallPart.InnerCorner, notch));
                        var point = IsoGrid.CellCenter(notch) - new Vector2(0, s * IsoGrid.HalfH);
                        // The right face (from the up-left walkway) keeps the left half and fades in;
                        // the left face (from the up-right walkway, drawn first) keeps the right half.
                        piece.Clips.Add(new ClipZone(null, point.X, KeepLeft: !isLeft, Ramp: !isLeft, v.Blend, SeamLean(wall, v.Lean), point.Y));
                        if (isLeft) cornerAtMin = true; else cornerAtMax = true;
                        wrapNotch ??= point.X;
                        if (reportedInner.Add(notch))
                        {
                            junctions?.Add(new WallJunction(WallPart.InnerCorner, notch, point, wall, VariantAt(WallPart.InnerCorner, notch), up, wall.InnerCorners.Count));
                            if (v.Shadow > 0)
                            {
                                // Strongest right under the notch, fading away going down (unless depth is 0).
                                var shadowFade = v.ShadowDepth > 0 ? new EdgeFade(!up, 0, v.ShadowDepth, FadeAngle.Level).WithLine(point, 0) : fade;
                                var shadow = Strip(wall, WallPieceKind.Shadow, Around(point, wall.Depth), point, v.ShadowWidth, SeamLean(wall, v.Lean), shadowFade);
                                shadow.Opacity = v.Shadow;
                                overlays.Add(shadow);
                            }
                        }
                    }
                }
            }

            // Wall ends: where the wall stops next to 'no wall' cells, or where the walkway steps or
            // turns (not corners, which have their own pieces, and not at the tile's edge, where the
            // next tile carries on: a plain cut there).
            foreach (var (w, isStart) in new[] { (run[0], true), (run[^1], false) })
            {
                bool capped = isStart ? capStart : capEnd;
                if (!capped && !(isStart ? naturalStart : naturalEnd)) continue;
                // A corner that's really built here has its own pieces. (Open on both sides but with
                // walkway right under the point - a step - there's no corner: it's an end.)
                if (outer.Contains(w) && Column(Down(w), wall.Depth).Count > 0) continue;
                if ((isLeft ? notchLeft : notchRight).TryGetValue(w, out var nv) && Column(nv, wall.Depth).Count > 0) continue;
                if (!capped && AtTileEdge(w, isLeft, isStart)) continue;
                var col = Column(isLeft ? LeftN(w) : RightN(w), wall.Depth);
                if (col.Count == 0) continue;
                int visible = VisibleDepth(col);
                // Which way the wall stops is known below; work it out first (swaps are kept per side).
                float xdir0 = !up && !isLeft ? -1 : 1;
                bool endOnRight0 = isStart ? xdir0 < 0 : xdir0 > 0;
                var cap = wall.Cap(VariantAt(WallPart.EndCap, col[0], endOnRight0));
                // Where the wall stops: the end of this cell's edge that touches the gap. Along a
                // line, later cells sit further right, except for down-right faces.
                float xdir = !up && !isLeft ? -1 : 1;
                float cx = EdgeMid(w, isLeft, up).X + (isStart ? -xdir : xdir) * IsoGrid.HalfW / 2;
                bool endOnRight = isStart ? xdir < 0 : xdir > 0;
                // The end's frame: from the inner side to where it stops, slices hanging from the edge line.
                float inner = endOnRight ? cx - IsoGrid.HalfW : cx + IsoGrid.HalfW;
                float slope = (isLeft ^ up) ? 0.5f : -0.5f;
                var mid = EdgeMid(w, isLeft, up);
                float edgeY = mid.Y + slope * (inner - mid.X);
                var frame = new EndStencil(inner, cx, edgeY, slope, 0, up, false, "", Lean: piece.ScreenLean);
                // The marker sits on the end itself (just in from where it stops, half a cell down),
                // so two ends at one cell don't sit on top of each other.
                var spot = frame.Forward(cx + (inner - cx) * 0.25f, EndStencil.Size * 0.5f * Math.Min(visible, 2));
                junctions?.Add(new WallJunction(WallPart.EndCap, col[0], spot, wall, VariantAt(WallPart.EndCap, col[0], endOnRight), up, wall.EndCapVariants.Count, endOnRight)
                    { Frame = frame, Slices = visible });
                if (cap.Style == EndCapStyle.Soft)
                    piece.Clips.Add(new ClipZone(null, cx, KeepLeft: endOnRight, Ramp: true, cap.Softness, piece.ScreenLeanDegrees, piece.EdgeYAt(cx)));
                else if (cap.Style == EndCapStyle.Stencil)
                {
                    // Slice by slice down the end: keep, shape with a mask, or hide. The end is the last
                    // edge's width of the face, from the inner side to where the wall stops.
                    var rows = cap.RowsFrom(combos);
                    for (int i = 0; i < col.Count && i < rows.Count; i++)
                    {
                        var row = rows[i];
                        if (row.Mode == EndCapRowMode.Keep) continue;
                        piece.Ends.Add(new EndStencil(inner, cx, edgeY, slope, i, up, row.Mode == EndCapRowMode.Hide, row.Stencil,
                            row.Rotation, row.OffsetX, row.OffsetY, row.Scale, row.FlipY, Last: i == col.Count - 1, Lean: piece.ScreenLean, FlipX: row.FlipX));
                    }
                }
            }

            // Bottom shapes (from the fade the wall uses): each edge cell's stretch can use its own variant.
            var shapes = entry.EffectiveFade(floor, up)?.BottomEdges ?? new List<BottomEdgeVariant>();
            if (fade is not null && shapes.Count > 0)
                foreach (var w in run)
                {
                    float cx = IsoGrid.CellCenter(w).X;
                    float a = isLeft ? cx - IsoGrid.HalfW : cx, b = isLeft ? cx : cx + IsoGrid.HalfW;
                    var top = isLeft ? LeftN(w) : RightN(w);
                    int vi = Math.Clamp(VariantAt(WallPart.BottomEdge, top), 0, shapes.Count - 1);
                    var be = shapes[vi];
                    // Corners: stretch the end segments over the seam so both sides of a corner match.
                    if (outer.Contains(w) || (isLeft ? notchLeft : notchRight).ContainsKey(w)) { a -= 40; b += 40; }
                    if (!string.IsNullOrEmpty(be.Stencil))
                    {
                        var seg = new BottomSegment(a, b, be.Stencil, be.Offset, be.Height, be.Repeat, be.FlipX, be.Hardness);
                        piece.Bottom.Add(seg);
                        // The corner's bevel / highlight end the same way as the face beside them.
                        if (cornerExtras.TryGetValue(w, out var extras)) foreach (var x in extras) x.Bottom.Add(seg with { MinX = cx - 80, MaxX = cx + 80 });
                    }
                    junctions?.Add(new WallJunction(WallPart.BottomEdge, top, EdgeMid(w, isLeft, up) + new Vector2(0, s * (fade.Value.StartCells + fade.Value.LengthCells * 0.5f) * EdgeFade.CellPx), wall, vi, up, shapes.Count));
                }

            // The picture carries on round a corner (outer corners first: they're in front).
            if (wall.WrapCorners && piece.Mirror) piece.WrapAt = wrapOuter ?? wrapNotch;

            // Trim to the edges' width (whole mask: the soft edge spills past cell borders).
            // With a slant they lean with the picture, so the face's ends follow its lines.
            float lean = piece.ScreenLean, leanDeg = piece.ScreenLeanDegrees;
            // Not where the face runs off the tile: it carries on into the next tile and the screen
            // border cuts it (a slanted cut there carved a wedge out of the wall at the border).
            bool borderAtMin = false, borderAtMax = false;
            foreach (var (w, isStart) in new[] { (run[0], true), (run[^1], false) })
            {
                if (!AtTileEdge(w, isLeft, isStart)) continue;
                float xdir = !up && !isLeft ? -1 : 1;
                float endX = EdgeMid(w, isLeft, up).X + (isStart ? -xdir : xdir) * IsoGrid.HalfW / 2;
                if (MathF.Abs(endX - minX) < MathF.Abs(endX - maxX)) borderAtMin = true; else borderAtMax = true;
            }
            if (!cornerAtMax && !borderAtMax) AddEndCut(new ClipZone(null, maxX + 0.5f, KeepLeft: true, Ramp: false, 0, leanDeg, piece.EdgeYAt(maxX)));
            if (!cornerAtMin && !borderAtMin) AddEndCut(new ClipZone(null, minX - 0.5f, KeepLeft: false, Ramp: false, 0, leanDeg, piece.EdgeYAt(minX)));
            void AddEndCut(ClipZone cut)
            {
                piece.Clips.Add(cut);
                // A slanted end: the face round the corner from it is cut by it too (see the end of Build).
                if (lean != 0) slantedEnds.GetValueOrDefault(piece)?.Add(cut);
            }
            if (lean != 0)
            {
                // A leaning face reaches past its last column on the side it leans toward: hang more
                // columns from the same edge line there (so the fade still starts at the edge), and
                // let the leaning cut above trim them.
                int side = Math.Sign(lean * s);                        // +1: the bottom drifts right
                if (side > 0 ? !cornerAtMax : !cornerAtMin)
                {
                    float drift = Math.Abs(lean) * (wall.Depth + 1) * IsoGrid.CellHeight;
                    int extra = (int)MathF.Ceiling(drift / IsoGrid.HalfW) + 1;
                    var step = (isLeft ^ up) ? new CellCoord(1, 0) : new CellCoord(0, 1);  // along the edge line
                    float limit = side > 0 ? maxX : minX;
                    foreach (var end in new[] { run[0], run[^1] })
                        for (int k = -extra; k <= extra; k++)
                        {
                            var at = new CellCoord(end.Q + k * step.Q, end.R + k * step.R);
                            foreach (var c in Column(isLeft ? LeftN(at) : RightN(at), wall.Depth).Concat(Column(Down(at), wall.Depth)))
                            {
                                float cx = IsoGrid.CellCenter(c).X;
                                if (side > 0 ? cx > limit - IsoGrid.HalfW : cx < limit + IsoGrid.HalfW) piece.Cells.Add(c);
                            }
                        }
                }
            }
            var distinct = piece.Cells.Distinct().ToList();
            piece.Cells.Clear();
            piece.Cells.AddRange(distinct);
            if (piece.Cells.Count == 0) return;
            (isLeft ? lefts : rights).Add(piece);
            if (wall.Rim) rims.Add(MakeRim(wall, run, isLeft, piece));
        }

        // Bevel face + highlight for an outer corner (added once, with the left face). Returns them.
        List<WallPiece> AddOuterCornerExtras(WallDef wall, OuterCornerVariant v, List<CellCoord> col, Vector2 point, EdgeFade? fade, CellCoord w)
        {
            var made = new List<WallPiece>();
            junctions?.Add(new WallJunction(WallPart.OuterCorner, w, point, wall, VariantAt(WallPart.OuterCorner, w), up, wall.OuterCorners.Count));
            float x = point.X;
            float edge = x;
            if (v.Style == CornerStyle.Bevel && v.BevelWidth > 0)
            {
                // A narrow face looking straight out of the corner, between the left and right faces.
                var bevel = new WallPiece
                {
                    Wall = wall, Kind = WallPieceKind.Bevel, Up = up, Lip = point, Skew = 0, Mirror = false, Fade = fade,
                    Shade = v.BevelShade ?? (wall.LeftShade + wall.RightShade) / 2f,
                };
                bevel.Cells.AddRange(Around(point, wall.Depth));
                bevel.Clips.Add(new ClipZone(null, x - v.BevelWidth / 2, KeepLeft: false, Ramp: true, v.Blend, SeamLean(wall, v.Lean), point.Y));
                bevel.Clips.Add(new ClipZone(null, x + v.BevelWidth / 2, KeepLeft: true, Ramp: false, v.Blend, SeamLean(wall, v.Lean), point.Y));
                bevels.Add(bevel);
                made.Add(bevel);
                edge = x - v.BevelWidth / 2; // the lit edge: where the left face turns onto the bevel
            }
            if (v.Highlight > 0)
            {
                var hl = Strip(wall, WallPieceKind.Highlight, Around(point, wall.Depth), new Vector2(edge, point.Y), v.HighlightWidth, SeamLean(wall, v.Lean), fade);
                hl.Opacity = v.Highlight;
                overlays.Add(hl);
                made.Add(hl);
            }
            return made;
        }

        // The cells of an end's column you can actually see: it's hidden from the first cell where
        // another face (in front, lower on screen) starts. E.g. a step: one cell.
        int VisibleDepth(List<CellCoord> col)
        {
            for (int i = 1; i < col.Count; i++)
            {
                var c = col[i];
                bool faceTop = up
                    ? Walk(new CellCoord(c.Q + 1, c.R)) || Walk(new CellCoord(c.Q, c.R + 1))
                    : Walk(new CellCoord(c.Q, c.R - 1)) || Walk(new CellCoord(c.Q - 1, c.R));
                if (faceTop) return i;
            }
            return col.Count;
        }

        // The run's end touches the tile's edge: the cell beyond it along the line (or its column) is off the tile.
        bool AtTileEdge(CellCoord w, bool isLeft, bool isStart)
        {
            var step = (isLeft ^ up) ? new CellCoord(1, 0) : new CellCoord(0, 1);
            int dir = (up && isLeft ? -1 : 1) * (isStart ? -1 : 1);
            var next = new CellCoord(w.Q + dir * step.Q, w.R + dir * step.R);
            return !IsoGrid.InTile(next) || !IsoGrid.InTile(isLeft ? LeftN(next) : RightN(next));
        }

        // A corner's line: straight down from the corner point unless the corner has its own lean.
        // Not the wall's slant: the slant leans the picture inside each face, but the fold between two
        // faces runs straight down - leaning it made one face spill past the corner over the other,
        // and their fades (each measured from its own edge, which cross at the point) stop matching.
        static float SeamLean(WallDef wall, float degrees) => degrees;

        // The empty cells under (or over) a corner point, one column either side included: a band down
        // the corner line crosses the tips of the neighbouring columns too.
        List<CellCoord> Around(Vector2 point, int depth, float lean = 0)
        {
            float reach = depth * IsoGrid.CellHeight + IsoGrid.CellHeight;
            return IsoGrid.AllCells.Where(c =>
            {
                if (!Void(c)) return false;
                var p = IsoGrid.CellCenter(c);
                float dy = (p.Y - point.Y) * s;
                // With a slant the corner line leans: follow it down.
                return Math.Abs(p.X - lean * (p.Y - point.Y) - point.X) <= IsoGrid.HalfW + 1 && dy > -IsoGrid.HalfH && dy <= reach;
            }).ToList();
        }

        // A soft vertical (or leaning) band, e.g. a corner highlight or a notch shadow.
        WallPiece Strip(WallDef wall, WallPieceKind kind, List<CellCoord> col, Vector2 at, float width, float lean, EdgeFade? fade)
        {
            var strip = new WallPiece { Wall = wall, Kind = kind, Up = up, Lip = at, Fade = fade };
            strip.Cells.AddRange(col);
            float half = Math.Max(1f, width / 2f);
            strip.Clips.Add(new ClipZone(null, at.X - half / 2, KeepLeft: false, Ramp: true, half, lean, at.Y));
            strip.Clips.Add(new ClipZone(null, at.X + half / 2, KeepLeft: true, Ramp: true, half, lean, at.Y));
            return strip;
        }

        WallPiece MakeRim(WallDef wall, List<CellCoord> run, bool isLeft, WallPiece face)
        {
            var rim = new WallPiece { Wall = wall, Kind = WallPieceKind.Rim, RightFace = face.RightFace, Up = up, Skew = face.Skew, Mirror = face.Mirror, Lip = face.Lip, EdgeSlope = face.EdgeSlope };
            rim.Cells.AddRange(run);
            float cells = Math.Max(0.05f, wall.RimHeight / EdgeFade.CellPx);
            var angle = !wall.SkewFaces ? FadeAngle.Level : (isLeft ^ up ? FadeAngle.DownRight : FadeAngle.DownLeft);
            rim.Fade = new EdgeFade(Lower: up, 0, cells, angle);
            return rim;
        }

        EdgeFade? FadeFor(FloorWall entry) => entry.EffectiveFade(floor, up)?.ToEdge(!up);
    }

    /// <summary>Midpoint of a cell's lower-left / lower-right (or upper) edge.</summary>
    public static Vector2 EdgeMid(CellCoord c, bool left, bool up)
    {
        var p = IsoGrid.CellCenter(c);
        return p + new Vector2(left ? -IsoGrid.HalfW / 2 : IsoGrid.HalfW / 2, (up ? -1 : 1) * IsoGrid.HalfH / 2);
    }
}
