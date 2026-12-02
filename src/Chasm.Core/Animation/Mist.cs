using Chasm.Core.Content;
using Chasm.Core.World;

namespace Chasm.Core.Animation;

/// <summary>What a frame-art layer is for. Only <see cref="Art"/> is drawn as a picture.</summary>
public enum TrackRole
{
    /// <summary>A painted part of the creature (drawn).</summary>
    Art,
    /// <summary>An <c>fx_smoke_</c> blob: where the creature billows smoke (its opacity is the density). Not drawn as art.</summary>
    Smoke,
    /// <summary>An <c>fx_trail_</c> blob: where wisps stream off. Not drawn as art.</summary>
    Trail,
    /// <summary>An <c>fx_emit_</c> dot: where puffs come out. Not drawn as art.</summary>
    Emitter,
}

/// <summary>Where a mist effect's look (texture, colour, drift) comes from.</summary>
public enum MistSource
{
    /// <summary>The monster's home floor's clouds (the floor it's on when it has no home floor set).</summary>
    Home,
    /// <summary>The clouds of the floor it's on now.</summary>
    Current,
    /// <summary>One chosen cloud preset (or just a colour).</summary>
    Fixed,
}

public enum MistMode
{
    /// <summary>Churns in place and spills past the outline on every side.</summary>
    Billow,
    /// <summary>Streams off in one direction, like wisps in the wind.</summary>
    Trail,
}

/// <summary>A mist effect's resolved look: borrowed from a cloud layer.</summary>
public sealed record MistLook(string Texture, string Tint, float Opacity, float Speed, float Direction, float Scale, string From)
{
    public static readonly MistLook Plain = new(CloudStack.DefaultTexture, "#ffffff", 1f, 20f, 0f, 1f, "plain white mist");
}

/// <summary>Picks a mist effect's look from the clouds: home floor, current floor or a fixed preset.</summary>
public static class MistMaterials
{
    /// <param name="homeFloor">The monster's home floor number (null = no home set: uses the current floor).</param>
    /// <param name="currentFloor">The floor it's standing on now (null = a sketch tile).</param>
    public static MistLook Resolve(TrackEffect effect, int? homeFloor, int? currentFloor, DefRegistry defs)
    {
        CloudPrefabDef? Prefab(string id) => defs.TryGet<CloudPrefabDef>(id, out var p) ? p : null;
        MistLook FromLayers(IEnumerable<CloudLayer> layers, string from)
        {
            var l = layers.FirstOrDefault(x => x.Enabled && x.Opacity > 0 && !string.IsNullOrEmpty(x.Texture));
            if (l is null) return MistLook.Plain with { Tint = effect.Tint ?? MistLook.Plain.Tint, From = from + " (no clouds: plain mist)" };
            return new MistLook(l.Texture, effect.Tint ?? l.Tint, l.Opacity, l.Speed, l.Direction, l.Scale, $"{from}: {l.Name}");
        }
        MistLook FromFloor(int? number, string what)
        {
            var floor = number is int n ? defs.All<FloorDef>().FirstOrDefault(f => f.Number == n && !f.Archived) ?? defs.All<FloorDef>().FirstOrDefault(f => f.Number == n) : null;
            if (floor is null) return MistLook.Plain with { Tint = effect.Tint ?? MistLook.Plain.Tint, From = $"{what} (no floor: plain mist)" };
            return FromLayers(FloorLayers(floor, Prefab), $"{what} {floor.Number} ({floor.DisplayName})");
        }

        switch (effect.Source)
        {
            case MistSource.Fixed:
                if (Prefab(effect.Preset) is { } p) return FromLayers(p.Layers.Where(x => string.IsNullOrEmpty(x.Prefab)), $"preset {p.DisplayName}");
                return MistLook.Plain with { Tint = effect.Tint ?? MistLook.Plain.Tint, From = "a fixed colour" };
            case MistSource.Current:
                return FromFloor(currentFloor, "this floor");
            default:
                return homeFloor is null ? FromFloor(currentFloor, "home = this floor") : FromFloor(homeFloor, "home floor");
        }
    }

    /// <summary>A floor's cloud layers, back to front, with prefabs opened up (no tile overrides).</summary>
    public static IEnumerable<CloudLayer> FloorLayers(FloorDef floor, Func<string, CloudPrefabDef?> prefabs)
    {
        foreach (var layer in floor.Clouds.Concat(floor.TopClouds))
        {
            if (!layer.Enabled || layer.Opacity <= 0) continue;
            if (!string.IsNullOrEmpty(layer.Prefab))
            {
                foreach (var inner in layer.Layers ?? prefabs(layer.Prefab)?.Layers ?? new())
                    if (inner.Enabled && string.IsNullOrEmpty(inner.Prefab)) yield return inner;
                continue;
            }
            yield return layer;
        }
    }
}

/// <summary>
/// Reading imported layer file names: an optional order number ("03 body_fill", "03_body_fill"),
/// then the name. Names starting fx_smoke_, fx_trail_ or fx_emit_ are effect layers.
/// </summary>
public static class FrameNames
{
    public readonly record struct Parsed(int? Order, string Name, TrackRole Role);

    public static Parsed Parse(string fileName)
    {
        string s = Path.GetFileNameWithoutExtension(fileName).Trim();
        int i = 0;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        int? order = null;
        if (i > 0 && i < s.Length && s[i] is ' ' or '_' or '-' or '.')
        {
            order = int.Parse(s[..i]);
            s = s[(i + 1)..];
        }
        else if (i == s.Length && i > 0) order = int.Parse(s);
        string name = string.Join("_", s.ToLowerInvariant().Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries)).Trim('_');
        var role = name.StartsWith("fx_smoke", StringComparison.Ordinal) ? TrackRole.Smoke
            : name.StartsWith("fx_trail", StringComparison.Ordinal) ? TrackRole.Trail
            : name.StartsWith("fx_emit", StringComparison.Ordinal) ? TrackRole.Emitter
            : TrackRole.Art;
        return new Parsed(order, name.Length == 0 ? "layer" : name, role);
    }
}

/// <summary>
/// Distance from a picture's outline, per pixel: negative inside (how deep), positive outside (how
/// far). Mist uses it to spill past the outline by a chosen reach, or to smoke only near the edge.
/// Exact Euclidean distances (Felzenszwalb &amp; Huttenlocher), computed once per picture.
/// </summary>
public static class DistanceField
{
    /// <param name="alpha">Coverage 0..1, row by row.</param>
    /// <param name="threshold">Coverage counted as "inside".</param>
    public static float[] Compute(float[] alpha, int width, int height, float threshold = 0.5f)
    {
        var inside = new bool[alpha.Length];
        for (int i = 0; i < alpha.Length; i++) inside[i] = alpha[i] >= threshold;
        var toInside = Edt(inside, width, height, target: true);    // outside pixels: distance to the shape
        var toOutside = Edt(inside, width, height, target: false); // inside pixels: distance to the edge
        var d = new float[alpha.Length];
        for (int i = 0; i < d.Length; i++)
            d[i] = inside[i] ? -(MathF.Sqrt(toOutside[i]) - 0.5f) : MathF.Sqrt(toInside[i]) - 0.5f;
        return d;
    }

    private const double Inf = 1e20;

    /// <summary>Squared distance from every pixel to the nearest pixel where inside == target.</summary>
    private static float[] Edt(bool[] inside, int w, int h, bool target)
    {
        var f = new double[w * h];
        for (int i = 0; i < f.Length; i++) f[i] = inside[i] == target ? 0 : Inf;
        int n = Math.Max(w, h);
        var col = new double[n]; var outp = new double[n]; var v = new int[n]; var z = new double[n + 1];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) col[y] = f[y * w + x];
            Pass(col, h, outp, v, z);
            for (int y = 0; y < h; y++) f[y * w + x] = outp[y];
        }
        for (int y = 0; y < h; y++)
        {
            Array.Copy(f, y * w, col, 0, w);
            Pass(col, w, outp, v, z);
            Array.Copy(outp, 0, f, y * w, w);
        }
        var r = new float[f.Length];
        for (int i = 0; i < r.Length; i++) r[i] = (float)Math.Min(f[i], 1e12);
        return r;
    }

    /// <summary>One dimension of the transform: lower envelope of parabolas.</summary>
    private static void Pass(double[] f, int n, double[] d, int[] v, double[] z)
    {
        int k = 0;
        v[0] = 0; z[0] = -Inf; z[1] = Inf;
        for (int q = 1; q < n; q++)
        {
            double s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
            while (s <= z[k])
            {
                k--;
                s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
            }
            k++;
            v[k] = q; z[k] = s; z[k + 1] = Inf;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            d[q] = (double)(q - v[k]) * (q - v[k]) + f[v[k]];
        }
    }
}
