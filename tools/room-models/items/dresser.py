"""Low cabinet with two doors (the "dresser" in the back view of the room). Front is Blender -Y.

Separate objects: the body (Dresser) and Dresser_DoorLeft / Dresser_DoorRight. Each door has its origin on
its hinge (the outer edge, on its front face), so Unity swings it open toward the front. Inside: one shelf.
"""
from roomlib import box, carcass_with_openings, join, material, set_pivot, turned
from spec import DRESSER as Ds, PALETTE

NAME = "Dresser"


def _door(name, x0, x1, z0, z1, y_front, wood, wood_dark, brass, knob_x):
    t = 2.0
    w, h = x1 - x0, z1 - z0
    cx, cz = (x0 + x1) / 2, (z0 + z1) / 2
    y = y_front + t / 2
    parts = [
        box(f"{name}Board", (w, t, h), (cx, y, cz), wood, bevel_cm=0.3),
        # Raised panel with a darker border, standing in for a moulded frame.
        box(f"{name}Frame", (w - 7, 0.6, h - 9), (cx, y_front - 0.3, cz), wood_dark, bevel_cm=0.2),
        box(f"{name}Panel", (w - 10, 1.0, h - 12), (cx, y_front - 0.6, cz), wood, bevel_cm=0.5),
        turned(f"{name}Knob", (knob_x, y_front - 0.6, cz + 4), (knob_x, y_front - 2.8, cz + 4),
               [(0, 0.5), (0.45, 0.5), (0.65, 1.3), (1, 1.1)], brass, 10),
    ]
    return join(name, parts)


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    inside = material("WoodInside", PALETTE["wood_light"], roughness=0.7)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)

    W, Dp, H = Ds["W"], Ds["D"], Ds["H"]
    top_t, base_h, overhang = 3.0, 9.0, 2.0
    bw, bd = W - 2 * overhang, Dp - 2 * overhang
    z0, z1 = base_h, H - top_t
    rail = 2.0
    opening = (z0 + rail, z1 - rail)

    body = carcass_with_openings("Body", bw, bd, z0, z1, [opening], wood)
    inner = bw - 4.0
    body += [
        box("Top", (W, Dp, top_t), (0, 0, H - top_t / 2), wood, bevel_cm=0.8),
        box("TopLip", (W - 2, Dp - 2, 1.2), (0, 0, H - top_t - 0.6), wood_dark),
        box("Shelf", (inner, bd - 5, 1.5), (0, 0.5, (opening[0] + opening[1]) / 2), inside),
        box("InsideBack", (inner, 0.4, opening[1] - opening[0]), (0, bd / 2 - 1.2, (opening[0] + opening[1]) / 2), inside),
        box("Divider", (2.0, 3.0, opening[1] - opening[0]), (0, -bd / 2 + 1.5, (opening[0] + opening[1]) / 2), wood),
        # Base: a plinth with bracket feet at the corners.
        box("Plinth", (bw + 2, bd + 2, 4.0), (0, 0, base_h - 2.0), wood_dark, bevel_cm=0.4),
    ]
    for sx in (-1, 1):
        for sy in (-1, 1):
            body.append(box(f"Foot{sx}{sy}", (8, 8, base_h - 4.0), (sx * (bw / 2 - 3), sy * (bd / 2 - 3), (base_h - 4.0) / 2),
                            wood_dark, bevel_cm=1.0))
    parts = [join(NAME, body)]

    gap = 0.3
    yf = -bd / 2
    left = _door("Dresser_DoorLeft", -inner / 2 + gap, -1.0 - gap, opening[0] + gap, opening[1] - gap, yf, wood, wood_dark, brass,
                 knob_x=-6.0)
    right = _door("Dresser_DoorRight", 1.0 + gap, inner / 2 - gap, opening[0] + gap, opening[1] - gap, yf, wood, wood_dark, brass,
                  knob_x=6.0)
    parts.append(set_pivot(left, (-inner / 2 + gap, yf, opening[0])))
    parts.append(set_pivot(right, (inner / 2 - gap, yf, opening[0])))
    return parts
