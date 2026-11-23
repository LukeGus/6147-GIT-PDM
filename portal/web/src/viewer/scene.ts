import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";

export type Axis = "x" | "y" | "z";

// Everything the 3D preview does, without React. One instance per canvas.
export class PreviewScene {
  readonly renderer: THREE.WebGLRenderer;
  readonly scene = new THREE.Scene();
  readonly camera = new THREE.PerspectiveCamera(45, 1, 0.001, 1000);
  readonly controls: OrbitControls;
  private model: THREE.Object3D | null = null;
  private box = new THREE.Box3();
  private plane = new THREE.Plane(new THREE.Vector3(-1, 0, 0), 0);
  private ray = new THREE.Raycaster();
  private picks: THREE.Vector3[] = [];
  private marks = new THREE.Group();
  private frame = 0;
  private resize: ResizeObserver;
  private dirty = true;
  accent = new THREE.Color("#ffd105");
  onMeasure: (mm: number | null, points: number) => void = () => {};

  constructor(private host: HTMLElement) {
    this.renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
    this.renderer.localClippingEnabled = true;
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    host.appendChild(this.renderer.domElement);
    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.addEventListener("change", () => (this.dirty = true));
    this.scene.add(new THREE.HemisphereLight(0xffffff, 0x444444, 2));
    const key = new THREE.DirectionalLight(0xffffff, 2);
    key.position.set(1, 2, 3);
    this.camera.add(key);
    this.scene.add(this.camera);
    this.scene.add(this.marks);
    this.resize = new ResizeObserver(() => this.fitCanvas());
    this.resize.observe(host);
    this.fitCanvas();
    const loop = () => {
      this.frame = requestAnimationFrame(loop);
      const moved = this.controls.update();
      if (moved || this.dirty) {
        this.renderer.render(this.scene, this.camera);
        this.dirty = false;
      }
    };
    loop();
  }

  private fitCanvas() {
    const w = this.host.clientWidth || 1;
    const h = this.host.clientHeight || 1;
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    this.dirty = true;
  }

  async load(url: string) {
    const gltf = await new GLTFLoader().loadAsync(url);
    this.model = gltf.scene;
    this.model.traverse((o) => {
      const m = o as THREE.Mesh;
      if (!m.isMesh) return;
      const mats = Array.isArray(m.material) ? m.material : [m.material];
      for (const mat of mats) {
        mat.clippingPlanes = [];
        mat.clipShadows = true;
        mat.side = THREE.DoubleSide;
      }
    });
    this.scene.add(this.model);
    this.box.setFromObject(this.model);
    this.fit();
  }

  get size() {
    return this.box.getSize(new THREE.Vector3());
  }

  fit() {
    if (!this.model) return;
    const size = this.box.getSize(new THREE.Vector3());
    const center = this.box.getCenter(new THREE.Vector3());
    const radius = Math.max(size.length() / 2, 1e-4);
    const dist = radius / Math.sin(THREE.MathUtils.degToRad(this.camera.fov / 2));
    const dir = new THREE.Vector3(1, 0.8, 1.2).normalize();
    this.camera.position.copy(center).addScaledVector(dir, dist);
    this.camera.near = dist / 100;
    this.camera.far = dist * 100;
    this.camera.updateProjectionMatrix();
    this.controls.target.copy(center);
    this.controls.update();
    this.dirty = true;
  }

  // Cuts the model at a fraction (0 to 1) along an axis. Null turns the cut off.
  section(axis: Axis | null, at = 0.5, flip = false) {
    if (!this.model) return;
    const planes = axis ? [this.plane] : [];
    if (axis) {
      const n = new THREE.Vector3(axis === "x" ? 1 : 0, axis === "y" ? 1 : 0, axis === "z" ? 1 : 0).multiplyScalar(flip ? 1 : -1);
      const lo = this.box.min[axis];
      const hi = this.box.max[axis];
      const pos = lo + (hi - lo) * at;
      this.plane.normal.copy(n);
      this.plane.constant = flip ? -pos : pos;
    }
    this.model.traverse((o) => {
      const m = o as THREE.Mesh;
      if (!m.isMesh) return;
      for (const mat of Array.isArray(m.material) ? m.material : [m.material]) {
        mat.clippingPlanes = planes;
        mat.needsUpdate = true;
      }
    });
    this.dirty = true;
  }

  // Picks a point on the model under the pointer. Two points give a distance.
  pick(clientX: number, clientY: number) {
    if (!this.model) return;
    const r = this.renderer.domElement.getBoundingClientRect();
    const ndc = new THREE.Vector2(((clientX - r.left) / r.width) * 2 - 1, -((clientY - r.top) / r.height) * 2 + 1);
    this.ray.setFromCamera(ndc, this.camera);
    const hits = this.ray.intersectObject(this.model, true).filter((h) => {
      const mats = (h.object as THREE.Mesh).material;
      const planes = (Array.isArray(mats) ? mats[0] : mats)?.clippingPlanes ?? [];
      return planes.every((p) => p.distanceToPoint(h.point) >= 0);
    });
    if (hits.length === 0) return;
    if (this.picks.length >= 2) this.clearMeasure();
    this.picks.push(hits[0].point.clone());
    const dotSize = Math.max(this.size.length() / 150, 1e-4);
    const dot = new THREE.Mesh(new THREE.SphereGeometry(dotSize, 16, 12), new THREE.MeshBasicMaterial({ color: this.accent, depthTest: false }));
    dot.renderOrder = 10;
    dot.position.copy(hits[0].point);
    this.marks.add(dot);
    if (this.picks.length === 2) {
      const geo = new THREE.BufferGeometry().setFromPoints(this.picks);
      const line = new THREE.Line(geo, new THREE.LineBasicMaterial({ color: this.accent, depthTest: false }));
      line.renderOrder = 10;
      this.marks.add(line);
      // GLB files are in meters.
      this.onMeasure(this.picks[0].distanceTo(this.picks[1]) * 1000, 2);
    } else {
      this.onMeasure(null, 1);
    }
    this.dirty = true;
  }

  clearMeasure() {
    this.picks = [];
    for (const c of [...this.marks.children]) {
      this.marks.remove(c);
      const m = c as THREE.Mesh;
      m.geometry?.dispose();
      (m.material as THREE.Material)?.dispose();
    }
    this.onMeasure(null, 0);
    this.dirty = true;
  }

  dispose() {
    cancelAnimationFrame(this.frame);
    this.resize.disconnect();
    this.controls.dispose();
    this.scene.traverse((o) => {
      const m = o as THREE.Mesh;
      m.geometry?.dispose();
      const mats = m.material ? (Array.isArray(m.material) ? m.material : [m.material]) : [];
      for (const mat of mats) mat.dispose();
    });
    this.renderer.dispose();
    this.renderer.domElement.remove();
  }
}
