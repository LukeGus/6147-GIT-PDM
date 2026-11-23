import { Maximize, Scissors } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { Button, Notice } from "../ui";
import { PreviewScene, type Axis } from "./scene";

// 3D preview of a GLB: orbit, fit and section plane.
export default function Viewer({ url, pngUrl }: { url: string; pngUrl?: string | null }) {
  const host = useRef<HTMLDivElement>(null);
  const scene = useRef<PreviewScene | null>(null);
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [axis, setAxis] = useState<Axis | null>(null);
  const [at, setAt] = useState(50);
  const [flip, setFlip] = useState(false);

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
      >
        {state === "loading" && <div className="viewer-hint">Loading the 3D view</div>}
      </div>
      <div className="viewer-tools">
        <Button icon={Maximize} onClick={() => scene.current?.fit()} disabled={state !== "ready"}>
          Fit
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
