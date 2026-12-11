"""Shared helpers for the room model generators (run inside Blender).

Conventions (see README.md):
- Sizes in the spec are centimetres; Blender scene units are metres.
- The front of every model faces Blender -Y. Unity's glTF import then shows it facing -Z.
- The origin is the bottom centre of the footprint (wall-mounted items: bottom centre of the wall side).
"""
import math

import bmesh
import bpy
from mathutils import Matrix, Vector

CM = 0.01


def reset_scene():
    # Reloading factory settings from inside a running script crashes Blender 5.2, so clear data instead.
    for collection in (bpy.data.objects, bpy.data.meshes, bpy.data.materials, bpy.data.cameras,
                       bpy.data.lights, bpy.data.worlds):
        for block in list(collection):
            collection.remove(block)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0


def material(name, rgb_hex, roughness=0.5, metallic=0.0, alpha=1.0):
    """Blender's default (no backface culling) exports as glTF doubleSided, which thin cloth relies on."""
    mat = bpy.data.materials.get(name)
    if mat is not None:
        return mat
    mat = bpy.data.materials.new(name)
    rgb = tuple(int(rgb_hex[i:i + 2], 16) / 255.0 for i in (1, 3, 5))
    linear = tuple(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb)
    mat.diffuse_color = (*linear, 1.0)
    bsdf = mat.node_tree.nodes.get("Principled BSDF") if mat.node_tree else None
    if bsdf is not None:
        bsdf.inputs["Base Color"].default_value = (*linear, 1.0)
        bsdf.inputs["Roughness"].default_value = roughness
        bsdf.inputs["Metallic"].default_value = metallic
        if alpha < 1.0:
            bsdf.inputs["Alpha"].default_value = alpha
    if alpha < 1.0:
        mat.diffuse_color = (*linear, alpha)
        mat.surface_render_method = "BLENDED"   # exported as glTF alphaMode BLEND
    return mat


def _object_from_bmesh(name, bm, mat):
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    if mat is not None:
        mesh.materials.append(mat)
    for poly in mesh.polygons:
        poly.use_smooth = False
    return obj


def box(name, size_cm, center_cm, mat=None, bevel_cm=0.0):
    """Axis-aligned box. size/center in cm (x, y, z)."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    sx, sy, sz = (s * CM for s in size_cm)
    bmesh.ops.scale(bm, vec=(sx, sy, sz), verts=bm.verts)
    bmesh.ops.translate(bm, vec=Vector(center_cm) * CM, verts=bm.verts)
    obj = _object_from_bmesh(name, bm, mat)
    if bevel_cm > 0:
        add_bevel(obj, bevel_cm)
    return obj


def add_bevel(obj, width_cm, segments=2):
    mod = obj.modifiers.new("Bevel", "BEVEL")
    mod.width = width_cm * CM
    mod.segments = segments
    mod.limit_method = "ANGLE"
    return mod


def turned(name, p0_cm, p1_cm, profile, mat=None, segments=12):
    """Lathe-like turned part between two points.

    profile: list of (t, radius_cm) with t from 0 (p0) to 1 (p1), t ascending.
    """
    p0 = Vector(p0_cm) * CM
    p1 = Vector(p1_cm) * CM
    axis = p1 - p0
    length = axis.length
    bm = bmesh.new()
    rings = []
    for t, r in profile:
        ring = []
        for i in range(segments):
            a = 2 * math.pi * i / segments
            ring.append(bm.verts.new((math.cos(a) * r * CM, math.sin(a) * r * CM, t * length)))
        rings.append(ring)
    for lower, upper in zip(rings, rings[1:]):
        for i in range(segments):
            j = (i + 1) % segments
            bm.faces.new((lower[i], lower[j], upper[j], upper[i]))
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    rot = Vector((0, 0, 1)).rotation_difference(axis.normalized()).to_matrix().to_4x4()
    bmesh.ops.transform(bm, matrix=Matrix.Translation(p0) @ rot, verts=bm.verts)
    obj = _object_from_bmesh(name, bm, mat)
    for poly in obj.data.polygons:
        poly.use_smooth = True
    return obj


def curved_slab(name, width_cm, thickness_cm, height_cm, center_cm, sag_cm, mat=None, segments=12, bevel_cm=0.0):
    """A slab along X whose ends bend toward -Y by sag_cm (a chair top rail, for example)."""
    cx, cy, cz = center_cm
    bm = bmesh.new()
    cols = []
    for i in range(segments + 1):
        u = -1.0 + 2.0 * i / segments
        x = cx + u * width_cm / 2
        y = cy - sag_cm * u * u
        col = [bm.verts.new(((x) * CM, (y + dy) * CM, (cz + dz) * CM))
               for dy, dz in ((-thickness_cm / 2, -height_cm / 2), (thickness_cm / 2, -height_cm / 2),
                              (thickness_cm / 2, height_cm / 2), (-thickness_cm / 2, height_cm / 2))]
        cols.append(col)
    for a, b in zip(cols, cols[1:]):
        for k in range(4):
            m = (k + 1) % 4
            bm.faces.new((a[k], a[m], b[m], b[k]))
    bm.faces.new(list(reversed(cols[0])))
    bm.faces.new(cols[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    obj = _object_from_bmesh(name, bm, mat)
    if bevel_cm > 0:
        add_bevel(obj, bevel_cm)
    return obj


def join(name, objects):
    """Apply modifiers and join objects into one mesh object named `name`."""
    depsgraph = bpy.context.evaluated_depsgraph_get()
    bm = bmesh.new()
    mats = []
    for obj in objects:
        evaluated = obj.evaluated_get(depsgraph)
        mesh = evaluated.to_mesh()
        mesh.transform(obj.matrix_world)
        offset = len(mats)
        # Use the original materials: the evaluated mesh points at temporary copies that are freed later.
        for m in obj.data.materials:
            mats.append(m)
        tmp = bmesh.new()
        tmp.from_mesh(mesh)
        for f in tmp.faces:
            f.material_index += offset
        tmp_mesh = bpy.data.meshes.new("tmp")
        tmp.to_mesh(tmp_mesh)
        tmp.free()
        bm.from_mesh(tmp_mesh)
        bpy.data.meshes.remove(tmp_mesh)
        evaluated.to_mesh_clear()
    for obj in objects:
        bpy.data.objects.remove(obj, do_unlink=True)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    unique = []
    remap = []
    for m in mats:
        if m not in unique:
            unique.append(m)
        remap.append(unique.index(m))
    for m in unique:
        mesh.materials.append(m)
    for poly in mesh.polygons:
        poly.material_index = remap[poly.material_index] if remap else 0
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def set_pivot(obj, pivot_cm):
    """Put the object's origin at pivot_cm (a hinge line, for example) without moving its geometry.

    Moving parts keep this origin in the GLB, so Unity rotates or scales them around it.
    """
    p = Vector(pivot_cm) * CM
    obj.data.transform(Matrix.Translation(-p))
    obj.location = p
    obj["pivot"] = True
    bpy.context.view_layer.update()
    return obj


def origin_to_bottom_center(objects):
    """Move the given objects together so the bottom centre of their bounds sits at the origin."""
    bpy.context.view_layer.update()
    pts = [o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    shift = Vector(((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, lo.z))
    for o in objects:
        if o.get("pivot"):
            o.location -= shift          # keep the pivot where it is on the part
        else:
            o.data.transform(Matrix.Translation(-shift))
    bpy.context.view_layer.update()
    return hi - lo


def report(objects):
    pts = [o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    size = Vector((max(p.x for p in pts) - min(p.x for p in pts),
                   max(p.y for p in pts) - min(p.y for p in pts),
                   max(p.z for p in pts) - min(p.z for p in pts)))
    tris = sum(sum(len(p.vertices) - 2 for p in o.data.polygons) for o in objects)
    pivots = {o.name: [round(v / CM, 1) for v in o.location] for o in objects if o.get("pivot")}
    if pivots:
        return {"size_cm": [round(v / CM, 1) for v in size], "triangles": tris, "pivots_cm": pivots}
    return {"size_cm": [round(v / CM, 1) for v in size], "triangles": tris}


def export_glb(path, objects):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objects:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.export_scene.gltf(
        filepath=str(path),
        export_format="GLB",
        use_selection=True,
        export_yup=True,
        export_apply=True,
        export_materials="EXPORT",
        export_extras=True,
    )


def save_blend(path):
    bpy.ops.wm.save_as_mainfile(filepath=str(path), compress=True)


def swept(name, path_cm, radii_cm, mat=None, segments=10):
    """A tube along a polyline (path points in cm) with a radius per point; capped at both ends."""
    pts = [Vector(p) * CM for p in path_cm]
    bm = bmesh.new()
    rings = []
    prev_side = None
    for i, p in enumerate(pts):
        if i == 0:
            tangent = (pts[1] - pts[0]).normalized()
        elif i == len(pts) - 1:
            tangent = (pts[-1] - pts[-2]).normalized()
        else:
            tangent = (pts[i + 1] - pts[i - 1]).normalized()
        ref = Vector((1, 0, 0)) if abs(tangent.x) < 0.9 else Vector((0, 1, 0))
        side = (ref - tangent * ref.dot(tangent)).normalized() if prev_side is None else \
            (prev_side - tangent * prev_side.dot(tangent)).normalized()
        prev_side = side
        up = tangent.cross(side)
        r = radii_cm[i] * CM
        rings.append([bm.verts.new(p + (side * math.cos(2 * math.pi * k / segments) +
                                        up * math.sin(2 * math.pi * k / segments)) * r)
                      for k in range(segments)])
    for lower, upper in zip(rings, rings[1:]):
        for k in range(segments):
            m = (k + 1) % segments
            bm.faces.new((lower[k], lower[m], upper[m], upper[k]))
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    obj = _object_from_bmesh(name, bm, mat)
    for poly in obj.data.polygons:
        poly.use_smooth = True
    return obj


def sphere(name, center_cm, radius_cm, mat=None, squash=1.0, segments=12, rings=8):
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=segments, v_segments=rings, radius=radius_cm * CM)
    bmesh.ops.scale(bm, vec=(1, 1, squash), verts=bm.verts)
    bmesh.ops.translate(bm, vec=Vector(center_cm) * CM, verts=bm.verts)
    obj = _object_from_bmesh(name, bm, mat)
    for poly in obj.data.polygons:
        poly.use_smooth = True
    return obj


def extruded_profile(name, profile_yz_cm, x0_cm, x1_cm, mat=None):
    """Extrude a closed (y, z) polygon along X from x0 to x1 (a side panel with a shaped edge)."""
    bm = bmesh.new()
    a = [bm.verts.new((x0_cm * CM, y * CM, z * CM)) for y, z in profile_yz_cm]
    b = [bm.verts.new((x1_cm * CM, y * CM, z * CM)) for y, z in profile_yz_cm]
    n = len(a)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((a[i], a[j], b[j], b[i]))
    bm.faces.new(list(reversed(a)))
    bm.faces.new(b)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return _object_from_bmesh(name, bm, mat)


def beaded_rod(name, p0_cm, p1_cm, radius_cm, beads, mat=None):
    """A rod with regular beads, standing in for rope (gadroon) moulding."""
    profile = []
    for i in range(beads * 2 + 1):
        profile.append((i / (beads * 2), radius_cm * (0.8 if i % 2 == 0 else 1.0)))
    return turned(name, p0_cm, p1_cm, profile, mat, segments=6)


def drawer(name, width_cm, height_cm, depth_cm, front_center_cm, front_mat, box_mat, knob_mat=None,
           front_t_cm=1.8, bevel_cm=0.3):
    """A drawer that slides along -Y: a front whose face is at front_center y, and an open box behind it.

    width/height are the front's size; the box is 1.2 cm narrower and 3 cm lower, depth_cm deep (behind the
    front). Returns the parts (not joined) so the caller can add a pull and join them.
    """
    x, y, z = front_center_cm
    box_w, box_h = width_cm - 1.2, height_cm - 3.0
    by0 = y + front_t_cm                   # box starts behind the front
    bz = z - height_cm / 2 + 1.2 + box_h / 2
    parts = [
        box(f"{name}Front", (width_cm, front_t_cm, height_cm), (x, y + front_t_cm / 2, z), front_mat, bevel_cm=bevel_cm),
        box(f"{name}SideL", (1.0, depth_cm, box_h), (x - box_w / 2 + 0.5, by0 + depth_cm / 2, bz), box_mat),
        box(f"{name}SideR", (1.0, depth_cm, box_h), (x + box_w / 2 - 0.5, by0 + depth_cm / 2, bz), box_mat),
        box(f"{name}Back", (box_w - 2.0, 1.0, box_h), (x, by0 + depth_cm - 0.5, bz), box_mat),
        box(f"{name}Bottom", (box_w - 2.0, depth_cm - 1.0, 0.8), (x, by0 + (depth_cm - 1.0) / 2, bz - box_h / 2 + 0.4), box_mat),
    ]
    if knob_mat is not None:
        parts.append(turned(f"{name}Knob", (x, y, z), (x, y - 2.2, z), [(0, 0.5), (0.45, 0.5), (0.65, 1.3), (1, 1.1)],
                            knob_mat, 10))
    return parts


def carcass_with_openings(prefix, width_cm, depth_cm, z0_cm, z1_cm, rows_cm, mat, side_t=2.0, rail_t=2.0, back_t=1.0):
    """Cabinet body between z0 and z1 whose front is open where drawers or doors go.

    rows_cm: list of (z_bottom, z_top) openings, bottom to top. Sides, back, a bottom board and the front
    rails between the openings; the openings are clear so drawers slide out and doors show the inside.
    """
    hw, hd = width_cm / 2, depth_cm / 2
    zc, h = (z0_cm + z1_cm) / 2, z1_cm - z0_cm
    parts = [
        box(f"{prefix}SideL", (side_t, depth_cm, h), (-hw + side_t / 2, 0, zc), mat),
        box(f"{prefix}SideR", (side_t, depth_cm, h), (hw - side_t / 2, 0, zc), mat),
        box(f"{prefix}Back", (width_cm - 2 * side_t, back_t, h), (0, hd - back_t / 2, zc), mat),
        box(f"{prefix}Floor", (width_cm - 2 * side_t, depth_cm - back_t, rail_t), (0, -back_t / 2, z0_cm + rail_t / 2), mat),
    ]
    inner = width_cm - 2 * side_t
    # Rails fill the front between consecutive openings (and under the top).
    tops = [z0_cm + rail_t] + [r[1] for r in rows_cm]
    bottoms = [r[0] for r in rows_cm] + [z1_cm]
    for k, (lo, hi) in enumerate(zip(tops, bottoms)):
        if hi - lo > 0.05:
            parts.append(box(f"{prefix}Rail{k}", (inner, 3.0, hi - lo), (0, -hd + 1.5, (lo + hi) / 2), mat))
            # Runner board behind each rail, so the drawer above has something to sit on.
            parts.append(box(f"{prefix}Runner{k}", (inner, depth_cm - back_t - 3.0, 1.0), (0, -hd + 3.0 + (depth_cm - back_t - 3.0) / 2, hi - 0.5), mat))
    return parts


def extruded_xz(name, profile_xz_cm, y0_cm, y1_cm, mat=None):
    """Extrude a closed (x, z) polygon along Y from y0 to y1 (an arched crest seen from the front, for example)."""
    bm = bmesh.new()
    a = [bm.verts.new((x * CM, y0_cm * CM, z * CM)) for x, z in profile_xz_cm]
    b = [bm.verts.new((x * CM, y1_cm * CM, z * CM)) for x, z in profile_xz_cm]
    n = len(a)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((a[i], a[j], b[j], b[i]))
    bm.faces.new(list(reversed(a)))
    bm.faces.new(b)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return _object_from_bmesh(name, bm, mat)
