"""What goes inside the case: motherboard, memory, pump block, radiator and graphics card. All our own shapes.

Millimetres. Each part is built around its own origin, stated on its builder, so the app can put it anywhere.
"""
import math

import kit
from kit import annulus, box, disc, facing_viewer, make, span

BOARD_SIZES = {"eatx": (330, 305), "atx": (244, 305), "matx": (244, 244), "itx": (170, 170)}


def _face(name, u, v, w, h, depth, mat, width, height, bevel=0.6, lift=0.0):
    """A block on the board's face: u from the left edge, v from the top, standing "depth" proud of the board."""
    return span(name, u - width / 2, u + w - width / 2, -depth - lift, -lift, height / 2 - v - h, height / 2 - v, mat, bevel=bevel)


def board(size="atx"):
    """Origin: the middle of the board's face. X is its width, Z its height; parts stand out towards -Y."""
    width, height = BOARD_SIZES[size]
    pcb, metal, plastic, steel, rubber = kit.pcb(), kit.anodised(), kit.plastic(), kit.steel(), kit.rubber()
    gold = kit.material("contact_gold", (0.75, 0.55, 0.2), rough=0.35, metal=1.0)
    small = height < 250

    def at(name, u, v, w, h, depth, mat, **kw):
        return _face(name, u, v, w, h, depth, mat, width, height, **kw)

    out = [span("pcb", -width / 2, width / 2, 0, 1.6, -height / 2, height / 2, pcb, bevel=0.3)]

    # Port cover and the two heatsinks round the processor, with fins.
    out.append(at("io_cover", 4, 6, 34, min(150, height - 20), 38, metal, bevel=4.0))
    out.append(at("io_cover_trim", 36, 14, 2.5, min(132, height - 36), 38.8, steel, bevel=0.8))
    out.append(at("io_light", 12, 30, 3, 84 if not small else 60, 39, kit.zone("rgb_board"), bevel=0.8))
    for i in range(9):
        out.append(at("vrm_side_fin", 41, 30 + i * 9.4, 20, 5.2, 27, metal, bevel=1.0))
    for i in range(8):
        out.append(at("vrm_top_fin", 66 + i * 9.4, 6, 5.2, 20, 24, metal, bevel=1.0))

    # Processor socket (hidden under the cooler).
    cpu_u, cpu_v = width * 0.40, min(88, height * 0.34)
    out.append(at("socket_frame", cpu_u - 28, cpu_v - 28, 56, 56, 3.2, steel, bevel=1.0))
    out.append(at("socket", cpu_u - 20, cpu_v - 20, 40, 40, 4.4, rubber, bevel=0.5))

    # Memory slots.
    slots = ram_slots(size)
    for u in slots:
        out.append(at("ram_slot", u - 3.2, 18, 6.4, min(142, height - 40), 5.5, plastic, bevel=0.5))

    # Card slots and drive covers below the processor.
    first = min(178, height - 40)
    out.append(at("pcie_x16", 44, first - 4, 94, 8, 10, steel, bevel=0.8))
    out.append(at("pcie_x16_gap", 47, first - 1, 88, 2, 10.4, rubber, bevel=0))
    if not small:
        out.append(at("pcie_x16_2", 44, first + 74, 94, 8, 10, plastic, bevel=0.8))
        out.append(at("pcie_x1", 44, first + 40, 28, 7, 9, plastic, bevel=0.6))
        out.append(at("m2_cover_1", 40, first - 30, 112, 18, 6, metal, bevel=2.0))
        out.append(at("m2_cover_2", 40, first + 16, 112, 18, 6, metal, bevel=2.0))
        out.append(at("m2_cover_3", 40, first + 50, 112, 18, 6, metal, bevel=2.0))
        out.append(at("chipset", 160, first + 8, 70, 66, 14, metal, bevel=5.0))
        out.append(at("chipset_line", 168, first + 40, 54, 2.2, 14.8, steel, bevel=0.5))
        out.append(at("audio_shield", 5, height - 118, 30, 104, 9, metal, bevel=2.0))
        for i in range(5):
            out.append(facing_viewer(disc("audio_cap", 4.2, 0, 9, gold, n=16, bevel=0.8),
                                     (46 - width / 2, -0.5, height / 2 - (height - 108 + i * 16))))

    # Power and data connectors along the edges.
    out.append(at("atx24", width - 12, min(96, height * 0.36), 9, 52, 12, plastic, bevel=0.8))
    out.append(at("eps8", 46, 1, 19, 7, 11, plastic, bevel=0.6))
    for i in range(6):
        out.append(at("header", 60 + i * 26, height - 9, 17, 5, 7, plastic, bevel=0.4))
    for i in range(3):
        out.append(at("sata", width - 13, height * 0.62 + i * 17, 11, 13, 9, plastic, bevel=0.6))

    # Small parts and screw rings.
    for u, v in ((6, 6), (width - 7, 6), (6, height - 7), (width - 7, height - 7), (width - 7, height * 0.5), (150, height * 0.5)):
        out.append(facing_viewer(annulus("screw_ring", 2.2, 4.2, 0, 0.5, gold, n=16, bevel=0),
                                 (u - width / 2, -0.05, height / 2 - v)))
    for i in range(40):
        u = 40 + (i * 67) % (width - 70)
        v = 34 + (i * 41) % (height - 60)
        out.append(at("chip", u, v, 4 + i % 3, 3 + i % 2, 1.4, rubber if i % 4 else steel, bevel=0.2))
    return out


def ram_slots(size):
    """Where the memory slots sit, from the board's left edge."""
    width = BOARD_SIZES[size][0]
    return [width - 76 + i * 10.5 for i in range(4)] if size != "itx" else [width - 36, width - 24]


def ram_stick(rgb=True, tall=True):
    """Origin: the middle of the edge that sits in the slot. Long axis Z, standing out towards -Y."""
    metal, plastic, steel = kit.anodised(), kit.plastic(), kit.steel()
    high = 44 if tall else 33
    out = [
        span("ram_pcb", -0.7, 0.7, -8, 0, -66.5, 66.5, kit.pcb(), bevel=0),
        span("ram_spreader", -3.4, 3.4, -(high - 8), -5, -66.5, 66.5, metal, bevel=1.2),
        span("ram_stripe", -3.7, 3.7, -(high - 20), -(high - 23), -52, 52, steel, bevel=0.4),
        span("ram_crown", -3.2, 3.2, -(high - 6), -(high - 9), -66.5, 66.5, plastic, bevel=0.6),
    ]
    top = kit.zone("rgb_ram") if rgb else steel
    out.append(span("ram_light", -3.0, 3.0, -high, -(high - 6.2), -62, 62, top, bevel=2.2))
    return out


def pump_block():
    """A round pump block. Origin: the middle of its base, on the board; it stands out towards -Y."""
    metal, plastic, steel, rubber = kit.anodised(), kit.plastic(), kit.steel(), kit.rubber()
    out = [
        span("cold_plate", -26, 26, -7, -3, -24, 24, kit.material("copper", (0.75, 0.38, 0.2), rough=0.3, metal=1.0), bevel=1.0),
        span("bracket", -42, 42, -10, -6, -26, 26, metal, bevel=1.5),
        facing_viewer(disc("body", 36, 7, 42, plastic, n=64, bevel=2.2)),
        facing_viewer(annulus("body_band", 36.1, 37.3, 20, 30, metal, n=64, bevel=0.5)),
        facing_viewer(annulus("light_ring", 27.5, 35.0, 41, 46, kit.zone("rgb_pump"), n=64, bevel=1.8)),
        facing_viewer(disc("cap", 27.2, 41, 45, steel, n=64, bevel=1.0, dome=1.6)),
        facing_viewer(annulus("cap_groove", 17, 17.8, 45.2, 46.3, rubber, n=48, bevel=0.1)),
    ]
    for x in (-37, 37):
        for z in (-20, 20):
            out.append(facing_viewer(disc("spring_screw", 3.6, 9, 20, steel, n=16, bevel=0.6), (x, 0, z)))
    for z in (-12, 12):
        fitting = disc("pump_fitting", 8.5, 0, 17, metal, n=24, bevel=1.2)
        fitting.rotation_euler = (0, math.radians(90), 0)
        fitting.location = (31, -24, z)
        out.append(fitting)
    return out


def radiator(length=394, width=120, thick=27):
    """A radiator standing upright. Origin: its centre. Length along Z, width along X, thickness along Y."""
    metal, plastic, steel = kit.anodised(), kit.plastic(), kit.steel()
    fin = kit.material("radiator_fin", (0.03, 0.033, 0.038), rough=0.5, metal=0.85)
    h, w, t = length / 2, width / 2, thick / 2
    out = [
        span("tank_top", -w, w, -t, t, h - 22, h, metal, bevel=3.0),
        span("tank_bottom", -w, w, -t, t, -h, -h + 22, metal, bevel=3.0),
        span("rail_a", -w, -w + 3, -t, t, -h + 20, h - 20, metal, bevel=0.8),
        span("rail_b", w - 3, w, -t, t, -h + 20, h - 20, metal, bevel=0.8),
    ]
    z = -h + 25
    while z < h - 24:
        out.append(span("fin", -w + 2.5, w - 2.5, -t + 2.5, t - 2.5, z, z + 1.0, fin, bevel=0))
        z += 3.4
    for x in (-w / 2, 0, w / 2):
        out.append(span("water_tube", x - 1.2, x + 1.2, -t + 2, t - 2, -h + 21, h - 21, fin, bevel=0))
    out.append(span("tank_line", -w + 8, w - 8, -t - 0.5, -t + 0.4, h - 12, h - 10.4, steel, bevel=0.2))
    for z in (h - 12, h - 38):
        out.append(radiator_fitting(-w, z))
    return out


def radiator_fitting(x, z):
    fitting = disc("rad_fitting", 8.5, 0, 15, kit.anodised(), n=24, bevel=1.2)
    fitting.rotation_euler = (0, math.radians(-90), 0)
    fitting.location = (x, 0, z)
    return fitting


def _card_fan(x, z, radius, name):
    """One graphics card fan, facing down (-Z), at height z."""
    plastic, steel = kit.plastic(), kit.steel()
    blade = kit.material("card_blade", (0.03, 0.033, 0.04), rough=0.35)
    out = [
        annulus(name + "_rim", radius, radius + 2.2, z - 3, z + 2, plastic, n=40, bevel=0.6, at=(x, 0)),
        disc(name + "_hub", radius * 0.32, z - 3.4, z + 4, plastic, n=32, bevel=1.0, at=(x, 0)),
        disc(name + "_cap", radius * 0.2, z - 4.2, z - 3.2, steel, n=24, bevel=0.3, at=(x, 0)),
    ]
    for b in range(9):
        a0 = 2 * math.pi * b / 9
        verts, nu, nv = [], 6, 3
        for i in range(nu + 1):
            u = i / nu
            r = radius * (0.3 + 0.66 * u)
            for j in range(nv + 1):
                v = j / nv - 0.5
                ang = a0 + math.radians(36) * u ** 1.4 + math.radians(34) * v
                verts.append((x + r * math.cos(ang), r * math.sin(ang), z + v * 6.5))
        faces = [(i * (nv + 1) + j, i * (nv + 1) + j + 1, (i + 1) * (nv + 1) + j + 1, (i + 1) * (nv + 1) + j)
                 for i in range(nu) for j in range(nv)]
        out.append(make(f"{name}_blade_{b}", verts, faces, blade, solidify=0.9))
    return out


def graphics_card(length=304, high=137, thick=40, fans=3):
    """Origin: where the bracket meets the board, at the slot's height. X along the card, -Y away from the
    board, Z up: backplate on top, fans underneath."""
    metal, plastic, steel, rubber = kit.anodised(), kit.plastic(), kit.steel(), kit.rubber()
    lamp = kit.zone("rgb_gpu")
    out = [
        span("bracket", -3, 0, -high + 8, 2, -thick + 2, 8, steel, bevel=0.5),
        span("fingers", 46, 134, -1, 8, -1.6, 0, kit.material("contact_gold", (0.75, 0.55, 0.2), rough=0.35, metal=1.0), bevel=0),
        span("card_pcb", 0, length - 18, -high + 14, 0, -2, -0.4, kit.pcb(), bevel=0),
        span("backplate", 2, length, -high, -2, 0.4, 3.4, metal, bevel=1.0),
        span("heatsink_core", 8, length - 8, -high + 10, -10, -thick + 14, -3, kit.material("radiator_fin", (0.03, 0.033, 0.038), rough=0.5, metal=0.85), bevel=0),
    ]
    x = 12
    while x < length - 12:
        out.append(span("card_fin", x, x + 1.1, -high + 5, -5, -thick + 13, -2, steel, bevel=0))
        x += 7.5
    # The shroud: its long front edge is what you see through the glass.
    out.append(span("shroud_edge", 0, length, -high - 2, -high + 8, -thick, -thick + 13, plastic, bevel=3.0))
    out.append(span("shroud_back_edge", 0, length, -12, -2, -thick, -thick + 13, plastic, bevel=3.0))
    out.append(span("edge_trim", 10, length - 10, -high - 3, -high - 1.6, -thick + 10.4, -thick + 11.6, steel, bevel=0.3))
    out.append(span("edge_light", length * 0.30, length * 0.86, -high - 3.4, -high - 1.4, -thick + 4, -thick + 8, lamp, bevel=0.9))
    # Cover plates at both ends of that edge leave a window of fins between them.
    for a, b in ((0, length * 0.24), (length * 0.80, length)):
        out.append(span("edge_cover", a, b, -high - 1.4, -high + 8, -thick + 11, -1, plastic, bevel=3.0))
        out.append(span("edge_cover_line", a + 12, b - 12, -high - 2.2, -high - 1.2, -thick / 2 - 0.6, -thick / 2 + 0.6, steel, bevel=0.2))
    out.append(span("edge_top_rail", length * 0.22, length * 0.82, -high - 0.6, -high + 6, -4, -1, metal, bevel=1.0))
    out.append(span("power_socket", length * 0.58, length * 0.58 + 30, -high + 2, -high + 18, 3, 11, plastic, bevel=0.8))
    for i in range(5):
        out.append(span("backplate_vent", length - 60 + i * 9, length - 56 + i * 9, -high + 18, -18, 3.1, 3.9, rubber, bevel=0.3))
    out.append(span("backplate_line", 14, length * 0.68, -high * 0.52, -high * 0.52 + 2, 3.1, 4.0, steel, bevel=0.3))

    if fans:
        radius = min(high / 2 - 20, length / (2 * fans) - 6)
        step = length / fans
        centres = [step * (i + 0.5) for i in range(fans)]
        for i, cx in enumerate(centres):
            part = _card_fan(cx, -thick + 6, radius, f"card_fan_{i}")
            for o in part:
                o.location.y += -high / 2
            out += part
        edges = [0] + [step * i for i in range(1, fans)] + [length]
        for x in edges:
            a, b = max(0, x - 7), min(length, x + 7)
            out.append(span("shroud_rib", a, b, -high + 4, -6, -thick - 0.5, -thick + 8, plastic, bevel=2.4))
    return out
