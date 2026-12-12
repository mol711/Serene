"""Hanging wall shelf (the sketch's shelf on the left wall): two shaped side boards, a back board, three shelves
and a cap. The lowest compartment is tall enough for the jug with its flowers (scaled down, RoomModelPrefabs
puts it there); a few books and a small box sit on the upper shelves.

Origin (KEEP_ORIGIN): bottom centre of the back face (the side against the wall). Front is Blender -Y.
"""
import random

from roomlib import box, extruded_profile, join, material
from spec import PALETTE, WALL_SHELF as S

NAME = "WallShelf"
KEEP_ORIGIN = True

BOOK_COLOURS = ["#6e2a2e", "#2c3550", "#2f4a3c", "#5a3a28", "#4b2c45"]


def board_tops():
    """Top surface height of each shelf board, from the bottom (cm)."""
    t = S["board_t"]
    tops, z = [], t
    for h in S["rows"]:
        tops.append(z)
        z += h + t
    return tops


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.5)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)
    books = [material(f"Book{i}", c, roughness=0.7) for i, c in enumerate(BOOK_COLOURS)]
    rng = random.Random(20261213)

    W, D, t = S["W"], S["D"], S["board_t"]
    tops = board_tops()
    H = tops[-1] + S["rows"][-1] + t
    side_t = 2.0
    inner = W - 2 * side_t
    parts = [box("Back", (inner, 1.5, H - 2), (0, -0.75, (H - 2) / 2 + 1), wood_dark)]
    # Side boards: full depth at the top, a curved cut-in toward the bottom.
    profile = [(0, -6), (-D * 0.45, -6), (-D * 0.75, 6), (-D, 20), (-D, H + 3), (0, H + 3)]
    for name, x0 in (("L", -W / 2), ("R", W / 2 - side_t)):
        parts.append(extruded_profile(f"Side{name}", profile, x0, x0 + side_t, wood))
    for i, top in enumerate(tops):
        parts.append(box(f"Board{i}", (inner, D - 2.5, t), (0, -(D - 2.5) / 2 - 1.5, top - t / 2), wood, bevel_cm=0.3))
        # A thin gallery rail along the front of each shelf.
        parts.append(box(f"Rail{i}", (inner, 0.8, 1.2), (0, -D + 1.6, top + 3.5), brass))
    parts.append(box("Cap", (W + 3, D + 2, 2.5), (0, -(D + 2) / 2 + 0.5, H + 3 + 1.25), wood, bevel_cm=0.5))
    parts.append(box("Crest", (W - 10, 1.5, 6), (0, -D + 0.5, H + 4.25 + 3), wood, bevel_cm=0.3))

    # Books on the middle and top shelves (left part), a small box on the middle shelf (right).
    for row in (1, 2):
        x = -inner / 2 + 1.5
        end = rng.uniform(5, 20) if row == 1 else rng.uniform(10, 30)
        while True:
            bw = rng.uniform(2.2, 4.0)
            if x + bw > end:
                break
            h = S["rows"][row] * rng.uniform(0.55, 0.8)
            bd = rng.uniform(13, 17)
            parts.append(box(f"Book{row}_{len(parts)}", (bw, bd, h), (x + bw / 2, -bd / 2 - 3, tops[row] + h / 2),
                             rng.choice(books)))
            x += bw + rng.uniform(0, 0.3)
    parts.append(box("Box", (12, 9, 7), (inner / 2 - 12, -9, tops[1] + 3.5), wood_dark, bevel_cm=0.6))
    parts.append(box("BoxLid", (12.6, 9.6, 1.2), (inner / 2 - 12, -9, tops[1] + 7.6), brass, bevel_cm=0.4))
    return [join(NAME, parts)]
