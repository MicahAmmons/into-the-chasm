using Chasm.Tools.MapEditor;
using Chasm.Core;
using Chasm.Game.Hosting;
using Chasm.Game.Scenes;
using Chasm.Tools.ImGuiHost;
using Chasm.Tools.Scenes;

// Developer launcher. --mode map|world|content|combat|anim [--arg <tile id>] jumps straight into a tool.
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
    return;
}

// --generate-brushes: (re)build the premade brush tips for painting edges in content/art/brushes.
if (args.Contains("--generate-brushes"))
{
    var brPaths = Chasm.Game.Assets.ContentPaths.Resolve();
    foreach (var f in Chasm.Tools.Art.BrushArt.Generate(brPaths.Art)) Console.WriteLine($"  {Path.GetRelativePath(brPaths.Root, f)}");
    return;
}

// --generate-edges: (re)build the starter edge prefab ("Grass fringe") in content/art/edges and content/defs/edgeprefabs.
if (args.Contains("--generate-edges"))
{
    Chasm.Core.Serialization.ChasmJson.RegisterAssembly(typeof(ChasmGame).Assembly);
    var edPaths = Chasm.Game.Assets.ContentPaths.Resolve();
    var edReg = new Chasm.Core.Content.DefRegistry();
    edReg.LoadAll(edPaths.Defs);
    foreach (var f in Chasm.Tools.Art.EdgeArt.GenerateStarter(edPaths.Art, edReg)) Console.WriteLine($"  {Path.GetRelativePath(edPaths.Root, f)}");
    return;
}

// --import-frames <folder> --creature <id> --animation <Idle|Walk|...> --frame <n> [--canvas <px> | --scale <f> | --keep-size]
// Imports one frame of layered Procreate art (see docs/animation-pipeline.md).
if (args.Contains("--import-frames"))
{
    Chasm.Core.Serialization.ChasmJson.RegisterAssembly(typeof(ChasmGame).Assembly);
    var ip = Chasm.Game.Assets.ContentPaths.Resolve();
    var reg = new Chasm.Core.Content.DefRegistry();
    reg.LoadAll(ip.Defs);
    string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
    var folder = Arg("--import-frames")!;
    var state = Enum.Parse<Chasm.Core.Animation.AnimState>(Arg("--animation") ?? "Idle", ignoreCase: true);
    int? canvas = args.Contains("--keep-size") || Arg("--scale") is not null ? null : int.Parse(Arg("--canvas") ?? "384");
    float? scale = Arg("--scale") is { } sc ? float.Parse(sc, System.Globalization.CultureInfo.InvariantCulture) : null;
    var opts = new Chasm.Tools.Art.FrameImport.Options(Arg("--creature") ?? Path.GetFileName(Path.GetFullPath(folder)), state, int.Parse(Arg("--frame") ?? "1"), canvas, scale);
    foreach (var line in Chasm.Tools.Art.FrameImport.Run(folder, opts, ip.Art, reg)) Console.WriteLine(line);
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
        "world" => new WorldSandboxScene(options.StartArgument),
        "content" => new ContentBrowserScene(options.StartArgument),
        "combat" => new CombatSandboxScene(options.StartArgument),
        "anim" => new AnimationLabScene(options.StartArgument),
        _ => (Scene)new LauncherScene(),
    };
}, new ImGuiExtension());
game.Run();
