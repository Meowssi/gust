// The case at its real size, built from its measurements by the rules in art/parts/case.py (change both together).
// Also the leads, water tubes and stand-in parts that depend on where other parts are.
import { Builder, at } from './shapes.js';

export const BOARD_SIZES = { eatx: [330, 305], atx: [244, 305], matx: [244, 244], itx: [170, 170] };

/** Where the motherboard sits in a case, in the part scripts' coordinates. */
export function boardPlace(box, size) {
  const [wide, high] = BOARD_SIZES[size] ?? BOARD_SIZES.atx;
  const tray = box.width / 2 - (box.chamber || 6);
  const left = -box.depth / 2 + 12;
  const top = Math.max(Math.min(box.height - 32, box.height), Math.min(high + 8, box.height - 8));
  const face = tray - 7;
  return {
    wide, high, tray, left, top, face,
    centre: [left + wide / 2, face, top - high / 2],
    cpu: [left + wide * 0.4, face, top - Math.min(88, high * 0.34)],
    slotZ: top - Math.min(178, high - 40),
  };
}

function foot(b, m, x, y) {
  b.rod(m.metal, [x, y, -13], [x, y, 0], 17, 32);
  b.rod(m.rubber, [x, y, -16], [x, y, -12.8], 14, 32);
  b.ring(m.steel, [x, y, -3.4], 16.8, 18.2, 1.6, 'z', 32);
}

function grommet(b, m, x, y, z, height, wide = 22) {
  const w = wide / 2, h = height / 2;
  b.span(m.rubber, x - w, x + w, y - 4.5, y - 0.5, z - h, z + h, 3);
  for (let i = -Math.floor(height / 12); i <= Math.floor(height / 12); i++) {
    b.span(m.plastic, x - w + 3, x + w - 3, y - 5.1, y - 4.4, z + i * 6 - 0.5, z + i * 6 + 0.5, 0);
  }
  for (const [a, c, d, e] of [[x - w - 2, x - w, z - h - 2, z + h + 2], [x + w, x + w + 2, z - h - 2, z + h + 2],
    [x - w, x + w, z - h - 2, z - h], [x - w, x + w, z + h, z + h + 2]]) {
    b.span(m.metal, a, c, y - 3.2, y - 0.4, d, e, 0.8);
  }
}

/**
 * The shell, feet and glass. rearFans are the rear fan positions as [x, y, z] in the part scripts' coordinates. The pieces
 * that can stand in front of a radiator's back fans are separate groups (userData.wall = that face), so they can be cut away.
 */
export function buildCase(m, box, board, rearFans) {
  const { width, height, depth, chamber, glass, psuShroud } = box;
  const x0 = -depth / 2, x1 = depth / 2, y0 = -width / 2, y1 = width / 2;
  const dual = chamber > 0;
  const tray = board.tray;
  const b = new Builder(), panes = new Builder();
  const walls = { side: new Builder(), top: new Builder(), front: new Builder(), bottom: new Builder(), rear: new Builder() };

  // Floor: a rim and cross slats, open like a bottom intake.
  for (const [a, c, d, e] of [[x0, x1, y0, y0 + 16], [x0, x1, y1 - 16, y1], [x0, x0 + 16, y0, y1], [x1 - 16, x1, y0, y1]]) {
    b.span(m.metal, a, c, d, e, -3, 2, 1.2);
  }
  for (let x = x0 + 24; x < x1 - 20; x += 11) walls.bottom.span(m.plastic, x, x + 4.5, y0 + 14, tray - 6, -2.2, 0.4, 0.7);
  if (dual) {
    b.span(m.metal, x0, x1, tray - 8, tray + 8, -3, 2, 1.2);
    b.span(m.plastic, x0 + 10, x1 - 10, tray + 6, y1 - 10, -2.5, 0.5, 0.5);
  }
  b.span(m.metal, x0, x1, y0 - 1, y0 + 7, -3, 12, 2.2);
  b.span(m.metal, x1 - 7, x1 + 1, y0 - 1, y1, -3, 12, 2.2);
  b.span(m.steel, x0 + 20, x1 - 20, y0 - 1.6, y0 - 0.8, 3.4, 4.6, 0.2);

  // Roof frame.
  for (const [a, c, d, e] of [[x0, x1, y0, y0 + 14], [x0, x1, y1 - 14, y1], [x0, x0 + 18, y0, y1], [x1 - 14, x1, y0, y1]]) {
    b.span(m.metal, a, c, d, e, height - 7, height + 3, 2);
  }
  if (dual) {
    b.span(m.metal, x0, x1, tray - 7, tray + 7, height - 7, height + 3, 2);
    b.span(m.metal, x0 + 14, x1 - 12, tray + 6, y1 - 12, height - 2, height + 1.5, 0.8);
  }

  // Rear: posts, fan grilles, the port opening and card slots. A dual-chamber case has no post at the front glass corner.
  for (const y of [y0 + 5, tray, y1 - 5]) b.span(m.metal, x0, x0 + 6, y - 5, y + 5, 0, height, 1.4);
  if (!dual) b.span(m.metal, x1 - 10, x1, y0, y0 + 10, 0, height, 1.4);
  for (const [, y, z] of rearFans) {
    for (let i = 1; i < 6; i++) walls.rear.ring(m.metal, [x0 + 1.5, y, z], i * 11.5, i * 11.5 + 2.2, 2.4, 'x');
    for (const turn of [1, -1]) walls.rear.tube(m.metal, [[x0 + 1.5, y - 41, z - 41 * turn], [x0 + 1.5, y + 41, z + 41 * turn]], 1.3, 4, 1);
  }
  b.span(m.metal, x0, x0 + 4, y0 + 8, tray, height - 34, height - 6);
  b.span(m.metal, x0, x0 + 4, y0 + 8, tray, height - 182, height - 166);
  b.span(m.plastic, x0, x0 + 4, Math.min(y0 + 156, tray - 20), tray, height - 166, height - 34);
  for (let i = 0; i < 7; i++) {
    const z = height - 196 - i * 20.3;
    if (z < 20) break;
    b.span(m.steel, x0, x0 + 3, tray - 122, tray - 8, z - 8.4, z + 8.4, 0.8);
    b.rod(m.plastic, [x0 + 6, tray - 128, z], [x0 + 6, tray - 129.6, z], 2.6, 12);
  }
  if (height > 360) b.span(m.metal, x0, x0 + 4, y0 + 8, tray, 8, height - 340);

  // Motherboard tray, with grommets beside the board.
  // The tray stays behind the motherboard; only the part past it, where a side radiator hangs, can be cut away.
  const split = Math.min(board.left + board.wide + 34, x1 - 140);
  b.span(m.metal, x0 + 6, split, tray - 0.6, tray + 1.4, 2, height - 7, 0.5);
  walls.side.span(m.metal, split, x1 - 6, tray - 0.6, tray + 1.4, 2, height - 7, 0.5);
  const right = board.left + board.wide, bottom = board.top - board.high;
  if (right + 33 < x1) {
    for (const z of [(bottom + board.top) / 2 + 58, (bottom + board.top) / 2 - 52]) grommet(b, m, right + 20, tray, z, Math.min(84, board.high * 0.3));
  }
  if (bottom > 60) grommet(b, m, right - 70, tray, bottom - 34, 26, 52);
  if (board.top + 20 < height) {
    for (let i = 0; i < 6; i++) b.span(m.rubber, x0 + 40 + i * 26, x0 + 54 + i * 26, tray - 1.2, tray, board.top + 11, board.top + 17, 2);
  }

  if (dual) {
    for (const x of [x1 - 130, x1 - 10]) walls.side.span(m.metal, x, x + 4, tray - 12, tray - 4, 24, height - 20, 1);
    walls.side.span(m.metal, x0 + 4, x1 - 4, y1 - 2.4, y1, 2, height - 4, 0.6);
    walls.side.span(m.metal, x1 - 5, x1, tray + 3, y1, 12, height - 5, 1.4);
    for (const [z, r] of [[height - 40, 7], [height - 66, 4], [height - 82, 4]]) {
      walls.side.rod(m.steel, [x1 - 0.5, tray + chamber / 2, z], [x1 + 1.5, tray + chamber / 2, z], r);
    }
  } else if (psuShroud) {
    b.span(m.metal, x0 + 6, x1 - depth * 0.22, y0 + 6, tray - 1, 3, Math.min(104, height * 0.22), 3);
    b.span(m.steel, x0 + 30, x1 - depth * 0.22 - 24, y0 + 5, y0 + 6.5, 40, 42, 0.3);
  } else {
    // No cover, so the power supply itself shows.
    const long = Math.min(160, depth * 0.45);
    b.span(m.plastic, x0 + 6, x0 + 6 + long, tray - 152, tray - 2, 4, 90, 3);
    for (let i = 1; i < 5; i++) b.ring(m.metal, [x0 + 6 + long / 2, tray - 153, 47], i * 8, i * 8 + 1.4, 1.4, 'y');
  }

  // Glass, or a slotted panel where a face is not glass.
  if (glass.includes('left')) {
    panes.span(m.glass, x0 + 8, x1 - 0.5, y0, y0 + 4, 12, height - 7, 0.8);
    for (const z of [24, height - 20]) b.rod(m.steel, [x0 + 16, y0, z], [x0 + 16, y0 - 4, z], 5.5);
  }
  if (glass.includes('front')) panes.span(m.glass, x1 - 4, x1, y0 + 4.5, tray - 1, 12, height - 7, 0.8);
  else for (let y = y0 + 14; y < (dual ? tray : y1) - 10; y += 9) walls.front.span(m.plastic, x1 - 3, x1 - 1, y, y + 2.4, 14, height - 10, 0);
  if (glass.includes('top')) panes.span(m.glass, x0 + 18, x1 - 14, y0 + 14, tray - 7, height - 1, height + 3, 0.8);
  else for (let x = x0 + 24; x < x1 - 18; x += 9) walls.top.span(m.plastic, x, x + 2.4, y0 + 14, tray - 8, height - 2, height, 0);

  for (const x of [x0 + 40, x1 - 40]) for (const y of [y0 + 36, y1 - 36]) foot(b, m, x, y);

  const group = b.group();
  group.add(panes.group());
  for (const [face, builder] of Object.entries(walls)) {
    const wall = builder.group();
    wall.userData.wall = face;
    group.add(wall);
  }
  return group;
}

/** A plain finned tower, for an air cooler (its own model comes with the rest of the kit). */
export function buildAirCooler(m, board) {
  const b = new Builder();
  const [x, y, z] = board.cpu;
  const high = Math.min(130, board.face + board.wide);
  for (let d = 34; d < high; d += 4.2) b.span(m.fin, x - 46, x + 46, y - d - 1.2, y - d, z - 60, z + 60, 0);
  b.span(m.metal, x - 48, x + 48, y - high - 5, y - high, z - 62, z + 62, 3);
  b.span(m.steel, x - 20, x + 20, y - 12, y - 3, z - 20, z + 20, 2);
  for (const dx of [-26, -9, 9, 26]) b.rod(m.steel, [x + dx, y - 8, z], [x + dx, y - high, z], 3.2, 12);
  return b.group();
}

/** Power leads from the board's edges and the graphics card into the grommets. */
export function buildLeads(m, board, gpu) {
  const b = new Builder();
  const gx = board.left + board.wide + 20;
  const edge = board.left + board.wide - 7;
  const mid = board.top - Math.min(96, board.high * 0.36) - 26;
  for (let i = 0; i < 12; i++) {
    const row = Math.floor(i / 2), col = i % 2;
    const z = mid + (row - 2.5) * 4.4, y = board.face - 13 - col * 4;
    b.tube(m.sleeve, [[edge, y, z], [edge + 17, y - 14, z], [gx + 2, y - 5, z + 8], [gx, board.tray + 6, z + 12]], 1.7, 6, 14);
  }
  for (let i = 0; i < 4; i++) {
    const x = board.left + 48 + i * 4.4;
    b.tube(m.sleeve, [[x, board.face - 12, board.top - 5], [x, board.face - 20, board.top + 8], [x + 8, board.tray + 5, board.top + 14]], 1.7, 6, 10);
  }
  if (gpu) {
    const sx = board.left - 4 + gpu.length * 0.58, sy = board.face - gpu.height + 2, bottom = board.top - board.high;
    for (let i = 0; i < 6; i++) {
      const x = sx + 4 + i * 4.4, back = board.left + board.wide - 80 + i * 4.4;
      b.tube(m.sleeve, [[x, sy + 6, board.slotZ + 9], [x + 4, sy - 12, board.slotZ + 6], [x + 28, sy + 16, board.slotZ - 46],
        [back, board.tray - 34, bottom - 30], [back, board.tray + 5, bottom - 34]], 1.7, 6, 30);
    }
  }
  return b.group();
}

/** The cooler's two water tubes, from the pump block's fittings to the radiator's (given as scene points). */
export function buildWaterTubes(m, board, ports) {
  const b = new Builder();
  const [cx, cy, cz] = board.cpu;
  ports.forEach((port, i) => {
    const dz = i ? -12 : 12, bow = i ? -60 : -78;
    const start = at(cx + 47, cy - 24, cz + dz);
    const first = at(cx + 102, cy + bow, cz + dz + 14);
    const last = port.end.clone().addScaledVector(port.out, 62);
    last.z = Math.max(last.z, at(0, cy + bow * 0.7, 0).z);
    b.tube(m.braid, [start, first, last, port.end], 6.8, 12, 48);
  });
  return b.group();
}
