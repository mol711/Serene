"""Night table with three drawers and round knobs. Front is Blender -Y.

Separate objects: the body (Nightstand) and Nightstand_Drawer0..2 (bottom to top). Each drawer is a front
with an open box behind it, sitting in an open slot of the body, so it slides out along -Y in Unity.
"""
from roomlib import box, carcass_with_openings, drawer, join, material, turned
from spec import NIGHTSTAND as N, PALETTE

NAME = "Nightstand"


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    inside = material("WoodInside", PALETTE["wood_light"], roughness=0.7)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)

    W, Dp, H = N["W"], N["D"], N["H"]
    top_t, leg_h, overhang = 2.5, 10.0, 1.5
    bw, bd = W - 2 * overhang, Dp - 2 * overhang      # body under the top
    z0, z1 = leg_h, H - top_t
    rail = 2.0
    n = N["drawers"]
    slot = (z1 - z0 - rail * (n + 1)) / n
    rows = [(z0 + rail + k * (slot + rail), z0 + rail + k * (slot + rail) + slot) for k in range(n)]

    body = carcass_with_openings("Body", bw, bd, z0, z1, rows, wood)
    body.append(box("Top", (W, Dp, top_t), (0, 0, H - top_t / 2), wood, bevel_cm=0.6))
    body.append(box("Plinth", (bw + 1, bd + 1, 2.0), (0, 0, z0 + 1.0), wood_dark, bevel_cm=0.3))
    # Short turned legs under the corners.
    for sx in (-1, 1):
        for sy in (-1, 1):
            x, y = sx * (bw / 2 - 2.5), sy * (bd / 2 - 2.5)
            body.append(turned(f"Leg{sx}{sy}", (x, y, 0), (x, y, z0), [(0, 1.3), (0.15, 1.0), (0.5, 1.8), (0.85, 1.4), (1, 2.0)],
                               wood, 10))
    parts = [join(NAME, body)]

    inner = bw - 4.0
    for k, (lo, hi) in enumerate(rows):
        pieces = drawer(f"D{k}", inner - 0.4, slot - 0.4, bd - 6.0, (0, -bd / 2, (lo + hi) / 2), wood, inside, brass)
        parts.append(join(f"Nightstand_Drawer{k}", pieces))
    return parts
