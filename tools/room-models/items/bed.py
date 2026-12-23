"""Single bed with four posts and pointed finials. Front (the foot end) is Blender -Y; the headboard is +Y.

Separate objects: the frame with the mattress (Bed), the duvet (Bed_Duvet) and the pillow (Bed_Pillow).
The character sits on the +X long side (the room side in the layout); see RoomModelPrefabs for the seat.
"""
import math

import bmesh
import bpy

from roomlib import CM, box, join, material, turned
from spec import BED as Bd, PALETTE

NAME = "Bed"

MATTRESS_T = 20.0


def _post(name, x, y, height, wood):
    """Square-ish turned post with a pointed finial on top."""
    finial = 14.0
    shaft = height - finial
    return [
        turned(f"{name}Shaft", (x, y, 0), (x, y, shaft),
               [(0, 2.8), (0.05, 2.4), (0.12, 2.4), (0.15, 3.2), (0.2, 2.6), (0.85, 2.6), (0.9, 3.2), (1, 3.0)], wood, 12),
        turned(f"{name}Finial", (x, y, shaft), (x, y, height),
               [(0, 3.0), (0.15, 2.0), (0.3, 2.6), (0.5, 1.6), (0.8, 0.7), (1, 0.05)], wood, 12),
    ]


def _board(name, width, height, z0, y, wood, wood_dark, arch):
    """Head or foot board between the posts: a panel with an arched top rail and spindles."""
    parts = [
        box(f"{name}Bottom", (width, 3.0, 8.0), (0, y, z0 + 4.0), wood, bevel_cm=0.4),
        box(f"{name}Panel", (width - 2, 1.6, height * 0.35), (0, y, z0 + 8.0 + height * 0.175), wood_dark),
    ]
    # Arched top rail made of short segments.
    segs = 12
    top0 = z0 + height
    for i in range(segs):
        u0, u1 = -1 + 2 * i / segs, -1 + 2 * (i + 1) / segs
        um = (u0 + u1) / 2
        zt = top0 + arch * math.cos(um * math.pi / 2)
        parts.append(box(f"{name}Arch{i}", (width / segs + 0.4, 3.2, 6.0), (um * width / 2, y, zt - 3.0), wood, bevel_cm=0.3))
    mid_top = z0 + 8.0 + height * 0.35
    for k in range(7):
        x = -width / 2 + width * (k + 1) / 8
        zt = top0 + arch * math.cos((x / (width / 2)) * math.pi / 2) - 6.0
        parts.append(turned(f"{name}Spindle{k}", (x, y, mid_top), (x, y, zt), [(0, 0.9), (0.5, 1.3), (1, 0.9)], wood, 8))
    return parts


def _duvet(name, w, length, top_z, drape, y_head_end, mat):
    """A cover over the mattress from the foot end to y_head_end, hanging `drape` cm over the sides and foot.

    It stays inside the side rails and the foot board (the gap between them and the mattress is about 1 cm)."""
    bm = bmesh.new()
    hw = w / 2
    y_foot = -length / 2
    # Cross-section across x: down the -x side, over the top, down the +x side (rounded edges).
    xs = [(-hw - 0.4, top_z - drape), (-hw - 0.4, top_z - 4), (-hw + 1, top_z + 1.5), (-hw + 8, top_z + 3)]
    xs += [(x, top_z + 3 + 0.6 * math.sin(x / 7)) for x in (-hw * 0.6, -hw * 0.2, hw * 0.2, hw * 0.6)]
    xs += [(hw - 8, top_z + 3), (hw - 1, top_z + 1.5), (hw + 0.4, top_z - 4), (hw + 0.4, top_z - drape)]
    ys = [y_head_end] + [y_foot + (y_head_end - y_foot) * (1 - t) for t in (0.25, 0.5, 0.75)] + [y_foot + 1.5]
    grid = []
    for y in ys:
        grid.append([bm.verts.new((x * CM, y * CM, z * CM)) for x, z in xs])
    for a, b in zip(grid, grid[1:]):
        for i in range(len(xs) - 1):
            bm.faces.new((a[i], a[i + 1], b[i + 1], b[i]))
    # Foot end: the cover drops down over the end of the mattress.
    end = [bm.verts.new((x * CM, (y_foot - 0.3) * CM, min(z, top_z - 4) * CM)) for x, z in xs]
    low = [bm.verts.new((x * CM, (y_foot - 0.3) * CM, (top_z - drape) * CM)) for x, _ in xs]
    for i in range(len(xs) - 1):
        bm.faces.new((grid[-1][i], grid[-1][i + 1], end[i + 1], end[i]))
        bm.faces.new((end[i], end[i + 1], low[i + 1], low[i]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    mesh.materials.append(mat)
    for poly in mesh.polygons:
        poly.use_smooth = True
    return obj


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    linen = material("Linen", "#f2ede6", roughness=0.9)
    duvet_mat = material("DuvetLilac", "#c7b0d8", roughness=0.9)
    pillow_mat = material("Pillow", "#efe6f2", roughness=0.9)

    W, L = Bd["W"], Bd["D"]
    hw, hl = W / 2, L / 2
    top = Bd["mattress_top"]
    post_in = 3.0                                    # post centre inside the outline
    frame = []
    for name, sy, height in (("Head", 1, Bd["head_h"]), ("Foot", -1, Bd["foot_h"])):
        for sx in (-1, 1):
            frame += _post(f"{name}Post{sx}", sx * (hw - post_in), sy * (hl - post_in), height, wood)
        frame += _board(f"{name}Board", W - 2 * post_in - 4, (height - 30) * 0.75, 22.0, sy * (hl - post_in), wood, wood_dark,
                        arch=8.0 if name == "Head" else 4.0)
    # Side rails and slats under the mattress.
    rail_z = top - MATTRESS_T - 6.0
    for sx in (-1, 1):
        frame.append(box(f"Rail{sx}", (3.0, L - 2 * post_in - 3, 12.0), (sx * (hw - post_in), 0, rail_z), wood, bevel_cm=0.4))
    frame.append(box("Slats", (W - 2 * post_in - 3, L - 2 * post_in - 3, 2.0), (0, 0, top - MATTRESS_T - 1.0), wood_dark))
    frame.append(box("Mattress", (W - 2 * post_in - 4, L - 2 * post_in - 4, MATTRESS_T), (0, 0, top - MATTRESS_T / 2), linen,
                     bevel_cm=3.0))
    parts = [join(NAME, frame)]

    mw, ml = W - 2 * post_in - 4, L - 2 * post_in - 4
    parts.append(_duvet("Bed_Duvet", mw, ml, top, drape=19.0, y_head_end=ml / 2 - 48.0, mat=duvet_mat))
    pillow = box("PillowCore", (62.0, 38.0, 11.0), (0, ml / 2 - 24.0, top + 5.0), pillow_mat, bevel_cm=4.5)
    parts.append(join("Bed_Pillow", [pillow]))
    return parts
