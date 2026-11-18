// 3D-Ansicht im Explorer: STEP (0.47.0) oder leichtes Netz STL/GLB aus der Ableitung „3D-Ansicht“ (0.55.0).
// Aufruf: index.html?file=<URL der Datei (.stp/.step/.stl/.glb)>&up=z|y
import * as THREE from 'three';
import { OrbitControls } from './lib/OrbitControls.js';

const params = new URLSearchParams(location.search);
const fileUrl = params.get('file');
const zUp = params.get('up') === 'z';
const statusEl = document.getElementById('status');
const infoEl = document.getElementById('info');
const pickEl = document.getElementById('pick');

function status(text, error = false) {
  statusEl.textContent = text;
  statusEl.classList.toggle('error', error);
  statusEl.classList.toggle('hidden', !text);
}

// ---------------------------------------------------------------- Szene
const container = document.getElementById('view');
const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, logarithmicDepthBuffer: true });
renderer.setPixelRatio(window.devicePixelRatio);
container.appendChild(renderer.domElement);

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(35, 1, 0.1, 1e7);
if (zUp) camera.up.set(0, 0, 1);
scene.add(new THREE.HemisphereLight(0xffffff, 0x8890a0, 1.6));
const headLight = new THREE.DirectionalLight(0xffffff, 1.4);
camera.add(headLight);
headLight.position.set(1, 2, 3);
scene.add(camera);

const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;
controls.dampingFactor = 0.12;
controls.screenSpacePanning = true;

const model = new THREE.Group();
const edges = new THREE.Group();
scene.add(model, edges);
let box = new THREE.Box3();

function resize() {
  const w = container.clientWidth, h = container.clientHeight;
  renderer.setSize(w, h, false);
  camera.aspect = w / Math.max(1, h);
  camera.updateProjectionMatrix();
}
window.addEventListener('resize', resize);
resize();

(function loop() {
  requestAnimationFrame(loop);
  controls.update();
  renderer.render(scene, camera);
})();

// ---------------------------------------------------------------- Ansichten
const up = zUp ? new THREE.Vector3(0, 0, 1) : new THREE.Vector3(0, 1, 0);
const directions = zUp
  ? { iso: [1, -1, 0.8], front: [0, -1, 0], top: [0, 0, 1], right: [1, 0, 0] }
  : { iso: [1, 0.8, 1], front: [0, 0, 1], top: [0, 1, 0], right: [1, 0, 0] };

function show(name) {
  if (box.isEmpty()) return;
  const dir = new THREE.Vector3(...directions[name]).normalize();
  const center = box.getCenter(new THREE.Vector3());
  const radius = box.getBoundingSphere(new THREE.Sphere()).radius || 1;
  const distance = radius / Math.sin(THREE.MathUtils.degToRad(camera.fov / 2)) * 1.05;
  // genau von oben: "oben" der Kamera muss quer dazu liegen
  camera.up.copy(Math.abs(dir.dot(up)) > 0.99 ? (zUp ? new THREE.Vector3(0, 1, 0) : new THREE.Vector3(0, 0, -1)) : up);
  camera.position.copy(center).addScaledVector(dir, distance);
  camera.near = distance / 1000;
  camera.far = distance * 100;
  camera.updateProjectionMatrix();
  controls.target.copy(center);
  controls.update();
}

let lastView = 'iso';
document.querySelectorAll('[data-view]').forEach(b => b.addEventListener('click', () => show(lastView = b.dataset.view)));
document.getElementById('fit').addEventListener('click', () => show(lastView));
const edgesButton = document.getElementById('edges');
edgesButton.addEventListener('click', () => {
  edges.visible = !edges.visible;
  edgesButton.classList.toggle('on', edges.visible);
});

// ---------------------------------------------------------------- Teil anklicken: Namen zeigen
const raycaster = new THREE.Raycaster();
let down = null;
renderer.domElement.addEventListener('pointerdown', e => { down = [e.clientX, e.clientY]; });
renderer.domElement.addEventListener('pointerup', e => {
  if (!down || Math.hypot(e.clientX - down[0], e.clientY - down[1]) > 4) return;   // gedreht, nicht geklickt
  const r = renderer.domElement.getBoundingClientRect();
  raycaster.setFromCamera(new THREE.Vector2((e.clientX - r.left) / r.width * 2 - 1, -(e.clientY - r.top) / r.height * 2 + 1), camera);
  const hit = raycaster.intersectObjects(model.children, true)[0];   // GLB: Teile liegen in Gruppen
  highlight(hit?.object ?? null);
});
renderer.domElement.addEventListener('dblclick', e => {
  const r = renderer.domElement.getBoundingClientRect();
  raycaster.setFromCamera(new THREE.Vector2((e.clientX - r.left) / r.width * 2 - 1, -(e.clientY - r.top) / r.height * 2 + 1), camera);
  if (raycaster.intersectObjects(model.children, true).length === 0) show(lastView);
});

let selected = null;
function highlight(mesh) {
  if (selected) selected.material = selected.userData.material;
  selected = mesh;
  if (mesh) {
    mesh.material = new THREE.MeshStandardMaterial({ color: 0x3b82f6, metalness: 0.1, roughness: 0.6, side: THREE.DoubleSide });
    pickEl.textContent = mesh.name || 'Teil ohne Namen';
    pickEl.style.display = 'block';
  } else {
    pickEl.style.display = 'none';
  }
}

// ---------------------------------------------------------------- STEP lesen und aufbauen
const materials = new Map();
function material(rgb) {
  const key = rgb ? rgb.map(v => Math.round(v * 255)).join(',') : 'default';
  if (!materials.has(key)) {
    const color = rgb ? new THREE.Color(rgb[0], rgb[1], rgb[2]) : new THREE.Color(0xb8bec8);
    materials.set(key, new THREE.MeshStandardMaterial({ color, metalness: 0.15, roughness: 0.65, side: THREE.DoubleSide,
      polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1 }));
  }
  return materials.get(key);
}

// Namen der Knoten (Baugruppe > Teil) fuer die Meshes, die sie tragen
function names(node, path, out) {
  const here = node.name ? [...path, node.name] : path;
  for (const i of node.meshes ?? []) out[i] = here.slice(-2).join(' › ');
  for (const c of node.children ?? []) names(c, here, out);
  return out;
}

function build(result) {
  const meshNames = result.root ? names(result.root, [], {}) : {};
  let triangles = 0;
  result.meshes.forEach((m, i) => {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.Float32BufferAttribute(m.attributes.position.array, 3));
    if (m.attributes.normal) g.setAttribute('normal', new THREE.Float32BufferAttribute(m.attributes.normal.array, 3));
    else g.computeVertexNormals();
    g.setIndex(m.index.array);
    triangles += m.index.array.length / 3;

    // Flaechenfarben (brep_faces) als Gruppen, sonst die Farbe des Teils
    const faceColors = (m.brep_faces ?? []).some(f => f.color);
    let mat;
    if (faceColors) {
      const list = [];
      for (const f of m.brep_faces) {
        const fm = material(f.color ?? m.color);
        let k = list.indexOf(fm);
        if (k < 0) { k = list.length; list.push(fm); }
        g.addGroup(f.first * 3, (f.last - f.first + 1) * 3, k);
      }
      mat = list;
    } else {
      mat = material(m.color);
    }
    const mesh = new THREE.Mesh(g, mat);
    mesh.name = meshNames[i] || m.name || '';
    mesh.userData.material = mat;
    model.add(mesh);
  });

  finish(result.meshes.length, triangles);
}

// ---------------------------------------------------------------- 3D-Ansicht (0.55.0): STL (HiCAD) oder GLB (Inventor) direkt
function buildMesh(object) {
  // GLB: Szene mit Teilen und Farben; STL: ein Koerper ohne Farben
  object.updateMatrixWorld(true);
  let triangles = 0, bodies = 0;
  object.traverse(o => {
    if (!o.isMesh) return;
    bodies++;
    triangles += (o.geometry.index ? o.geometry.index.count : o.geometry.attributes.position.count) / 3;
    const mats = Array.isArray(o.material) ? o.material : [o.material];
    for (const m of mats) { m.side = THREE.DoubleSide; m.polygonOffset = true; m.polygonOffsetFactor = 1; m.polygonOffsetUnits = 1; }
    o.name = [o.parent?.name, o.name].filter(n => n && !/^mesh_?\d*$/i.test(n)).slice(-2).join(' › ');
    o.userData.material = o.material;
  });
  model.add(object);
  finish(bodies, triangles);
}

function finish(bodies, triangles) {
  box = new THREE.Box3().setFromObject(model);
  // Kanten machen das Modell lesbar wie im CAD; bei sehr grossen Modellen kosten sie zu viel (Speicher, Zeit)
  if (triangles < 800000) {
    const lineMat = new THREE.LineBasicMaterial({ color: 0x30343b, transparent: true, opacity: 0.55 });
    model.updateMatrixWorld(true);
    model.traverse(mesh => {
      if (!mesh.isMesh) return;
      const line = new THREE.LineSegments(new THREE.EdgesGeometry(mesh.geometry, 25), lineMat);
      line.matrixAutoUpdate = false;
      line.matrix.copy(mesh.matrixWorld);
      edges.add(line);
    });
  } else {
    edges.visible = false;
    edgesButton.classList.remove('on');
    edgesButton.disabled = true;
    edgesButton.title = 'Bei sehr großen Modellen ohne Kanten';
  }

  const size = box.getSize(new THREE.Vector3());
  infoEl.textContent = `${bodies} Körper · ${Math.round(triangles).toLocaleString('de-DE')} Dreiecke · ` +
    `${Math.round(size.x).toLocaleString('de-DE')} × ${Math.round(size.y).toLocaleString('de-DE')} × ${Math.round(size.z).toLocaleString('de-DE')} mm`;
  infoEl.classList.remove('hidden');
  document.getElementById('bar').classList.remove('hidden');
  show('iso');
}

async function load() {
  if (!fileUrl) { status('Keine Datei angegeben.', true); return; }
  try {
    const kind = decodeURIComponent(fileUrl).toLowerCase().match(/\.(stl|glb|gltf)$/)?.[1];
    status(kind ? '3D-Ansicht wird geladen …' : 'STEP wird geladen …');
    const response = await fetch(fileUrl);
    if (!response.ok) throw new Error(`Datei nicht lesbar (${response.status})`);
    if (kind) {
      // leichtes Netz: ohne OpenCascade, ohne Web Worker - auch grosse Hallen in Sekunden
      const data = await response.arrayBuffer();
      status(`3D-Ansicht wird aufgebaut (${(data.byteLength / 1048576).toFixed(1).replace('.', ',')} MB) …`);
      if (kind === 'stl') {
        const { STLLoader } = await import('./lib/STLLoader.js');
        const geometry = new STLLoader().parse(data);
        const mesh = new THREE.Mesh(geometry, geometry.hasColors
          ? new THREE.MeshStandardMaterial({ vertexColors: true, metalness: 0.15, roughness: 0.65 })
          : material(null));
        buildMesh(mesh);
      } else {
        const { GLTFLoader } = await import('./lib/GLTFLoader.js');
        const gltf = await new GLTFLoader().parseAsync(data, '');
        gltf.scene.scale.setScalar(1000);   // glTF rechnet in Metern, die Ansicht (Masse, STEP, STL) in Millimetern
        buildMesh(gltf.scene);
      }
      status('');
      return;
    }
    const buffer = new Uint8Array(await response.arrayBuffer());
    status(`STEP wird gelesen (${(buffer.length / 1048576).toFixed(1).replace('.', ',')} MB) … das kann bei großen Baugruppen etwas dauern.`);
    const started = performance.now();
    // eigener Worker (0.54.1): meldet Fehler zurueck, statt bei zu wenig Speicher still stehen zu bleiben
    const worker = new Worker('./occt-worker.js');
    const result = await new Promise((resolve, reject) => {
      worker.onmessage = ev => ev.data?.error ? reject(new Error(ev.data.error)) : resolve(ev.data?.result);
      worker.onerror = ev => reject(new Error(ev.message || 'Fehler beim Lesen'));
      worker.onmessageerror = () => reject(new Error('Ergebnis zu groß für die Übergabe an die Ansicht'));
      worker.postMessage({ format: 'step', buffer, params: { linearUnit: 'millimeter', linearDeflectionType: 'bounding_box_ratio', linearDeflection: 0.001, angularDeflection: 0.5 } }, [buffer.buffer]);
    });
    worker.terminate();
    if (!result?.success || !result.meshes?.length) { status('Die STEP-Datei enthält keine darstellbare Geometrie.', true); return; }
    build(result);
    status('');
    console.log(`STEP gelesen in ${Math.round(performance.now() - started)} ms`);
  } catch (e) {
    const text = String(e?.message ?? e);
    status(/Speicher|memory|allocat/i.test(text)
      ? 'Das Modell ist zu groß für die 3D-Ansicht im Explorer (' + text + '). Bitte im CAD-Programm ansehen.'
      : '3D-Ansicht nicht möglich: ' + text, true);
  }
}
load();
