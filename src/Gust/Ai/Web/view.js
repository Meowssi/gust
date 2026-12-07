// Gust's 3D view. It only draws what it is told: Gust sends the scene (what is in the case and where) and the fans'
// colours and speeds; this page sends back which fan position was clicked, pointed at or dropped on.
//
// In:  {type:'scene', ...}, {type:'fans', fans:[{slot,color,rpm}], accent, card:[rpm]}, {type:'running', value},
//      {type:'look', yaw, pitch}
// Out: {type:'ready'}, {type:'drawn'}, {type:'click', slot, ctrl}, {type:'hover', slot}, {type:'drop', slot, fan},
//      {type:'failed', message}. The graphics card counts as a position called 'card'.
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/addons/loaders/DRACOLoader.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { materials, at } from './shapes.js';
import { boardPlace, buildAirCooler, buildCase, buildLeads, buildWaterTubes } from './case.js';

const SPIN = 0.12;           // shown turns per real turn, as the fan list's rotors
const CARD = 'card';
const DRAG_PREFIX = 'gust-fan:';
const host = window.chrome?.webview;
const tell = message => host?.postMessage(message);
const canvas = document.getElementById('view');

function fail(error) {
  tell({ type: 'failed', message: String(error?.message ?? error).slice(0, 300) });
}

let renderer;
try {
  renderer = new THREE.WebGLRenderer({ canvas, antialias: true, powerPreference: 'low-power' });
} catch (error) {
  fail(error);
  throw error;
}
renderer.setPixelRatio(Math.min(window.devicePixelRatio, 1.5));
renderer.toneMapping = THREE.NeutralToneMapping;
canvas.addEventListener('webglcontextlost', () => fail('the graphics driver stopped the drawing'));

const scene = new THREE.Scene();
scene.background = new THREE.Color('#0f1420');
const pmrem = new THREE.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
scene.environmentIntensity = 0.35;
pmrem.dispose();

for (const [colour, strength, x, y, z] of [[0xffffff, 2.0, -700, 1100, 1200], [0xbfd4ff, 1.0, 1300, 500, 700], [0xccd9ff, 1.4, 500, 900, -900]]) {
  const light = new THREE.DirectionalLight(colour, strength);
  light.position.set(x, y, z);
  scene.add(light);
}
// A soft light inside the case so the board can be read, and a tint of the fans' own colour near the floor.
const inside = new THREE.PointLight(0xdde6ff, 40000, 0, 2);
const glow = new THREE.PointLight(0x2080ff, 6000, 320, 2);
scene.add(inside, glow);

const camera = new THREE.PerspectiveCamera(30, 1, 10, 20000);
const controls = new OrbitControls(camera, canvas);
controls.enablePan = false;
controls.minPolarAngle = 0.25;
controls.maxPolarAngle = 2.0;
controls.minDistance = 500;
controls.maxDistance = 4500;
controls.addEventListener('change', () => { dirty = true; });

const draco = new DRACOLoader().setDecoderPath('vendor/three/jsm/libs/draco/gltf/');
const loader = new GLTFLoader().setDRACOLoader(draco);
const cache = new Map();
function part(name) {
  if (!cache.has(name)) cache.set(name, loader.loadAsync(`parts/${name}.glb`).then(gltf => tune(gltf.scene)));
  return cache.get(name);
}

/** The part files carry the Blender looks; a few need other settings to read well when drawn live, and cheaply. */
const blade = new THREE.MeshStandardMaterial({
  name: 'blade', color: new THREE.Color(0.3, 0.34, 0.4), roughness: 0.4, transparent: true, opacity: 0.62,
  depthWrite: false, side: THREE.DoubleSide,
});
function tune(root) {
  root.traverse(node => {
    if (!node.isMesh) return;
    // Brushed-metal stretching needs surface directions the part files do not carry; without them it glares white.
    if (node.material.anisotropy) node.material.anisotropy = 0;
    // The frosted blades' see-through effect would cost a second drawing of the whole scene.
    if (node.material.name === 'frosted_blade') node.material = blade;
    else if (node.material.name === 'brushed_metal') { node.material.color.setRGB(0.24, 0.26, 0.3); node.material.roughness = 0.45; }
    else if (node.material.name === 'anodised_aluminium') node.material.roughness = 0.42;
  });
  return root;
}

/** A fresh copy of a part, in millimetres. */
async function copy(name) {
  const object = (await part(name)).clone(true);
  object.scale.setScalar(1000);
  const holder = new THREE.Group();
  holder.add(object);
  return holder;
}

let model = null;            // the group holding the whole PC
let slots = new Map();       // slot id -> { rotor, lamps, rpm, angle, filled }
let accents = [];            // rgb materials that are not a fan's
let built = 0;               // drops a build that a newer one overtook
let dirty = true;
let running = true;
let framed = '';
let latest = null;           // the last 'fans' message, applied again after a rebuild
let cardFans = [];           // the graphics card's turning parts, { rotor, rpm, angle }
let cut = null;              // { wall, face, box }: the case wall to hide while looking from behind the radiator

function lampsOf(object) {
  const lamps = [];
  object.traverse(node => {
    if (!node.isMesh) return;
    const own = material => {
      const lit = material.name.startsWith('rgb_');
      if (!lit && material.name !== 'blade') return material;
      const clone = material.clone();
      if (lit) clone.color.setRGB(0.02, 0.02, 0.025);
      clone.emissive.setRGB(0, 0, 0);
      clone.emissiveIntensity = lit ? 1.35 : 0.22;     // the blades only catch the ring's colour
      lamps.push(clone);
      return clone;
    };
    node.material = Array.isArray(node.material) ? node.material.map(own) : own(node.material);
  });
  return lamps;
}

const scenePoint = (box, p) => new THREE.Vector3(p.z - box.depth / 2, p.y, box.width / 2 - p.x);

/** Turns a fan standing and facing the glass so that its front looks into the case. */
function fanTurn(face) {
  return {
    bottom: new THREE.Euler(-Math.PI / 2, 0, 0), top: new THREE.Euler(Math.PI / 2, 0, 0),
    rear: new THREE.Euler(0, Math.PI / 2, 0), front: new THREE.Euler(0, -Math.PI / 2, 0),
  }[face] ?? new THREE.Euler();
}

function outline(size, colour, opacity, grow) {
  const half = size / 2 + grow;
  const points = [[-half, -half], [half, -half], [half, half], [-half, half]].map(([x, y]) => new THREE.Vector3(x, y, 0));
  const line = new THREE.LineLoop(new THREE.BufferGeometry().setFromPoints(points),
    new THREE.LineBasicMaterial({ color: colour, transparent: true, opacity }));
  line.userData.own = true;
  return line;
}

async function addSlot(group, box, slot, found) {
  const holder = new THREE.Group();
  holder.position.copy(scenePoint(box, slot));
  holder.rotation.copy(fanTurn(slot.face));
  const entry = { rotor: null, lamps: [], rpm: 0, angle: 0, filled: slot.filled };
  if (slot.filled) {
    const fan = await copy('fan');
    const scale = slot.size / 120;
    fan.scale.set(scale, scale, 1);
    // A fan behind the radiator shows its lit face outwards, where it is looked at from.
    if (slot.behind) fan.rotation.y = Math.PI;
    entry.rotor = fan.getObjectByName('rotor');
    entry.lamps = lampsOf(fan);
    holder.add(fan);
  } else {
    for (const z of [-12.5, 12.5]) {
      const line = outline(slot.size, 0x8fb4e8, 0.4, -2);
      line.position.z = z;
      holder.add(line);
    }
  }
  if (slot.selected) {
    const line = outline(slot.size, 0x7fe3ff, 1, 5);
    line.position.z = 14;
    holder.add(line);
  }
  const target = new THREE.Mesh(new THREE.BoxGeometry(slot.size, slot.size, 30), new THREE.MeshBasicMaterial());
  target.visible = false;      // only for clicks
  target.userData = { own: true, slot: slot.id };
  holder.add(target);
  group.add(holder);
  found.set(slot.id, entry);
}

/**
 * The card's fans turn like the others. The card is stretched to the described size, so each rotor gets a holder that takes
 * the stretch out again; otherwise it would wobble as it turned.
 */
function cardRotors(card, scale) {
  const found = [];
  const round = Math.min(scale.x, scale.z);
  for (let i = 0; ; i++) {
    const rotor = card.getObjectByName(`rotor_${i}`);
    if (!rotor) return found;
    const pivot = new THREE.Group();
    pivot.position.copy(rotor.position);
    pivot.scale.set(round / scale.x, 1, round / scale.z);
    rotor.parent.add(pivot);
    rotor.position.set(0, 0, 0);
    pivot.add(rotor);
    found.push({ rotor, rpm: 0, angle: 0 });
  }
}

function memoryPlaces(board, size, sticks) {
  const slotsAt = size === 'itx' ? [board.wide - 36, board.wide - 24] : [0, 1, 2, 3].map(i => board.wide - 76 + i * 10.5);
  // Two sticks sit in every other slot, as board makers ask.
  const order = sticks === 2 && slotsAt.length === 4 ? [1, 3] : slotsAt.map((_, i) => i).slice(0, sticks);
  return order.map(i => [board.left + slotsAt[i], board.face - 4, board.top - 18 - Math.min(142, board.high - 40) / 2]);
}

/** Puts a part where the part scripts' coordinates say. */
function put(object, point) {
  object.position.copy(at(...point));
  return object;
}

async function addRadiator(group, box, radiator) {
  const object = await copy(`radiator-${radiator.length}`);
  object.position.copy(scenePoint(box, radiator));
  // Modelled upright with its faces towards the glass.
  if (radiator.face === 'front' || radiator.face === 'rear') object.rotation.y = Math.PI / 2;
  if (radiator.face === 'top' || radiator.face === 'bottom') object.rotation.set(Math.PI / 2, Math.PI / 2, 0, 'YXZ');
  group.add(object);
  object.updateMatrixWorld(true);
  const half = (radiator.length + 34) / 2, side = (radiator.length % 140 === 0 ? 140 : 120) / 2;
  return [half - 12, half - 38].map(up => {
    const end = new THREE.Vector3(-side - 14, up, 0).applyMatrix4(object.matrixWorld);
    const out = new THREE.Vector3(-1, 0, 0).applyQuaternion(object.quaternion);
    return { end, out };
  });
}

function dispose(group, shared) {
  group.traverse(node => {
    if (!node.isMesh && !node.isLine) return;
    // Geometry that came from a part file is shared with the cache and stays.
    if (node.userData.own || !shared.has(node.geometry)) node.geometry?.dispose();
    for (const material of [node.material].flat()) material?.dispose();
  });
}

const shared = new Set();
async function remember(name) {
  (await part(name)).traverse(node => { if (node.isMesh) shared.add(node.geometry); });
}

async function build(data) {
  const mine = ++built;
  const box = data.case;
  const m = materials();
  const group = new THREE.Group();
  const found = new Map();
  const board = boardPlace(box, data.board);

  const wanted = ['fan', `board-${data.board}`, 'ram', 'pump'];
  if (data.gpu) wanted.push(`gpu-${data.gpu.fans}`);
  if (data.radiator) wanted.push(`radiator-${data.radiator.length}`);
  await Promise.all(wanted.map(remember));

  const rear = data.slots.filter(s => s.face === 'rear').map(s => [s.z - box.depth / 2, s.x - box.width / 2, s.y]);
  const shell = buildCase(m, box, board, rear);
  group.add(shell);
  group.add(put(await copy(`board-${data.board}`), board.centre));
  for (const place of memoryPlaces(board, data.board, data.ram)) group.add(put(await copy('ram'), place));
  let rotors = [];
  if (data.gpu) {
    const card = await copy(`gpu-${data.gpu.fans}`);
    card.scale.set(data.gpu.length / 304, data.gpu.thickness / 40, data.gpu.height / 137);
    rotors = cardRotors(card, card.scale);
    const target = new THREE.Object3D();   // marks everything on the card as the position 'card' for clicks
    target.userData.slot = CARD;
    card.add(target);
    group.add(put(card, [board.left - 4, board.face - 3, board.slotZ]));
    if (data.cardSelected) {
      card.updateMatrixWorld(true);
      const line = new THREE.Box3Helper(new THREE.Box3().setFromObject(card).expandByScalar(3), 0x7fe3ff);
      line.userData.own = true;
      group.add(line);
    }
  }
  let ports = null;
  if (data.radiator) ports = await addRadiator(group, box, data.radiator);
  if (data.cooler === 'aio') {
    group.add(put(await copy('pump'), board.cpu));
    if (ports) group.add(buildWaterTubes(m, board, ports));
  } else if (data.cooler === 'air') {
    group.add(buildAirCooler(m, board));
  }
  group.add(buildLeads(m, board, data.gpu));
  // Lights on parts that are not fans, taken before the fans go in: each fan keeps its own.
  const others = lampsOf(group);
  for (const slot of data.slots) await addSlot(group, box, slot, found);

  if (mine !== built) { dispose(group, shared); return; }

  if (model) { scene.remove(model); dispose(model, shared); }
  model = group;
  slots = found;
  accents = others;
  cardFans = rotors;
  cut = data.radiator?.both
    ? { wall: shell.children.find(child => child.userData.wall === data.radiator.face), face: data.radiator.face, box }
    : null;
  scene.add(model);

  inside.position.set(-20, box.height - 40, 80);
  glow.position.set(0, 55, 60);
  scene.background.set(data.background ?? '#0f1420');
  const shape = `${box.width}x${box.height}x${box.depth}`;
  if (shape !== framed) {      // a new case is framed whole; after that the user's turn and zoom stay
    framed = shape;
    controls.target.set(0, box.height / 2 - 8, 0);
    look(0.38, 0.22, Math.max(box.height, box.depth) * 2.85);
  }
  if (latest) colour(latest);
  dirty = true;
  draw();
  tell({ type: 'drawn' });
}

function look(yaw, pitch, distance) {
  const far = distance ?? camera.position.distanceTo(controls.target);
  camera.position.set(Math.sin(yaw) * Math.cos(pitch), Math.sin(pitch), Math.cos(yaw) * Math.cos(pitch))
    .multiplyScalar(far).add(controls.target);
  controls.update();
  dirty = true;
}

function colour(data) {
  latest = data;
  for (const fan of data.fans) {
    const entry = slots.get(fan.slot);
    if (!entry) continue;
    entry.rpm = fan.rpm;
    for (const lamp of entry.lamps) lamp.emissive.set(fan.color);
  }
  for (const lamp of accents) lamp.emissive.set(data.accent);
  glow.color.set(data.accent);
  const read = data.card ?? [];
  // A card often reads fewer speeds than it has fans: the readings are shared out in order.
  cardFans.forEach((fan, i) => { fan.rpm = read.length ? read[Math.floor(i * read.length / cardFans.length)] : 0; });
  dirty = true;
}

function resize() {
  const width = canvas.clientWidth, height = canvas.clientHeight;
  if (!width || !height) return;
  renderer.setSize(width, height, false);
  camera.aspect = width / height;
  // A narrow window zooms out rather than cutting the case off.
  camera.zoom = Math.min(1, camera.aspect / 0.95);
  camera.updateProjectionMatrix();
  dirty = true;
}
new ResizeObserver(resize).observe(canvas);
resize();

/** Hides the wall on the radiator's face while the camera is outside it, so the fans behind the radiator can be seen. */
function cutAway() {
  if (!cut?.wall) return;
  const { x, y, z } = camera.position;
  const { depth, height } = cut.box;
  const outside = {
    side: z < 0, top: y > height, bottom: y < 0, front: x > depth / 2, rear: x < -depth / 2,
  }[cut.face];
  cut.wall.visible = !outside;
}

function draw() {
  cutAway();
  renderer.render(scene, camera);
  dirty = false;
}

let last = performance.now();
function frame(now) {
  const seconds = Math.min((now - last) / 1000, 0.25);
  last = now;
  if (running) {
    for (const entry of slots.values()) {
      if (!entry.rotor || !(entry.rpm > 0)) continue;
      entry.angle = (entry.angle - entry.rpm / 60 * Math.PI * 2 * SPIN * seconds) % (Math.PI * 2);
      entry.rotor.rotation.z = entry.angle;
      dirty = true;
    }
    for (const fan of cardFans) {
      if (!(fan.rpm > 0)) continue;
      fan.angle = (fan.angle - fan.rpm / 60 * Math.PI * 2 * SPIN * seconds) % (Math.PI * 2);
      fan.rotor.rotation.y = fan.angle;
      dirty = true;
    }
  }
  if (dirty) draw();
  requestAnimationFrame(frame);
}
requestAnimationFrame(frame);

const ray = new THREE.Raycaster();
function slotAt(event) {
  if (!model) return null;
  const bounds = canvas.getBoundingClientRect();
  const point = new THREE.Vector2((event.clientX - bounds.left) / bounds.width * 2 - 1, -(event.clientY - bounds.top) / bounds.height * 2 + 1);
  ray.setFromCamera(point, camera);
  for (const hit of ray.intersectObject(model, true)) {
    if (cut?.wall && !cut.wall.visible && hit.object.parent === cut.wall) continue;   // a cut-away wall hides nothing
    if (hit.object.userData.slot) return hit.object.userData.slot;
    const material = hit.object.material;
    if (hit.object.isLine || material?.transparent) continue;        // glass does not stop a click
    // A solid part hides what is behind it, except the position's own fan.
    let node = hit.object;
    while (node && node !== model) {
      const target = node.children.find(child => child.userData.slot);
      if (target) return target.userData.slot;
      node = node.parent;
    }
    return null;
  }
  return null;
}

let down = null;
let hovered = null;
canvas.addEventListener('pointerdown', event => { down = event.button === 0 ? [event.clientX, event.clientY] : null; });
canvas.addEventListener('pointerup', event => {
  if (down && Math.hypot(event.clientX - down[0], event.clientY - down[1]) <= 4) {
    tell({ type: 'click', slot: slotAt(event), ctrl: event.ctrlKey || event.metaKey });
  }
  down = null;
});
canvas.addEventListener('pointermove', event => {
  if (event.buttons) return;
  const slot = slotAt(event);
  if (slot !== hovered) { hovered = slot; tell({ type: 'hover', slot }); }
});
canvas.addEventListener('pointerleave', () => { if (hovered !== null) { hovered = null; tell({ type: 'hover', slot: null }); } });
document.addEventListener('dragover', event => {
  event.preventDefault();
  event.dataTransfer.dropEffect = 'move';
});
document.addEventListener('drop', event => {
  event.preventDefault();
  const text = event.dataTransfer.getData('text/plain');
  const slot = slotAt(event);
  if (slot && text.startsWith(DRAG_PREFIX)) tell({ type: 'drop', slot, fan: text.slice(DRAG_PREFIX.length) });
});

function receive(message) {
  if (message.type === 'scene') build(message).catch(fail);
  else if (message.type === 'fans') colour(message);
  else if (message.type === 'running') { running = message.value; last = performance.now(); }
  else if (message.type === 'look') { look(message.yaw, message.pitch); draw(); }
}
host?.addEventListener('message', event => receive(event.data));
window.gust = { receive };     // for trying the page in an ordinary browser
tell({ type: 'ready' });
