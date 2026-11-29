import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Download, Hash, Upload } from "lucide-react";
import { useEffect, useState } from "react";
import { useSearchParams } from "react-router";
import { api } from "../api/client";
import { useSearch, useSubsystems, useTemplates } from "../api/hooks";
import type { FileSummary, NumberReservation } from "../api/types";
import { PageHead } from "../layout/Shell";
import { ButtonLink, Button, Card, CopyButton, errorText, Icon, Input, Notice, PartNumber, Select, Skeleton } from "../ui";

type NewKind = "part" | "assembly" | "drawing";
const EXT: Record<NewKind, string> = { part: ".SLDPRT", assembly: ".SLDASM", drawing: ".SLDDRW" };
const WORDS: Record<NewKind, string> = { part: "part", assembly: "assembly", drawing: "drawing" };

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
      <Input label="Part or assembly the drawing shows" placeholder="Number or name" value={text} onChange={(e) => setText(e.target.value)} />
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
  const templates = useTemplates();
  const qc = useQueryClient();
  const [params] = useSearchParams();
  const folder = params.get("folder")?.replace(/\/+$/, "") || null;
  const [kind, setKind] = useState<NewKind>("part");
  const [sub, setSub] = useState("");
  // Opened from a folder in Browse: pick the subsystem whose folder holds it.
  useEffect(() => {
    if (!folder || !subs.data || sub) return;
    const hit = subs.data
      .filter((s) => s.folder && (folder.toLowerCase() === s.folder.toLowerCase() || folder.toLowerCase().startsWith(s.folder.toLowerCase() + "/")))
      .sort((a, b) => b.folder.length - a.folder.length)[0];
    if (hit) setSub(hit.code);
  }, [folder, subs.data, sub]);
  const [description, setDescription] = useState("");
  const [model, setModel] = useState<FileSummary | null>(null);
  const [result, setResult] = useState<{ number: string; folder: string } | null>(null);

  const reserve = useMutation({
    mutationFn: () => api<NumberReservation>("/numbers", { method: "POST", json: { subsystem: sub, kind, description: description.trim() } }),
    onSuccess: (r) => {
      setResult({ number: r.number, folder: folder ?? subs.data?.find((s) => s.code === r.subsystem)?.folder ?? "" });
      qc.invalidateQueries({ queryKey: ["myNumbers"] });
    },
  });

  const reset = () => {
    setResult(null);
    reserve.reset();
  };
  const template = templates.data?.find((t) => t.kind === kind);
  const desc = description.trim();
  const fileName = result ? `${result.number} ${desc}${EXT[kind]}` : model ? `${model.number} ${desc}${EXT[kind]}` : "";
  const ready = kind === "drawing" ? !!model && !!desc : !!sub && !!desc;

  const go = () => {
    if (kind === "drawing" && model) setResult({ number: model.number!, folder: folder ?? model.path.split("/").slice(0, -1).join("/") });
    else reserve.mutate();
  };

  return (
    <>
      <PageHead title="New file" sub={folder ? `For the folder ${folder}. Get a part number and the team template, then save your file with the right name.` : "Get a part number and the team template, then save your file with the right name."} />
      <div className="narrow">
        <Card title={result ? "Your new file" : "What are you making?"}>
          {!result ? (
            <div className="form">
              <Select label="Type" value={kind} onChange={(e) => { setKind(e.target.value as NewKind); setModel(null); }}>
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
              <Input label="Name" value={description} maxLength={80} onChange={(e) => setDescription(e.target.value)}
                help="Short words for what it is, for example Bracket or Intake Roller Plate. It goes after the number." />
              {reserve.isError && <Notice kind="error" title="Could not get a number"><p>{errorText(reserve.error)}</p></Notice>}
              <div className="btn-row">
                <Button kind="primary" icon={Hash} disabled={!ready || reserve.isPending} onClick={go}>
                  {kind === "drawing" ? "Show the drawing name" : reserve.isPending ? "Getting a number" : "Get part number"}
                </Button>
              </div>
            </div>
          ) : (
            <div className="card-body stack">
              <PartNumber value={result.number} big copy />
              <div className="stack-tight">
                <span className="small muted">Save it with exactly this name</span>
                <p className="line">
                  <span className="mono">{fileName}</span>
                  <CopyButton text={fileName.replace(/\.[^.]+$/, "")} label="Copy the name" />
                </p>
                {result.folder && <span className="small muted">It goes in the folder {result.folder}.</span>}
              </div>
              <ol className="steps">
                {kind === "drawing" ? (
                  <>
                    <li>Open the {model?.kind ?? "part"} {model?.number} in SOLIDWORKS. Download it from its page if you do not have it.</li>
                    <li>Choose File, Make Drawing from Part, and pick the team drawing template{template ? ` (${template.name})` : ""}.</li>
                  </>
                ) : (
                  <li>Download the team template below and double click it. SOLIDWORKS opens a new {WORDS[kind]}.</li>
                )}
                <li>Build it. You can save as often as you like.</li>
                <li>Choose File, Save As, and paste the name above. Keep the {EXT[kind]} type.</li>
                <li>Go to Check in and drop the file there. Check the folder, fill in the data card, and check it in.</li>
              </ol>
              <div className="btn-row">
                {template && (
                  <a className="btn" href={`/api/files/${template.fileId}/download`} download>
                    <Icon icon={Download} /> Download the {WORDS[kind]} template
                  </a>
                )}
                <ButtonLink to={result.folder ? `/check-in?folder=${encodeURIComponent(result.folder)}` : "/check-in"} kind="primary" icon={Upload}>Go to Check in</ButtonLink>
                <Button kind="ghost" onClick={reset}>Make another</Button>
              </div>
              {!template && templates.isSuccess && (
                <p className="muted small">The vault has no {WORDS[kind]} template yet. Use File, New in SOLIDWORKS and ask an admin about templates.</p>
              )}
            </div>
          )}
        </Card>
      </div>
    </>
  );
}
