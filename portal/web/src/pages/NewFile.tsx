import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Download, Upload } from "lucide-react";
import { useEffect, useState } from "react";
import { useSearchParams } from "react-router";
import { api, withRepo } from "../api/client";
import { useSearch, useSubsystems } from "../api/hooks";
import type { FileSummary } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, ButtonLink, Card, CopyButton, errorText, Input, Notice, PartNumber, Select, Skeleton } from "../ui";

type NewKind = "part" | "assembly" | "drawing";
type Made = { number: string; fileName: string; folder: string; download: string };

function ModelPicker({ value, onPick }: { value: FileSummary | null; onPick: (f: FileSummary | null) => void }) {
  const [text, setText] = useState("");
  const [q, setQ] = useState("");
  useEffect(() => {
    const t = setTimeout(() => setQ(text.trim()), 200);
    return () => clearTimeout(t);
  }, [text]);
  const hits = useSearch(q);
  if (value)
    return (
      <div className="line">
        <PartNumber value={value.number} />
        <span>{value.description ?? value.name}</span>
        <Button kind="ghost" onClick={() => onPick(null)}>Pick another</Button>
      </div>
    );
  return (
    <div className="stack-tight">
      <Input label="Part the drawing shows" placeholder="Number or name" value={text} onChange={(e) => setText(e.target.value)} />
      {q && hits.data && (
        <ul className="list">
          {hits.data.filter((h) => (h.file.kind === "part" || h.file.kind === "assembly") && h.file.number).slice(0, 6).map((h) => (
            <li key={h.file.id}>
              <div className="grow line">
                <PartNumber value={h.file.number} />
                <span className="ellipsis">{h.file.description ?? h.file.name}</span>
              </div>
              <Button onClick={() => onPick(h.file)}>Pick</Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function NewFilePage() {
  const subs = useSubsystems();
  const qc = useQueryClient();
  const [params] = useSearchParams();
  const folder = params.get("folder")?.replace(/\/+$/, "") || null;
  const [kind, setKind] = useState<NewKind>("part");
  const [sub, setSub] = useState("");
  const [name, setName] = useState("");
  const [model, setModel] = useState<FileSummary | null>(null);
  const [made, setMade] = useState<Made | null>(null);

  // Opened from a folder in Browse: pick the subsystem that folder belongs to.
  useEffect(() => {
    if (!folder || !subs.data || sub) return;
    const f = folder.toLowerCase();
    const hit = subs.data
      .filter((s) => s.folder && (f === s.folder.toLowerCase() || f.startsWith(s.folder.toLowerCase() + "/")))
      .sort((a, b) => b.folder.length - a.folder.length)[0];
    if (hit) setSub(hit.code);
  }, [folder, subs.data, sub]);

  const create = useMutation({
    mutationFn: () => api<Made>(withRepo("/new-file"), { method: "POST", json: { kind, subsystem: sub, name: name.trim() } }),
    onSuccess: (r) => {
      setMade(r);
      qc.invalidateQueries({ queryKey: ["myNumbers"] });
      // Starts the download of the empty file, already named.
      const a = document.createElement("a");
      a.href = r.download;
      a.download = r.fileName;
      a.click();
    },
  });

  const word = kind === "assembly" ? "assembly" : kind === "drawing" ? "drawing" : "part";
  const drawingName = model?.number && name.trim() ? `${model.number} ${name.trim()}.SLDDRW` : "";
  const checkInLink = `/check-in${folder || made?.folder ? `?folder=${encodeURIComponent(folder ?? made!.folder)}` : ""}`;
  const reset = () => {
    setMade(null);
    setName("");
    create.reset();
  };

  return (
    <div className="narrow">
      <PageHead title="New file" sub={folder ? `In ${folder}` : undefined} />
      <Card>
        {made ? (
          <div className="card-body stack">
            <PartNumber value={made.number} big copy />
            <p>
              Your new {word} <span className="mono">{made.fileName}</span> is downloading. Open it in SOLIDWORKS, build it, press Save, then check it in.
            </p>
            <div className="btn-row">
              <a className="btn" href={made.download} download={made.fileName}>
                <Download className="icon" strokeWidth={1.75} aria-hidden="true" /> Download again
              </a>
              <Button kind="ghost" onClick={reset}>Make another</Button>
              <ButtonLink to={checkInLink} kind="primary" icon={Upload}>Go to Check in</ButtonLink>
            </div>
          </div>
        ) : (
          <div className="form">
            <Select label="What are you making?" value={kind} onChange={(e) => { setKind(e.target.value as NewKind); setModel(null); }}>
              <option value="part">Part</option>
              <option value="assembly">Assembly</option>
              <option value="drawing">Drawing</option>
            </Select>
            {kind === "drawing" ? (
              <ModelPicker value={model} onPick={setModel} />
            ) : subs.isPending ? (
              <Skeleton rows={1} />
            ) : (
              <Select label="Subsystem" value={sub} onChange={(e) => setSub(e.target.value)}>
                <option value="">Pick one</option>
                {subs.data?.map((s) => (
                  <option key={s.code} value={s.code}>
                    {s.code} {s.name}
                  </option>
                ))}
              </Select>
            )}
            <Input label="Name" value={name} maxLength={80} placeholder="Bracket" onChange={(e) => setName(e.target.value)} />
            {create.isError && <Notice kind="error" title="That did not work"><p>{errorText(create.error)}</p></Notice>}
            {kind === "drawing" ? (
              drawingName && (
                <Notice title="Make it from the part">
                  <p>Open the part in SOLIDWORKS and choose File, Make Drawing from Part. Save it with this name, then check it in:</p>
                  <p className="line">
                    <span className="mono">{drawingName}</span>
                    <CopyButton text={drawingName.replace(/\.SLDDRW$/, "")} label="Copy the name" />
                  </p>
                </Notice>
              )
            ) : (
              <div className="btn-row">
                <Button kind="primary" icon={Download} disabled={!sub || !name.trim() || create.isPending} onClick={() => create.mutate()}>
                  {create.isPending ? "Making it" : `Download new ${word}`}
                </Button>
              </div>
            )}
          </div>
        )}
      </Card>
    </div>
  );
}
