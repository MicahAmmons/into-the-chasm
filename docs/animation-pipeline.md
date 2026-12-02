# Animation art pipeline

How hand-painted animation art gets from Procreate into the game. Read this before importing art
for a monster (or anything animated).

## 1. Paint (Procreate)

- One canvas size for every frame of a monster. Don't crop or move the canvas between frames.
- Facing **right**, transparent background. Keep the feet on the same line in every frame.
- Each frame is a stack of layers (body, beak, legs, eye...). Keep a layer's name the same in
  every frame. Parts that should move on their own (a head for a peck, a tail flick) need their
  own layer.
- **Number the layers** back to front: `01 beak fill`, `02 body fill`... The import reads the
  draw order from the numbers (Procreate's export loses it) and drops them.
- **Effect layers**: don't paint smoke, paint where it goes. A flat blob in any colour (red is easy
  to see); its opacity is the density, so a soft brush gives thick smoke thinning out.
  - `fx_smoke_<name>`: smoke billows from this area.
  - `fx_trail_<name>`: wisps stream off from here (direction set in the lab).
  - `fx_emit_<name>`: a dot where puffs come out.
  Its place in the stack decides whether the smoke is behind or in front of the body. These layers
  aren't drawn; they only shape their effects.
- Export with **Share > PNG Files** (one PNG per layer, full canvas).

## 2. Import (Claude does this)

```
ChasmTools --import-frames <folder> --creature bird --animation Idle --frame 1
```

(`dotnet run --project src/Chasm.Tools -- --import-frames ...`). It:

- Writes `content/art/monsters/<creature>/<animation>/<frame>/<layer>.png`, e.g.
  `monsters/bird/idle/01/body_fill.png` (names lowercase, underscores, order numbers dropped).
- **Shrinks to a 384 px canvas** (about 3x game size; `--canvas <px>` to change, `--keep-size` to
  keep an asset full size) with premultiplied alpha, so edges don't get dark fringes. Big originals
  stay in Procreate, not in git, which keeps the repository small.
- Adds the frame to `content/defs/animations/<creature>.json` (making it if new: Kind Monster,
  Scale 1/3, feet at the bottom middle of the art): one **track** per layer, in draw order, each
  with a frame list (`Image` where the picture changes, empty to keep the one before). New layers
  get a pivot in their middle; fx_smoke / fx_trail layers get a Mist effect.
- Makes a placeholder monster for a new creature so it shows in the Animation Lab.

Then in the lab: set pivots, `Follows` (beak, eye and shade lines follow the body) and the feet.

## Mist looks: home floor

A monster's mist borrows its look (texture, colour, drift) from the clouds:

- **Home** (default): its home floor's clouds, wherever it goes (set `HomeFloor` on the monster;
  empty = the floor it's on). A summon from floor 1 still carries floor 1's mist on floor 5.
- **Current**: the clouds of the floor it's on.
- **Fixed**: a chosen cloud preset, or just a colour.

## 3. Tune (Animation Lab)

Tools > Animation Lab, pick a tile, pick the monster, **Spawn Play Monster**.

- Animation buttons play each one. **+ Animation** makes a new one as a copy of Idle.
- The timeline (layers down, frames across) holds a frame when you click it. The panel on the left
  edits the selected layer (follows, opacity, pivot, order, effects) and the selected frame
  (picture, move, turn, size around the pivot).
- **Pick** sets a pivot (hip, neck) or the feet point by clicking the map.
- Size, ms per frame, loop / ping-pong / smooth are saved with the animation.
- **Save** (Ctrl+S) writes the animation file. Undo / redo with Ctrl+Z / Ctrl+Y.

## Effects

Effects belong to a layer and run on their own clock, smoothly across frame changes.

- **Scroll** (placeholder): the art slides across itself and wraps round, inside the layer's own
  shape. Done on the CPU.
- **Mist**: smoke from a layer's shape. Billow (churns, spills past the outline on every side) or
  Trail (streams off one way, fanning out). Two layers of the clouds' texture drift through it.
- **Puffs**: puffs of cloud let out from a layer's shape (usually an `fx_emit_` dot). Once out they
  stay in the world, so a walking creature leaves a trail. All creatures share a cap on puffs alive.
- Mist and Puffs take their look from the clouds (Home / Current / Fixed, see above). Effects
  belong to a layer in one animation; **Same in all animations** copies one to the same-named
  layer everywhere.
- The lab's **Walk back and forth** shows trails being left behind.
- Real effects (smoke...) are shaders: `content/shaders/game/*.fx`, compiled by the Windows build
  (see the README there). The lab's **Shader test** switch checks that shaders compile and load.

## Sprite sheets

The old format (one sheet, a row per layer, each layer with its own timing) still works and can be
tuned in the lab (ms, loop, ping-pong, raise, size). The turtle and the oozes use it.
