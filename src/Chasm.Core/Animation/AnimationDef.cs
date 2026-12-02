using Chasm.Core.Content;

namespace Chasm.Core.Animation;

/// <summary>Which animation a character is playing. Missing states fall back sensibly (see AnimationRules).</summary>
public enum AnimState
{
    Idle, Walk, WalkUp, WalkDown, StartWalk, EndWalk,
    Attack, AttackUp, AttackDown, Cast, Hurt, Death, Summoned,
}

public enum Facing { Right, Left }

/// <summary>Optional shader used when drawing a layer.</summary>
public enum LayerShader { None, Smoke, CloudMovement }

/// <summary>What an animation set is for: decides which animations it should have (see <see cref="AnimationKinds"/>).</summary>
public enum AnimationKind { Other, Monster, Player, Prop, Effect }

/// <summary>
/// All animations for one character or effect. Each state (Idle, Walk...) is drawn from either or
/// both of:
/// <list type="bullet">
/// <item>sprite-sheet <see cref="AnimationStateDef.Layers"/> (the original system: each layer reads a
/// row of a sheet, with its own timing), and</item>
/// <item>frame art <see cref="AnimationStateDef.Tracks"/>: loose pictures, one per layer per frame,
/// painted on the same canvas. Each track can also move per frame (offset, turn, scale around a
/// pivot), follow another track, and carry effects. Made and tuned in the Animation Lab.</item>
/// </list>
/// </summary>
[DefFolder("animations", "Animations")]
[Tooltip("Animations for a character or effect: sprite sheets and / or layered frame art.")]
public sealed class AnimationDef : Def
{
    [Tooltip("What it's for. Monsters should have Idle, Walk and Attack (missing ones play Idle).")]
    public AnimationKind Kind { get; set; } = AnimationKind.Other;

    [Tooltip("Draw size of every animation in the set (1 = as painted / as the sheet).")]
    [Range(0.02, 8)] public float Scale { get; set; } = 1f;

    [Group("Frame art"), Tooltip("Which way the frame art faces. It is mirrored automatically when facing the other way.")]
    public Facing ArtFaces { get; set; } = Facing.Right;

    [Group("Frame art"), Tooltip("Where the feet are on the frame art's canvas (pixels). This point stands on the cell. Empty = bottom middle.")]
    public float? AnchorX { get; set; }

    [Group("Frame art")]
    public float? AnchorY { get; set; }

    public List<AnimationStateDef> States { get; set; } = new();

    public AnimationStateDef? Find(AnimState state) => States.FirstOrDefault(s => s.State == state);
}

/// <summary>Which animations each kind of set should have.</summary>
public static class AnimationKinds
{
    public static IReadOnlyList<AnimState> Required(AnimationKind kind) => kind switch
    {
        AnimationKind.Monster => new[] { AnimState.Idle, AnimState.Walk, AnimState.Attack },
        AnimationKind.Player => new[] { AnimState.Idle, AnimState.Walk },
        _ => new[] { AnimState.Idle },
    };
}

public sealed class AnimationStateDef
{
    public AnimState State { get; set; }

    [Tooltip("Sprite-sheet layers. Drawn in list order: first is at the back.")]
    public List<AnimationLayerDef> Layers { get; set; } = new();

    [Group("Frame art"), Tooltip("Frame-art layers (loose pictures). Drawn in list order: first is at the back.")]
    public List<AnimationTrackDef> Tracks { get; set; } = new();

    [Group("Frame art"), Tooltip("How long each frame of the frame art shows, in milliseconds.")]
    [Range(1, 10000)] public int FrameDurationMs { get; set; } = 120;

    [Group("Frame art"), Tooltip("Repeat forever. Off = play once and hold the last frame.")]
    public bool Loop { get; set; } = true;

    [Group("Frame art"), Tooltip("Play forward then backward (1-2-3-2-1).")]
    public bool PingPong { get; set; }

    [Group("Frame art"), Tooltip("Move smoothly between frames (offsets, turns and sizes glide instead of jumping).")]
    public bool Tween { get; set; } = true;

    /// <summary>Frames in the frame art (the longest track).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int FrameCount => Tracks.Count == 0 ? 0 : Math.Max(1, Tracks.Max(t => t.Frames.Count));

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasArt => Layers.Count > 0 || Tracks.Count > 0;

    /// <summary>Gives every layer one entry per frame (added ones keep the picture and copy the movement).</summary>
    public void NormalizeFrames()
    {
        int n = Math.Max(1, FrameCount);
        foreach (var t in Tracks)
        {
            if (t.Frames.Count == 0) t.Frames.Add(new TrackFrame());
            while (t.Frames.Count < n) { var c = t.Frames[^1].Copy(); c.Image = ""; t.Frames.Add(c); }
        }
    }

    /// <summary>The frame art's timing as a layer, so it plays with the same clock as sheet layers.</summary>
    public AnimationLayerDef TrackTiming() => new() { FrameCount = Math.Max(1, FrameCount), FrameDurationMs = FrameDurationMs, Loop = Loop, PingPong = PingPong };

    public override string ToString() => $"{State} ({Layers.Count + Tracks.Count} layer{(Layers.Count + Tracks.Count == 1 ? "" : "s")})";
}

/// <summary>
/// One layer of frame art (beak, body, left leg...): a picture per frame, all on the same canvas,
/// plus how it moves on each frame.
/// </summary>
public sealed class AnimationTrackDef
{
    public string Name { get; set; } = "";

    [Tooltip("Art is drawn. Smoke / Trail / Emitter layers (fx_ in Procreate) only say where effects go; they aren't drawn.")]
    public TrackRole Role { get; set; } = TrackRole.Art;

    [Tooltip("One entry per frame. A frame with no picture keeps the picture before it.")]
    public List<TrackFrame> Frames { get; set; } = new();

    [Tooltip("Turns and size changes happen around this point (canvas pixels): a hip, a neck...")]
    public float PivotX { get; set; }
    public float PivotY { get; set; }

    [Tooltip("Moves with this other layer (by name), like a beak on a head. Its own movement adds on top.")]
    public string Follows { get; set; } = "";

    [Range(0, 1)] public float Opacity { get; set; } = 1f;
    public bool Hidden { get; set; }

    public List<TrackEffect> Effects { get; set; } = new();

    /// <summary>The picture shown on <paramref name="frame"/>: the nearest one at or before it (or the first one).</summary>
    public string ImageAt(int frame)
    {
        for (int i = Math.Min(frame, Frames.Count - 1); i >= 0; i--)
            if (!string.IsNullOrEmpty(Frames[i].Image)) return Frames[i].Image;
        return Frames.FirstOrDefault(f => !string.IsNullOrEmpty(f.Image))?.Image ?? "";
    }

    /// <summary>The frame's movement (the last frame's if this track is shorter).</summary>
    public TrackFrame At(int frame) => Frames.Count == 0 ? TrackFrame.Identity : Frames[Math.Clamp(frame, 0, Frames.Count - 1)];

    public override string ToString() => string.IsNullOrEmpty(Name) ? "(layer)" : Name;
}

/// <summary>One frame of a frame-art layer: its picture and how it's moved on this frame.</summary>
public sealed class TrackFrame
{
    public static readonly TrackFrame Identity = new();

    [Texture, Tooltip("Empty = keep the picture of the frame before.")]
    public string Image { get; set; } = "";

    [Tooltip("Move (canvas pixels).")] public float X { get; set; }
    public float Y { get; set; }
    [Tooltip("Turn around the layer's pivot (degrees, clockwise).")] public float Rotation { get; set; }
    [Tooltip("Size around the layer's pivot (1 = as painted).")] public float Scale { get; set; } = 1f;

    public TrackFrame Copy() => new() { Image = Image, X = X, Y = Y, Rotation = Rotation, Scale = Scale };
}

/// <summary>
/// Scroll: slides the art across itself and wraps round, kept inside the layer's own shape.
/// Mist: smoke from the layer's shape, spilling past its outline (billowing, or trailing off).
/// Puffs: puffs of cloud come out of the layer's shape and drift off into the world.
/// </summary>
public enum TrackEffectKind { Scroll, Mist, Puffs }

/// <summary>An effect on a frame-art layer. It runs on its own clock, smoothly across frame changes.</summary>
public sealed class TrackEffect
{
    public TrackEffectKind Kind { get; set; } = TrackEffectKind.Scroll;
    public bool Enabled { get; set; } = true;

    // ---- Scroll
    [Tooltip("Scroll: canvas pixels per second, right (+) / left (-).")] public float SpeedX { get; set; } = 20f;
    [Tooltip("Scroll: canvas pixels per second, down (+) / up (-).")] public float SpeedY { get; set; }

    // ---- Mist: shape
    [Group("Mist")] public MistMode Mode { get; set; } = MistMode.Billow;
    [Group("Mist"), Range(0, 256), Tooltip("How far it spills past the outline (canvas pixels).")] public float Reach { get; set; } = 24f;
    [Group("Mist"), Tooltip("Trail: which way the wisps stream, in degrees (0 = right, 90 = down, 180 = left, 270 = up). Mirrors with the creature.")]
    public float Direction { get; set; } = 180f;
    [Group("Mist"), Range(0, 1), Tooltip("How thick the mist is.")] public float Density { get; set; } = 0.8f;
    [Group("Mist"), Range(0.1, 8), Tooltip("Size of the puffs (1 = the cloud's own size).")] public float PuffSize { get; set; } = 1f;
    [Group("Mist"), Range(0, 8), Tooltip("How fast it churns / streams (1 = the cloud's own speed).")] public float Boil { get; set; } = 1f;
    [Group("Mist"), Tooltip("Only near the outline: the middle of the shape stays clear.")] public bool EdgeOnly { get; set; }

    // ---- Puffs (sizes and speeds in canvas pixels, like the art)
    [Group("Puffs"), Range(0, 200), Tooltip("Puffs per second.")] public float Rate { get; set; } = 10f;
    [Group("Puffs"), Range(0.1, 20), Tooltip("Seconds each puff lasts.")] public float Life { get; set; } = 1.6f;
    [Group("Puffs"), Range(1, 512), Tooltip("Size when it comes out (canvas pixels).")] public float StartSize { get; set; } = 14f;
    [Group("Puffs"), Range(1, 1024), Tooltip("Size when it's gone (canvas pixels).")] public float EndSize { get; set; } = 48f;
    [Group("Puffs"), Range(0, 1000), Tooltip("How fast puffs leave (canvas pixels per second), in Direction.")] public float Speed { get; set; } = 30f;
    [Group("Puffs"), Range(0, 360), Tooltip("How far either side of Direction they can go (degrees).")] public float Spread { get; set; } = 40f;
    [Group("Puffs"), Range(-500, 500), Tooltip("Drift upwards like smoke (canvas pixels per second; negative sinks).")] public float Rise { get; set; } = 18f;
    [Group("Puffs"), Range(0, 4), Tooltip("How much the clouds' own drift carries them (0 = not at all, 1 = with the clouds).")] public float Wind { get; set; } = 0.5f;

    // ---- Mist: look
    [Group("Mist look"), Tooltip("Home: the monster's home floor's clouds, wherever it goes. Current: the floor it's on. Fixed: the preset below.")]
    public MistSource Source { get; set; } = MistSource.Home;
    [Group("Mist look"), Ref(typeof(Chasm.Core.World.CloudPrefabDef)), Tooltip("Fixed: the cloud preset to look like (empty = just the colour).")]
    public string Preset { get; set; } = "";
    [Group("Mist look"), Tooltip("#RRGGBB over the clouds' own colour. Empty = the clouds' colour.")]
    public string? Tint { get; set; }

    /// <summary>The effect a layer of this role starts with: puffs for emitters, mist for the rest.</summary>
    public static TrackEffect ForRole(TrackRole role) => role == TrackRole.Emitter
        ? new TrackEffect { Kind = TrackEffectKind.Puffs, Direction = 270, Density = 0.7f }
        : MistFor(role);

    /// <summary>A new mist effect for a layer of this role (trails stream left by default; art smokes at the edge).</summary>
    public static TrackEffect MistFor(TrackRole role) => new()
    {
        Kind = TrackEffectKind.Mist,
        Mode = role == TrackRole.Trail ? MistMode.Trail : MistMode.Billow,
        Reach = role == TrackRole.Trail ? 48f : 24f,
        EdgeOnly = role == TrackRole.Art,
    };
}

public sealed class AnimationLayerDef
{
    [Texture, Required, Tooltip("Sprite sheet (relative to content/art).")]
    public string Texture { get; set; } = "";

    [Tooltip("Row of the sheet where this animation starts (1 = top row). Frames continue onto following rows if a row runs out.")]
    [Range(1, 64)] public int Row { get; set; } = 1;

    [Range(1, 256)] public int FrameCount { get; set; } = 1;
    [Range(1, 2048)] public int FrameWidth { get; set; } = 64;
    [Range(1, 2048)] public int FrameHeight { get; set; } = 64;

    [Tooltip("How long each frame shows, in milliseconds.")]
    [Range(1, 10000)] public int FrameDurationMs { get; set; } = 100;

    [Tooltip("Repeat forever. Off = play once and hold the last frame.")]
    public bool Loop { get; set; } = true;

    [Tooltip("Play forward then backward (1-2-3-2-1).")]
    public bool PingPong { get; set; }

    [Tooltip("Play the frames in reverse order.")]
    public bool Reverse { get; set; }

    [Tooltip("Extra frames to hold the last frame before repeating.")]
    [Range(0, 600)] public int EndPauseFrames { get; set; }

    [Tooltip("Blank frames before the animation starts (staggers layers).")]
    [Range(0, 600)] public int StartPauseFrames { get; set; }

    [Tooltip("Which way the art faces in the sheet. It is mirrored automatically when facing the other way.")]
    public Facing ArtFaces { get; set; } = Facing.Right;

    [Tooltip("Pixels to raise the sprite above the cell centre (so feet sit on the cell).")]
    public int YOffset { get; set; }

    [Tooltip("Blend smoothly into the next frame (the old 'FadeEffect').")]
    public bool Crossfade { get; set; }

    public LayerShader Shader { get; set; } = LayerShader.None;

    [Tooltip("Draw scale (1 = original pixel size).")]
    [Range(0.1, 8)] public float Scale { get; set; } = 1f;

    /// <summary>The frame order after reverse / pauses / ping-pong; -1 means "draw nothing" (start pause).</summary>
    public int[] BuildSequence() => FrameSequence.Build(FrameCount, Reverse, EndPauseFrames, PingPong, StartPauseFrames);
}

/// <summary>Pure frame-order logic, identical to the original Animation.FinalizeRectangleList.</summary>
public static class FrameSequence
{
    public static int[] Build(int frameCount, bool reverse, int endPause, bool pingPong, int startPause)
    {
        var frames = Enumerable.Range(0, Math.Max(1, frameCount)).ToList();
        if (reverse) frames.Reverse();
        int last = frames[^1];
        for (int i = 0; i < endPause; i++) frames.Add(last);
        if (pingPong)
            for (int i = frames.Count - 2; i >= 1; i--) frames.Add(frames[i]);
        var result = new List<int>();
        for (int i = 0; i < startPause; i++) result.Add(-1);
        result.AddRange(frames);
        return result.ToArray();
    }
}

/// <summary>Plays one layer: advances time, loops or holds. Pure (no drawing).</summary>
public sealed class LayerClock
{
    private readonly int[] _sequence;
    private readonly float _frameSeconds;
    private readonly bool _loop;
    private float _timer;
    private int _position;

    public LayerClock(AnimationLayerDef def, float speedMultiplier = 1f)
    {
        _sequence = def.BuildSequence();
        _frameSeconds = Math.Max(0.001f, def.FrameDurationMs / 1000f / Math.Max(0.01f, speedMultiplier));
        _loop = def.Loop;
    }

    /// <summary>Frame index into the sheet, or -1 for "nothing this frame".</summary>
    public int Frame => _sequence[_position];
    public int NextFrame => _sequence[_loop ? (_position + 1) % _sequence.Length : Math.Min(_position + 1, _sequence.Length - 1)];
    /// <summary>0..1 progress through the current frame (for crossfading).</summary>
    public float FrameProgress => _timer / _frameSeconds;
    public bool Finished { get; private set; }
    public int Position => _position;
    public int Length => _sequence.Length;

    public void Reset() { _timer = 0; _position = 0; Finished = false; }

    public void Update(float dt)
    {
        if (Finished) return;
        _timer += dt;
        while (_timer >= _frameSeconds)
        {
            _timer -= _frameSeconds;
            if (_position + 1 < _sequence.Length) _position++;
            else if (_loop) _position = 0;
            else { Finished = true; _timer = 0; return; }
        }
    }
}

/// <summary>Which state to actually play when the requested one isn't defined.</summary>
public static class AnimationRules
{
    public static AnimState? Resolve(AnimationDef def, AnimState wanted)
    {
        foreach (var s in Chain(wanted))
            if (def.Find(s) is { HasArt: true }) return s;
        return def.States.FirstOrDefault(s => s.HasArt)?.State;
    }

    private static IEnumerable<AnimState> Chain(AnimState s)
    {
        yield return s;
        switch (s)
        {
            case AnimState.WalkUp or AnimState.WalkDown: yield return AnimState.Walk; break;
            case AnimState.AttackUp or AnimState.AttackDown: yield return AnimState.Attack; yield return AnimState.Cast; break;
            case AnimState.Cast: yield return AnimState.Attack; break;
            case AnimState.StartWalk or AnimState.EndWalk: yield return AnimState.Walk; break;
        }
        yield return AnimState.Idle;
    }
}
