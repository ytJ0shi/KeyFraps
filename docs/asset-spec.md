# KeyFraps – Asset Technical Specification

Technical requirements for the new overlay graphics. The look and style are entirely up to the designer. This document only defines **formats, sizes, layer names, color handling and states**, so the assets can be dropped into the app without manual rework.

Three asset sets:

| Set | Format | Why |
|---|---|---|
| 1. Keycaps (3D look) | **PNG** (pre-rendered) | 3D renders are raster anyway; the app tints and stretches them |
| 2. PS5 controller (2D) | **SVG** | Many independently animated parts, must stay sharp at any scale |
| 3. Graphics tablet (2D) | **SVG** | Stretchable bezel and a separate pen cursor |

---

## 0. Global rules (apply to every asset)

### 0.1 How the app draws things

- The overlay uses a **base canvas of 330 × 290 units**. All positions in this document are in those units.
- At runtime everything is scaled by the `Scale` setting (0.4–4.0) × Windows DPI (1.0–2.0+), so **up to about 8× magnification**. Raster assets must hold up at that size.
- Rendering uses GDI+ (Windows, 2D only). **3D models (.blend, .fbx, .glb) can't be used.** They must be delivered as pre-rendered images.

### 0.2 Color: grayscale + tint (most important rule)

Users choose their own colors in the settings, and colors can change every frame (fade, rainbow mode, heatmap mode). So assets **contain no color**. They contain grayscale "light and shade" information that the app multiplies with the current user color:

```
output RGB   = (asset gray / 255) × user color RGB
output alpha = asset alpha × user color alpha
```

| Asset gray value | Result |
|---|---|
| 255 (white) | Exactly the user's color |
| ~150–220 | Darker shade of the user's color (side walls, shading) |
| 0 (black) | Black, whatever the user color is |
| Transparent | Nothing drawn |

Guidelines:
- The **main visible surface** of a part (keycap top face, button face) should be **close to white (240–255)**, so the user's chosen color shows accurately.
- Keep shading **mid gray or brighter** where possible. Very dark grays make every user color look nearly black.
- Use **no hue** at all, only pure grays (R = G = B). Any hue will be ignored or will distort the tint.

### 0.3 Shine layer (optional, recommended)

Multiplying can only **darken**, so a white highlight on a red key would come out red. For glossy highlights, provide a separate **shine layer** for each part and state:

- Contains **only highlights**: white (or light gray) with varying alpha, fully transparent everywhere else.
- **Not tinted.** It's drawn over the tinted base layer unchanged, using only the overlay's global opacity.
- Same canvas, same alignment as its base layer.
- Must look fine over **any** base color, including white (so keep it subtle) and black.

### 0.4 Edge / outline layer (optional)

The current app draws outlines using the user's **Border** color. To keep that customizable, put outlines or rims in a separate **edge layer**: white where the outline is, transparent elsewhere. It's tinted with the Border color. If no edge layer is provided, the app draws no outline.

### 0.5 Color roles (user settings that can be used for tinting)

| Role | Meaning in the settings | Typical use |
|---|---|---|
| `Idle` | Color of an unpressed button | Buttons, keys at rest |
| `Active` | Color of a pressed button | Buttons, keys when pressed |
| `Border` | Outline color | Edge layers |
| `Accent` | Highlight color | Stick caps, pen cursor |
| `Text` | Label color | Button symbols (△ ✕ □ ○) |
| `Panel` | Background panel color | Controller body, tablet bezel |

A button's live color is `lerp(Idle, Active, intensity)`, where intensity goes from 0 → 1 instantly on press and fades back over about 260 ms. Analog inputs (triggers) use their value 0..1 as the intensity.

### 0.6 Pressed states: `up` / `down`

Every interactive part can have an **up** (resting) and a **down** (pressed) version.
- Both must use the **same canvas size and alignment**. The app **crossfades** between them using the intensity value, so nothing may jump or shift between the two files except the intended press movement.
- The pressed version changes **shape or lighting only** (cap pushed down, less side wall visible, softer highlight). **Color comes from the tint**, so don't color the down state differently.
- Where `down` is marked optional and missing, the app uses `up` and only changes the tint.

### 0.7 Folder layout for delivery

```
Assets/Skins/default/
  keycaps/
    keycaps.json
    rounded_up.png        rounded_down.png
    rounded_up_shine.png  rounded_down_shine.png    (optional)
    rounded_up_edge.png   rounded_down_edge.png     (optional)
    rect_up.png  ...      (same set)
    circle_up.png ...     (same set)
  controller/
    ps5.svg
  tablet/
    tablet.svg
    pen_cursor.svg
```

All file names are **lowercase**, exactly as listed.

---

## 1. Keycaps (PNG, 3D look)

### 1.1 What's needed

**One set per key shape, not per key.** Labels ("W", "SPACE", "LMB", …) and the CPS counter are drawn by the app, because users bind arbitrary keys and can change font, alignment and offsets. **Keycaps must be blank. No letters or symbols.**

| Shape (app setting) | Files | Required |
|---|---|---|
| Rounded (`Abgerundet`) | `rounded_up.png`, `rounded_down.png` | yes |
| Rectangle (`Rechteck`) | `rect_up.png`, `rect_down.png` | yes |
| Circle (`Kreis`) | `circle_up.png`, `circle_down.png` | yes |
| (all) | `*_shine.png` | optional, recommended |
| (all) | `*_edge.png` | optional |

That's 6 required PNGs, plus up to 12 optional ones.

### 1.2 File format

- PNG-32: 8-bit RGBA, sRGB, **straight (non-premultiplied) alpha**.
- Canvas: **512 × 512 px**, square (represents a 1u key; default keys are 42 × 42 units, which is about 336 px at max scale).
- Base layers: grayscale only (see 0.2). Shine layers: white plus alpha only. Edge layers: white plus alpha only.
- **The canvas is the key's bounding box.** The whole cap, including visible side walls, must fit inside it. No drop shadow or glow beyond the canvas edge, because keys sit 7 units apart and hit-testing uses the box. Antialiased edges are fine.
- Camera: **straight-on or slightly from above, no perspective skew**, so the cap is symmetrical left/right. Otherwise stretched wide keys look wrong (see 1.3).
- Light direction: consistent across all shapes and states (any direction, but the same everywhere).

### 1.3 Stretching to any key size (9-slice)

Keys can have any width and height (SPACE is 136 × 32, mouse buttons 70 × 42, …). The app uses **9-slice scaling**: the four corners stay undistorted, edges stretch in one direction, the center stretches in both.

```
+------+--------------------+------+
|  TL  |   top (stretch X)  |  TR  |   ← inset.top
+------+--------------------+------+
| left |      center        | right|
| (Y)  |   (stretch X + Y)  | (Y)  |
+------+--------------------+------+
|  BL  | bottom (stretch X) |  BR  |   ← inset.bottom
+------+--------------------+------+
  ↑ inset.left            inset.right ↑
```

Requirements:
- All rounded corners, bevels and corner highlights must sit **inside the corner zones**.
- Edge and center zones must contain only content that can be **stretched without visible distortion** (flat surfaces, straight gradients running perpendicular to the stretch direction).
- No texture, noise or detail in the center that would look smeared when stretched.
- **Circle is the exception:** circle keys are scaled uniformly (or into an ellipse for non-square keys), with no 9-slice. No insets needed.

### 1.4 Pressed state

- `*_down.png` uses the same 512 × 512 canvas.
- The bottom of the cap (where it meets the "board") stays at the same position. The **top face moves down** and less side wall is visible.
- The app crossfades `up` → `down` over the press intensity, so the two images must line up perfectly everywhere except the pressed part.

### 1.5 Manifest `keycaps.json`

The app needs the slice insets and the position of the top face (where labels go, and how far they move when pressed). All values are **pixels in the 512 × 512 canvas**:

```json
{
  "version": 1,
  "canvas": 512,
  "shapes": {
    "rounded": {
      "insets": { "left": 120, "top": 100, "right": 120, "bottom": 140 },
      "topFace": {
        "up":   { "x": 60, "y": 40, "w": 392, "h": 360 },
        "down": { "x": 60, "y": 70, "w": 392, "h": 360 }
      }
    },
    "rect":   { "insets": { "...": 0 }, "topFace": { "up": {}, "down": {} } },
    "circle": { "insets": null,         "topFace": { "up": {}, "down": {} } }
  }
}
```

(The numbers above are examples only.)

- `insets`: 9-slice margins (see 1.3), `null` for circle.
- `topFace`: the flat top surface of the cap in each state. Labels and CPS numbers are aligned inside this rectangle and move with it when pressed.

---

## 2. PS5 controller (SVG)

### 2.1 File format and canvas

- One file: `ps5.svg`.
- `viewBox="0 0 330 290"`, which matches the overlay base canvas 1:1, so coordinates are used directly.
- Keep the artwork inside **x 15–315, y 15–255**. The strip **y 258–290 is reserved** for the app's status text ("Kein Controller verbunden").
- **Allowed SVG features:** `g`, `path`, `rect`, `circle`, `ellipse`, `polygon`, `polyline`, `line`, `linearGradient`, `radialGradient`, `clipPath`, `opacity`/`fill-opacity`, `transform`.
- **Not allowed** (the SVG library either can't render these reliably or they break tinting): `filter` (blur, drop-shadow, …), `mask`, `<text>` (convert text to paths), `<image>`/embedded bitmaps, `<style>` blocks/CSS classes (use inline attributes), `foreignObject`, animations, external references.
- Colors: grayscale only (0.2). Gradients are fine if they're grayscale.

### 2.2 Layer structure

Every part is a **top-level `<g>` with an exact `id`**, a direct child of the root `<svg>`. The app renders each group separately into its own cached bitmap, tints it and draws it. **Document order = draw order** (body first, buttons on top).

Naming pattern for a part named `X`:

| Group id | Content | Tinted with |
|---|---|---|
| `X_up` | Resting state | Role from the table below |
| `X_down` | Pressed state (optional, same position) | Same role |
| `X_shine` | Highlights (optional, see 0.3) | Not tinted |
| `X_edge` | Outline (optional, see 0.4) | `Border` |
| `X_glyph` | Symbol on the button (optional) | `Text` |

### 2.3 Required parts

The app reads exactly these inputs from the controller, so these are the parts that can react:

| Part id `X` | Physical button | Input type | Base tint |
|---|---|---|---|
| `body` | Controller shell | static | `Panel` |
| `cross` | ✕ | button | `Idle`→`Active` |
| `circle` | ○ | button | `Idle`→`Active` |
| `square` | □ | button | `Idle`→`Active` |
| `triangle` | △ | button | `Idle`→`Active` |
| `dpad_up`, `dpad_down`, `dpad_left`, `dpad_right` | D-pad arms (4 separate parts) | button | `Idle`→`Active` |
| `l1`, `r1` | Bumpers | button | `Idle`→`Active` |
| `l2`, `r2` | Triggers | **analog 0..1** | `Idle`→`Active` by value |
| `create` | Create button | button | `Idle`→`Active` |
| `options` | Options button | button | `Idle`→`Active` |
| `ps` | PS button | button | `Idle`→`Active` |
| `touchpad` | Touchpad (click only, no finger position) | button | `Idle`→`Active` |
| `ls_base`, `rs_base` | Stick wells (static) | static | `Idle` |
| `ls_cap`, `rs_cap` | Stick caps (moving) | position + click (L3/R3) | `Accent`, `Active` when clicked |

Notes:
- The **mute button** isn't tracked by the app. Draw it as part of `body` (static).
- Face-button symbols (✕ ○ □ △) go into `*_glyph` as **paths**, tinted with the `Text` color. Keep them in grayscale/white like everything else.
- **Triggers `l2` / `r2`** are analog: `up`→`down` crossfade and tint follow the trigger value (0 = released, 1 = fully pressed). Optional: a group `l2_fill` / `r2_fill` containing one closed shape. If present, the app fills it **from bottom to top** proportional to the value with `Active` (a level-meter look, like the current version).
- **Sticks:** `*_cap` is drawn **at its resting (centered) position** in the SVG. The app moves it by the stick deflection. Also add an **invisible** circle (`fill="none"`, no stroke) with id `ls_travel` / `rs_travel`. Its center is the stick's rest center and its radius is the maximum distance the cap may move. `*_cap_down` (optional) is the L3/R3 clicked look.
- Disconnected controller: the app fades everything to 35% opacity. No separate asset needed.
- The Xbox layout isn't part of this delivery. It keeps the current built-in vector drawing.

### 2.4 Example skeleton

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 330 290">
  <g id="body_up">…</g>
  <g id="body_shine">…</g>
  <g id="body_edge">…</g>

  <g id="l2_up">…</g>
  <g id="l2_down">…</g>
  <g id="l2_fill"><path d="…"/></g>

  <g id="ls_base_up">…</g>
  <g id="ls_cap_up">…</g>
  <g id="ls_cap_down">…</g>
  <circle id="ls_travel" cx="125" cy="188" r="12" fill="none"/>

  <g id="cross_up">…</g>
  <g id="cross_down">…</g>
  <g id="cross_glyph">…</g>
  <!-- … all other parts … -->
</svg>
```

(`ls_travel` is the one exception to the "every part is a `<g>`" rule. It's a bare `<circle>`.)

---

## 3. Graphics tablet (SVG)

### 3.1 Behavior to design for

- The tablet replaces the mouse circle in the overlay and is **centered** where the mouse circle normally sits.
- The **active area's aspect ratio varies per device** (reported by the tablet: 16:10 by default, but 16:9 and 4:3 tablets exist). The active area is fitted into a **maximum of 150 × 105 units**. **The tablet graphic has to stretch**, so it uses 9-slice like the keycaps (see 1.3), but driven by the SVG itself.
- The pen position is drawn as a cursor on the active area. Hover (pen in range, not touching) and touching (with pressure 0..1) look different.
- Pen buttons: two barrel buttons and the eraser. These show pressed/unpressed.
- Tilt data (X/Y, −1..1) is available. Showing it is optional.

### 3.2 `tablet.svg`

- Design at the reference size: **active area 150 × 94 units (16:10)**, with a bezel of any width around it (currently 9 units). Set the `viewBox` to the outer size of the whole tablet, origin at the top left.
- Same allowed and forbidden SVG features as 2.1. Grayscale only.

Required elements:

| id | Content | Tinted with | Stretch behavior |
|---|---|---|---|
| `bezel_up` | Tablet body/frame **including** the area behind the active surface | `Panel` | 9-slice |
| `bezel_shine` | Highlights (optional) | not tinted | 9-slice |
| `bezel_edge` | Outline (optional) | `Border` | 9-slice |
| `active_area` | **One `<rect>`** marking the active surface | `Idle` | defines the stretch center |
| `deco_*` | Any number of decorative parts (logo, express keys, status LED, …) | `Panel` | **not stretched**, anchored to nearest corner |
| `btn_barrel`, `btn_barrel2`, `btn_eraser` | Pen-button indicators, each with `_up` / `_down` (`_down` optional) | `Idle`→`Active` | not stretched, anchored to nearest corner |

How the stretching works:
- The rectangle `active_area` defines the 9-slice: everything **left/right/above/below** it is an edge zone, the four regions diagonal to it are corners, and `active_area` itself is the center.
- So the **bezel content** in the edge zones must stretch cleanly (flat or with straight gradients perpendicular to the edge). Put any detail (logo, keys) into separate `deco_*` / `btn_*` groups. Those keep their size and stay attached to the nearest tablet corner.
- The app draws the "Kein Tablet erkannt" (no tablet detected) text inside the active area. Nothing important should be there.

### 3.3 `pen_cursor.svg`

- Square `viewBox`, e.g. `0 0 40 40`. **The center of the viewBox is the pen tip (hotspot).**
- Displayed size: about 20 units across at full pressure.
- Grayscale. Tinted with `Accent`.

| id | When shown | App behavior |
|---|---|---|
| `cursor_hover` | Pen in range, not touching | Drawn at fixed size, ~80% opacity |
| `cursor_touch` | Pen touching | Scaled from **30% (pressure 0) to 100% (pressure 1)**, opacity from ~45% to 100% |
| `cursor_touch_shine` | Optional highlight for touch | Not tinted, scaled with `cursor_touch` |
| `cursor_tilt` | Optional: shape pointing **to the right (+X)** from the center, e.g. an arrow or pen-shaft line | Rotated to the tilt direction, length scaled by tilt strength |

---

## 4. Delivery checklist

**Keycaps**
- [ ] 6 required PNGs (`rounded/rect/circle` × `up/down`), 512 × 512, RGBA, sRGB, straight alpha
- [ ] Grayscale only, top face 240–255, no letters or symbols
- [ ] Nothing outside the canvas (no shadow overflow)
- [ ] `up` and `down` aligned pixel-perfectly except for the press movement
- [ ] Corners and details inside the 9-slice corner zones; edges and center stretchable
- [ ] `keycaps.json` with insets and top-face rectangles for both states
- [ ] Optional `*_shine.png` (white + alpha) and `*_edge.png` (white + alpha)

**PS5 controller**
- [ ] `ps5.svg`, `viewBox="0 0 330 290"`, art inside x 15–315 / y 15–255
- [ ] All parts from 2.3 as top-level groups with exact ids (`_up`, optional `_down`, `_shine`, `_edge`, `_glyph`)
- [ ] `ls_travel` / `rs_travel` invisible circles
- [ ] No filters, masks, text, embedded images or CSS classes; grayscale only

**Tablet**
- [ ] `tablet.svg` with `active_area` rect (150 × 94 reference), stretch-safe bezel, details in `deco_*` / `btn_*`
- [ ] `btn_barrel`, `btn_barrel2`, `btn_eraser` with `_up` (and optional `_down`)
- [ ] `pen_cursor.svg` with centered hotspot: `cursor_hover`, `cursor_touch`, optional `cursor_touch_shine` / `cursor_tilt`
