using Chasm.Tools.MapEditor;
using Chasm.Core;
using Chasm.Game.Hosting;
using Chasm.Game.Scenes;
using Chasm.Tools.ImGuiHost;
using Chasm.Tools.Scenes;

// Developer launcher. --mode map|walllab|world|content|combat [--arg <tile id>] jumps straight into a tool.
// --resave: load every content file and write it back in the current format (after format changes).
if (args.Contains("--resave"))
{
    Chasm.Core.Serialization.ChasmJson.RegisterAssembly(typeof(ChasmGame).Assembly);
    var paths = Chasm.Game.Assets.ContentPaths.Resolve();
    var reg = new Chasm.Core.Content.DefRegistry();
    reg.LoadAll(paths.Defs);
    foreach (var e in reg.LoadErrors) Console.WriteLine($"[load error] {e}");
    int n = 0;
    foreach (var t in Chasm.Core.Content.DefRegistry.DefTypes)
        foreach (var d in reg.All(t).ToList()) { if (d is Chasm.Core.World.TileDef td) td.CommitWalkable(); reg.Save(d); n++; }
    Console.WriteLine($"Re-saved {n} content files.");
    return;
}

// --make-demo: (re)build the clean test floor 2 with one demo tile and a placeholder wall.
if (args.Contains("--make-demo"))
{
    Chasm.Core.Serialization.ChasmJson.RegisterAssembly(typeof(ChasmGame).Assembly);
    var dp = Chasm.Game.Assets.ContentPaths.Resolve();
    var reg = new Chasm.Core.Content.DefRegistry();
    reg.LoadAll(dp.Defs);
    foreach (var line in Chasm.Tools.MapEditor.DemoContent.Build(reg)) Console.WriteLine(line);
    return;
}

// --generate-stencils: (re)build the starter carve-out stencils in content/art/stencils.
if (args.Contains("--generate-stencils"))
{
    var stPaths = Chasm.Game.Assets.ContentPaths.Resolve();
    foreach (var f in Chasm.Tools.Art.StencilArt.Generate(stPaths.Art)) Console.WriteLine($"  {Path.GetRelativePath(stPaths.Root, f)}");
    foreach (var f in Chasm.Tools.Art.StencilArt.GenerateBottomEdges(stPaths.Art)) Console.WriteLine($"  {Path.GetRelativePath(stPaths.Root, f)}");
    foreach (var f in Chasm.Tools.Art.StencilArt.GenerateEndCaps(stPaths.Art)) Console.WriteLine($"  {Path.GetRelativePath(stPaths.Root, f)}");
    return;
}

// --generate-art: (re)build the placeholder art pack in content/art/placeholder.
if (args.Contains("--generate-art"))
{
    var artPaths = Chasm.Game.Assets.ContentPaths.Resolve();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    foreach (var f in Chasm.Tools.Art.PlaceholderArt.Generate(artPaths.Art))
        Console.WriteLine($"  {Path.GetRelativePath(artPaths.Root, f)}  ({new FileInfo(f).Length / 1024} KB)");
    Console.WriteLine($"Placeholder art generated in {sw.Elapsed.TotalSeconds:0.0}s.");
    return;
}

var options = GameOptions.FromArgs(args, new GameOptions { WindowTitle = $"{GameInfo.Title} - Tools" });
using var game = new ChasmGame(options, s =>
{
    WorldSandboxScene.SandboxDefs = s.Defs;
    return options.StartMode switch
    {
        "map" => new MapEditorScene(options.StartArgument),
        "walllab" => new MapEditorScene(lab: true),
        "world" => new WorldSandboxScene(options.StartArgument),
        "content" => new ContentBrowserScene(options.StartArgument),
        "combat" => new CombatSandboxScene(options.StartArgument),
        _ => (Scene)new LauncherScene(),
    };
}, new ImGuiExtension());
game.Run();
