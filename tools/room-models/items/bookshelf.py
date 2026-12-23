"""Tall open bookshelf: 4 bays, 7 compartments high, pilasters and a stepped cornice. Front is Blender -Y.

Objects: the case (Bookshelf) and all books (Bookshelf_Books). Books use a fixed random seed, so a rebuild
gives the same arrangement.

spec BOOKSHELF["display"] = (bay, row, rows): in that bay, `rows` compartments from `row` up are merged into one
tall, empty compartment (the shelf boards between them are left out) for the gramophone. display_anchor() gives
where it stands.
"""
import math
import random

from mathutils import Matrix

from roomlib import box, join, material
from spec import BOOKSHELF as B, PALETTE

NAME = "Bookshelf"

BOOK_COLOURS = ["#6e2a2e", "#2c3550", "#2f4a3c", "#5a3a28", "#4b2c45", "#8a6a4a", "#7a3b30", "#3b2f4f"]


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.5)
    book_mats = [material(f"Book{i}", c, roughness=0.7) for i, c in enumerate(BOOK_COLOURS)]
    rng = random.Random(20261210)

    W, Dp, H = B["W"], B["D"], B["H"]
    cw, cd = W - 6, Dp - 3            # carcass: the cornice overhangs 3 cm at the front and sides
    back_y = Dp / 2                    # back face (+Y) is flush with the cornice back
    front_y = back_y - cd
    cy = (front_y + back_y) / 2
    plinth_h, top_z = 10.0, 225.0
    t_up, t_shelf = 3.0, 2.5
    bays, rows = B["bays"], B["shelves"]
    bay_w = (cw - (bays + 1) * t_up) / bays
    inner_bottom, inner_top = plinth_h + t_shelf, top_z - 3.0
    gap = (inner_top - inner_bottom - (rows - 1) * t_shelf) / rows

    case = [
        box("Plinth", (cw + 2, cd + 1, plinth_h), (0, cy - 0.5, plinth_h / 2), wood_dark, bevel_cm=0.5),
        box("Back", (cw, 1.5, top_z - plinth_h), (0, back_y - 0.75, (top_z + plinth_h) / 2), wood_dark),
        box("BottomDeck", (cw, cd, t_shelf), (0, cy, plinth_h + t_shelf / 2), wood),
        box("TopBoard", (cw, cd, 3.0), (0, cy, top_z - 1.5), wood),
        box("Frieze", (cw, 2, 7), (0, front_y - 1, top_z - 3.5), wood, bevel_cm=0.3),
        box("Cornice1", (cw + 2, cd + 1, 3), (0, cy - 0.5, top_z + 1.5), wood, bevel_cm=0.4),
        box("Cornice2", (W, Dp, 4), (0, 0, top_z + 5), wood, bevel_cm=0.6),
        box("Cornice3", (W - 2, Dp - 1, H - top_z - 7), (0, -0.5, (top_z + 7 + H) / 2), wood, bevel_cm=0.5),
    ]
    # Dentils along the frieze.
    n_dent = int(cw // 5)
    for i in range(n_dent):
        x = -cw / 2 + 2.5 + i * (cw - 5) / (n_dent - 1)
        case.append(box(f"Dentil{i}", (2, 1, 2), (x, front_y - 2.5, top_z - 4.5), wood))

    xs = []
    for i in range(bays + 1):
        x = -cw / 2 + t_up / 2 + i * (bay_w + t_up)
        xs.append(x)
        case.append(box(f"Upright{i}", (t_up, cd, top_z - plinth_h), (x, cy, (top_z + plinth_h) / 2), wood))
        # Pilaster on the front of each upright, with a base and a capital block.
        case.append(box(f"Pilaster{i}", (5, 2, top_z - plinth_h - 20), (x, front_y - 1, (top_z + plinth_h) / 2), wood,
                        bevel_cm=0.4))
        case.append(box(f"PilasterBase{i}", (7, 3, 8), (x, front_y - 1.5, plinth_h + 4), wood, bevel_cm=0.5))
        case.append(box(f"PilasterCap{i}", (7, 3, 8), (x, front_y - 1.5, top_z - 11), wood, bevel_cm=0.5))

    shelf_tops = []
    d_bay, d_row, d_rows = B.get("display") or (-1, -1, 0)
    hidden = set(range(d_row + 1, d_row + d_rows))   # boards inside the display compartment
    for r in range(rows):
        bottom = inner_bottom + r * (gap + t_shelf)
        shelf_tops.append(bottom)
        if r == 0:
            continue
        # One board per bay, between the uprights (the display bay leaves its inner boards out).
        for b in range(bays):
            if b == d_bay and r in hidden:
                continue
            x = (xs[b] + xs[b + 1]) / 2
            case.append(box(f"Shelf{r}_{b}", (bay_w + 0.4, cd - 2, t_shelf), (x, cy + 1, bottom - t_shelf / 2), wood))
    parts = [join(NAME, case)]

    books = []
    for b in range(bays):
        x0 = xs[b] + t_up / 2 + 0.5
        x1 = xs[b + 1] - t_up / 2 - 0.5
        for r, z0 in enumerate(shelf_tops):
            x = x0 + rng.uniform(0, 3)
            if b == d_bay and d_row <= r < d_row + d_rows:
                rng.random()   # keep the other compartments' books as they were
                continue
            end = x1 - rng.uniform(0, 8) if rng.random() < 0.6 else x1
            while True:
                w = rng.uniform(2.2, 4.8)
                if x + w > end:
                    break
                h = gap * rng.uniform(0.68, 0.93)
                d = rng.uniform(17, 24)
                y_front = front_y + rng.uniform(2.0, 4.0)
                mat = rng.choice(book_mats)
                books.append(box(f"Book{b}_{r}_{len(books)}", (w, d, h), (x + w / 2, y_front + d / 2, z0 + h / 2), mat))
                x += w + rng.uniform(0, 0.3)
            # Sometimes one book leans against the last upright of the row.
            if x1 - x > 7 and rng.random() < 0.5:
                w, h, d = 3.0, gap * 0.8, 20.0
                lean = rng.uniform(12, 20)
                book = box(f"Lean{b}_{r}", (w, d, h), (0, 0, h / 2), rng.choice(book_mats))
                pivot_x = x1 - 0.5
                book.data.transform(Matrix.Translation((pivot_x * 0.01, (front_y + 3 + d / 2) * 0.01, z0 * 0.01))
                                    @ Matrix.Rotation(math.radians(lean), 4, "Y")
                                    @ Matrix.Translation((-w / 2 * 0.01, 0, 0)))
                books.append(book)
    parts.append(join("Bookshelf_Books", books))
    return parts


def display_anchor():
    """Bottom centre of the display compartment (cm, model space before the origin move: x, y front face, z)."""
    W, Dp = B["W"], B["D"]
    cw, cd = W - 6, Dp - 3
    front_y = Dp / 2 - cd
    t_up, t_shelf = 3.0, 2.5
    bays, rows = B["bays"], B["shelves"]
    bay_w = (cw - (bays + 1) * t_up) / bays
    plinth_h, top_z = 10.0, 225.0
    inner_bottom, inner_top = plinth_h + t_shelf, top_z - 3.0
    gap = (inner_top - inner_bottom - (rows - 1) * t_shelf) / rows
    d_bay, d_row, d_rows = B["display"]
    x = -cw / 2 + t_up / 2 + (d_bay + 0.5) * (bay_w + t_up)
    z0 = inner_bottom + d_row * (gap + t_shelf)
    return {"x": x, "front_y": front_y, "depth": cd, "z": z0, "height": d_rows * gap + (d_rows - 1) * t_shelf,
            "width": bay_w}
