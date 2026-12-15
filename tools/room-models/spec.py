"""Provisional dimensions for the classic room (cm). W = x, D = y (depth), H = z (height).

Source of truth for the numbers: the team's room-3d spec (provisional, adopted 2026-12-10).
Change a value here and rebuild; do not hand-edit the exported GLB.
"""

PALETTE = {
    "wood_dark": "#4a2a2c",
    "wood": "#6b3f3c",
    "wood_light": "#8a5a50",
    "brass": "#b08a40",
    "iron": "#3a3438",
    "paint_white": "#e8e2dc",
    "fabric_lilac": "#c9b6d6",
    "wall_lilac": "#d9cfd6",
}

ROOM = {"W": 500, "D": 300, "H": 270, "wainscot_h": 90, "skirting_h": 12, "cornice_h": 15}

CHAIR = {
    "W": 45, "D": 45, "H": 85,
    "seat_h": 40, "seat_t": 3.5,   # 40: Mogana's feet reach the floor (Unity check 2026-12-10)
    "leg_splay": 2.5,          # how far each foot sits outside the seat corner
    "spindles": 4,             # thin back spindles between the two turned posts
    "rail_h": 7, "rail_t": 3, "rail_sag": 2.5,
}

# hutch: False since the sketch layout (2026-12-13): the camera looks across the desk at the sitter, so a hutch
# at the back would hide her.
DESK = {"W": 110, "D": 55, "H": 110, "top_h": 75, "hutch_h": 35, "hutch": False}
LAPTOP = {"W": 32, "D": 22, "base_t": 1.8, "lid_t": 0.7, "lid_open_deg": 110}
# display: one tall, empty compartment (bay index, lowest row, rows merged) for the gramophone, or None.
# 2026-12-15: the gramophone went to the desk (designer feedback) and back to the bookshelf (user) the same day.
BOOKSHELF = {"W": 190, "D": 40, "H": 240, "bays": 4, "shelves": 7, "display": (2, 2, 2)}
GRAMOPHONE = {"W": 28, "D": 28, "box_h": 13, "horn_r": 14, "H": 46}
BED = {"W": 100, "D": 200, "head_h": 110, "foot_h": 75, "mattress_top": 50}
NIGHTSTAND = {"W": 45, "D": 40, "H": 60, "drawers": 3}
WALL_CLOCK = {"W": 40, "D": 18, "H": 80}
WINDOW = {"W": 115, "D": 10, "H": 180, "sill_h": 60, "cols": 2, "rows": 5}
VASE = {"diameter": 20, "H": 40, "H_with_flowers": 65}
# Wall shelf on the left wall above the chair rail: rows from the bottom (cm); the jug (scaled) stands in the first.
WALL_SHELF = {"W": 90, "D": 22, "bottom": 100, "rows": (44, 30, 30), "board_t": 2.5}
# Ceiling lamp: three hanging lanterns on curved arms under one canopy.
CEILING_LAMP = {"drop": 75, "span": 34, "lantern_w": 15, "lantern_h": 19, "arms": 3}
PAINTING = {"W": 60, "D": 5, "H": 50}
DRESSER = {"W": 100, "D": 45, "H": 80}
DOOR = {"W": 85, "D": 4, "H": 205}
RUG = {"W": 240, "D": 160, "H": 1}
CURTAIN = {"W": 60, "H": 255}
