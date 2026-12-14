"""Room shell: floor boards, four walls with wainscot, skirting, chair rail and cornice, and the ceiling.

Room coordinates (cm) follow the spec: x to the right along the window wall, z toward the door wall,
origin in the corner of the left wall and the window wall. In Blender the room is centred:
Bx = x - W/2, By = D/2 - z, so the window wall is at +Y. In Unity the window wall ends up at +Z and
furniture fronts (-Z) face the door, matching the layout.

Openings (the sketch layout, 2026-12-13): the window on the right wall (z 115-230, sill 60, height 180), out of
the camera's view, and the door (x 300-385, height 205) behind the camera. The "window wall" (z = 0) keeps its
name but has no opening now: it is the back wall the camera looks at.
2026-12-15 (designer feedback): a second window of the same size on the left wall (z 12.5-127.5), in view, in
place of the wall shelf. It has no curtain: a curtain rail as wide as the right one would run into the back wall.
The origin is the centre of the floor surface (KEEP_ORIGIN), not the bottom of the floor boards.
"""
from roomlib import box, join, material
from spec import PALETTE, ROOM as R

NAME = "Room"
KEEP_ORIGIN = True
PREVIEW_HIDE = ["Room_Ceiling", "Room_Wall_Door", "Room_Wall_Right"]

WINDOW_OPENING = (115, 230, 60, 240)    # u0, u1, v0, v1 on the right wall (u = room z)
LEFT_WINDOW_OPENING = (12.5, 127.5, 60, 240)   # on the left wall (u = room z), above the bed's foot
DOOR_OPENING = (300, 385, 0, 205)      # on the door wall (u = room x)
WALL_T = 12.0


def _intervals(u0, u1, cuts):
    edges = sorted({u0, u1, *[c for c in cuts if u0 < c < u1]})
    return list(zip(edges, edges[1:]))


def _strip(u0, u1, v0, v1, openings):
    """Rectangles covering [u0,u1] x [v0,v1] minus the openings."""
    rects = []
    cuts = [o[0] for o in openings] + [o[1] for o in openings]
    for a, b in _intervals(u0, u1, cuts):
        mid = (a + b) / 2
        blocks = sorted((o[2], o[3]) for o in openings if o[0] <= mid <= o[1])
        v = v0
        for z0, z1 in blocks:
            if z0 > v:
                rects.append((a, b, v, min(z0, v1)))
            v = max(v, z1)
        if v < v1:
            rects.append((a, b, v, v1))
    return [r for r in rects if r[3] > r[2] and r[1] > r[0]]


class Wall:
    """Maps (u along the wall, v height, depth from the interior face) to Blender boxes."""

    def __init__(self, name, kind):
        self.name, self.kind = name, kind   # kind: window, door, left, right

    def box(self, label, u0, u1, v0, v1, d0, d1, mat, bevel=0.0):
        """d0..d1: depth measured from the interior face, positive into the room."""
        W, D = R["W"], R["D"]
        depth = d1 - d0
        if self.kind in ("window", "door"):
            inward = -1 if self.kind == "window" else 1
            plane = D / 2 if self.kind == "window" else -D / 2
            y = plane + inward * (d0 + d1) / 2
            return box(f"{self.name}_{label}", (u1 - u0, depth, v1 - v0), ((u0 + u1) / 2 - W / 2, y, (v0 + v1) / 2),
                       mat, bevel_cm=bevel)
        inward = 1 if self.kind == "left" else -1
        plane = -W / 2 if self.kind == "left" else W / 2
        x = plane + inward * (d0 + d1) / 2
        return box(f"{self.name}_{label}", (depth, u1 - u0, v1 - v0), (x, D / 2 - (u0 + u1) / 2, (v0 + v1) / 2),
                   mat, bevel_cm=bevel)


def build():
    W, D, H = R["W"], R["D"], R["H"]
    wall_mat = material("Wallpaper", PALETTE["wall_lilac"], roughness=0.9)
    paint = material("PaintWhite", PALETTE["paint_white"], roughness=0.7)
    skirting = material("WoodDark", PALETTE["wood_dark"], roughness=0.5)
    floor_a = material("FloorA", "#4a2f2a", roughness=0.35)
    floor_b = material("FloorB", "#55362e", roughness=0.35)
    ceiling = material("Ceiling", "#f1ede9", roughness=0.9)

    parts = []
    # Floor boards run along x; 25 boards of 12 cm across the 300 cm depth.
    boards = []
    n = 25
    bw = D / n
    for i in range(n):
        y = D / 2 - bw * (i + 0.5)
        boards.append(box(f"Board{i}", (W, bw - 0.3, 2.0), (0, y, -1.0), floor_a if i % 2 else floor_b))
    boards.append(box("FloorBase", (W, D, 3.0), (0, 0, -3.5), floor_a))
    parts.append(join("Room_Floor", boards))

    walls = [Wall("Room_Wall_Window", "window"), Wall("Room_Wall_Door", "door"),
             Wall("Room_Wall_Left", "left"), Wall("Room_Wall_Right", "right")]
    span = {"window": W, "door": W, "left": D, "right": D}
    openings = {"window": [], "door": [DOOR_OPENING], "left": [LEFT_WINDOW_OPENING], "right": [WINDOW_OPENING]}
    for wall in walls:
        k = wall.kind
        length = span[k]
        ops = openings[k]
        pieces = []
        # Body: the long walls extend over the corners so the outside corners are closed.
        u0, u1 = (-WALL_T, length + WALL_T) if k in ("window", "door") else (0, length)
        for i, (a, b, v0, v1) in enumerate(_strip(u0, u1, 0, H, ops)):
            pieces.append(wall.box(f"Body{i}", a, b, v0, v1, -WALL_T, 0, wall_mat))
        # Wainscot panel (2 cm proud) up to 90, chair rail on top, skirting at the floor, cornice at the ceiling.
        wh = R["wainscot_h"]
        for i, (a, b, v0, v1) in enumerate(_strip(0, length, 0, wh, ops)):
            pieces.append(wall.box(f"Wainscot{i}", a, b, v0, v1, 0, 2, paint))
        for i, (a, b, v0, v1) in enumerate(_strip(0, length, wh, wh + 3, ops)):
            pieces.append(wall.box(f"Rail{i}", a, b, v0, v1, 0, 3.5, paint, bevel=0.5))
        for i, (a, b, v0, v1) in enumerate(_strip(0, length, 0, R["skirting_h"], ops)):
            pieces.append(wall.box(f"Skirting{i}", a, b, v0, v1, 0, 3, skirting, bevel=0.4))
        ch = R["cornice_h"]
        pieces.append(wall.box("Cornice", 0, length, H - ch, H, 0, 4, paint, bevel=0.5))
        pieces.append(wall.box("CorniceLip", 0, length, H - ch - 3, H - ch, 0, 2, paint))
        # Window: interior trim around the opening. Door: casing on the interior face.
        for (a, b, v0, v1) in ops:
            pieces += [
                wall.box("TrimL", a - 8, a, max(v0 - 4, 0), v1 + 8, 0, 2.5, paint, bevel=0.4),
                wall.box("TrimR", b, b + 8, max(v0 - 4, 0), v1 + 8, 0, 2.5, paint, bevel=0.4),
                wall.box("TrimTop", a - 8, b + 8, v1, v1 + 8, 0, 2.5, paint, bevel=0.4),
            ]
            if v0 > 0:   # window sill
                pieces.append(wall.box("Sill", a - 10, b + 10, v0 - 4, v0, -WALL_T, 6, paint, bevel=0.5))
        parts.append(join(wall.name, pieces))

    parts.append(join("Room_Ceiling", [box("CeilingSlab", (W + 2 * WALL_T, D + 2 * WALL_T, 10),
                                           (0, 0, H + 5), ceiling)]))
    return parts
