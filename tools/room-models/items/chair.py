"""Spindle-back wooden chair. Front (the side you sit facing) is Blender -Y; the back rest is at +Y."""
from roomlib import box, curved_slab, join, material, turned
from spec import CHAIR as C, PALETTE

NAME = "Chair"

# Turned leg: thin at the foot, a bead in the middle, thicker under the seat.
LEG = [(0.0, 1.5), (0.08, 1.7), (0.35, 1.9), (0.40, 2.3), (0.45, 1.9), (0.75, 2.1), (0.95, 2.2), (1.0, 2.2)]
POST = [(0.0, 1.9), (0.15, 1.6), (0.30, 2.2), (0.36, 1.5), (0.70, 1.7), (0.85, 1.4), (1.0, 1.4)]
SPINDLE = [(0.0, 0.9), (0.5, 1.1), (1.0, 0.8)]


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.45)
    hw, hd = C["W"] / 2, C["D"] / 2
    seat_top = C["seat_h"]
    seat_bottom = seat_top - C["seat_t"]
    parts = [box("Seat", (C["W"], C["D"], C["seat_t"]), (0, 0, seat_bottom + C["seat_t"] / 2), wood, bevel_cm=0.8)]

    # Legs: from a point under the seat (inset 4 cm) splayed out to the floor.
    inset = 4.0
    s = C["leg_splay"]
    legs = {}
    for name, sx, sy in (("FL", -1, -1), ("FR", 1, -1), ("BL", -1, 1), ("BR", 1, 1)):
        top = (sx * (hw - inset), sy * (hd - inset), seat_bottom + 0.5)
        foot = (sx * (hw - inset + s), sy * (hd - inset + s), 0.0)
        legs[name] = (foot, top)
        parts.append(turned(f"Leg{name}", foot, top, LEG, wood))

    # Two stretcher levels: H-shaped like the drawing (sides + front/back).
    def lerp(a, b, t):
        return tuple(a[i] + (b[i] - a[i]) * t for i in range(3))

    rod = [(0.0, 1.0), (0.5, 1.2), (1.0, 1.0)]
    for t, pairs in ((0.25, (("FL", "FR"), ("BL", "BR"))), (0.32, (("FL", "BL"), ("FR", "BR")))):
        for a, b in pairs:
            pa = lerp(*legs[a], t)
            pb = lerp(*legs[b], t)
            parts.append(turned(f"Stretcher{a}{b}", pa, pb, rod, wood, segments=8))

    # Back: two turned posts, thin spindles, curved top rail.
    rail_center_z = C["H"] - C["rail_h"] / 2
    back_y = hd - 3.0
    post_top = C["H"] - C["rail_h"] + 1.0
    for name, sx in (("L", -1), ("R", 1)):
        x = sx * (hw - 5.0)
        y = back_y - C["rail_sag"] * ((x / (C["W"] / 2 + 1)) ** 2)
        parts.append(turned(f"Post{name}", (x, back_y, seat_top - 0.5), (x, y, post_top), POST, wood))
    n = C["spindles"]
    for i in range(n):
        u = -1 + 2 * (i + 1) / (n + 1)
        x = u * (hw - 5.0)
        y = back_y - C["rail_sag"] * ((x / (C["W"] / 2 + 1)) ** 2)
        parts.append(turned(f"Spindle{i}", (x, back_y, seat_top - 0.5), (x, y, post_top), SPINDLE, wood, segments=8))
    parts.append(curved_slab("TopRail", C["W"] - 2, C["rail_t"], C["rail_h"], (0, back_y, rail_center_z),
                             C["rail_sag"], wood, bevel_cm=0.6))
    return [join(NAME, parts)]
