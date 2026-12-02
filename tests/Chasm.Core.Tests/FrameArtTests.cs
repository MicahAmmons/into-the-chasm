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

/// <summary>Mist groundwork: layer names, distance maps, where a mist's look comes from.</summary>
public class MistTests
{
    [Theory]
    [InlineData("03 body_fill.png", 3, "body_fill", TrackRole.Art)]
    [InlineData("03_Body Fill.png", 3, "body_fill", TrackRole.Art)]
    [InlineData("body_fill.png", null, "body_fill", TrackRole.Art)]
    [InlineData("10 fx trail tail.png", 10, "fx_trail_tail", TrackRole.Trail)]
    [InlineData("fx_smoke_back.png", null, "fx_smoke_back", TrackRole.Smoke)]
    [InlineData("7-fx_emit nostrils.png", 7, "fx_emit_nostrils", TrackRole.Emitter)]
    public void Layer_names_give_order_name_and_role(string file, int? order, string name, TrackRole role)
    {
        var p = FrameNames.Parse(file);
        Assert.Equal(order, p.Order);
        Assert.Equal(name, p.Name);
        Assert.Equal(role, p.Role);
    }

    [Fact]
    public void Distance_is_negative_inside_and_grows_outside()
    {
        int w = 21, h = 21;
        var a = new float[w * h];
        for (int y = 8; y <= 12; y++) for (int x = 8; x <= 12; x++) a[y * w + x] = 1;   // a 5x5 square
        var d = Chasm.Core.Animation.DistanceField.Compute(a, w, h);
        Assert.True(d[10 * w + 10] < -2);                       // the middle, deep inside
        Assert.InRange(d[10 * w + 13], 0.4f, 0.6f);             // just outside the right edge
        Assert.InRange(d[10 * w + 18], 5.4f, 5.6f);             // six pixels right of the edge
        Assert.True(d[2 * w + 2] > d[10 * w + 18]);             // a far corner is further
    }

    private static Chasm.Core.Content.DefRegistry Registry()
    {
        var reg = new Chasm.Core.Content.DefRegistry();
        reg.Put(new Chasm.Core.World.FloorDef { Id = "f1", Number = 1, Name = "Moss", Clouds = new() { new Chasm.Core.World.CloudLayer { Name = "green", Texture = "a.png", Tint = "#00ff00" } } });
        reg.Put(new Chasm.Core.World.FloorDef { Id = "f2", Number = 2, Name = "Acid", Clouds = new() { new Chasm.Core.World.CloudLayer { Name = "yellow", Texture = "b.png", Tint = "#ffff00" } } });
        reg.Put(new Chasm.Core.World.CloudPrefabDef { Id = "storm", Name = "Storm", Layers = { new Chasm.Core.World.CloudLayer { Name = "grey", Texture = "c.png", Tint = "#808080" } } });
        return reg;
    }

    [Fact]
    public void Home_mist_comes_with_the_monster_and_current_mist_from_where_it_is()
    {
        var reg = Registry();
        var home = new TrackEffect { Kind = TrackEffectKind.Mist, Source = MistSource.Home };
        Assert.Equal("#00ff00", MistMaterials.Resolve(home, homeFloor: 1, currentFloor: 2, reg).Tint);   // floor 1's mist on floor 2
        Assert.Equal("#ffff00", MistMaterials.Resolve(home, homeFloor: null, currentFloor: 2, reg).Tint); // no home: the floor it's on
        var current = new TrackEffect { Kind = TrackEffectKind.Mist, Source = MistSource.Current };
        Assert.Equal("#ffff00", MistMaterials.Resolve(current, homeFloor: 1, currentFloor: 2, reg).Tint);
        var fixedLook = new TrackEffect { Kind = TrackEffectKind.Mist, Source = MistSource.Fixed, Preset = "storm" };
        Assert.Equal("c.png", MistMaterials.Resolve(fixedLook, 1, 2, reg).Texture);
        var own = new TrackEffect { Kind = TrackEffectKind.Mist, Source = MistSource.Home, Tint = "#ff00ff" };
        Assert.Equal("#ff00ff", MistMaterials.Resolve(own, 1, 2, reg).Tint);                              // own colour wins
        Assert.Equal(MistLook.Plain.Texture, MistMaterials.Resolve(home, 9, 9, reg).Texture);             // no such floor: plain mist
    }

    [Fact]
    public void Effect_layers_start_with_the_right_effect()
    {
        Assert.Equal(TrackEffectKind.Puffs, TrackEffect.ForRole(TrackRole.Emitter).Kind);
        Assert.Equal(MistMode.Billow, TrackEffect.ForRole(TrackRole.Smoke).Mode);
        Assert.Equal(MistMode.Trail, TrackEffect.ForRole(TrackRole.Trail).Mode);
        Assert.True(TrackEffect.ForRole(TrackRole.Art).EdgeOnly);   // mist on painted art keeps the middle readable
    }
}
