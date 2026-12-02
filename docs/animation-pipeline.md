# Animation art pipeline

How hand-painted animation art gets from Procreate into the game. Read this before importing art
for a monster (or anything animated).

## 1. Paint (Procreate)

- One canvas size for every frame of a monster. Don't crop or move the canvas between frames.
- Facing **right**, transparent background. Keep the feet on the same line in every frame.
- Each frame is a stack of layers (body, beak, legs, eye...). Keep a layer's name the same in
  every frame. Parts that should move on their own (a head for a peck, a tail flick) need their
  own layer.
- Export with **Share > PNG Files** (one PNG per layer, full canvas). Layer order is lost in the
  export, so say the order (back to front) when sending.

## 2. Import (Claude does this)

- Files go to `content/art/monsters/<creature>/<animation>/<frame>/<layer>.png`,
  e.g. `monsters/bird/idle/01/body_fill.png`. Lowercase, underscores.
- **Shrink on import to about 3x game size** (the bird's 1020 px canvas became 384 px). Big
  originals stay in Procreate, not in git, which keeps the repository small. If an asset must stay
  full size, say so when sending it.
- Shrink with premultiplied alpha (PIL: `convert('RGBa')`, resize, `convert('RGBA')`) so edges
  don't get dark fringes.
- Write or extend `content/defs/animations/<creature>.json`:
  - `Kind` (Monster: should have Idle, Walk, Attack; missing ones play Idle).
  - `Scale` (game size; 1/3 for art imported at 3x), `ArtFaces`, `AnchorX/AnchorY` (the feet, in
    canvas pixels).
  - One state per animation with one **track** per layer, in draw order (first = back). Each track
    has a frame list: `Image` on a frame where the picture changes, empty to keep the one before.
  - `Follows` links parts that move together (beak, eye and shade lines follow the body).
- Make sure the monster (`content/defs/monsters/<creature>.json`) points at the animation.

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
- Real effects (smoke...) are shaders: `content/shaders/game/*.fx`, compiled by the Windows build
  (see the README there). The lab's **Shader test** switch checks that shaders compile and load.

## Sprite sheets

The old format (one sheet, a row per layer, each layer with its own timing) still works and can be
tuned in the lab (ms, loop, ping-pong, raise, size). The turtle and the oozes use it.
