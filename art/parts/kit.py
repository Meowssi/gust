"""Shared helpers for Gust's own part models: one art style, no downloaded mesh, texture or logo.

Parts are modelled in millimetres. Materials whose names start with "rgb_" are the ones the app recolours
live from Gust's lighting.
"""
import math
from pathlib import Path

import bmesh
import bpy
from mathutils import Matrix, Vector

SEGMENTS = 64
MM = Matrix.Scale(0.001, 4)


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def material(name, colour, rough=0.5, metal=0.0, **extra):
    """A material by name; asking again gives the same one, so parts share their look."""
    if name in bpy.data.materials:
        return bpy.data.materials[name]
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = (*colour, 1)
    b.inputs["Roughness"].default_value = rough
    b.inputs["Metallic"].default_value = metal
    for key, value in extra.items():
        b.inputs[key.replace("_", " ")].default_value = value
    return m


def plastic():
    return material("matte_plastic", (0.012, 0.013, 0.016), rough=0.46)


def rubber():
    return material("rubber", (0.004, 0.004, 0.005), rough=0.85)


def steel():
    return material("brushed_metal", (0.62, 0.65, 0.70), rough=0.3, metal=1.0, Anisotropic=0.85)


def anodised():
    return material("anodised_aluminium", (0.045, 0.05, 0.06), rough=0.34, metal=1.0, Anisotropic=0.7)


def frost():
    return material("frosted_blade", (0.78, 0.82, 0.88), rough=0.38, Transmission_Weight=0.82, IOR=1.46)


def glass():
    return material("tempered_glass", (0.75, 0.84, 0.9), rough=0.03, Transmission_Weight=1.0, IOR=1.05)


def pcb():
    return material("circuit_board", (0.006, 0.008, 0.011), rough=0.55)


def zone(name):
    return material(name, (0.5, 0.5, 0.5), rough=0.35, Emission_Strength=1.0)


def light(colours):
    """Colours every rgb_ material: by its own name when given, else colours["all"]."""
    for m in bpy.data.materials:
        if not m.name.startswith("rgb_"):
            continue
        b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
        c = colours.get(m.name, colours["all"])
        b.inputs["Base Color"].default_value = (*[v * 0.35 for v in c], 1)
        b.inputs["Emission Color"].default_value = (*c, 1)
        b.inputs["Emission Strength"].default_value = colours.get("strength", 2.2)


def make(name, verts, faces, mat, smooth=True, bevel=0.0, solidify=0.0):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], faces)
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()
    mesh.materials.append(mat)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    if solidify:
        s = obj.modifiers.new("solidify", "SOLIDIFY")
        s.thickness, s.offset = solidify, 0
    if bevel:
        b = obj.modifiers.new("bevel", "BEVEL")
        b.width, b.segments, b.limit_method, b.angle_limit = bevel, 1, "ANGLE", math.radians(35)
    if smooth:
        for p in mesh.polygons:
            p.use_smooth = True
        mesh.set_sharp_from_angle(angle=math.radians(38))
    return obj


def loft(name, loops, mat, close=True, **kw):
    """Joins equally long closed loops of points into a skin; with close, the last loop joins the first."""
    n = len(loops[0])
    verts = [v for loop in loops for v in loop]
    faces = []
    for k in range(len(loops) if close else len(loops) - 1):
        a, b = k * n, ((k + 1) % len(loops)) * n
        for i in range(n):
            j = (i + 1) % n
            faces.append((a + i, a + j, b + j, b + i))
    return make(name, verts, faces, mat, **kw)


def circle(r, z, n=SEGMENTS):
    return [(r * math.cos(2 * math.pi * i / n), r * math.sin(2 * math.pi * i / n), z) for i in range(n)]


def rounded_square(half, corner, z, n=SEGMENTS):
    """Where a ray at each angle leaves a square with rounded corners."""
    out = []
    for i in range(n):
        a = 2 * math.pi * i / n
        c, s = math.cos(a), math.sin(a)
        lo, hi = 0.0, half * 1.5
        for _ in range(40):
            mid = (lo + hi) / 2
            x, y = abs(mid * c), abs(mid * s)
            dx, dy = max(x - (half - corner), 0), max(y - (half - corner), 0)
            inside = x <= half and y <= half and math.hypot(dx, dy) <= corner
            lo, hi = (mid, hi) if inside else (lo, mid)
        out.append((lo * c, lo * s, z))
    return out


def annulus(name, inner, outer, z0, z1, mat, n=SEGMENTS, bevel=0.35, at=(0, 0)):
    loops = [circle(outer, z0, n), circle(outer, z1, n), circle(inner, z1, n), circle(inner, z0, n)]
    loops = [[(x + at[0], y + at[1], z) for x, y, z in loop] for loop in loops]
    return loft(name, loops, mat, bevel=bevel)


def disc(name, r, z0, z1, mat, n=40, bevel=0.5, dome=0.0, at=(0, 0)):
    loops = [circle(r, z0, n), circle(r, z1, n)]
    if dome:
        loops += [circle(r * f, z1 + dome * (1 - f * f), n) for f in (0.85, 0.6, 0.3)]
    loops.append(circle(0.01, z1 + dome, n))
    loops.insert(0, circle(0.01, z0, n))
    loops = [[(x + at[0], y + at[1], z) for x, y, z in loop] for loop in loops]
    return loft(name, loops, mat, close=False, bevel=bevel)


def box(name, cx, cy, cz, sx, sy, sz, mat, bevel=0.4):
    v = [(cx + dx * sx / 2, cy + dy * sy / 2, cz + dz * sz / 2) for dz in (-1, 1) for dy in (-1, 1) for dx in (-1, 1)]
    f = [(0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5)]
    return make(name, v, f, mat, bevel=bevel)


def span(name, x0, x1, y0, y1, z0, z1, mat, bevel=0.4):
    """A box given by its faces."""
    return box(name, (x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2, x1 - x0, y1 - y0, z1 - z0, mat, bevel=bevel)


def tube(name, points, radius, mat, resolution=10, sides=1):
    """A smooth sleeve through the points."""
    curve = bpy.data.curves.new(name, "CURVE")
    curve.dimensions, curve.bevel_depth, curve.bevel_resolution, curve.resolution_u = "3D", radius, sides, resolution
    spline = curve.splines.new("BEZIER")
    spline.bezier_points.add(len(points) - 1)
    for p, co in zip(spline.bezier_points, points):
        p.co = co
        p.handle_left_type = p.handle_right_type = "AUTO"
    obj = bpy.data.objects.new(name, curve)
    bpy.context.collection.objects.link(obj)
    curve.materials.append(mat)
    return obj


def facing_viewer(obj, at=(0, 0, 0)):
    """Turns something built along +Z so that it faces -Y, then moves it."""
    obj.rotation_euler = (math.radians(90), 0, 0)
    obj.location = at
    return obj


def join(objects, name):
    """Applies modifiers and transforms and joins into one object, so the app draws few meshes."""
    for o in bpy.context.selected_objects:
        o.select_set(False)
    for o in objects:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.object.convert(target="MESH")
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    bpy.ops.object.join()
    o = bpy.context.view_layer.objects.active
    o.name = o.data.name = name
    return o


def place(obj, at=(0, 0, 0), rotation=Matrix.Identity(4)):
    """Puts a part (modelled in mm around its own origin) into a scene measured in metres."""
    obj.matrix_world = MM @ Matrix.Translation(at) @ rotation
    return obj


def copy_of(obj, name):
    twin = obj.copy()
    twin.name = name
    bpy.context.collection.objects.link(twin)
    return twin


def triangles(objects):
    total = 0
    for o in objects:
        o.data.calc_loop_triangles()
        total += len(o.data.loop_triangles)
    return total


def export(objects, path: Path):
    """Draco-compressed GLB of exactly these objects, in metres."""
    for o in bpy.context.scene.objects:
        o.select_set(o in objects)
    bpy.ops.export_scene.gltf(filepath=str(path), export_format="GLB", use_selection=True,
                              export_draco_mesh_compression_enable=True, export_draco_mesh_compression_level=6)
    print(f"GUST part={path.stem} triangles={triangles(objects)} glb_bytes={path.stat().st_size}")


def area(name, at, energy, size, colour=(1, 1, 1), towards=(0, 0, 0)):
    data = bpy.data.lights.new(name, "AREA")
    data.energy, data.size, data.color = energy, size, colour
    o = bpy.data.objects.new(name, data)
    o.location = at
    o.rotation_euler = (Vector(towards) - Vector(at)).to_track_quat("-Z", "Y").to_euler()
    bpy.context.collection.objects.link(o)
    return o


def stage(floor=-0.0745, lens=85, samples=160, size=(1400, 1050)):
    """Dark studio, camera and renderer. The lights are the caller's."""
    scene = bpy.context.scene
    world = bpy.data.worlds.new("w")
    scene.world = world
    world.use_nodes = True
    bg = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
    bg.inputs["Color"].default_value = (0.0065, 0.0105, 0.021, 1)

    floor_mat = material("floor", (0.012, 0.016, 0.026), rough=0.28)
    make("floor", [(-9, -9, floor), (9, -9, floor), (9, 9, floor), (-9, 9, floor)], [(0, 1, 2, 3)], floor_mat, smooth=False)

    cam = bpy.data.cameras.new("cam")
    cam.lens = lens
    camera = bpy.data.objects.new("cam", cam)
    scene.collection.objects.link(camera)
    scene.camera = camera

    scene.render.engine = "CYCLES"
    scene.cycles.samples = samples
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y = size
    scene.view_settings.view_transform = "Standard"
    return camera


def shoot(camera, at, path: Path, towards=(0, 0, -0.004)):
    camera.location = at
    camera.rotation_euler = (Vector(towards) - Vector(at)).to_track_quat("-Z", "Y").to_euler()
    bpy.context.scene.render.filepath = str(path)
    bpy.ops.render.render(write_still=True)
