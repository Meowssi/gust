// The kit's materials and basic shapes, in the part scripts' own coordinates (art/parts/kit.py), in millimetres:
// X from the rear to the front, Y away from the glass side, Z up. Three.js has Y up, so a point (x, y, z) is placed at
// (x, z, -y), which is also what the exported part models use.
import * as THREE from 'three';
import { RoundedBoxGeometry } from 'three/addons/geometries/RoundedBoxGeometry.js';
import { mergeGeometries } from 'three/addons/utils/BufferGeometryUtils.js';

export const at = (x, y, z) => new THREE.Vector3(x, z, -y);

function standard(r, g, b, roughness, metalness = 0) {
  return new THREE.MeshStandardMaterial({ color: new THREE.Color(r, g, b), roughness, metalness });
}

export function materials() {
  return {
    metal: standard(0.045, 0.05, 0.06, 0.46, 1),
    plastic: standard(0.012, 0.013, 0.016, 0.46),
    rubber: standard(0.004, 0.004, 0.005, 0.85),
    steel: standard(0.24, 0.26, 0.3, 0.45, 1),
    sleeve: standard(0.006, 0.007, 0.009, 0.6),
    braid: standard(0.012, 0.013, 0.017, 0.4, 0.35),
    fin: standard(0.03, 0.033, 0.038, 0.5, 0.85),
    glass: new THREE.MeshPhysicalMaterial({
      color: new THREE.Color(0.75, 0.84, 0.9), roughness: 0.03, metalness: 0, transparent: true, opacity: 0.07,
      depthWrite: false, envMapIntensity: 2.2,
    }),
  };
}

/** Collects shapes by material, then hands back one mesh per material, so a case is a handful of draw calls. */
export class Builder {
  constructor() { this.parts = new Map(); }

  add(material, geometry) {
    if (geometry.index) geometry = geometry.toNonIndexed();
    if (!this.parts.has(material)) this.parts.set(material, []);
    this.parts.get(material).push(geometry);
  }

  /** A box given by its faces, with rounded edges when bevel is more than nothing. */
  span(material, x0, x1, y0, y1, z0, z1, bevel = 0.4) {
    const sx = Math.max(0.1, x1 - x0), sy = Math.max(0.1, z1 - z0), sz = Math.max(0.1, y1 - y0);
    const radius = Math.min(bevel, sx / 2.05, sy / 2.05, sz / 2.05);
    const g = radius >= 0.8 ? new RoundedBoxGeometry(sx, sy, sz, 1, radius) : new THREE.BoxGeometry(sx, sy, sz);
    g.translate((x0 + x1) / 2, (z0 + z1) / 2, -(y0 + y1) / 2);
    this.add(material, g);
  }

  /** A cylinder from one point to another. */
  rod(material, from, to, radius, sides = 24) {
    const a = at(...from), b = at(...to);
    const g = new THREE.CylinderGeometry(radius, radius, a.distanceTo(b), sides);
    g.applyQuaternion(new THREE.Quaternion().setFromUnitVectors(new THREE.Vector3(0, 1, 0), b.clone().sub(a).normalize()));
    g.translate((a.x + b.x) / 2, (a.y + b.y) / 2, (a.z + b.z) / 2);
    this.add(material, g);
  }

  /** A flat ring whose axis runs along the given direction ('x', 'y' or 'z' of the part scripts). */
  ring(material, centre, inner, outer, depth, axis, sides = 40) {
    const shape = new THREE.Shape().absarc(0, 0, outer, 0, Math.PI * 2, false);
    shape.holes.push(new THREE.Path().absarc(0, 0, inner, 0, Math.PI * 2, true));
    const g = new THREE.ExtrudeGeometry(shape, { depth, bevelEnabled: false, curveSegments: sides / 2 });
    g.translate(0, 0, -depth / 2);
    if (axis === 'x') g.rotateY(Math.PI / 2);
    if (axis === 'z') g.rotateX(-Math.PI / 2);
    const p = at(...centre);
    g.translate(p.x, p.y, p.z);
    this.add(material, g);
  }

  /** A sleeve through the points, smoothly. */
  tube(material, points, radius, sides = 6, steps = 28) {
    const curve = new THREE.CatmullRomCurve3(points.map(p => (p.isVector3 ? p : at(...p))), false, 'centripetal');
    this.add(material, new THREE.TubeGeometry(curve, steps, radius, sides, false));
  }

  group() {
    const group = new THREE.Group();
    for (const [material, list] of this.parts) {
      for (const g of list) { g.deleteAttribute('uv'); }
      const merged = mergeGeometries(list, false);
      list.forEach(g => g.dispose());
      group.add(new THREE.Mesh(merged, material));
    }
    return group;
  }
}
