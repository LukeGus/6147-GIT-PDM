import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { BadgeCheck, Check, Copy, Download, FolderInput, MessageSquare, Pencil, RotateCcw, Trash2, Upload } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { api } from "../api/client";
import { refreshWork, useAsk, useCardRules, useCopy, useFolders, useMaterialChoices, useMe, useMove, useReleasePlan, useRollback, useSaveCard, useWhereUsed } from "../api/hooks";
import type { Card as CardData, FileDetail, ReleaseExport, ShopFile, Version, WebRelease } from "../api/types";
import { Button, ButtonLink, Dialog, errorText, Icon, Input, Menu, Notice, Select, TextArea, useToast, type MenuItem } from "../ui";
import { CheckOutButton, DownloadToEdit, UndoCheckOutButton } from "./Actions";
import { CardEditor } from "./CardEditor";

function cardOf(d: FileDetail): CardData {
  return {
    properties: { ...(d.meta?.properties ?? d.properties ?? {}) },
    configurations: (d.meta?.configurations ?? []).map((c) => ({ name: c.name, properties: { ...(c.properties ?? {}) }, mass: c.mass ?? null })),
    references: d.meta?.references ?? [],
  };
}

// Change the data card right here. The portal checks it in for you, no check out needed.
export function EditCardButton({ d }: { d: FileDetail }) {
  const me = useMe();
  const rules = useCardRules();
  const materials = useMaterialChoices();
  const save = useSaveCard();
  const toast = useToast();
  const [card, setCard] = useState<CardData | null>(null);
  const theirs = !!d.lock && d.lock.owner !== me.data?.login;
  const close = () => { if (!save.isPending) { save.reset(); setCard(null); } };
  if (d.file.kind === "other" || d.file.deleted) return null;
  return (
    <>
      <Button icon={Pencil} disabled={theirs || !me.data?.canWork} title={theirs ? `${d.lock?.ownerName || d.lock?.owner} has this checked out` : undefined}
        onClick={() => setCard(cardOf(d))}>
        Edit data card
      </Button>
      <Dialog open={card !== null} title={`Data card of ${d.file.name}`} onClose={close}
        footer={<>
          <Button onClick={close} disabled={save.isPending}>Cancel</Button>
          <Button kind="primary" disabled={save.isPending || !card}
            onClick={() => card && save.mutate({ id: d.file.id, card }, { onSuccess: () => { setCard(null); toast("The data card is saved."); } })}>
            {save.isPending ? "Saving" : "Save data card"}
          </Button>
        </>}>
        {card && rules.data && (
          <CardEditor kind={d.file.kind} card={card} rules={rules.data} materials={materials.data ?? []} onChange={setCard} />
        )}
        {save.isError && <Problems text={errorText(save.error)} />}
      </Dialog>
    </>
  );
}

function Problems({ text }: { text: string }) {
  return (
    <Notice kind="error" title="That did not work">
      {text.split("\n").map((l, i) => <p key={i}>{l}</p>)}
    </Notice>
  );
}

// One upload slot per shop file. Each file goes up as soon as it is picked, is checked by the server and shows in Done.
// All of them are optional.
export function ExportUploads({ releaseId, exports, done: already, onReady }: {
  releaseId: number; exports: ReleaseExport[]; done: ShopFile[]; onReady?: () => void;
}) {
  const qc = useQueryClient();
  const [hashes, setHashes] = useState<Record<string, string>>(() => Object.fromEntries(already.map((s) => [s.name, s.sha256])));
  const [busy, setBusy] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [finished, setFinished] = useState(false);
  const complete = useMutation({
    mutationFn: () => api(`/releases/${releaseId}/done/complete`, { method: "POST", json: { files: hashes } }),
    onSuccess: async () => {
      setFinished(true);
      await refreshWork(qc);
      onReady?.();
    },
  });
  const send = async (x: ReleaseExport, file: File) => {
    setBusy(x.name);
    setErrors((e) => ({ ...e, [x.name]: "" }));
    try {
      const r = await api<{ sha256: string }>(`/releases/${releaseId}/done/${encodeURIComponent(x.name)}`, {
        method: "PUT",
        body: file,
        headers: { "Content-Type": "application/octet-stream" },
      });
      setHashes((h) => ({ ...h, [x.name]: r.sha256 }));
    } catch (e) {
      setErrors((all) => ({ ...all, [x.name]: errorText(e) }));
    } finally {
      setBusy(null);
    }
  };
  const missing = exports.filter((x) => !hashes[x.name]);
  const sent = exports.length - missing.length;
  const finish = async () => {
    // Marking the package ready is a nice to have. The files already show in Done.
    if (missing.length === 0 && exports.length > 0 && (await complete.mutateAsync().then(() => true, () => false))) return;
    await refreshWork(qc);
    setFinished(true);
    onReady?.();
  };
  if (finished)
    return (
      <Notice title={sent > 0 ? "The shop files are saved" : "Released"}>
        <p>{sent > 0 ? "The shop sees them in Done now." : "The part is in Done. You can add shop files later from the Releases tab."}</p>
      </Notice>
    );
  return (
    <div className="stack">
      <ul className="list">
        {exports.map((x) => (
          <li key={x.name}>
            <div className="grow stack-tight">
              <p className="line">
                {hashes[x.name] && <span className="c-success"><Icon icon={Check} /></span>}
                <span className="mono small">{x.name}</span>
              </p>
              <p className="muted small">{x.how}</p>
              {errors[x.name] && <p className="c-danger small">{errors[x.name]}</p>}
            </div>
            <label className={"btn" + (busy ? " is-disabled" : "")}>
              <Icon icon={Upload} />
              {busy === x.name ? "Sending" : hashes[x.name] ? "Replace" : "Upload"}
              <input
                type="file"
                className="visually-hidden"
                accept={"." + x.kind}
                disabled={!!busy}
                onChange={(e) => {
                  const f = e.target.files?.[0];
                  e.target.value = "";
                  if (f) send(x, f);
                }}
              />
            </label>
          </li>
        ))}
      </ul>
      <div className="btn-row">
        <Button kind="primary" icon={BadgeCheck} disabled={complete.isPending || !!busy} onClick={finish}>
          {complete.isPending ? "Finishing" : sent === 0 ? "Skip for now" : "Done"}
        </Button>
      </div>
    </div>
  );
}

function ReleaseDialog({ d, open, onClose }: { d: FileDetail; open: boolean; onClose: () => void }) {
  const plan = useReleasePlan(d.file.id, open);
  const qc = useQueryClient();
  const [comment, setComment] = useState("");
  const [made, setMade] = useState<WebRelease | null>(null);
  const release = useMutation({
    mutationFn: () => api<WebRelease>(`/files/${d.file.id}/web-release`, { method: "POST", json: { comment: comment.trim() } }),
    onSuccess: async (r) => {
      setMade(r);
      await refreshWork(qc);
    },
  });
  const close = () => {
    if (release.isPending) return;
    setMade(null);
    release.reset();
    setComment("");
    onClose();
  };
  const p = plan.data;
  return (
    <Dialog
      open={open}
      title={made ? `Rev ${made.release.revision} is released. Add the shop files` : `Release ${d.file.number ?? d.file.name}`}
      onClose={close}
      footer={!made && (
        <>
          <Button onClick={close} disabled={release.isPending}>Cancel</Button>
          <Button kind="primary" icon={BadgeCheck} onClick={() => release.mutate()}
            disabled={!p || p.problems.length > 0 || !comment.trim() || release.isPending}>
            {release.isPending ? "Releasing" : p ? `Release rev ${p.revision}` : "Release"}
          </Button>
        </>
      )}
    >
      {made ? (
        <div className="stack">
          <p>Shop files are optional. Upload the ones the shop needs, or skip this and add them later from the Releases tab.</p>
          <ExportUploads releaseId={made.release.id} exports={made.exports} done={[]} />
        </div>
      ) : plan.isPending ? (
        <p className="muted">Checking the data card</p>
      ) : plan.isError ? (
        <Problems text={errorText(plan.error)} />
      ) : (
        <div className="stack">
          <p>
            This makes rev <strong>{p!.revision}</strong> for the shop. Work can go on after it, and the next release replaces it.
          </p>
          {p!.members.length > 1 && <p className="muted small">Its drawings are released with it: {p!.members.slice(1).map((m) => m.split("/").pop()).join(", ")}.</p>}
          {p!.problems.length > 0 ? (
            <Notice kind="warning" title="Fix these first">
              {p!.problems.map((l, i) => <p key={i}>{l}</p>)}
              <p>Fix them with Edit data card on the Data card tab.</p>
            </Notice>
          ) : (
            <>
              {p!.exports.length > 0 && <p className="muted small">After this you can upload files for the shop ({p!.exports.map((x) => x.kind.toUpperCase()).join(", ")}). They are optional.</p>}
              <TextArea label="What is this release for?" value={comment} onChange={(e) => setComment(e.target.value)} maxLength={300} />
            </>
          )}
          {release.isError && <Problems text={errorText(release.error)} />}
        </div>
      )}
    </Dialog>
  );
}

// Shop files for a release that is still waiting for them.
export function FinishRelease({ releaseId, done }: { releaseId: number; done: ShopFile[] }) {
  const [open, setOpen] = useState(false);
  const q = useQuery({ queryKey: ["exports", releaseId], queryFn: () => api<ReleaseExport[]>(`/releases/${releaseId}/exports`), enabled: open });
  return (
    <>
      <Button icon={Upload} onClick={() => setOpen(true)}>{done.length > 0 ? "Change shop files" : "Add shop files"}</Button>
      <Dialog open={open} title="Shop files for this release" onClose={() => setOpen(false)}>
        {q.isPending ? <p className="muted">Loading</p> : q.isError ? <Problems text={errorText(q.error)} /> :
          <ExportUploads releaseId={releaseId} exports={q.data} done={done} onReady={() => setOpen(false)} />}
      </Dialog>
    </>
  );
}

function CopyDialog({ d, open, onClose }: { d: FileDetail; open: boolean; onClose: () => void }) {
  const [desc, setDesc] = useState("");
  const copy = useCopy();
  const nav = useNavigate();
  const close = () => { if (!copy.isPending) { copy.reset(); onClose(); } };
  return (
    <Dialog open={open} title={`Copy ${d.file.name}`} onClose={close}
      footer={<>
        <Button onClick={close} disabled={copy.isPending}>Cancel</Button>
        <Button kind="primary" icon={Copy} disabled={!desc.trim() || copy.isPending}
          onClick={() => copy.mutate({ id: d.file.id, description: desc.trim() }, {
            onSuccess: (r) => { onClose(); const id = r.files[0]?.fileId; if (id) nav(`/files/${id}`); },
          })}>
          {copy.isPending ? "Copying" : "Make the copy"}
        </Button>
      </>}>
      <p>{d.file.kind === "drawing" ? "The copy is a new drawing of the same part." : d.file.kind === "assembly"
        ? "The copy gets a new number and uses the same parts." : "The copy gets a new part number and goes in the same folder."}</p>
      <Input label="Name of the copy" value={desc} maxLength={80} onChange={(e) => setDesc(e.target.value)} />
      {copy.isError && <Problems text={errorText(copy.error)} />}
    </Dialog>
  );
}

function MoveDialog({ d, open, onClose }: { d: FileDetail; open: boolean; onClose: () => void }) {
  const folderNow = d.file.path.split("/").slice(0, -1).join("/");
  const [folder, setFolder] = useState(folderNow);
  const [desc, setDesc] = useState(d.file.description ?? "");
  const used = useWhereUsed(d.file.id);
  const move = useMove();
  const close = () => { if (!move.isPending) { move.reset(); onClose(); } };
  const users = used.data?.length ?? 0;
  const folders = useFolders();
  return (
    <Dialog open={open} title={`Move or rename ${d.file.name}`} onClose={close}
      footer={<>
        <Button onClick={close} disabled={move.isPending}>Cancel</Button>
        <Button kind="primary" icon={FolderInput} disabled={!folder.trim() || move.isPending}
          onClick={() => move.mutate({ id: d.file.id, folder: folder.trim(), description: desc.trim() !== (d.file.description ?? "") ? desc.trim() : undefined },
            { onSuccess: onClose })}>
          {move.isPending ? "Moving" : "Move the file"}
        </Button>
      </>}>
      <Select label="Folder" value={folder} onChange={(e) => setFolder(e.target.value)}>
        {!(folders.data ?? []).includes(folder) && <option value={folder}>{folder}</option>}
        {(folders.data ?? []).map((p) => <option key={p} value={p}>{p}</option>)}
      </Select>
      <Input label="Name" value={desc} maxLength={80} onChange={(e) => setDesc(e.target.value)} help="The part of the file name after the number." />
      {users > 0 && (
        <p className="muted small">
          {users === 1 ? "1 file uses" : `${users} files use`} this. Their BOM is updated for you. When you next open them in SOLIDWORKS and it asks where this file went, pick the new one.
        </p>
      )}
      {move.isError && <Problems text={errorText(move.error)} />}
    </Dialog>
  );
}

function AskButton({ d }: { d: FileDetail }) {
  const [open, setOpen] = useState(false);
  const [msg, setMsg] = useState("");
  const ask = useAsk();
  const toast = useToast();
  const who = d.lock?.ownerName || d.lock?.owner;
  const close = () => { if (!ask.isPending) { ask.reset(); setOpen(false); } };
  return (
    <>
      <Button kind="primary" icon={MessageSquare} onClick={() => setOpen(true)}>Ask to check in</Button>
      <Dialog open={open} title={`Ask ${who} to check in ${d.file.name}?`} onClose={close}
        footer={<>
          <Button onClick={close} disabled={ask.isPending}>Cancel</Button>
          <Button kind="primary" disabled={ask.isPending}
            onClick={() => ask.mutate({ id: d.file.id, message: msg.trim() || undefined }, { onSuccess: () => { setOpen(false); toast(`${who} will see your message.`); } })}>
            {ask.isPending ? "Sending" : "Send the message"}
          </Button>
        </>}>
        <p>{who} sees this on their Home page and in the messages at the top.</p>
        <Input label="Message (optional)" value={msg} maxLength={300} onChange={(e) => setMsg(e.target.value)} placeholder="I need to add the motor mount holes" />
        {ask.isError && <Problems text={errorText(ask.error)} />}
      </Dialog>
    </>
  );
}

export function RollbackButton({ d, v }: { d: FileDetail; v: Version }) {
  const me = useMe();
  const mine = d.lock?.owner === me.data?.login;
  const [open, setOpen] = useState(false);
  const [keep, setKeep] = useState(false);
  const rb = useRollback();
  const toast = useToast();
  const close = () => { if (!rb.isPending) { rb.reset(); setOpen(false); } };
  return (
    <>
      <Button kind="ghost" icon={RotateCcw} disabled={!mine} title={mine ? undefined : "Check out the file first"} onClick={() => setOpen(true)}>
        Make this the newest
      </Button>
      <Dialog open={open} title="Go back to this version?" onClose={close}
        footer={<>
          <Button onClick={close} disabled={rb.isPending}>Cancel</Button>
          <Button kind="primary" disabled={rb.isPending}
            onClick={() => rb.mutate({ id: d.file.id, versionId: v.id, keep }, { onSuccess: () => { setOpen(false); toast("That version is the newest one now."); } })}>
            {rb.isPending ? "Going back" : "Make this the newest"}
          </Button>
        </>}>
        <p>This checks in the version from {new Date(v.date).toLocaleDateString()} by {v.author} as the newest one. The versions after it stay in history.</p>
        <label className="line">
          <input type="checkbox" checked={keep} onChange={(e) => setKeep(e.target.checked)} />
          Keep it checked out
        </label>
        {rb.isError && <Problems text={errorText(rb.error)} />}
      </Dialog>
    </>
  );
}

type Open = "release" | "copy" | "move" | "delete" | null;

// The actions at the top of a file page: one main action for the state the file is in, the rest under More.
export function FileActions({ d, renderDelete }: { d: FileDetail; renderDelete: (open: boolean, close: () => void) => React.ReactNode }) {
  const me = useMe();
  const [open, setOpen] = useState<Open>(null);
  const f = { id: d.file.id, name: d.file.name, kind: d.file.kind };
  const mine = !!d.lock && d.lock.owner === me.data?.login;
  const theirs = !!d.lock && !mine;
  const cad = d.file.kind !== "other";
  const canWork = !!me.data?.canWork;
  const close = () => setOpen(null);
  const items: MenuItem[] = [
    { label: "Release new revision", icon: BadgeCheck, onSelect: () => setOpen("release"), disabled: !d.file.number || !canWork || d.file.kind === "drawing",
      title: d.file.kind === "drawing" ? "Release the part. Its drawings go with it." : undefined },
    { label: "Make a copy", icon: Copy, onSelect: () => setOpen("copy"), disabled: !canWork },
    { label: "Move or rename", icon: FolderInput, onSelect: () => setOpen("move"), disabled: !mine, title: mine ? undefined : "Check out the file first" },
    { label: "Delete file", icon: Trash2, onSelect: () => setOpen("delete"), danger: true, disabled: !!d.lock || d.file.state === "Revising",
      title: d.lock ? "Check in this file before deleting it." : undefined },
  ];
  if (!cad)
    return (
      <a className="btn" href={`/api/files/${d.file.id}/download`} download>
        <Icon icon={Download} /> Download
      </a>
    );
  return (
    <>
      {mine ? (
        <>
          <UndoCheckOutButton file={f} />
          <DownloadToEdit file={f} />
          <ButtonLink to="/check-in" kind="primary" icon={Upload}>Check in</ButtonLink>
        </>
      ) : theirs ? (
        <>
          <a className="btn" href={`/api/files/${d.file.id}/download`} download title="A copy to look at. You cannot check it in.">
            <Icon icon={Download} /> Download a copy
          </a>
          <AskButton d={d} />
        </>
      ) : (
        <>
          <a className="btn" href={`/api/files/${d.file.id}/download`} download>
            <Icon icon={Download} /> Download
          </a>
          {canWork ? <CheckOutButton file={f} /> : <Link className="btn" to="/">Sign in again to check out</Link>}
        </>
      )}
      <Menu label="More" items={items} />
      <ReleaseDialog d={d} open={open === "release"} onClose={close} />
      <CopyDialog d={d} open={open === "copy"} onClose={close} />
      {open === "move" && <MoveDialog d={d} open onClose={close} />}
      {renderDelete(open === "delete", close)}
    </>
  );
}
