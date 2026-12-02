using Chasm.Core.Animation;
using Chasm.Core.Combat;
using Chasm.Core.Content;
using StbImageSharp;

namespace Chasm.Tools.Art;

/// <summary>
/// Imports one frame of layered art exported from Procreate (Share &gt; PNG Files): every PNG in a
/// folder is a layer of the same frame, on the same canvas.
/// <list type="bullet">
/// <item>Names: an optional order number ("03 body_fill") sets the draw order (low = back) and is
/// dropped; fx_smoke_ / fx_trail_ / fx_emit_ layers become effect layers.</item>
/// <item>Shrinks (premultiplied, so edges stay clean) to a canvas size, about 3x game size, so the
/// repository stays small; big originals stay in Procreate.</item>
/// <item>Writes art/monsters/&lt;creature&gt;/&lt;animation&gt;/&lt;frame&gt;/&lt;layer&gt;.png and adds the
/// frame to the creature's animation (making the animation, and the monster, if they're new).</item>
/// </list>
/// See docs/animation-pipeline.md.
/// </summary>
public static class FrameImport
{
    public sealed record Options(string Creature, AnimState Animation, int Frame, int? Canvas = 384, float? Scale = null);

    public static IEnumerable<string> Run(string folder, Options o, string artRoot, DefRegistry defs)
    {
        var files = Directory.GetFiles(folder, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { yield return $"No PNGs in {folder}."; yield break; }
        string creature = FrameNames.Parse(o.Creature).Name;
        string anim = o.Animation.ToString().ToLowerInvariant();
        string rel = $"monsters/{creature}/{anim}/{o.Frame:00}";
        Directory.CreateDirectory(Path.Combine(artRoot, rel));

        var layers = new List<(FrameNames.Parsed name, string key, int w, int h, byte[] px)>();
        int? srcW = null, srcH = null;
        foreach (var f in files)
        {
            var name = FrameNames.Parse(f);
            ImageResult img;
            using (var stream = File.OpenRead(f)) img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            srcW ??= img.Width; srcH ??= img.Height;
            if (img.Width != srcW || img.Height != srcH)
                yield return $"  note: {Path.GetFileName(f)} is {img.Width}x{img.Height}, the others {srcW}x{srcH} (layers should share one canvas).";
            float factor = o.Scale ?? (o.Canvas is int c && Math.Max(img.Width, img.Height) > c ? c / (float)Math.Max(img.Width, img.Height) : 1f);
            var (w, h, px) = factor < 0.999f ? Shrink(img.Data, img.Width, img.Height, factor) : (img.Width, img.Height, img.Data);
            string key = $"{rel}/{name.Name}.png";
            PngWriter.Write(Path.Combine(artRoot, key), w, h, px, alpha: true);
            layers.Add((name, key, w, h, px));
            yield return $"  {Path.GetFileName(f)}  ->  {key}  ({w}x{h}{(name.Role != TrackRole.Art ? ", " + name.Role + " layer" : "")}{(name.Order is int ord ? ", order " + ord : "")})";
        }

        // The animation set (made if new) and this animation in it.
        bool newDef = !defs.TryGet<AnimationDef>(creature, out var def);
        if (newDef)
        {
            def = new AnimationDef { Id = creature, Name = Title(creature), Kind = AnimationKind.Monster, Scale = 1f / 3f };
            // Feet: the bottom middle of everything that's art.
            int minX = int.MaxValue, maxX = -1, maxY = -1;
            foreach (var l in layers.Where(l => l.name.Role == TrackRole.Art))
                for (int y = 0; y < l.h; y++)
                    for (int x = 0; x < l.w; x++)
                        if (l.px[(y * l.w + x) * 4 + 3] > 24) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
            if (maxX >= 0) { def.AnchorX = (minX + maxX) / 2f; def.AnchorY = maxY; }
        }
        var state = def!.Find(o.Animation);
        if (state is null) { state = new AnimationStateDef { State = o.Animation, FrameDurationMs = 150 }; def.States.Add(state); }

        foreach (var l in layers)
        {
            var track = state.Tracks.FirstOrDefault(t => t.Name == l.name.Name);
            if (track is null)
            {
                var (cx, cy) = Centre(l.px, l.w, l.h);
                track = new AnimationTrackDef { Name = l.name.Name, Role = l.name.Role, PivotX = cx, PivotY = cy };
                if (l.name.Role is TrackRole.Smoke or TrackRole.Trail) track.Effects.Add(TrackEffect.MistFor(l.name.Role));
                state.Tracks.Add(track);
            }
            while (track.Frames.Count < o.Frame) { var c = track.Frames.Count > 0 ? track.Frames[^1].Copy() : new TrackFrame(); c.Image = ""; track.Frames.Add(c); }
            track.Frames[o.Frame - 1].Image = l.key;
        }
        // Order numbers set the draw order of the layers they name; the rest keep their places after them.
        var order = layers.Where(l => l.name.Order is not null).ToDictionary(l => l.name.Name, l => l.name.Order!.Value);
        if (order.Count > 0)
        {
            var old = state.Tracks.ToList();
            state.Tracks.Sort((a, b) =>
            {
                int ka = order.TryGetValue(a.Name, out var oa) ? oa : 100000 + old.IndexOf(a);
                int kb = order.TryGetValue(b.Name, out var ob) ? ob : 100000 + old.IndexOf(b);
                return ka.CompareTo(kb);
            });
        }
        state.NormalizeFrames();
        defs.Save(def);
        yield return $"{(newDef ? "Made" : "Updated")} animation '{def.Id}': {o.Animation} frame {o.Frame}, {state.Tracks.Count} layers ({string.Join(", ", state.Tracks.Select(t => t.Name))}).";

        if (!defs.All<MonsterDef>().Any(m => m.Animation == def.Id))
        {
            var monster = new MonsterDef { Id = def.Id, Name = def.DisplayName, Animation = def.Id, Description = "Imported art: stats are placeholders." };
            if (!defs.Exists(typeof(MonsterDef), monster.Id)) { defs.Save(monster); yield return $"Made monster '{monster.Id}' (placeholder stats) so it shows in the Animation Lab."; }
        }
    }

    private static string Title(string id) => string.Join(" ", id.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    /// <summary>Middle of the layer's visible pixels (a starting pivot).</summary>
    private static (float, float) Centre(byte[] px, int w, int h)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] > 24) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
        return maxX < 0 ? (w / 2f, h / 2f) : (MathF.Round((minX + maxX) / 2f), MathF.Round((minY + maxY) / 2f));
    }

    /// <summary>Area-average shrink with premultiplied alpha (no dark fringes); straight RGBA in and out.</summary>
    public static (int w, int h, byte[] px) Shrink(byte[] src, int sw, int sh, float factor)
    {
        int dw = Math.Max(1, (int)MathF.Round(sw * factor)), dh = Math.Max(1, (int)MathF.Round(sh * factor));
        double fx = sw / (double)dw, fy = sh / (double)dh;
        var outp = new byte[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            double y0 = y * fy, y1 = y0 + fy;
            for (int x = 0; x < dw; x++)
            {
                double x0 = x * fx, x1 = x0 + fx;
                double r = 0, g = 0, b = 0, a = 0, wsum = 0;
                for (int sy = (int)y0; sy < Math.Min(sh, (int)Math.Ceiling(y1)); sy++)
                {
                    double wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                    for (int sx = (int)x0; sx < Math.Min(sw, (int)Math.Ceiling(x1)); sx++)
                    {
                        double wgt = wy * (Math.Min(x1, sx + 1) - Math.Max(x0, sx));
                        int i = (sy * sw + sx) * 4;
                        double al = src[i + 3] / 255.0 * wgt;
                        r += src[i] * al; g += src[i + 1] * al; b += src[i + 2] * al; a += al; wsum += wgt;
                    }
                }
                int o = (y * dw + x) * 4;
                if (a > 1e-9)
                {
                    outp[o] = (byte)Math.Clamp(Math.Round(r / a), 0, 255);
                    outp[o + 1] = (byte)Math.Clamp(Math.Round(g / a), 0, 255);
                    outp[o + 2] = (byte)Math.Clamp(Math.Round(b / a), 0, 255);
                }
                outp[o + 3] = (byte)Math.Clamp(Math.Round(a / Math.Max(1e-9, wsum) * 255), 0, 255);
            }
        }
        return (dw, dh, outp);
    }
}
