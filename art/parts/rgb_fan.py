"""Gust's own RGB-ring fan (120 x 120 x 25 mm), made from nothing: no downloaded mesh, texture or logo.

Run headless:
    blender --background --factory-startup --python art/parts/rgb_fan.py -- <output folder>

Writes fan-120-rgb.glb and two pictures of it. Materials whose names start with "rgb_" are the ones the
app recolours live from the fan's lighting. The object "rotor" is the part that spins, about its own axis.
Modelled with the axis on +Z (front), in millimetres, then scaled to metres.
"""
import math
import sys
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parent))

import kit  # noqa: E402
from kit import annulus, box, disc, join, loft, make, rounded_square, circle, tube  # noqa: E402

SIZE, DEPTH, CORNER = 120.0, 25.0, 9.0
OPENING = 56.9          # radius of the round hole through the frame
WAIST = 1.4             # how far the frame's sides step in, between the plates
TIP, HUB = 51.6, 20.0   # blade tip and hub radius
SEGMENTS = 64           # round the fan; with the bevels, this sets the triangle count
BLADES = 9


def build(lead=True):
    """The fan around its own centre, axis on +Z (front): (still parts, spinning parts)."""
    plastic, rubber, metal, frost = kit.plastic(), kit.rubber(), kit.steel(), kit.frost()
    rgb = {zone: kit.zone(zone) for zone in ("rgb_ring_front", "rgb_ring_back", "rgb_hub", "rgb_side")}

    static, spinning = [], []
    h = DEPTH / 2

    # Frame: front and back plates joined by the outer wall and the round opening.
    half = SIZE / 2
    static.append(loft("frame_shell", [
        rounded_square(half, CORNER, -h), rounded_square(half, CORNER, -h + 4.2),
        rounded_square(half - WAIST, CORNER, -h + 5.6), rounded_square(half - WAIST, CORNER, h - 5.6),
        rounded_square(half, CORNER, h - 4.2), rounded_square(half, CORNER, h),
        circle(OPENING + 0.9, h), circle(OPENING, h - 1.0), circle(OPENING, -h + 1.0), circle(OPENING + 0.9, -h),
    ], plastic, bevel=0.55))

    # Light rings: one at the front of the opening, one at the back.
    static.append(annulus("ring_front", 52.3, 56.7, h - 3.4, h + 0.35, rgb["rgb_ring_front"], bevel=1.1))
    static.append(annulus("ring_back", 52.7, 56.7, -h - 0.35, -h + 3.0, rgb["rgb_ring_back"], bevel=1.0))
    static.append(annulus("ring_seat", 56.4, OPENING + 0.05, h - 6.0, h - 3.4, rubber, bevel=0))

    # Side light strips in the waist of the frame, and corner pads with screw holes.
    for a in range(4):
        ang = a * math.pi / 2
        x, y = (half - 1.0) * math.cos(ang), (half - 1.0) * math.sin(ang)
        long_x = abs(math.sin(ang)) > 0.5
        static.append(box(f"side_light_{a}", x, y, 0, 62 if long_x else 1.4, 1.4 if long_x else 62, 5.0, rgb["rgb_side"], bevel=0.6))
        static.append(box(f"side_trim_{a}", x * 0.994, y * 0.994, 0, 74 if long_x else 0.8, 0.8 if long_x else 74, 8.4, metal, bevel=0.4))
    for sx in (-1, 1):
        for sy in (-1, 1):
            at = (sx * 52.5, sy * 52.5)
            for z0, z1 in ((h - 0.2, h + 1.1), (-h - 1.1, -h + 0.2)):
                static.append(annulus("pad", 2.6, 6.2, z0, z1, rubber, n=24, bevel=0.45, at=at))
                static.append(disc("hole", 2.6, z0 + 0.15, z0 + 0.35, rubber, n=16, bevel=0, at=at))

    # Motor and its four swept struts at the back.
    static.append(disc("motor", HUB - 0.6, -h + 0.4, -h + 6.4, plastic, bevel=1.2))
    for a in range(4):
        base = a * math.pi / 2 + math.radians(28)
        loops = []
        for k in range(8):
            u = k / 7
            r = HUB - 2 + (OPENING + 0.3 - (HUB - 2)) * u
            ang = base + math.radians(26) * math.sin(u * math.pi * 0.5)
            c, s = math.cos(ang), math.sin(ang)
            tx, ty = -s, c
            w, t = 2.1, 1.5
            z = -h + 2.4
            loops.append([(r * c + tx * w * i, r * s + ty * w * i, z + t * j) for i, j in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
        static.append(loft(f"strut_{a}", loops, plastic, close=False, bevel=0.5))

    # Rotor: hub, hub light, brushed cap and nine swept blades.
    spinning.append(disc("hub", HUB, -h + 7.0, h - 5.2, plastic, bevel=1.4))
    spinning.append(annulus("hub_light", 13.6, 18.3, h - 5.6, h - 3.6, rgb["rgb_hub"], bevel=0.8))
    spinning.append(disc("hub_cap", 13.4, h - 5.4, h - 3.9, metal, bevel=0.5, dome=1.3))
    spinning.append(annulus("hub_groove", 8.2, 8.7, h - 3.3, h - 2.75, rubber, n=40, bevel=0.1))

    nu, nv = 11, 7
    for b in range(BLADES):
        a0 = 2 * math.pi * b / BLADES
        verts = []
        for i in range(nu + 1):
            u = i / nu
            r = HUB - 0.8 + (TIP - (HUB - 0.8)) * u
            sweep = math.radians(34) * u ** 1.5
            chord = math.radians(36 - 5 * u) * (1 - 0.28 * max(0, u - 0.86) / 0.14)
            rise = 12.5 - 4.0 * u
            for j in range(nv + 1):
                v = j / nv - 0.5
                ang = a0 + sweep + chord * v
                camber = 2.4 * (1 - 4 * v * v)
                verts.append((r * math.cos(ang), r * math.sin(ang), -0.6 + v * rise + camber))
        faces = []
        for i in range(nu):
            for j in range(nv):
                p = i * (nv + 1) + j
                faces.append((p, p + 1, p + nv + 2, p + nv + 1))
        spinning.append(make(f"blade_{b}", verts, faces, frost, solidify=1.15))

    # A short sleeved lead leaving one corner.
    if lead:
        static.append(tube("lead", [(-48, -59, -4), (-52, -70, -7), (-30, -74, -12), (4, -70, -15)], 2.0, rubber, resolution=8))

    return static, spinning


def finished(lead=True, suffix=""):
    """The fan as two objects, "frame" and "rotor", standing and facing -Y (the viewer), still in millimetres."""
    static, spinning = build(lead)
    parts = [join(static, "frame" + suffix), join(spinning, "rotor" + suffix)]
    for o in parts:
        o.rotation_euler = (math.radians(90), 0, 0)
        o.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
    return parts


def main():
    out = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
    out.mkdir(parents=True, exist_ok=True)
    kit.clear()
    parts = finished()
    for o in parts:
        o.scale = (0.001, 0.001, 0.001)
        o.select_set(True)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    kit.export(parts, out / "fan-120-rgb.glb")

    camera = kit.stage()
    kit.area("key", (-0.28, -0.36, 0.34), 3.2, 0.22)
    kit.area("fill", (0.42, -0.2, 0.08), 0.9, 0.3, (0.75, 0.83, 1.0))
    kit.area("rim", (0.16, 0.34, 0.24), 3.0, 0.14, (0.8, 0.88, 1.0))
    kit.area("top", (0.0, -0.05, 0.46), 1.0, 0.4)
    kit.light({"all": (0.05, 0.55, 1.0)})
    kit.shoot(camera, (-0.20, -0.43, 0.115), out / "fan-front.png")
    kit.light({"all": (1.0, 0.06, 0.35), "rgb_hub": (0.35, 0.1, 1.0), "rgb_side": (0.35, 0.1, 1.0)})
    kit.shoot(camera, (0.36, -0.30, 0.13), out / "fan-side.png")


if __name__ == "__main__":
    main()
