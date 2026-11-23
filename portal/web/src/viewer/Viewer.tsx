import { Maximize, Ruler, Scissors } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { Button, Notice } from "../ui";
import { PreviewScene, type Axis } from "./scene";

// 3D preview of a GLB: orbit, fit, section plane and measure distance.
export default function Viewer({ url, pngUrl }: { url: string; pngUrl?: string | null }) {
  const host = useRef<HTMLDivElement>(null);
  const scene = useRef<PreviewScene | null>(null);
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [axis, setAxis] = useState<Axis | null>(null);
  const [at, setAt] = useState(50);
  const [flip, setFlip] = useState(false);
  const [measuring, setMeasuring] = useState(false);
  const [measure, setMeasure] = useState<{ mm: number | null; points: number }>({ mm: null, points: 0 });
  const down = useRef<{ x: number; y: number } | null>(null);

  useEffect(() => {
    if (!host.current) return;
    let s: PreviewScene;
    try {
      s = new PreviewScene(host.current);
    } catch {
      setState("error");
      return;
    }
    scene.current = s;
    const accent = getComputedStyle(document.documentElement).getPropertyValue("--accent").trim();
    if (accent) s.accent.set(accent);
    s.onMeasure = (mm, points) => setMeasure({ mm, points });
    s.load(url).then(
      () => setState("ready"),
      () => setState("error"),
    );
    return () => {
      s.dispose();
      scene.current = null;
    };
  }, [url]);

  useEffect(() => {
    scene.current?.section(axis, at / 100, flip);
  }, [axis, at, flip, state]);

  useEffect(() => {
    if (!measuring) scene.current?.clearMeasure();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && measuring) setMeasuring(false);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [measuring]);

  if (state === "error")
    return pngUrl ? (
      <div className="card-body">
        <img className="viewer-img" src={pngUrl} alt="Picture of the part" />
        <p className="muted small center">The 3D view did not load on this device, so this is the picture instead.</p>
      </div>
    ) : (
      <div className="card-body">
        <Notice kind="warning" title="The 3D view did not load">
          <p>This device may not support 3D in the browser. Try another browser or computer.</p>
        </Notice>
      </div>
    );

  return (
    <div>
      <div
        ref={host}
        className="viewer"
        data-state={state}
        aria-label="3D view. Drag to turn, scroll or pinch to zoom, right drag to move."
        role="img"
        onPointerDown={(e) => (down.current = { x: e.clientX, y: e.clientY })}
        onPointerUp={(e) => {
          const d = down.current;
          down.current = null;
          if (!measuring || !d || Math.hypot(e.clientX - d.x, e.clientY - d.y) > 4) return;
          scene.current?.pick(e.clientX, e.clientY);
        }}
      >
        {state === "loading" && <div className="viewer-hint">Loading the 3D view</div>}
        {state === "ready" && measuring && (
          <div className="viewer-hint" aria-live="polite">
            {measure.points === 2 && measure.mm != null
              ? `Distance: ${measure.mm.toFixed(measure.mm < 100 ? 2 : 1)} mm. Click again to start over.`
              : measure.points === 1
                ? "Now click the second point."
                : "Click two points on the part."}
          </div>
        )}
      </div>
      <div className="viewer-tools">
        <Button icon={Maximize} onClick={() => scene.current?.fit()} disabled={state !== "ready"}>
          Fit
        </Button>
        <Button
          icon={Ruler}
          kind={measuring ? "primary" : "secondary"}
          aria-pressed={measuring}
          onClick={() => setMeasuring((m) => !m)}
          disabled={state !== "ready"}
        >
          {measuring ? "Stop measuring" : "Measure"}
        </Button>
        <Button
          icon={Scissors}
          kind={axis ? "primary" : "secondary"}
          aria-pressed={axis != null}
          onClick={() => setAxis((a) => (a ? null : "x"))}
          disabled={state !== "ready"}
        >
          {axis ? "Stop cutting" : "Section"}
        </Button>
        {axis && (
          <>
            <label className="range">
              <span className="visually-hidden">Cut along</span>
              <select className="select" value={axis} onChange={(e) => setAxis(e.target.value as Axis)} aria-label="Cut along axis">
                <option value="x">X</option>
                <option value="y">Y</option>
                <option value="z">Z</option>
              </select>
            </label>
            <label className="range">
              <span className="small muted">Where</span>
              <input type="range" min={0} max={100} value={at} onChange={(e) => setAt(Number(e.target.value))} aria-label="Where to cut" />
            </label>
            <label className="check">
              <input type="checkbox" checked={flip} onChange={(e) => setFlip(e.target.checked)} />
              Flip side
            </label>
          </>
        )}
      </div>
    </div>
  );
}
