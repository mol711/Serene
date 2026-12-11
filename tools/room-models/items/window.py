"""Double casement window that fits the window opening of the room shell (115 x 180 cm, sill at 60).

Origin (KEEP_ORIGIN): bottom centre of the opening on the wall's interior face. The room side is Blender -Y
(the model's front); the frame goes 10 cm into the 12 cm wall (+Y).

Moving parts: Window_LeafLeft and Window_LeafRight have their origin on the hinge line (the outer edge of
the leaf, on its room-side face), so Unity can swing them into the room around the vertical axis.
The right leaf carries the long espagnolette bar and the handle, and the strip that covers the gap.
"""
from roomlib import box, join, material, set_pivot, turned
from spec import PALETTE, WINDOW as Wn

NAME = "Window"
KEEP_ORIGIN = True

FRAME = 5.0        # frame member width
FRAME_D = 10.0     # frame depth into the wall
LEAF_D = 4.0       # leaf thickness
LEAF_Y0 = 1.0      # leaf room-side face (y), 1 cm behind the wall face
GAP = 0.3


def _leaf(name, x0, x1, z0, z1, paint, glass, brass, right):
    """One leaf between x0 and x1 (x0 < x1): stiles, rails, a 2 x 5 grid of panes, glass."""
    y = LEAF_Y0 + LEAF_D / 2
    stile, top, bottom, bar = 5.0, 5.5, 8.0, 2.0
    w, h = x1 - x0, z1 - z0
    cx = (x0 + x1) / 2
    parts = [
        box(f"{name}StileA", (stile, LEAF_D, h), (x0 + stile / 2, y, (z0 + z1) / 2), paint, bevel_cm=0.3),
        box(f"{name}StileB", (stile, LEAF_D, h), (x1 - stile / 2, y, (z0 + z1) / 2), paint, bevel_cm=0.3),
        box(f"{name}Top", (w - 2 * stile, LEAF_D, top), (cx, y, z1 - top / 2), paint, bevel_cm=0.3),
        box(f"{name}Bottom", (w - 2 * stile, LEAF_D, bottom), (cx, y, z0 + bottom / 2), paint, bevel_cm=0.3),
    ]
    ix0, ix1, iz0, iz1 = x0 + stile, x1 - stile, z0 + bottom, z1 - top
    cols, rows = Wn["cols"], Wn["rows"]
    for c in range(1, cols):
        x = ix0 + (ix1 - ix0) * c / cols
        parts.append(box(f"{name}Mullion{c}", (bar, LEAF_D - 1, iz1 - iz0), (x, y, (iz0 + iz1) / 2), paint))
    for r in range(1, rows):
        z = iz0 + (iz1 - iz0) * r / rows
        parts.append(box(f"{name}Bar{r}", (ix1 - ix0, LEAF_D - 1, bar), ((ix0 + ix1) / 2, y, z), paint))
    parts.append(box(f"{name}Glass", (ix1 - ix0, 0.4, iz1 - iz0), ((ix0 + ix1) / 2, y + 0.5, (iz0 + iz1) / 2), glass))
    if right:
        # Meeting edge of the right leaf (its x0 side): cover strip, espagnolette bar, guides and handle.
        ex = x0 + stile / 2
        parts.append(box(f"{name}Cover", (3.0, 0.8, h), (x0 - 0.2, LEAF_Y0 - 0.4, (z0 + z1) / 2), paint, bevel_cm=0.2))
        parts.append(turned(f"{name}Espag", (ex, LEAF_Y0 - 1.2, z0 - 3), (ex, LEAF_Y0 - 1.2, z1 + 3),
                            [(0, 0.55), (1, 0.55)], brass, 8))
        for k, gz in enumerate((z0 + 15, (z0 + z1) / 2 + 30, z1 - 15)):
            parts.append(box(f"{name}Guide{k}", (2.2, 1.2, 1.4), (ex, LEAF_Y0 - 0.6, gz), brass))
        hz = z0 + h * 0.48
        parts.append(box(f"{name}HandlePlate", (2.6, 0.6, 7.0), (ex, LEAF_Y0 - 1.9, hz), brass, bevel_cm=0.2))
        parts.append(turned(f"{name}HandleStem", (ex, LEAF_Y0 - 2.2, hz), (ex, LEAF_Y0 - 3.6, hz),
                            [(0, 0.5), (1, 0.45)], brass, 8))
        parts.append(turned(f"{name}Handle", (ex, LEAF_Y0 - 3.6, hz), (ex, LEAF_Y0 - 3.6, hz - 9),
                            [(0, 0.6), (0.7, 0.45), (1, 0.7)], brass, 8))
    return join(name, parts)


def build():
    paint = material("PaintWindow", PALETTE["paint_white"], roughness=0.75)
    glass = material("Glass", "#cfe0e6", roughness=0.05, alpha=0.18)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)

    W, H = Wn["W"], Wn["H"]
    hw = W / 2
    fy = FRAME_D / 2
    frame = [
        box("JambL", (FRAME, FRAME_D, H), (-hw + FRAME / 2, fy, H / 2), paint, bevel_cm=0.3),
        box("JambR", (FRAME, FRAME_D, H), (hw - FRAME / 2, fy, H / 2), paint, bevel_cm=0.3),
        box("Head", (W - 2 * FRAME, FRAME_D, FRAME), (0, fy, H - FRAME / 2), paint, bevel_cm=0.3),
        box("SillRail", (W - 2 * FRAME, FRAME_D, FRAME), (0, fy, FRAME / 2), paint, bevel_cm=0.3),
        # Stop behind the leaves, so the closed leaves look seated in the frame.
        box("StopTop", (W - 2 * FRAME, 1.2, 1.5), (0, LEAF_Y0 + LEAF_D + 0.6, H - FRAME - 0.75), paint),
        box("StopBottom", (W - 2 * FRAME, 1.2, 1.5), (0, LEAF_Y0 + LEAF_D + 0.6, FRAME + 0.75), paint),
    ]
    ix = hw - FRAME
    for side in (-1, 1):
        for k, z in enumerate((22, H - 28)):
            frame.append(turned(f"Hinge{side}{k}", (side * (ix + 0.2), LEAF_Y0 - 0.6, z), (side * (ix + 0.2), LEAF_Y0 - 0.6, z + 8),
                                [(0, 0.7), (0.1, 0.8), (0.9, 0.8), (1, 0.7)], brass, 8))
    parts = [join("Window_Frame", frame)]

    z0, z1 = FRAME + GAP, H - FRAME - GAP
    left = _leaf("Window_LeafLeft", -ix, -GAP, z0, z1, paint, glass, brass, right=False)
    right = _leaf("Window_LeafRight", GAP, ix, z0, z1, paint, glass, brass, right=True)
    parts.append(set_pivot(left, (-ix, LEAF_Y0, 0)))
    parts.append(set_pivot(right, (ix, LEAF_Y0, 0)))
    return parts
