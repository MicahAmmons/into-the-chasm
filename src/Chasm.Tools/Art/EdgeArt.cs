using Chasm.Core.Content;
using Chasm.Core.World;

namespace Chasm.Tools.Art;

/// <summary>
/// The starter edge prefab, "Grass fringe" (--generate-edges): painted with the premade brushes,
/// the same way the edge builder paints, and saved monotone to content/art/edges/grass_fringe/.
/// Down: tufts along the edge with a few wisps hanging over the cliff. Up: blades growing up
/// against the wall. Ends taper off to the right (left-hand ends mirror); corners are clumps.
/// </summary>
public static class EdgeArt
{
    public const int RunW = 128, RunH = 64, PieceW = 128, PieceH = 96;

    public static IEnumerable<string> GenerateStarter(string artRoot, DefRegistry defs)
    {
        var tuft = BrushArt.Make("grass tuft");
        var blades = BrushArt.Make("grass blades");
        var wispy = BrushArt.Make("wispy grass");
        var hang = BrushArt.Make("hanging moss");
        var rng = new Random(1234);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);

        // Down run: the edge line at 50%. Blades rise above it onto the ground, wisps hang below it.
        var downRun = new MonoCanvas(RunW, RunH);
        for (int i = 0; i < 4; i++) downRun.Stamp(hang, i * 32 + R(0, 16), 48, 0.32f, 0, R(0.6f, 0.8f), 0.55f, false, wrapX: true);
        for (int i = 0; i < 9; i++) downRun.Stamp(tuft, i * 14.2f + R(-3, 3), 26, R(0.42f, 0.55f), R(-0.15f, 0.15f), R(0.85f, 1.05f), 1f, false, wrapX: true);
        for (int i = 0; i < 5; i++) downRun.Stamp(wispy, i * 25.6f + R(0, 10), 24, R(0.32f, 0.4f), R(-0.1f, 0.1f), 1.05f, 0.8f, false, wrapX: true);

        // Up run: the edge line at 70%: blades grow up from it against the wall above.
        var upRun = new MonoCanvas(RunW, RunH);
        for (int i = 0; i < 8; i++) upRun.Stamp(blades, i * 16 + R(-3, 3), 26, R(0.42f, 0.55f), R(-0.12f, 0.12f), R(0.75f, 0.95f), 1f, false, wrapX: true);
        for (int i = 0; i < 9; i++) upRun.Stamp(tuft, i * 14.2f + R(-3, 3), 36, R(0.32f, 0.42f), 0, R(0.9f, 1.05f), 1f, false, wrapX: true);

        // Pieces: 128 x 96, the point in the middle (at 50% down).
        MonoCanvas Piece(Action<MonoCanvas> paint) { var c = new MonoCanvas(PieceW, PieceH); paint(c); return c; }
        var downEnd = Piece(c =>   // the edge comes in from the left and stops in the middle: taper off
        {
            for (int i = 0; i < 6; i++) c.Stamp(tuft, 8 + i * 10, 40, 0.5f - i * 0.05f, R(-0.1f, 0.1f) + i * 0.05f, 0.95f, 1f, false, false);
            c.Stamp(hang, 30, 62, 0.28f, 0, 0.7f, 0.5f, false, false);
        });
        var upEnd = Piece(c => { for (int i = 0; i < 6; i++) c.Stamp(blades, 8 + i * 10, 40, 0.5f - i * 0.05f, i * 0.06f, 0.85f, 1f, false, false); });
        var downOuter = Piece(c =>
        {
            for (int i = 0; i < 7; i++) c.Stamp(tuft, 64 + R(-26, 26), 40 + R(-6, 4), R(0.45f, 0.6f), R(-0.2f, 0.2f), R(0.85f, 1.05f), 1f, false, false);
            c.Stamp(hang, 64, 62, 0.34f, 0, 0.7f, 0.55f, false, false);
        });
        var upOuter = Piece(c => { for (int i = 0; i < 7; i++) c.Stamp(blades, 64 + R(-24, 24), 42 + R(-4, 4), R(0.45f, 0.58f), R(-0.2f, 0.2f), R(0.8f, 0.95f), 1f, false, false); });
        var downInner = Piece(c => { for (int i = 0; i < 4; i++) c.Stamp(tuft, 64 + R(-16, 16), 42, R(0.4f, 0.5f), 0, 0.9f, 1f, false, false); });
        var upInner = Piece(c => { for (int i = 0; i < 4; i++) c.Stamp(blades, 64 + R(-14, 14), 44, R(0.4f, 0.5f), 0, 0.85f, 1f, false, false); });

        string dir = Path.Combine(artRoot, "edges", "grass_fringe");
        Directory.CreateDirectory(dir);
        string Save(string name, MonoCanvas c)
        {
            PngWriter.Write(Path.Combine(dir, name + ".png"), c.Width, c.Height, c.ToRgba(), alpha: true);
            return $"edges/grass_fringe/{name}.png";
        }
        var def = new EdgePrefabDef
        {
            Id = "grass_fringe", Name = "Grass fringe", Category = "Grass",
            Notes = "Starter edge, painted with the premade brushes. Edit it in the edge builder, or use it as a base.",
            Down = new EdgeSideDef
            {
                Run = new() { Texture = Save("down_run", downRun), Anchor = 0.5f },
                End = new() { Texture = Save("down_end", downEnd), Anchor = 0.5f },
                OuterCorner = new() { Texture = Save("down_outer", downOuter), Anchor = 0.5f },
                InnerCorner = new() { Texture = Save("down_inner", downInner), Anchor = 0.5f },
            },
            Up = new EdgeSideDef
            {
                Run = new() { Texture = Save("up_run", upRun), Anchor = 0.7f },
                End = new() { Texture = Save("up_end", upEnd), Anchor = 0.55f },
                OuterCorner = new() { Texture = Save("up_outer", upOuter), Anchor = 0.55f },
                InnerCorner = new() { Texture = Save("up_inner", upInner), Anchor = 0.55f },
            },
        };
        defs.Save(def);
        foreach (var f in Directory.GetFiles(dir, "*.png").OrderBy(f => f)) yield return f;
        yield return defs.PathFor(typeof(EdgePrefabDef), def.Id);
    }
}
