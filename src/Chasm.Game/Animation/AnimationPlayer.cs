using Chasm.Core.Animation;
using Chasm.Game.Assets;
using Chasm.Game.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Chasm.Game.Animation;

/// <summary>
/// Plays an <see cref="AnimationDef"/> for one character: tracks the current state, advances each
/// layer's clock, and queues the frames for drawing at the character's feet. Draws both sprite-sheet
/// layers and frame-art tracks (loose pictures that move per frame, follow each other and carry
/// effects).
///
/// With no AnimationDef (or missing art) it draws a labelled placeholder box, so a brand-new monster
/// is visible and testable before it has art.
/// </summary>
public sealed class AnimationPlayer
{
    private AnimationStateDef? _state;
    private LayerClock[] _clocks = Array.Empty<LayerClock>();
    private LayerClock? _trackClock;
    private float _fxTime;
    private readonly Dictionary<AnimationTrackDef, ScrollEffect> _scrolls = new();

    public AnimationDef? Def { get; private set; }
    public AnimState Requested { get; private set; } = AnimState.Idle;
    public AnimState? Playing => _state?.State;
    public AnimationStateDef? State => _state;
    public float Speed { get; set; } = 1f;

    /// <summary>Size of the placeholder box when there is no art.</summary>
    public Point PlaceholderSize { get; set; } = new(70, 90);

    /// <summary>Where mist effects get their look (the monster's home floor, the floor it's on...). Null = plain white mist.</summary>
    public Func<TrackEffect, MistLook>? MistLooks { get; set; }

    /// <summary>The compiled Mist shader, if there is one. Null = the CPU stand-in draws the mist (slower, same look).</summary>
    public Effect? MistShader { get; set; }

    private readonly Dictionary<TrackEffect, MistCpu> _mistCpu = new();

    /// <summary>Puffs this creature has let out (they drift on in the world).</summary>
    public Puffs Puffs { get; } = new();

    /// <summary>Also draw the effect layers (fx_smoke / fx_trail / fx_emit blobs), in see-through red. Editors use it.</summary>
    public bool ShowEffectLayers { get; set; }

    /// <summary>Show this frame of the frame art (no movement between frames). Null = play normally. Editors use it.</summary>
    public int? HoldFrame { get; set; }

    public AnimationPlayer(AnimationDef? def) { SetDef(def); }

    public void SetDef(AnimationDef? def)
    {
        Def = def;
        _state = null;
        Play(Requested, restart: true);
    }

    /// <summary>Request a state. Re-requesting the current state does nothing unless <paramref name="restart"/>.</summary>
    public void Play(AnimState state, bool restart = false)
    {
        Requested = state;
        if (Def is null) return;
        var resolved = AnimationRules.Resolve(Def, state);
        var next = resolved is null ? null : Def.Find(resolved.Value);
        if (next == _state && !restart) return;
        _state = next;
        _clocks = _state?.Layers.Select(l => new LayerClock(l, Speed)).ToArray() ?? Array.Empty<LayerClock>();
        _trackClock = _state is { Tracks.Count: > 0 } ? new LayerClock(_state.TrackTiming(), Speed) : null;
    }

    /// <summary>True when every non-looping layer has played through (attack finished, etc.).</summary>
    public bool Finished => (_clocks.Length == 0 || _clocks.All(c => c.Finished)) && (_trackClock?.Finished ?? true);

    /// <summary>Current position in the frame sequence (attack timing, "hit on frame 34").</summary>
    public int Position => _trackClock?.Position ?? (_clocks.Length > 0 ? _clocks[0].Position : 0);

    /// <summary>The frame-art frame showing now.</summary>
    public int TrackFrame => HoldFrame ?? Math.Max(0, _trackClock?.Frame ?? 0);

    public void Update(float dt)
    {
        _fxTime += dt;
        foreach (var c in _clocks) c.Update(dt);
        _trackClock?.Update(dt);
        Puffs.Update(dt, _state?.Tracks.Where(t => !t.Hidden).SelectMany(t => t.Effects).Where(e => e.Enabled && e.Kind == TrackEffectKind.Puffs));
    }

    public void Draw(RenderQueue queue, TextureStore textures, Draw draw, Vector2 feet, Facing facing,
        Color tint, string label, RenderLayer layer = RenderLayer.Entities, float? sortY = null, Effect? effect = null)
    {
        float sort = sortY ?? feet.Y;
        if (_state is null || !_state.HasArt)
        {
            var size = PlaceholderSize;
            var box = new Rectangle((int)feet.X - size.X / 2, (int)feet.Y - size.Y + 8, size.X, size.Y);
            queue.Add(layer, sort, b => draw.Placeholder(b, box, label));
            return;
        }
        float setScale = Def?.Scale ?? 1f;

        for (int i = 0; i < _state.Layers.Count; i++)
        {
            var def = _state.Layers[i];
            var clock = _clocks[i];
            int frame = clock.Frame;
            if (frame < 0) continue;
            var tex = textures.Get(def.Texture);
            float sc = def.Scale * setScale;
            int w = (int)(def.FrameWidth * sc), h = (int)(def.FrameHeight * sc);
            var dest = new Rectangle((int)(feet.X - w / 2f), (int)(feet.Y - h / 2f - def.YOffset * setScale), w, h);
            var fx = facing == def.ArtFaces ? SpriteEffects.None : SpriteEffects.FlipHorizontally;
            float layerSort = sort + i * 0.001f;

            if (textures.IsPlaceholder(tex))
            {
                queue.Add(layer, layerSort, b => draw.Placeholder(b, dest, $"{label}\n{_state.State}"));
                continue;
            }
            var src = SourceRect(tex, def, frame);
            if (def.Crossfade)
            {
                float t = clock.FrameProgress;
                var next = SourceRect(tex, def, Math.Max(0, clock.NextFrame));
                queue.Sprite(layer, layerSort, tex, dest, src, tint * (1 - t), fx, effect);
                queue.Sprite(layer, layerSort, tex, dest, next, tint * t, fx, effect);
            }
            else
            {
                queue.Sprite(layer, layerSort, tex, dest, src, tint, fx, effect);
            }
        }

        if (_state.Tracks.Count > 0) DrawTracks(queue, textures, feet, facing, tint, layer, sort + _state.Layers.Count * 0.001f, setScale, effect);
    }

    // ------------------------------------------------------------------ frame art

    /// <summary>Where a track's own canvas point ends up this frame (canvas pixels), its turn and size.</summary>
    public readonly record struct Pose(Vector2 Pivot, Vector2 PivotAt, float Rotation, float Scale)
    {
        public static Pose Identity(Vector2 pivot) => new(pivot, pivot, 0, 1);

        /// <summary>Applies this pose to a canvas point.</summary>
        public Vector2 Apply(Vector2 p)
        {
            var d = (p - Pivot) * Scale;
            float c = MathF.Cos(Rotation), s = MathF.Sin(Rotation);
            return PivotAt + new Vector2(d.X * c - d.Y * s, d.X * s + d.Y * c);
        }
    }

    /// <summary>The frame shown, the next one and how far between them (tweening).</summary>
    private (int frame, int next, float t) FramePosition()
    {
        if (HoldFrame is int h || _trackClock is null) return (HoldFrame ?? 0, HoldFrame ?? 0, 0);
        int f = Math.Max(0, _trackClock.Frame);
        if (_state is not { Tween: true } || (_trackClock.Finished)) return (f, f, 0);
        return (f, Math.Max(0, _trackClock.NextFrame), Math.Clamp(_trackClock.FrameProgress, 0, 1));
    }

    /// <summary>A track's pose this frame, including whatever it follows.</summary>
    public Pose PoseOf(AnimationStateDef state, AnimationTrackDef track) => PoseOf(state, track, FramePosition(), 0);

    private Pose PoseOf(AnimationStateDef state, AnimationTrackDef track, (int frame, int next, float t) at, int depth)
    {
        var a = track.At(at.frame);
        var b = track.At(at.next);
        float L(float x, float y) => x + (y - x) * at.t;
        var pivot = new Vector2(track.PivotX, track.PivotY);
        var own = new Pose(pivot, pivot + new Vector2(L(a.X, b.X), L(a.Y, b.Y)), MathHelper.ToRadians(L(a.Rotation, b.Rotation)), L(a.Scale, b.Scale));
        if (depth < 8 && track.Follows.Length > 0 && state.Tracks.FirstOrDefault(t => t.Name == track.Follows && t != track) is { } parent)
        {
            var p = PoseOf(state, parent, at, depth + 1);
            return new Pose(pivot, p.Apply(own.PivotAt), own.Rotation + p.Rotation, own.Scale * p.Scale);
        }
        return own;
    }

    /// <summary>The canvas point that stands on the cell (the feet).</summary>
    public Vector2 Anchor(TextureStore textures)
    {
        if (Def is { AnchorX: float ax, AnchorY: float ay }) return new Vector2(ax, ay);
        var first = _state?.Tracks.Select(t => t.ImageAt(0)).FirstOrDefault(k => k.Length > 0);
        var tex = textures.Get(first);
        return new Vector2(tex.Width / 2f, tex.Height);
    }

    /// <summary>Canvas pixel of the frame art to screen (canvas) position, for this player standing at <paramref name="feet"/>.</summary>
    public Vector2 ArtToWorld(Vector2 art, Vector2 feet, Facing facing, TextureStore textures)
    {
        var d = (art - Anchor(textures)) * (Def?.Scale ?? 1f);
        if (Def is not null && facing != Def.ArtFaces) d.X = -d.X;
        return feet + d;
    }

    /// <summary>Screen position back to a canvas pixel of the frame art (unmoved), for picking pivots and feet.</summary>
    public Vector2 WorldToArt(Vector2 world, Vector2 feet, Facing facing, TextureStore textures)
    {
        var d = (world - feet) / Math.Max(0.0001f, Def?.Scale ?? 1f);
        if (Def is not null && facing != Def.ArtFaces) d.X = -d.X;
        return Anchor(textures) + d;
    }

    private void DrawTracks(RenderQueue queue, TextureStore textures, Vector2 feet, Facing facing, Color tint, RenderLayer layer, float sort, float setScale, Effect? effect)
    {
        var state = _state!;
        var at = FramePosition();
        bool mirror = Def is not null && facing != Def.ArtFaces;
        var anchor = Anchor(textures);
        for (int i = 0; i < state.Tracks.Count; i++)
        {
            var track = state.Tracks[i];
            if (track.Hidden || track.Opacity <= 0) continue;
            string key = track.ImageAt(at.frame);
            if (key.Length == 0) continue;
            var tex = textures.Get(key);
            if (textures.IsPlaceholder(tex)) continue;
            bool art = track.Role == TrackRole.Art;
            if (art && track.Effects.FirstOrDefault(e => e.Enabled && e.Kind == TrackEffectKind.Scroll) is { } scroll)
            {
                if (!_scrolls.TryGetValue(track, out var se)) _scrolls[track] = se = new ScrollEffect();
                tex = se.Apply(tex, scroll.SpeedX * _fxTime, scroll.SpeedY * _fxTime);
            }
            var pose = PoseOf(state, track, at, 0);
            var d = (pose.PivotAt - anchor) * setScale;
            if (mirror) d.X = -d.X;
            var pos = feet + d;
            var origin = new Vector2(mirror ? tex.Width - track.PivotX : track.PivotX, track.PivotY);
            float rot = mirror ? -pose.Rotation : pose.Rotation;
            float scale = pose.Scale * setScale;
            var color = tint * track.Opacity;
            var fx = mirror ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
            float layerSort = sort + i * 0.001f;

            // Puffs let out from this layer's shape: from here on they drift in the world.
            foreach (var pe in track.Effects)
            {
                if (!pe.Enabled || pe.Kind != TrackEffectKind.Puffs) continue;
                var look = MistLooks?.Invoke(pe) ?? MistLook.Plain;
                var cloud = textures.Get(look.Texture);
                if (textures.IsPlaceholder(cloud)) continue;
                var pp = pose;
                var picture = textures.Get(key);
                Vector2 ToWorld(Vector2 artPt)
                {
                    var dd = (pp.Apply(artPt) - anchor) * setScale;
                    if (mirror) dd.X = -dd.X;
                    return feet + dd;
                }
                var puffColor = Chasm.Game.World.TileRenderer.ParseColor(look.Tint, Color.White) * (track.Opacity * (tint.A / 255f));
                Puffs.Emit(pe, picture, ToWorld, setScale, mirror, look, NoiseSource.Of(cloud), puffColor, layerSort);
            }

            // Mist from this layer's shape: behind the layer itself when it's art.
            foreach (var mist in track.Effects)
            {
                if (!mist.Enabled || mist.Kind != TrackEffectKind.Mist || track.Role == TrackRole.Emitter) continue;
                var look = MistLooks?.Invoke(mist) ?? MistLook.Plain;
                var field = MistShapes.FieldOf(textures.Get(key), MistShapes.PadFor(mist.Reach));
                var shape = MistShapes.ShapeOf(field, mist);
                var mistColor = Chasm.Game.World.TileRenderer.ParseColor(look.Tint, Color.White) * (look.Opacity * track.Opacity) * (tint.A / 255f);
                var mistOrigin = new Vector2(mirror ? field.Width - (track.PivotX + field.Pad) : track.PivotX + field.Pad, track.PivotY + field.Pad);
                float mistSort = layerSort - (art ? 0.0004f : 0);
                var noiseTex = textures.Get(look.Texture);
                if (textures.IsPlaceholder(noiseTex))
                {
                    // No cloud texture to move it with: just the still shape.
                    queue.Add(layer, mistSort, b => b.Draw(shape, pos, null, mistColor, rot, mistOrigin, scale, fx, 0), effect);
                    continue;
                }
                var motion = MistMotion.For(mist, look, _fxTime);
                var noiseStats = NoiseSource.Of(noiseTex);
                if (MistShader is { } sh)
                {
                    var size = new Vector2(shape.Width, shape.Height);
                    queue.AddWithSettings(layer, mistSort, b => b.Draw(shape, pos, null, mistColor, rot, mistOrigin, scale, fx, 0), sh, () =>
                    {
                        sh.Parameters["NoiseTexture"]?.SetValue(noiseStats.Texture);
                        sh.Parameters["ShapeSize"]?.SetValue(size);
                        sh.Parameters["Offset1"]?.SetValue(motion.Offset1);
                        sh.Parameters["Offset2"]?.SetValue(motion.Offset2);
                        sh.Parameters["Scale1"]?.SetValue(motion.Scale1);
                        sh.Parameters["Scale2"]?.SetValue(motion.Scale2);
                        sh.Parameters["Dir"]?.SetValue(motion.Dir);
                        sh.Parameters["Stretch"]?.SetValue(motion.Stretch);
                        sh.Parameters["Trail"]?.SetValue(motion.Trail ? 1f : 0f);
                        sh.Parameters["NoiseLow"]?.SetValue(noiseStats.Low);
                        sh.Parameters["NoiseInvRange"]?.SetValue(1f / (noiseStats.High - noiseStats.Low));
                        sh.GraphicsDevice.SamplerStates[1] = SamplerState.LinearWrap;
                    });
                }
                else
                {
                    if (!_mistCpu.TryGetValue(mist, out var cpu)) _mistCpu[mist] = cpu = new MistCpu();
                    var moving = cpu.Draw(shape, noiseStats, motion);
                    queue.Add(layer, mistSort, b => b.Draw(moving, pos, null, mistColor, rot, mistOrigin, scale, fx, 0), effect);
                }
            }

            if (!art)
            {
                if (!ShowEffectLayers) continue;
                var red = new Color(255, 60, 60) * 0.45f;
                var maskTex = tex;
                queue.Add(RenderLayer.WorldUi, layerSort, b => b.Draw(maskTex, pos, null, red, rot, origin, scale, fx, 0));
                continue;
            }
            var drawTex = tex;
            queue.Add(layer, layerSort, b => b.Draw(drawTex, pos, null, color, rot, origin, scale, fx, 0), effect);
        }
        Puffs.Draw(queue, layer);
    }

    /// <summary>Frames read across a row and continue onto the next row, like the original.</summary>
    public static Rectangle SourceRect(Texture2D tex, AnimationLayerDef def, int frame)
    {
        int perRow = Math.Max(1, tex.Width / Math.Max(1, def.FrameWidth));
        int col = frame % perRow;
        int row = def.Row - 1 + frame / perRow;
        return new Rectangle(col * def.FrameWidth, row * def.FrameHeight, def.FrameWidth, def.FrameHeight);
    }
}

/// <summary>
/// The placeholder Scroll effect, done on the CPU: the layer's picture slides across itself and wraps
/// round inside its own bounding box, but keeps its own outline (the colours move, the shape stays).
/// One working texture per layer; recomputed when the offset changes.
/// </summary>
internal sealed class ScrollEffect
{
    private Texture2D? _source, _target;
    private Color[] _src = Array.Empty<Color>(), _out = Array.Empty<Color>();
    private Vector3[] _straight = Array.Empty<Vector3>();   // un-premultiplied colour
    private Rectangle _box;
    private float _lastX = float.NaN, _lastY = float.NaN;

    public Texture2D Apply(Texture2D source, float offsetX, float offsetY)
    {
        if (source != _source) Load(source);
        if (_box.Width <= 1 || _box.Height <= 1) return source;
        float ox = Wrap(offsetX, _box.Width), oy = Wrap(offsetY, _box.Height);
        if (MathF.Abs(ox - _lastX) < 0.25f && MathF.Abs(oy - _lastY) < 0.25f) return _target!;
        _lastX = ox; _lastY = oy;
        int w = source.Width, bw = _box.Width, bh = _box.Height;
        int ix = (int)ox, iy = (int)oy;
        float fx = ox - ix, fy = oy - iy;
        for (int y = _box.Top; y < _box.Bottom; y++)
        {
            int ly = y - _box.Top;
            int sy0 = Mod(ly - iy, bh) + _box.Top, sy1 = Mod(ly - iy - 1, bh) + _box.Top;
            for (int x = _box.Left; x < _box.Right; x++)
            {
                int i = y * w + x;
                byte a = _src[i].A;
                if (a == 0) { _out[i] = Color.Transparent; continue; }
                int lx = x - _box.Left;
                int sx0 = Mod(lx - ix, bw) + _box.Left, sx1 = Mod(lx - ix - 1, bw) + _box.Left;
                // Bilinear between the four source pixels, weighted by their own coverage.
                var c = Sample(sx0, sy0, (1 - fx) * (1 - fy), w) + Sample(sx1, sy0, fx * (1 - fy), w)
                      + Sample(sx0, sy1, (1 - fx) * fy, w) + Sample(sx1, sy1, fx * fy, w);
                var rgb = c.W > 0.0001f ? new Vector3(c.X, c.Y, c.Z) / c.W : _straight[i];
                float af = a / 255f;
                _out[i] = new Color(rgb.X * af, rgb.Y * af, rgb.Z * af, af);   // premultiplied, the layer's own alpha
            }
        }
        _target!.SetData(_out);
        return _target;
    }

    private Vector4 Sample(int x, int y, float weight, int w)
    {
        int i = y * w + x;
        float a = _src[i].A / 255f * weight;
        var s = _straight[i];
        return new Vector4(s.X * a, s.Y * a, s.Z * a, a);
    }

    private void Load(Texture2D source)
    {
        _source = source;
        _src = new Color[source.Width * source.Height];
        source.GetData(_src);
        _out = (Color[])_src.Clone();
        _straight = new Vector3[_src.Length];
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
            {
                int i = y * source.Width + x;
                var c = _src[i];
                if (c.A == 0) continue;
                float a = c.A / 255f;
                _straight[i] = Vector3.Clamp(new Vector3(c.R / 255f / a, c.G / 255f / a, c.B / 255f / a), Vector3.Zero, Vector3.One);
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        _box = maxX < 0 ? Rectangle.Empty : new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        _target?.Dispose();
        _target = new Texture2D(source.GraphicsDevice, source.Width, source.Height);
        _target.SetData(_out);
        _lastX = _lastY = float.NaN;
    }

    private static float Wrap(float v, float m) { v %= m; return v < 0 ? v + m : v; }
    private static int Mod(int v, int m) { v %= m; return v < 0 ? v + m : v; }
}
