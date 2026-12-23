"""Curtain rail and two pleated lilac curtain panels for the window.

Origin (KEEP_ORIGIN): on the floor under the centre of the window, on the window wall's interior face.
The room side is Blender -Y (the model's front).

The panels are modelled closed (they meet at the window centre). Each panel's origin is on its outer edge,
so Unity draws a curtain open by scaling it along x toward that edge: the pleats bunch up, as real
curtains do. Open, each panel keeps OPEN_SCALE of its width, just outside the window opening.
"""
import math

import bmesh
import bpy

from roomlib import CM, box, join, material, set_pivot, sphere, turned
from spec import CURTAIN as C, PALETTE, WINDOW as Wn

NAME = "Curtain"
KEEP_ORIGIN = True

RAIL_Z = C["H"]            # rail height above the floor
RAIL_Y = -12.0             # rail centre, in front of the wall
PANEL_Y = -13.0            # middle of the pleats
PLEAT = 10.0               # pleat period along x (closed)
AMPLITUDE = 3.0            # pleat depth, either side of PANEL_Y
OUTER = 80.0               # each panel spans x from -OUTER to 0 (left) or 0 to OUTER (right)
OPEN_SCALE = (OUTER - Wn["W"] / 2) / OUTER   # open, the panel ends at the window edge


def _panel(name, x_outer, x_inner, mat):
    """A pleated sheet hanging from just below the rail to 1.5 cm above the floor."""
    bm = bmesh.new()
    width = abs(x_inner - x_outer)
    cols = int(width / 2.5)
    top, bottom = RAIL_Z - 4.0, 1.5
    rows = 8
    grid = []
    for r in range(rows + 1):
        v = r / rows
        z = bottom + (top - bottom) * v
        row = []
        for c in range(cols + 1):
            u = c / cols
            x = x_outer + (x_inner - x_outer) * u
            # Pleats get a little deeper toward the hem, where the cloth hangs free.
            amp = AMPLITUDE * (1.15 - 0.3 * v)
            y = PANEL_Y + amp * math.sin(2 * math.pi * width * u / PLEAT)
            hem = 0.6 * math.sin(2 * math.pi * width * u / (PLEAT * 2.3)) * (1 - v) ** 4
            row.append(bm.verts.new((x * CM, y * CM, (z + hem) * CM)))
        grid.append(row)
    # Face normals toward the room (-Y), so the lit side is the side people see: with x increasing to the
    # right and z up, (lower-left, lower-right, upper-right, upper-left) is counter-clockwise from -Y.
    right_to_left = x_inner < x_outer
    for a, b in zip(grid, grid[1:]):
        for c in range(cols):
            quad = (a[c], a[c + 1], b[c + 1], b[c])
            bm.faces.new(tuple(reversed(quad)) if right_to_left else quad)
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
    cloth = material("CurtainCloth", PALETTE["fabric_lilac"], roughness=0.95)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)

    rail_half = OUTER + 12.0
    rail = [
        turned("Rod", (-rail_half, RAIL_Y, RAIL_Z), (rail_half, RAIL_Y, RAIL_Z), [(0, 1.2), (1, 1.2)], brass, 10),
        sphere("FinialL", (-rail_half - 2.5, RAIL_Y, RAIL_Z), 2.6, brass, segments=10, rings=6),
        sphere("FinialR", (rail_half + 2.5, RAIL_Y, RAIL_Z), 2.6, brass, segments=10, rings=6),
    ]
    for side in (-1, 1):
        x = side * (OUTER + 4.0)
        rail.append(box(f"Bracket{side}", (1.5, abs(RAIL_Y) + 1.5, 2.0), (x, RAIL_Y / 2, RAIL_Z), brass))
    # Rings along the rod, spaced like the pleats of the closed panels.
    n = int(OUTER / PLEAT)
    for side in (-1, 1):
        for k in range(n + 1):
            x = side * k * PLEAT
            rail.append(turned(f"Ring{side}{k}", (x - 0.4, RAIL_Y, RAIL_Z), (x + 0.4, RAIL_Y, RAIL_Z),
                               [(0, 1.9), (1, 1.9)], brass, 8))
    parts = [join("Curtain_Rail", rail)]

    left = _panel("Curtain_Left", -OUTER, 0.0, cloth)
    right = _panel("Curtain_Right", OUTER, 0.0, cloth)
    parts.append(set_pivot(left, (-OUTER, PANEL_Y, 0)))
    parts.append(set_pivot(right, (OUTER, PANEL_Y, 0)))
    return parts
