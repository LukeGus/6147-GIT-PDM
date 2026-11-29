import { useQueryClient } from "@tanstack/react-query";
import { Check, CircleAlert, FileUp, Upload } from "lucide-react";
import { useMemo, useState } from "react";
import { Link, useSearchParams } from "react-router";
import { api, withRepo } from "../api/client";
import { refreshWork, useCardRules, useMe, useMine } from "../api/hooks";
import type { Card as CardData, CheckInResult, Inspect, Kind, MineItem, StagedItem } from "../api/types";
import { uploadFiles } from "../api/upload";
import { PageHead } from "../layout/Shell";
import { bytes, plainName } from "../lib/time";
import { Button, Card, DropZone, EmptyState, errorText, Icon, Input, LoadError, Notice, PartNumber, Skeleton, StatusBadge, TextArea } from "../ui";
import { CardEditor } from "../work/CardEditor";

type Entry = { include: boolean; card: CardData; folder: string };

const ROLE_WORDS: Record<string, string> = {
  update: "Changes to your check out",
  new: "New file",
  blocked: "Cannot check in",
};

function Checks({ item }: { item: StagedItem }) {
  return (
    <ul className="checks">
      {item.checks.map((c, i) => (
        <li key={i} className={c.ok ? "muted small" : "c-danger small"}>
          <Icon icon={c.ok ? Check : CircleAlert} />
          <span>{c.text}</span>
        </li>
      ))}
    </ul>
  );
}

function SaveHelp() {
  return (
    <Card title="Before you upload">
      <div className="card-body stack">
        <ol className="steps">
          <li>In SOLIDWORKS press Save. For an assembly use File, Save All, so its parts are saved too.</li>
          <li>Keep the same file names you downloaded. The portal matches files by name.</li>
          <li>New parts need a number first. Get one on <Link to="/new">New file</Link>.</li>
        </ol>
        <details>
          <summary>Many files at once</summary>
          <p className="muted small">
            For a big assembly, use File, Pack and Go in SOLIDWORKS, pick Save to Zip file, and add the zip here. Only the files you have checked out and new files are used.
          </p>
        </details>
      </div>
    </Card>
  );
}

export function CheckInPage() {
  const me = useMe();
  const mine = useMine();
  const rules = useCardRules();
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

  const checkedOut: MineItem[] = inspect?.checkedOut ?? mine.data?.checkedOut ?? [];
  const staged = inspect?.files ?? [];
  const cardOnly = checkedOut.filter((m) => !m.uploaded);

  const entry = (key: string, fallback: Entry): Entry => entries[key] ?? fallback;
  const setEntry = (key: string, e: Entry) => setEntries((all) => ({ ...all, [key]: e }));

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
        const folder = f.role === "new" && targetFolder ? targetFolder : f.folder ?? "";
        next["u:" + f.name] = { include: f.role !== "blocked" && f.checks.every((c) => c.ok), card: f.card, folder };
      }
      setEntries(next);
    } catch (e) {
      setUploadError(errorText(e));
    } finally {
      setProgress(null);
    }
  };

  const picked = useMemo(() => {
    const list: { key: string; name: string }[] = [];
    for (const f of staged) if (entries["u:" + f.name]?.include) list.push({ key: "u:" + f.name, name: f.name });
    for (const m of cardOnly) if (entries["c:" + m.fileId]?.include) list.push({ key: "c:" + m.fileId, name: m.name });
    return list;
  }, [staged, cardOnly, entries]);

  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      const items = [
        ...staged
          .filter((f) => entries["u:" + f.name]?.include)
          .map((f) => {
            const e = entries["u:" + f.name];
            return { name: f.name, fileId: f.fileId, folder: f.role === "new" ? e.folder : null, card: e.card };
          }),
        ...cardOnly
          .filter((m) => entries["c:" + m.fileId]?.include)
          .map((m) => ({ name: null, fileId: m.fileId, folder: null, card: entries["c:" + m.fileId].card })),
      ];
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

  const noCheckouts = checkedOut.length === 0 && staged.length === 0;
  const canSend = picked.length > 0 && comment.trim().length > 0 && !busy;

  return (
    <>
      <PageHead title="Check in" sub="Send the files you saved in SOLIDWORKS back to the vault, so the team gets them." />
      {done && (
        <Notice title={done.files.length === 1 ? "Checked in 1 file" : `Checked in ${done.files.length} files`}>
          <ul className="steps">
            {done.files.map((f) => (
              <li key={f.path}>{f.fileId ? <Link to={`/files/${f.fileId}`}>{f.path.split("/").pop()}</Link> : f.path}</li>
            ))}
          </ul>
          {!keep && <p>They are not checked out anymore.</p>}
        </Notice>
      )}
      <div className="grid-main">
        <div className="stack">
          <Card title="Your files">
            <div className="card-body stack">
              <DropZone onFiles={add} disabled={progress !== null || busy || !me.data?.canWork} title="Drop your saved files here"
                accept=".sldprt,.sldasm,.slddrw,.zip,.SLDPRT,.SLDASM,.SLDDRW,.ZIP">
                {targetFolder ? `New files go in ${targetFolder}. ` : ""}Parts, assemblies and drawings, or a Pack and Go zip.
              </DropZone>
              {progress !== null && (
                <div className="stack-tight" aria-live="polite">
                  <span className="small muted">{progress < 1 ? `Uploading ${Math.round(progress * 100)}%` : "Checking your files"}</span>
                  <div className="progress"><span style={{ width: `${Math.round(progress * 100)}%` }} /></div>
                </div>
              )}
              {uploadError && <Notice kind="error" title="The upload did not work"><p>{uploadError}</p></Notice>}
            </div>
            {staged.map((f) => {
              const key = "u:" + f.name;
              const e = entry(key, { include: false, card: f.card ?? { properties: {}, configurations: [], references: [] }, folder: f.folder ?? "" });
              return (
                <div key={key} className="check-file">
                  <div className="check-head">
                    {f.number && <PartNumber value={f.number} />}
                    <strong>{plainName(f.name, f.number)}</strong>
                    <span className="muted small">{bytes(f.size)}{f.fromZip ? `, from ${f.fromZip}` : ""}</span>
                    {f.role === "blocked" ? <StatusBadge kind="theirs">{ROLE_WORDS.blocked}</StatusBadge> : <span className="small">{ROLE_WORDS[f.role]}</span>}
                  </div>
                  <Checks item={f} />
                  {f.role !== "blocked" && (
                    <>
                      <label className="line">
                        <input type="checkbox" checked={e.include} onChange={(ev) => setEntry(key, { ...e, include: ev.target.checked })} />
                        Check in this file
                      </label>
                      {e.include && f.role === "new" && (
                        <Input label="Folder in the vault" value={e.folder} onChange={(ev) => setEntry(key, { ...e, folder: ev.target.value })}
                          help="Where the file goes, for example 2027/Robot/Drivetrain. Copy it from Browse if you are not sure." />
                      )}
                      {e.include && rules.data && <CardEditor kind={f.kind as Kind} card={e.card} rules={rules.data} onChange={(c) => setEntry(key, { ...e, card: c })} />}
                    </>
                  )}
                </div>
              );
            })}
          </Card>
          {cardOnly.length > 0 && (
            <Card title={staged.length ? "Other files you have checked out" : "Files you have checked out"}>
              <p className="card-body muted small">Upload a file above to send its changes. Or change only its data card here.</p>
              {cardOnly.map((m) => {
                const key = "c:" + m.fileId;
                const e = entry(key, { include: false, card: m.card, folder: "" });
                return (
                  <div key={key} className="check-file">
                    <div className="check-head">
                      <PartNumber value={m.number} />
                      <Link to={`/files/${m.fileId}`}>{plainName(m.name, m.number)}</Link>
                    </div>
                    <label className="line">
                      <input type="checkbox" checked={e.include} onChange={(ev) => setEntry(key, { ...e, include: ev.target.checked })} />
                      Change only the data card
                    </label>
                    {e.include && rules.data && <CardEditor kind={m.kind} card={e.card} rules={rules.data} onChange={(c) => setEntry(key, { ...e, card: c })} />}
                  </div>
                );
              })}
            </Card>
          )}
          {noCheckouts && !inspect && (
            <Card>
              <EmptyState icon={FileUp} title="You have nothing checked out">
                Open a file and choose Check out first. New files with a number can be dropped above without a check out.
              </EmptyState>
            </Card>
          )}
          <Card title="Send">
            <div className="form">
              <TextArea label="What did you change?" value={comment} onChange={(e) => setComment(e.target.value)} maxLength={500}
                help="Teammates see this in History, for example: Moved the bolt holes 2 mm out." />
              <label className="line">
                <input type="checkbox" checked={keep} onChange={(e) => setKeep(e.target.checked)} />
                Keep them checked out, I am not done yet
              </label>
              {error && (
                <Notice kind="error" title="The check in did not go through">
                  {error.split("\n").map((l, i) => <p key={i}>{l}</p>)}
                </Notice>
              )}
              <div className="btn-row">
                <Button kind="primary" icon={Upload} disabled={!canSend} onClick={submit}>
                  {busy ? "Checking in" : picked.length === 1 ? "Check in 1 file" : `Check in ${picked.length} files`}
                </Button>
                {!comment.trim() && picked.length > 0 && <span className="muted small">Add a comment first.</span>}
              </div>
            </div>
          </Card>
        </div>
        <SaveHelp />
      </div>
    </>
  );
}
