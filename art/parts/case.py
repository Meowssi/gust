"""The case at its real size: a dual-chamber, glass-sided case, made from nothing (no brand logos).

Coordinates are the case's own, in millimetres: X runs from the rear (negative) to the front, Y from the glass
side (negative) to the far side, Z from the floor (0) up. The design file's (x, y, z) is therefore
(z - depth / 2, x - width / 2, y). Every size comes in as a number, so the same rules draw any case.

Three groups, so the app can treat them apart: "shell" (metal), "glass" and "feet".
"""
import math

import kit
from kit import annulus, box, disc, facing_viewer, span

WALL = 4.0
FOOT = 16.0


def foot(x, y):
    """One foot, its top at the floor of the case."""
    return [
        disc("foot_cap", 17, -FOOT + 3, 0, kit.anodised(), n=32, bevel=1.4, at=(x, y)),
        disc("foot_pad", 14, -FOOT, -FOOT + 3.2, kit.rubber(), n=32, bevel=0.8, at=(x, y)),
        annulus("foot_ring", 17.1, 18.2, -4.2, -2.6, kit.steel(), n=32, bevel=0.3, at=(x, y)),
    ]


def grommet(x, y, z, height, wide=22):
    """A rubber cable pass-through in the motherboard tray, seen from -Y, in a metal surround."""
    w = wide / 2
    out = [span("grommet", x - w, x + w, y - 4.5, y - 0.5, z - height / 2, z + height / 2, kit.rubber(), bevel=3.0)]
    for a, b, c, d in ((x - w - 2, x - w, z - height / 2 - 2, z + height / 2 + 2), (x + w, x + w + 2, z - height / 2 - 2, z + height / 2 + 2),
                       (x - w, x + w, z - height / 2 - 2, z - height / 2), (x - w, x + w, z + height / 2, z + height / 2 + 2)):
        out.append(span("grommet_surround", a, b, y - 3.2, y - 0.4, c, d, kit.anodised(), bevel=0.8))
    for i in range(-int(height // 12), int(height // 12) + 1):
        out.append(span("grommet_slit", x - w + 3, x + w - 3, y - 5.1, y - 4.4, z + i * 6 - 0.5, z + i * 6 + 0.5, kit.plastic(), bevel=0))
    return out


def build(width, height, depth, chamber, board_right, board_bottom, board_top, glass_panels=("left", "front", "top")):
    """board_right/bottom/top say where the motherboard ends, so the cable grommets sit beside it."""
    metal, dark, plastic, rubber, steel = kit.anodised(), kit.plastic(), kit.plastic(), kit.rubber(), kit.steel()
    x0, x1 = -depth / 2, depth / 2
    y0, y1 = -width / 2, width / 2
    tray = y1 - chamber
    shell, panes, feet = [], [], []

    # Floor: a rim and cross slats, open like the bottom intake of a real case.
    for a, b, c, d in ((x0, x1, y0, y0 + 16), (x0, x1, y1 - 16, y1), (x0, x0 + 16, y0, y1), (x1 - 16, x1, y0, y1),
                       (x0, x1, tray - 8, tray + 8)):
        shell.append(span("floor_rim", a, b, c, d, -3, 2, metal, bevel=1.2))
    x = x0 + 24
    while x < x1 - 20:
        shell.append(span("floor_slat", x, x + 4.5, y0 + 14, tray - 6, -2.2, 0.4, dark, bevel=0.7))
        x += 11
    shell.append(span("floor_chamber", x0 + 10, x1 - 10, tray + 6, y1 - 10, -2.5, 0.5, dark, bevel=0.5))
    # A thick lower lip along the visible sides gives the case its base.
    shell.append(span("base_lip_side", x0, x1, y0 - 1, y0 + 7, -3, 12, metal, bevel=2.2))
    shell.append(span("base_lip_front", x1 - 7, x1 + 1, y0 - 1, y1, -3, 12, metal, bevel=2.2))
    shell.append(span("base_light_line", x0 + 20, x1 - 20, y0 - 1.6, y0 - 0.8, 3.4, 4.6, steel, bevel=0.2))

    # Roof: a brushed frame round the top glass.
    top = height
    for a, b, c, d in ((x0, x1, y0, y0 + 14), (x0, x1, y1 - 14, y1), (x0, x0 + 18, y0, y1), (x1 - 14, x1, y0, y1),
                       (x0, x1, tray - 7, tray + 7)):
        shell.append(span("roof_rim", a, b, c, d, top - 7, top + 3, metal, bevel=2.0))
    shell.append(span("roof_chamber", x0 + 14, x1 - 12, tray + 6, y1 - 12, top - 2, top + 1.5, metal, bevel=0.8))

    # Rear: posts, a fan grille, the board's port opening and the card slots. No post at the front glass corner.
    for y in (y0 + 5, tray, y1 - 5):
        shell.append(span("rear_post", x0, x0 + WALL + 2, y - 5, y + 5, 0, height, metal, bevel=1.4))
    rear_fan = (x0 + 1.5, y0 + 90, height - 102)
    for i in range(1, 6):
        r = i * 11.5
        ring = annulus("rear_grille", r, r + 2.2, -1.2, 1.2, metal, n=40, bevel=0)
        ring.rotation_euler = (0, math.radians(90), 0)
        ring.location = rear_fan
        shell.append(ring)
    for a in range(4):
        ang = a * math.pi / 2 + math.pi / 4
        spoke = box("rear_spoke", 0, 0, 0, 2.4, 118, 3.0, metal, bevel=0)
        spoke.rotation_euler = (ang, 0, 0)
        spoke.location = rear_fan
        shell.append(spoke)
    shell.append(span("rear_upper", x0, x0 + WALL, y0 + 8, tray, height - 34, height - 6, metal))
    shell.append(span("rear_middle", x0, x0 + WALL, y0 + 8, tray, height - 182, height - 166, metal))
    shell.append(span("rear_ports", x0, x0 + WALL, y0 + 156, tray, height - 166, height - 34, dark))
    for i in range(7):
        z = height - 196 - i * 20.3
        shell.append(span("slot_cover", x0, x0 + 3, tray - 122, tray - 8, z - 8.4, z + 8.4, steel, bevel=0.8))
        shell.append(kit.facing_viewer(disc("slot_screw", 2.6, 0, 1.6, dark, n=12), (x0 + 6, tray - 128, z)))
    shell.append(span("rear_lower", x0, x0 + WALL, y0 + 8, tray, 8, height - 340, metal))

    # Motherboard tray (the wall between the chambers), with standoffs behind the board and grommets beside it.
    shell.append(span("tray", x0 + 6, x1 - 6, tray - 0.6, tray + 1.4, 2, height - 7, metal, bevel=0.5))
    gx = board_right + 20
    for z, h in (((board_bottom + board_top) / 2 + 58, 84), ((board_bottom + board_top) / 2 - 52, 84)):
        shell += grommet(gx, tray, z, h)
    shell += grommet(board_right - 70, tray, board_bottom - 34, 26, wide=52)
    for i in range(6):
        shell.append(span("tray_slot", x0 + 40 + i * 26, x0 + 54 + i * 26, tray - 1.2, tray, board_top + 11, board_top + 17, rubber, bevel=2.0))

    # Side radiator mount: two uprights in front of the tray.
    for x in (x1 - 130, x1 - 10):
        shell.append(span("mount_rail", x, x + 4, tray - 12, tray - 4, 24, height - 20, metal, bevel=1.0))

    # Far side panel and the front face of the power chamber.
    shell.append(span("far_panel", x0 + 4, x1 - 4, y1 - 2.4, y1, 2, height - 4, metal, bevel=0.6))
    shell.append(span("chamber_front", x1 - 5, x1, tray + 3, y1, 12, height - 5, metal, bevel=1.4))
    for z, r in ((height - 40, 7.0), (height - 66, 4.0), (height - 82, 4.0)):
        button = disc("button", r, 0, 2.0, steel, n=24, bevel=0.6)
        button.rotation_euler = (0, math.radians(90), 0)
        button.location = (x1 - 0.5, tray + chamber / 2, z)
        shell.append(button)

    # Glass.
    if "left" in glass_panels:
        panes.append(span("glass_left", x0 + 8, x1 - 0.5, y0, y0 + 4, 12, height - 7, kit.glass(), bevel=0.8))
        for x, z in ((x0 + 16, 24), (x0 + 16, height - 20)):
            shell.append(facing_viewer(disc("thumb_screw", 5.5, 0, 4, steel, n=20, bevel=1.0), (x, y0, z)))
    if "front" in glass_panels:
        panes.append(span("glass_front", x1 - 4, x1, y0 + 4.5, tray - 1, 12, height - 7, kit.glass(), bevel=0.8))
    if "top" in glass_panels:
        panes.append(span("glass_top", x0 + 18, x1 - 14, y0 + 14, tray - 7, height - 1, height + 3, kit.glass(), bevel=0.8))

    for x in (x0 + 40, x1 - 40):
        for y in (y0 + 36, y1 - 36):
            feet += foot(x, y)
    return shell, panes, feet
