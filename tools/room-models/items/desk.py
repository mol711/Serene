"""Writing desk, with a hutch at the back (+Y) when spec DESK["hutch"] is set. Front (the side you sit at) is
Blender -Y.

Separate objects: the desk body, two big drawers, the desk-top accessories and, with the hutch, eight small
hutch drawers and the hutch door. The drawers slide out along -Y from where they are; the hutch door has its
origin on its hinge (left edge, front face).

Without the hutch (the sketch layout, 2026-12-13) the desk top carries a laptop opened toward the sitter and,
at the back right (the left as seen from across the desk), a quill standing in an ink pot.
"""
import math

from mathutils import Matrix, Vector

from roomlib import (beaded_rod, box, extruded_profile, join, material, set_pivot, sphere, swept, turned)
from spec import DESK as D, LAPTOP as L, PALETTE

# The paper on the open desk: centre (cm, desk space) and turn about Z. tools/room-textures uses the same values.
PAPER = {"x": -4.0, "y": 16.0, "deg": -4.0}
# Leather colours of the desk books: the bookshelf's Book0, Book1 and Book3 (items/bookshelf.py BOOK_COLOURS).
DESK_BOOKS = [(0, "#6e2a2e"), (1, "#2c3550"), (3, "#5a3a28")]

NAME = "Desk"


def _pull(prefix, x, y, z, brass):
    """Bail pull: two short posts and a bar, on a drawer front facing -Y."""
    return [
        turned(f"{prefix}PostL", (x - 4, y, z + 0.6), (x - 4, y - 1.2, z + 0.6), [(0, 0.35), (1, 0.35)], brass, 6),
        turned(f"{prefix}PostR", (x + 4, y, z + 0.6), (x + 4, y - 1.2, z + 0.6), [(0, 0.35), (1, 0.35)], brass, 6),
        swept(f"{prefix}Bar", [(x - 4, y - 1.2, z + 0.6), (x - 3, y - 1.6, z - 0.9), (x + 3, y - 1.6, z - 0.9),
                               (x + 4, y - 1.2, z + 0.6)], [0.3, 0.3, 0.3, 0.3], brass, 6),
    ]


def _knob(name, x, y, z, brass, r=0.6):
    return turned(name, (x, y, z), (x, y - 1.0, z), [(0, 0.3), (0.4, 0.3), (0.6, r), (1, r * 0.8)], brass, 8)


def _cabriole(name, cx, cy, sx, sy, top_z, wood):
    """S-shaped leg: the knee bulges out toward the corner, the ankle tucks in, then a ball foot."""
    out = (sx / math.sqrt(2), sy / math.sqrt(2))
    shape = [(0.0, top_z, 3.0), (1.6, top_z - 5, 3.5), (2.0, top_z - 11, 3.2), (0.4, top_z - 22, 2.4),
             (-0.9, top_z - 34, 1.9), (-1.3, 11, 1.6), (-1.0, 7.5, 1.7)]
    path = [(cx + out[0] * o, cy + out[1] * o, z) for o, z, _ in shape]
    radii = [r for _, _, r in shape]
    leg = swept(name, path, radii, wood, segments=10)
    foot = sphere(f"{name}Foot", (cx - out[0] * 0.6, cy - out[1] * 0.6, 3.3), 3.4, wood, squash=0.95)
    return [leg, foot]


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)
    iron = material("Iron", PALETTE["iron"], roughness=0.5, metallic=0.6)
    paper = material("Paper", "#efe9df", roughness=0.9)
    glass = material("InkGlass", "#2a2833", roughness=0.15)

    W, Dp, top_h = D["W"], D["D"], D["top_h"]
    hw, hd = W / 2, Dp / 2
    top_t = 3.0
    apron_top = top_h - top_t
    apron_bottom = apron_top - 12
    inset = 2.5                       # apron sits this far inside the top's edge
    ax, ay = hw - inset, hd - inset   # apron outer faces
    body = []

    body.append(box("Top", (W, Dp, top_t), (0, 0, top_h - top_t / 2), wood, bevel_cm=0.8))
    body += [
        box("ApronFront", (2 * ax, 2, 12), (0, -ay + 1, (apron_top + apron_bottom) / 2), wood),
        box("ApronBack", (2 * ax, 2, 12), (0, ay - 1, (apron_top + apron_bottom) / 2), wood),
        box("ApronL", (2, 2 * ay, 12), (-ax + 1, 0, (apron_top + apron_bottom) / 2), wood),
        box("ApronR", (2, 2 * ay, 12), (ax - 1, 0, (apron_top + apron_bottom) / 2), wood),
    ]
    # Rope moulding under the top edge (front and sides) and along the apron's bottom edge.
    body += [
        beaded_rod("RopeTopFront", (-hw + 1, -hd + 0.6, top_h - top_t - 0.7), (hw - 1, -hd + 0.6, top_h - top_t - 0.7), 0.9, 55, wood),
        beaded_rod("RopeTopL", (-hw + 0.6, -hd + 1, top_h - top_t - 0.7), (-hw + 0.6, hd - 1, top_h - top_t - 0.7), 0.9, 28, wood),
        beaded_rod("RopeTopR", (hw - 0.6, -hd + 1, top_h - top_t - 0.7), (hw - 0.6, hd - 1, top_h - top_t - 0.7), 0.9, 28, wood),
        beaded_rod("RopeApron", (-ax, -ay - 0.3, apron_bottom + 0.6), (ax, -ay - 0.3, apron_bottom + 0.6), 0.8, 50, wood),
    ]
    # Legs: a square block behind each apron corner, then the cabriole leg.
    for name, sx, sy in (("FL", -1, -1), ("FR", 1, -1), ("BL", -1, 1), ("BR", 1, 1)):
        cx, cy = sx * (ax - 2.5), sy * (ay - 2.5)
        body.append(box(f"Block{name}", (5, 5, 12), (cx, cy, (apron_top + apron_bottom) / 2), wood))
        body += _cabriole(f"Leg{name}", cx, cy, sx, sy, apron_bottom + 0.5, wood)

    hutch = D.get("hutch", True)
    hutch_d = 15.0
    hy0 = hd - hutch_d if hutch else hd   # hutch front plane (y), or the desk's back edge
    hb = top_h                            # hutch bottom (z)
    ht = top_h + D["hutch_h"] - 1.5       # hutch top (z), under the 1.5 cm cap
    inner_l, inner_r = -hw + 3, hw - 3
    iw = inner_r - inner_l
    door_w = 16.0
    if hutch:
        body += _hutch_body(hd, hy0, hb, ht, hw, iw, hutch_d, door_w, wood, wood_dark)
    parts = [join(NAME, body)]

    # Big drawers (separate objects).
    drawer_w = (2 * ax - 6) / 2
    for name, sx in (("Left", -1), ("Right", 1)):
        x = sx * (drawer_w / 2 + 1.5)
        front = box(f"Desk_Drawer{name}Front", (drawer_w, 1.5, 9), (x, -ay - 0.75, (apron_top + apron_bottom) / 2),
                    wood, bevel_cm=0.4)
        parts.append(join(f"Desk_Drawer{name}", [front] + _pull(f"Pull{name}", x, -ay - 1.5,
                                                                (apron_top + apron_bottom) / 2, brass)))
    if hutch:
        parts += _hutch_parts(hy0, hb, iw, door_w, wood, wood_dark, brass)

    # Desk-top accessories (one object).
    if hutch:
        acc = _accessories_hutch(hw, hy0, top_h, iron, wood_dark, paper, glass, brass)
    else:
        acc = _accessories_open(hw, hd, top_h, iron, wood_dark, paper, glass, brass)
    parts.append(join("Desk_Accessories", acc))
    return parts


def _hutch_body(hd, hy0, hb, ht, hw, iw, hutch_d, door_w, wood, wood_dark):
    """Hutch at the back: shaped side panels, back panel, top cap, crest rail, shelf and dividers."""
    body = []
    side_profile = [(hd, hb), (hy0 - 6, hb), (hy0 - 6, hb + 3), (hy0 - 2.5, hb + 8), (hy0 - 0.5, hb + 16),
                    (hy0, hb + 26), (hy0 + 1, ht - 2), (hy0 + 4, ht), (hd, ht)]
    for name, x0 in (("L", -hw + 1), ("R", hw - 3)):
        body.append(extruded_profile(f"HutchSide{name}", side_profile, x0, x0 + 2, wood))
    body += [
        box("HutchBack", (iw + 4, 1.5, D["hutch_h"]), (0, hd - 0.75, (hb + ht) / 2), wood_dark),
        box("HutchCap", (iw + 6, hutch_d + 2, 1.5), (0, hd - (hutch_d + 2) / 2, ht + 0.75), wood, bevel_cm=0.4),
        box("HutchCrest", (iw, 1.5, 4), (0, hy0 + 0.75, ht - 3), wood),
        box("HutchShelf", (iw, hutch_d, 1.0), (0, hd - hutch_d / 2, hb + 16.5), wood),
    ]
    # Pigeonholes above the shelf: dividers on each side of the central door.
    for side in (-1, 1):
        x_in, x_out = side * (door_w / 2), side * (iw / 2)
        for k in range(5):
            x = x_in + (x_out - x_in) * k / 4
            body.append(box(f"Divider{side}{k}", (1, hutch_d - 1, 8), (x, hd - hutch_d / 2, hb + 21), wood))
        body.append(box(f"DoorPost{side}", (1.2, hutch_d, 26), (x_in, hd - hutch_d / 2, hb + 13), wood))
    return body


def _hutch_parts(hy0, hb, iw, door_w, wood, wood_dark, brass):
    """Eight small drawers (2 x 2 each side of the door) and the hinged door, as separate objects."""
    parts = []
    for side, label in ((-1, "L"), (1, "R")):
        x_in, x_out = side * (door_w / 2 + 0.6), side * (iw / 2)
        cw = abs(x_out - x_in) / 2
        for col in range(2):
            for row in range(2):
                x = x_in + side * cw * (col + 0.5)
                z = hb + 0.5 + 7.75 * row + 3.6
                drawer = box(f"SmallFront{label}{col}{row}", (cw - 0.6, 1.2, 7.0), (x, hy0 + 0.6, z), wood, bevel_cm=0.3)
                parts.append(join(f"Desk_SmallDrawer{label}{col}{row}",
                                  [drawer, _knob(f"Knob{label}{col}{row}", x, hy0, z, brass, 0.5)]))
    door = box("DoorPanel", (door_w - 1.2, 1.2, 24), (0, hy0 + 0.6, hb + 12.5), wood, bevel_cm=0.3)
    oval = turned("DoorOval", (0, hy0, hb + 13), (0, hy0 - 0.4, hb + 13), [(0, 4.2), (1, 3.6)], wood_dark, 16)
    oval.data.transform(Matrix.Translation((0, 0, (hb + 13) * 0.01)) @ Matrix.Diagonal((0.8, 1.0, 1.35, 1.0))
                        @ Matrix.Translation((0, 0, -(hb + 13) * 0.01)))
    hutch_door = join("Desk_HutchDoor", [door, oval, _knob("DoorKnob", 5.5, hy0, hb + 12, brass, 0.45)])
    # Hinged on the left edge (the knob is on the right), on its front face.
    parts.append(set_pivot(hutch_door, (-(door_w - 1.2) / 2, hy0, hb)))

    return parts


def _accessories_hutch(hw, hy0, top_h, iron, wood_dark, paper, glass, brass):
    acc = []
    pen_x, pen_y = -hw + 8, hy0 - 6
    acc.append(turned("PenHolder", (pen_x, pen_y, top_h), (pen_x, pen_y, top_h + 10),
                      [(0, 3.2), (0.1, 3.0), (0.9, 3.0), (1, 3.3)], iron, 12))
    for i, (dx, dy, lean) in enumerate(((-1.0, 0.5, -2.0), (1.0, -0.6, 2.5), (0.2, 1.2, 0.5))):
        acc.append(turned(f"Pen{i}", (pen_x + dx, pen_y + dy, top_h + 2), (pen_x + dx + lean, pen_y + dy, top_h + 16),
                          [(0, 0.5), (0.8, 0.5), (1, 0.3)], wood_dark if i else iron, 6))
    acc.append(swept("Quill", [(pen_x - 1.5, pen_y, top_h + 6), (pen_x - 4, pen_y, top_h + 18), (pen_x - 7.5, pen_y, top_h + 30)],
                     [0.3, 1.2, 0.2], paper, 6))
    acc.append(turned("InkBottle", (pen_x + 8, pen_y + 1, top_h), (pen_x + 8, pen_y + 1, top_h + 5.5),
                      [(0, 2.0), (0.7, 2.0), (0.8, 0.9), (0.92, 0.9), (0.95, 1.1), (1, 1.1)], glass, 10))
    acc.append(box("TrinketBox", (8, 6, 4.5), (hw - 12, hy0 - 5, top_h + 2.25), brass, bevel_cm=0.4))
    sheet = box("Paper", (29.7, 21, 0.2), (-4, -6, top_h + 0.1), paper)
    sheet.data.transform(Matrix.Translation((-0.04, -0.06, 0)) @ Matrix.Rotation(math.radians(-8), 4, "Z")
                         @ Matrix.Translation((0.04, 0.06, 0)))
    acc.append(sheet)
    acc.append(turned("Pen", (6, -10, top_h + 0.5), (20, -4, top_h + 0.5), [(0, 0.1), (0.1, 0.45), (1, 0.45)], iron, 6))
    return acc


def _laptop(cx, cy, top_h, shell, keys, screen):
    """Laptop opened toward the sitter (-Y): base on the desk, lid hinged at the base's back edge."""
    w, d, bt, lt = L["W"], L["D"], L["base_t"], L["lid_t"]
    out = [box("LaptopBase", (w, d, bt), (cx, cy, top_h + bt / 2), shell, bevel_cm=0.5),
           box("LaptopKeys", (w - 4, d * 0.45, 0.2), (cx, cy + d * 0.08, top_h + bt + 0.1), keys),
           box("LaptopPad", (w * 0.32, d * 0.22, 0.1), (cx, cy - d * 0.33, top_h + bt + 0.05), keys)]
    hinge = (cx, cy + d / 2 - 0.4, top_h + bt)
    lid = box("LaptopLid", (w, lt, d - 0.5), (cx, hinge[1] + lt / 2, hinge[2] + (d - 0.5) / 2), shell, bevel_cm=0.3)
    face = box("LaptopScreen", (w - 2.4, 0.1, d - 3.4), (cx, hinge[1] - 0.05, hinge[2] + (d - 0.5) / 2 + 0.3), screen)
    tilt = math.radians(L["lid_open_deg"] - 90)   # past upright, leaning away from the sitter
    pivot = Matrix.Translation(Vector(hinge) * 0.01) @ Matrix.Rotation(-tilt, 4, "X") @ Matrix.Translation(-Vector(hinge) * 0.01)
    for o in (lid, face):
        o.data.transform(pivot)
    return out + [lid, face]


def _quill(x, y, z, paper, shaft_mat):
    """A feather quill standing in its pot, leaning back and to the right; the vane is a flattened tube."""
    path = [(x, y, z), (x + 1.0, y + 0.6, z + 8), (x + 2.6, y + 1.4, z + 17), (x + 4.6, y + 2.2, z + 25),
            (x + 6.4, y + 3.0, z + 31)]
    vane = swept("QuillVane", path[1:], [0.4, 2.6, 2.4, 0.3], paper, 10)
    # Flatten the vane across its width (Y), so it reads as a feather, not a tube.
    centre = Vector(path[2]) * 0.01
    vane.data.transform(Matrix.Translation(centre) @ Matrix.Diagonal((1.0, 0.22, 1.0, 1.0)) @ Matrix.Translation(-centre))
    shaft = swept("QuillShaft", path, [0.25, 0.22, 0.18, 0.12, 0.06], shaft_mat, 6)
    return [vane, shaft]


def _book_stack(cx, cy, top_h):
    """Three books lying flat, each turned a little. Plain boxes (no bevel), so tools/room-textures maps the
    bindings the same way as on the bookshelf."""
    out, z = [], top_h
    for k, ((index, colour), (w, d, h, deg)) in enumerate(zip(DESK_BOOKS, ((20, 14, 3.5, 4), (18, 13, 3.0, -7), (16, 11, 2.5, 12)))):
        book = box(f"DeskBook{k}", (w, d, h), (cx, cy, z + h / 2), material(f"Book{index}", colour, roughness=0.7))
        book.data.transform(Matrix.Translation((cx * 0.01, cy * 0.01, 0)) @ Matrix.Rotation(math.radians(deg), 4, "Z")
                            @ Matrix.Translation((-cx * 0.01, -cy * 0.01, 0)))
        out.append(book)
        z += h
    return out


def _accessories_open(hw, hd, top_h, iron, wood_dark, paper, glass, brass):
    """No hutch: laptop in front of the sitter, quill in an ink pot at the back right, the paper in the middle, a
    pen holder, a trinket box and a stack of books."""
    shell = material("LaptopShell", "#b9b6b8", roughness=0.35, metallic=0.6)
    keys = material("LaptopKeys", "#2b2a2e", roughness=0.6)
    screen = material("LaptopScreen", "#1d2230", roughness=0.2)
    acc = _laptop(-4.0, -6.0, top_h, shell, keys, screen)
    # Ink pot and quill: back right (+X, +Y), which is the left as seen from across the desk.
    ix, iy = hw - 13, hd - 11
    acc.append(turned("InkPot", (ix, iy, top_h), (ix, iy, top_h + 6.0),
                      [(0, 3.0), (0.65, 3.0), (0.8, 1.5), (0.95, 1.5), (1, 1.8)], glass, 14))
    acc.append(turned("InkPotDish", (ix, iy, top_h), (ix, iy, top_h + 0.6), [(0, 5.0), (1, 5.0)], brass, 18))
    acc += _quill(ix, iy, top_h + 2.0, paper, wood_dark)
    # 2026-12-15 (designer feedback): the paper lies in the middle of the desk, between the laptop and the
    # camera (+Y), in landscape, and the right of the desk as seen from the camera (-X) gets a stack of books, the
    # pen holder and the trinket box. The gramophone stands at the back of the other end (+X, behind the ink pot;
    # Unity puts it on the desk prefab, RoomModelPrefabs.GramophoneOnDesk). Room-textures maps the paper with
    # PAPER.
    sx, sy = PAPER["x"], PAPER["y"]
    sheet = box("Paper", (29.7, 21, 0.2), (sx, sy, top_h + 0.1), paper)
    sheet.data.transform(Matrix.Translation((sx * 0.01, sy * 0.01, 0)) @ Matrix.Rotation(math.radians(PAPER["deg"]), 4, "Z")
                         @ Matrix.Translation((-sx * 0.01, -sy * 0.01, 0)))
    acc.append(sheet)
    px, py = -hw + 10, -14
    acc.append(turned("PenHolder", (px, py, top_h), (px, py, top_h + 10),
                      [(0, 3.2), (0.1, 3.0), (0.9, 3.0), (1, 3.3)], iron, 12))
    for i, (dx, dy, lean) in enumerate(((-1.0, 0.5, -2.0), (1.0, -0.6, 2.5), (0.2, 1.2, 0.5))):
        acc.append(turned(f"Pen{i}", (px + dx, py + dy, top_h + 2), (px + dx + lean, py + dy, top_h + 16),
                          [(0, 0.5), (0.8, 0.5), (1, 0.3)], wood_dark if i else iron, 6))
    acc.append(box("TrinketBox", (8, 6, 4.5), (-24, hd - 6.5, top_h + 2.25), brass, bevel_cm=0.4))
    acc += _book_stack(-44, 12, top_h)
    return acc
