using Chasm.Core.Animation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Chasm.Game.Animation;

/// <summary>
/// Puffs of cloud let out by a creature's Puffs effects. Once out they belong to the world: they
/// keep drifting where they were released, so a walking creature leaves a trail. Each grows, rises,
/// is carried a little by the clouds' drift, and fades. Everything alive shares one cap
/// (<see cref="MaxAlive"/>), so a big fight can't pile up puffs without end: past it, new puffs
/// aren't let out until old ones fade.
/// </summary>
public sealed class Puffs
{
    /// <summary>Most puffs alive at once, across every creature.</summary>
    public static int MaxAlive { get; set; } = 900;

    private static readonly List<WeakReference<Puffs>> Systems = new();

    /// <summary>Puffs alive across every creature still around.</summary>
    public static int Alive
    {
        get
        {
            int n = 0;
            for (int i = Systems.Count - 1; i >= 0; i--)
                if (Systems[i].TryGetTarget(out var s)) n += s._puffs.Count; else Systems.RemoveAt(i);
            return n;
        }
    }

    public Puffs() => Systems.Add(new WeakReference<Puffs>(this));

    private struct Puff
    {
        public Vector2 Pos, Vel, Drift;
        public float Age, Life, Size0, Size1, Rot, Spin, Alpha, SortY;
        public int Variant;
        public Color Color;
        public Texture2D Sprite;
    }

    private readonly List<Puff> _puffs = new();
    private readonly Dictionary<TrackEffect, float> _owed = new();   // puffs owed since the last draw (rate x time)
    private readonly Random _rng = new();

    public int Count => _puffs.Count;

    /// <summary>Ages, moves and fades every puff; counts up the puffs each effect owes.</summary>
    public void Update(float dt, IEnumerable<TrackEffect>? emitting)
    {
        for (int i = _puffs.Count - 1; i >= 0; i--)
        {
            var p = _puffs[i];
            p.Age += dt;
            if (p.Age >= p.Life) { _puffs.RemoveAt(i); continue; }
            p.Vel *= MathF.Pow(0.35f, dt);              // slows after leaving, like smoke
            p.Pos += (p.Vel + p.Drift) * dt;
            p.Rot += p.Spin * dt;
            _puffs[i] = p;
        }
        if (emitting is null) return;
        foreach (var e in emitting)
            _owed[e] = Math.Min(_owed.GetValueOrDefault(e) + e.Rate * dt, 50);
    }

    /// <summary>
    /// Lets out the puffs <paramref name="e"/> owes from a picture's shape, at its current place on
    /// screen. <paramref name="toWorld"/> takes a canvas pixel of the picture to the world.
    /// </summary>
    public void Emit(TrackEffect e, Texture2D picture, Func<Vector2, Vector2> toWorld, float artScale, bool mirror,
        MistLook look, NoiseSource noise, Color tint, float sortY)
    {
        if (!_owed.TryGetValue(e, out float owed) || owed < 1) return;
        int n = (int)owed;
        _owed[e] = owed - n;
        var points = EmitPoints.Of(picture);
        if (points.Count == 0) return;
        var sprites = PuffSprites.Of(noise);
        float dir = MathHelper.ToRadians(e.Direction);
        float windRad = MathHelper.ToRadians(look.Direction);
        var wind = new Vector2(MathF.Cos(windRad), MathF.Sin(windRad)) * look.Speed * e.Wind;
        int room = MaxAlive - Alive;
        for (int k = 0; k < n; k++)
        {
            if (room-- <= 0) return;
            var art = points[_rng.Next(points.Count)] + new Vector2((float)_rng.NextDouble(), (float)_rng.NextDouble());
            float a = dir + MathHelper.ToRadians(e.Spread) * ((float)_rng.NextDouble() - 0.5f);
            var v = new Vector2(MathF.Cos(a), MathF.Sin(a)) * e.Speed * (0.7f + 0.6f * (float)_rng.NextDouble());
            if (mirror) v.X = -v.X;
            float life = e.Life * (0.75f + 0.5f * (float)_rng.NextDouble());
            int variant = _rng.Next(sprites.Length);
            _puffs.Add(new Puff
            {
                Pos = toWorld(art),
                Vel = v * artScale,
                Drift = (wind + new Vector2(0, -e.Rise)) * artScale,
                Life = life,
                Size0 = e.StartSize * artScale,
                Size1 = e.EndSize * artScale,
                Rot = (float)_rng.NextDouble() * MathHelper.TwoPi,
                Spin = ((float)_rng.NextDouble() - 0.5f) * 0.8f,
                Alpha = Math.Clamp(e.Density, 0, 1) * look.Opacity,
                Color = tint,
                Variant = variant,
                Sprite = sprites[variant],
                SortY = sortY,
            });
        }
    }

    /// <summary>Draws every puff (fading in quickly, out slowly).</summary>
    public void Draw(Rendering.RenderQueue queue, Rendering.RenderLayer layer)
    {
        foreach (var p in _puffs)
        {
            float t = p.Age / p.Life;
            float fade = Math.Min(1, t / 0.12f) * (1 - t) * (1 - t) * (3 - 2 * (1 - t)) / 1f;
            float size = p.Size0 + (p.Size1 - p.Size0) * (1 - (1 - t) * (1 - t));
            var color = p.Color * (p.Alpha * fade);
            var sprite = p.Sprite;
            var pos = p.Pos;
            float rot = p.Rot, scale = size / sprite.Width;
            var origin = new Vector2(sprite.Width / 2f, sprite.Height / 2f);
            queue.Add(layer, p.SortY, b => b.Draw(sprite, pos, null, color, rot, origin, scale, SpriteEffects.None, 0));
        }
    }

    /// <summary>Lets go of every puff (the creature is gone).</summary>
    public void Clear() { _puffs.Clear(); _owed.Clear(); }
}

/// <summary>Where in a picture puffs can come from: its visible pixels.</summary>
internal static class EmitPoints
{
    private static readonly Dictionary<Texture2D, List<Vector2>> Cache = new();

    public static List<Vector2> Of(Texture2D t)
    {
        if (Cache.TryGetValue(t, out var list)) return list;
        var px = new Color[t.Width * t.Height];
        t.GetData(px);
        list = new();
        int step = Math.Max(1, (int)MathF.Sqrt(px.Length / 4000f));   // enough points, not every pixel
        for (int y = 0; y < t.Height; y += step)
            for (int x = 0; x < t.Width; x += step)
                if (px[y * t.Width + x].A > 80) list.Add(new Vector2(x, y));
        Cache[t] = list;
        return list;
    }
}

/// <summary>A few soft, lumpy puff sprites made from a cloud's noise (white, premultiplied, tinted when drawn).</summary>
internal static class PuffSprites
{
    private const int Size = 64, Variants = 4;
    private static readonly Dictionary<NoiseSource, Texture2D[]> Cache = new();

    public static Texture2D[] Of(NoiseSource noise)
    {
        if (Cache.TryGetValue(noise, out var s)) return s;
        s = new Texture2D[Variants];
        for (int v = 0; v < Variants; v++)
        {
            var px = new Color[Size * Size];
            var at = new Vector2(0.17f + v * 0.23f, 0.41f + v * 0.31f);
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float dx = (x + 0.5f) / Size * 2 - 1, dy = (y + 0.5f) / Size * 2 - 1;
                    float r = MathF.Sqrt(dx * dx + dy * dy);
                    float lump = noise.Normalized(at + new Vector2(x, y) / (Size * 2.2f));
                    float edge = 0.55f + 0.45f * lump;                   // a lumpy outline
                    float c = Math.Clamp(1 - r / edge, 0, 1);
                    c = c * c * (3 - 2 * c) * (0.75f + 0.25f * lump);    // soft, a little uneven inside
                    px[y * Size + x] = new Color(c, c, c, c);
                }
            s[v] = new Texture2D(noise.Texture.GraphicsDevice, Size, Size);
            s[v].SetData(px);
        }
        Cache[noise] = s;
        return s;
    }
}
