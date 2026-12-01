using Chasm.Core.Animation;
using Chasm.Core.Serialization;

namespace Chasm.Core.Tests;

/// <summary>Frame-art animations: layers of loose pictures that move per frame (the Animation Lab's format).</summary>
public class FrameArtTests
{
    private static AnimationTrackDef Track(params string[] images) =>
        new() { Name = "t", Frames = images.Select(i => new TrackFrame { Image = i }).ToList() };

    [Fact]
    public void A_frame_without_a_picture_keeps_the_one_before()
    {
        var t = Track("a.png", "", "", "b.png", "");
        Assert.Equal("a.png", t.ImageAt(0));
        Assert.Equal("a.png", t.ImageAt(2));
        Assert.Equal("b.png", t.ImageAt(3));
        Assert.Equal("b.png", t.ImageAt(4));
        Assert.Equal("b.png", t.ImageAt(9));   // past the end: the last one
    }

    [Fact]
    public void A_layer_whose_first_frames_are_empty_shows_its_first_picture()
    {
        var t = Track("", "x.png");
        Assert.Equal("x.png", t.ImageAt(0));
    }

    [Fact]
    public void A_shorter_layer_holds_its_last_movement()
    {
        var t = Track("a.png", "");
        t.Frames[1].Rotation = 12;
        Assert.Equal(12, t.At(5).Rotation);
        Assert.Equal(1, new AnimationTrackDef().At(0).Scale);
    }

    [Fact]
    public void Frame_count_is_the_longest_layer_and_timing_follows_the_state()
    {
        var s = new AnimationStateDef { Tracks = { Track("a.png"), Track("a.png", "", "") }, FrameDurationMs = 90, PingPong = true };
        Assert.Equal(3, s.FrameCount);
        Assert.True(s.HasArt);
        var timing = s.TrackTiming();
        Assert.Equal(3, timing.FrameCount);
        Assert.Equal(90, timing.FrameDurationMs);
        Assert.Equal(new[] { 0, 1, 2, 1 }, timing.BuildSequence());
    }

    [Fact]
    public void Missing_animations_fall_back_to_idle_made_of_frame_art()
    {
        var def = new AnimationDef { Kind = AnimationKind.Monster, States = { new AnimationStateDef { State = AnimState.Idle, Tracks = { Track("a.png") } } } };
        Assert.Equal(AnimState.Idle, AnimationRules.Resolve(def, AnimState.Walk));
        Assert.Equal(AnimState.Idle, AnimationRules.Resolve(def, AnimState.Attack));
        Assert.Equal(new[] { AnimState.Idle, AnimState.Walk, AnimState.Attack }, AnimationKinds.Required(AnimationKind.Monster));
    }

    [Fact]
    public void Frame_art_survives_saving_and_loading()
    {
        var def = new AnimationDef
        {
            Id = "bird", Kind = AnimationKind.Monster, Scale = 0.33f, AnchorX = 292, AnchorY = 344,
            States =
            {
                new AnimationStateDef
                {
                    State = AnimState.Walk, FrameDurationMs = 150, Tween = true,
                    Tracks =
                    {
                        new AnimationTrackDef
                        {
                            Name = "leg", PivotX = 292, PivotY = 182, Follows = "body",
                            Frames = { new TrackFrame { Image = "monsters/bird/idle/01/leg.png", Rotation = 12 }, new TrackFrame { Y = -4 } },
                            Effects = { new TrackEffect { SpeedX = -30 } },
                        },
                    },
                },
            },
        };
        var back = ChasmJson.Deserialize<AnimationDef>(ChasmJson.Serialize(def, typeof(AnimationDef)))!;
        Assert.Equal(AnimationKind.Monster, back.Kind);
        Assert.Equal(292, back.AnchorX);
        var t = back.Find(AnimState.Walk)!.Tracks[0];
        Assert.Equal("body", t.Follows);
        Assert.Equal(12, t.Frames[0].Rotation);
        Assert.Equal(-4, t.Frames[1].Y);
        Assert.Equal(-30, t.Effects[0].SpeedX);
        Assert.Null(new AnimationDef().AnchorX);   // empty = bottom middle
    }
}
