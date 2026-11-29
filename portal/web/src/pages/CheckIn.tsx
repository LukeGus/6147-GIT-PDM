import { useQueryClient } from "@tanstack/react-query";
import { Check, CircleAlert, FileUp, Upload } from "lucide-react";
import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { api, withRepo } from "../api/client";
import { refreshWork, useCardRules, useFolders, useMaterialChoices, useMe, useMine, useSubsystems } from "../api/hooks";
import type { Card as CardData, CheckInResult, Inspect, StagedItem } from "../api/types";
import { uploadFiles } from "../api/upload";
import { PageHead } from "../layout/Shell";
import { bytes, plainName } from "../lib/time";
import { Button, Card, DropZone, EmptyState, errorText, Icon, Input, LoadError, Notice, PartNumber, Select, Skeleton, StatusBadge, TextArea } from "../ui";
import { CardEditor } from "../work/CardEditor";

// What the student set for one uploaded file.
type Entry = { include: boolean; card: CardData; folder: string; name: string; subsystem: string };

function Problems({ item }: { item: StagedItem }) {
  const bad = item.checks.filter((c) => !c.ok);
  if (bad.length === 0)
    return (
      <p className="line small c-success">
        <Icon icon={Check} /> Looks good.
      </p>
    );
  return (
    <ul className="checks">
      {bad.map((c, i) => (
        <li key={i} className="c-danger small">
          <Icon icon={CircleAlert} />
          <span>{c.text}</span>
        </li>
      ))}
    </ul>
  );
}

export function CheckInPage() {
  const me = useMe();
  const mine = useMine();
  const rules = useCardRules();
  const folders = useFolders();
  const subs = useSubsystems();
  const materials = useMaterialChoices();
  const qc = useQueryClient();
  const [params] = useSearchParams();
  const targetFolder = params.get("folder");
  const [inspect, setInspect] = useState<Inspect | null>(null);
  const [progress, setProgress] = useState<number | null>(null);
  const [uploadError, setUploadError] = useState<string | null>(null);
  const [entries, setEntries] = useState<Record<string, Entry>>({});
  const [comment, setComment] = useState("");
  const [keep, setKeep] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<CheckInResult | null>(null);

  const staged = inspect?.files ?? [];
  const checkedOut = inspect?.checkedOut ?? mine.data?.checkedOut ?? [];
  const waiting = checkedOut.filter((m) => !m.uploaded);
  const setEntry = (key: string, e: Entry) => setEntries((all) => ({ ...all, [key]: e }));
  const folderOf = (code: string) => subs.data?.find((s) => s.code === code)?.folder ?? "";

  const add = async (files: File[]) => {
    setUploadError(null);
    setDone(null);
    setError(null);
    setProgress(0);
    try {
      const result = await uploadFiles<Inspect>(withRepo("/checkin/upload"), files, setProgress);
      setInspect(result);
      const next: Record<string, Entry> = {};
      for (const f of result.files) {
        if (!f.card) continue;
        next[f.name] = {
          include: f.role !== "blocked" && f.checks.every((c) => c.ok),
          card: f.card,
          folder: f.role === "new" ? targetFolder || f.folder || "" : f.folder ?? "",
          name: f.card.properties.Name ?? "",
          subsystem: "",
        };
      }
      setEntries(next);
    } catch (e) {
      setUploadError(errorText(e));
    } finally {
      setProgress(null);
    }
  };

  const picked = staged.filter((f) => f.role !== "blocked" && entries[f.name]?.include);
  const missing = picked.filter((f) => {
    const e = entries[f.name];
    return f.role === "new" && (!e.folder || !e.name.trim() || (!f.number && !e.subsystem));
  });

  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      const items = picked.map((f) => {
        const e = entries[f.name];
        const card = f.role === "new" ? { ...e.card, properties: { ...e.card.properties, Name: e.name.trim() } } : e.card;
        return f.role === "new"
          ? { name: f.name, fileId: null, folder: e.folder, card, subsystem: f.number ? null : e.subsystem, newName: f.number ? null : e.name.trim() }
          : { name: f.name, fileId: f.fileId, folder: null, card };
      });
      const result = await api<CheckInResult>(withRepo("/checkin"), {
        method: "POST",
        json: { uploadId: inspect?.uploadId ?? null, items, comment: comment.trim(), keepCheckedOut: keep },
      });
      setDone(result);
      setInspect(null);
      setEntries({});
      setComment("");
      await refreshWork(qc);
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  };

  if (mine.isPending || rules.isPending || me.isPending)
    return (
      <>
        <PageHead title="Check in" />
        <Card><Skeleton rows={6} /></Card>
      </>
    );
  if (mine.isError) return <Card><LoadError error={mine.error} retry={mine.refetch} /></Card>;
  if (rules.isError) return <Card><LoadError error={rules.error} retry={rules.refetch} /></Card>;

  const canSend = picked.length > 0 && missing.length === 0 && comment.trim().length > 0 && !busy;
  const folderList = folders.data ?? [];

  return (
    <div className="narrow stack">
      <PageHead title="Check in" sub="Send files you saved in SOLIDWORKS to the vault: changes to your check outs, or new files." />
      {done && (
        <Notice title={done.files.length === 1 ? "Checked in 1 file" : `Checked in ${done.files.length} files`}>
          <ul className="steps">
            {done.files.map((f) => (
              <li key={f.path}>{f.fileId ? <Link to={`/files/${f.fileId}`}>{f.path.split("/").pop()}</Link> : f.path}</li>
            ))}
          </ul>
        </Notice>
      )}
      <div className="stack">
        <Card>
          <div className="card-body stack">
            <DropZone onFiles={add} disabled={progress !== null || busy || !me.data?.canWork} title="Drop your saved files here"
              accept=".sldprt,.sldasm,.slddrw,.zip,.SLDPRT,.SLDASM,.SLDDRW,.ZIP">
              Save in SOLIDWORKS first (File, Save All for an assembly). Keep the file names. A Pack and Go zip works too.
            </DropZone>
            {progress !== null && (
              <div className="stack-tight" aria-live="polite">
                <span className="small muted">{progress < 1 ? `Uploading ${Math.round(progress * 100)}%` : "Checking your files"}</span>
                <div className="progress"><span style={{ width: `${Math.round(progress * 100)}%` }} /></div>
              </div>
            )}
            {uploadError && <Notice kind="error" title="The upload did not work"><p>{uploadError}</p></Notice>}
            {waiting.length > 0 && !inspect && (
              <p className="muted small">
                You have checked out: {waiting.map((m, i) => (
                  <span key={m.fileId}>{i > 0 && ", "}<Link to={`/files/${m.fileId}`}>{plainName(m.name, m.number)}</Link></span>
                ))}. Drop their saved files here to check them in.
              </p>
            )}
          </div>
          {staged.map((f) => {
            const e = entries[f.name];
            return (
              <div key={f.name} className="check-file">
                <div className="check-head">
                  {f.number && <PartNumber value={f.number} />}
                  <strong>{plainName(f.name, f.number)}</strong>
                  <span className="muted small">{bytes(f.size)}{f.fromZip ? `, from ${f.fromZip}` : ""}</span>
                  {f.role === "blocked" ? (
                    <StatusBadge kind="theirs">Cannot check in</StatusBadge>
                  ) : (
                    <span className="small">{f.role === "new" ? "New file" : "Your changes"}</span>
                  )}
                </div>
                <Problems item={f} />
                {f.role !== "blocked" && e && (
                  <>
                    <label className="line">
                      <input type="checkbox" checked={e.include} onChange={(ev) => setEntry(f.name, { ...e, include: ev.target.checked })} />
                      Check in this file
                    </label>
                    {e.include && f.role === "new" && (
                      <div className="card-grid">
                        <Input label="Name" value={e.name} maxLength={80} onChange={(ev) => setEntry(f.name, { ...e, name: ev.target.value })}
                          help={f.number ? undefined : "The file is saved as its new number and this name."} />
                        {!f.number && (
                          <Select label="Subsystem" value={e.subsystem}
                            onChange={(ev) => {
                              const code = ev.target.value;
                              const keepFolder = e.folder && e.folder !== folderOf(e.subsystem);
                              setEntry(f.name, { ...e, subsystem: code, folder: keepFolder ? e.folder : folderOf(code) });
                            }}>
                            <option value="">Pick one</option>
                            {subs.data?.map((s) => <option key={s.code} value={s.code}>{s.code} {s.name}</option>)}
                          </Select>
                        )}
                        <Select label="Folder" value={e.folder} onChange={(ev) => setEntry(f.name, { ...e, folder: ev.target.value })}>
                          <option value="">Pick a folder</option>
                          {e.folder && !folderList.includes(e.folder) && <option value={e.folder}>{e.folder}</option>}
                          {folderList.map((p) => <option key={p} value={p}>{p}</option>)}
                        </Select>
                      </div>
                    )}
                    {e.include && rules.data && (
                      <CardEditor kind={f.kind} card={e.card} rules={rules.data} materials={materials.data ?? []} hideName={f.role === "new"}
                        onChange={(c) => setEntry(f.name, { ...e, card: c })} />
                    )}
                  </>
                )}
              </div>
            );
          })}
        </Card>
        {!inspect && checkedOut.length === 0 && (
          <Card>
            <EmptyState icon={FileUp} title="Nothing checked out">
              To change a file, open it and choose Check out. New files can be dropped above at any time.
            </EmptyState>
          </Card>
        )}
        {staged.length > 0 && (
          <Card>
            <div className="form">
              <TextArea label="What did you change?" value={comment} onChange={(ev) => setComment(ev.target.value)} maxLength={500}
                help="Teammates see this in History, for example: Moved the bolt holes 2 mm out." />
              {picked.some((f) => f.role === "update") && (
                <label className="line">
                  <input type="checkbox" checked={keep} onChange={(ev) => setKeep(ev.target.checked)} />
                  Keep my files checked out, I am not done yet
                </label>
              )}
              {missing.length > 0 && <p className="muted small">Pick a name, subsystem and folder for each new file.</p>}
              {error && (
                <Notice kind="error" title="The check in did not go through">
                  {error.split("\n").map((l, i) => <p key={i}>{l}</p>)}
                </Notice>
              )}
              <div className="btn-row">
                <Button kind="primary" icon={Upload} disabled={!canSend} onClick={submit}>
                  {busy ? "Checking in" : picked.length === 1 ? "Check in 1 file" : `Check in ${picked.length} files`}
                </Button>
              </div>
            </div>
          </Card>
        )}
      </div>
    </div>
  );
}
