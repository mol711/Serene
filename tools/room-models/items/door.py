"""White four-panel door for the door opening of the room shell (85 x 205 cm), opening outward.

Origin (KEEP_ORIGIN): bottom centre of the opening on the wall's interior face. The room side is Blender -Y
(the model's front); the 12 cm wall goes toward +Y. Place it turned 180 degrees so the front faces the room.

Parts:
- Door_Frame: jamb lining, stop and threshold inside the opening.
- Door_Leaf: the leaf with both lever handles. Its origin is on the hinge line (right edge seen from the
  room, on the outside face), so Unity can swing it outward around the vertical axis.
- Door_Outside: a short closed corridor behind the opening, so the open door does not show empty space.
"""
from roomlib import box, join, material, set_pivot, swept, turned
from spec import DOOR as Dr, PALETTE

NAME = "Door"
KEEP_ORIGIN = True

WALL_T = 12.0
JAMB = 2.0
LEAF_T = Dr["D"]
LEAF_Y0 = 7.5          # room-side face of the leaf (y); the outside face is LEAF_Y0 + LEAF_T
GAP = 0.3


def _lever(prefix, x, face_y, outward, z, brass):
    """Rose plate and a lever pointing toward the hinge (+x), on the face at face_y."""
    s = 1 if outward else -1
    return [
        box(f"{prefix}Plate", (5.0, 0.6, 19.0), (x, face_y + s * 0.3, z - 3), brass, bevel_cm=0.25),
        turned(f"{prefix}Keyhole", (x, face_y + s * 0.6, z - 9), (x, face_y + s * 0.8, z - 9), [(0, 0.5), (1, 0.5)],
               material("Iron", PALETTE["iron"], roughness=0.5, metallic=0.6), 8),
        swept(f"{prefix}Lever", [(x, face_y + s * 0.6, z), (x, face_y + s * 4.5, z), (x + 3, face_y + s * 5.5, z),
                                 (x + 11, face_y + s * 5.2, z - 0.5)], [0.8, 0.7, 0.6, 0.7], brass, 8),
    ]


def build():
    paint = material("PaintDoor", PALETTE["paint_white"], roughness=0.6)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)
    outside_wall = material("OutsideWall", "#bdb2b8", roughness=0.9)
    outside_floor = material("OutsideFloor", "#3e2823", roughness=0.4)

    W, H = Dr["W"], Dr["H"]
    hw = W / 2
    wy = WALL_T / 2
    frame = [
        box("JambL", (JAMB, WALL_T, H), (-hw + JAMB / 2, wy, H / 2), paint),
        box("JambR", (JAMB, WALL_T, H), (hw - JAMB / 2, wy, H / 2), paint),
        box("Head", (W, WALL_T, JAMB), (0, wy, H - JAMB / 2), paint),
        box("Threshold", (W - 2 * JAMB, WALL_T, 1.0), (0, wy, 0.5), material("WoodDark", PALETTE["wood_dark"], 0.5)),
        # Stop on the room side of the leaf (the door opens outward, away from it).
        box("StopL", (1.5, 1.5, H - JAMB), (-hw + JAMB + 0.75, LEAF_Y0 - 0.75, (H - JAMB) / 2), paint),
        box("StopR", (1.5, 1.5, H - JAMB), (hw - JAMB - 0.75, LEAF_Y0 - 0.75, (H - JAMB) / 2), paint),
        box("StopTop", (W - 2 * JAMB, 1.5, 1.5), (0, LEAF_Y0 - 0.75, H - JAMB - 0.75), paint),
    ]
    lx = hw - JAMB - GAP           # leaf half width
    z0, z1 = 1.0 + GAP, H - JAMB - GAP
    for k, z in enumerate((z0 + 22, z1 - 28)):
        frame.append(turned(f"Hinge{k}", (lx + 0.3, LEAF_Y0 + LEAF_T + 0.5, z), (lx + 0.3, LEAF_Y0 + LEAF_T + 0.5, z + 10),
                            [(0, 0.8), (0.1, 0.9), (0.9, 0.9), (1, 0.8)], brass, 8))
    parts = [join("Door_Frame", frame)]

    # Leaf: a core board, stiles and rails, and a raised panel in each of the four fields (both faces).
    ly = LEAF_Y0 + LEAF_T / 2
    leaf = [box("Core", (2 * lx, 2.0, z1 - z0), (0, ly, (z0 + z1) / 2), paint)]
    stile, top_rail, mid_rail, bottom_rail = 12.0, 12.0, 18.0, 22.0
    mid_z = z0 + 95
    leaf += [
        box("StileL", (stile, LEAF_T, z1 - z0), (-lx + stile / 2, ly, (z0 + z1) / 2), paint, bevel_cm=0.3),
        box("StileR", (stile, LEAF_T, z1 - z0), (lx - stile / 2, ly, (z0 + z1) / 2), paint, bevel_cm=0.3),
        box("Muntin", (8.0, LEAF_T, z1 - z0 - top_rail - bottom_rail), (0, ly, (z0 + bottom_rail + z1 - top_rail) / 2), paint),
        box("TopRail", (2 * lx, LEAF_T, top_rail), (0, ly, z1 - top_rail / 2), paint, bevel_cm=0.3),
        box("MidRail", (2 * lx, LEAF_T, mid_rail), (0, ly, mid_z), paint, bevel_cm=0.3),
        box("BottomRail", (2 * lx, LEAF_T, bottom_rail), (0, ly, z0 + bottom_rail / 2), paint, bevel_cm=0.3),
    ]
    field_w = lx - stile - 4.0
    for col in (-1, 1):
        fx = col * (4.0 + field_w / 2)
        for label, fz0, fz1 in (("Low", z0 + bottom_rail, mid_z - mid_rail / 2), ("High", mid_z + mid_rail / 2, z1 - top_rail)):
            for face, fy in (("In", LEAF_Y0 + 0.6), ("Out", LEAF_Y0 + LEAF_T - 0.6)):
                leaf.append(box(f"Panel{col}{label}{face}", (field_w - 3, 1.6, fz1 - fz0 - 3), (fx, fy, (fz0 + fz1) / 2),
                                paint, bevel_cm=0.7))
    hx = -lx + 6.0
    leaf += _lever("LeverIn", hx, LEAF_Y0, False, z0 + 100, brass)
    leaf += _lever("LeverOut", hx, LEAF_Y0 + LEAF_T, True, z0 + 100, brass)
    leaf_obj = join("Door_Leaf", leaf)
    parts.append(set_pivot(leaf_obj, (lx, LEAF_Y0 + LEAF_T, 0)))

    # A short corridor outside: floor, ceiling, back and side walls, deep enough for the open leaf.
    cw, cd, ch = 140.0, 110.0, 230.0
    y0 = WALL_T
    parts.append(join("Door_Outside", [
        box("OutFloor", (cw, cd, 2.0), (0, y0 + cd / 2, -1.0), outside_floor),
        box("OutCeiling", (cw, cd, 2.0), (0, y0 + cd / 2, ch + 1.0), outside_wall),
        box("OutBack", (cw, 2.0, ch), (0, y0 + cd + 1.0, ch / 2), outside_wall),
        box("OutLeft", (2.0, cd, ch), (-cw / 2 - 1.0, y0 + cd / 2, ch / 2), outside_wall),
        box("OutRight", (2.0, cd, ch), (cw / 2 + 1.0, y0 + cd / 2, ch / 2), outside_wall),
    ]))
    return parts
