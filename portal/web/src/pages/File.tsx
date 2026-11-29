import { ArchiveRestore, Box, ChevronRight, Download, FileDown, Image, Layers, ListTree, Network } from "lucide-react";
import { formatWeight, WEIGHT_KEYS, weightSource } from "../lib/weight";
import { Fragment, lazy, Suspense, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api } from "../api/client";
import { useBom, useFile, useHistory, useMe, useRestore, useWhereUsed } from "../api/hooks";
import type { FileDetail } from "../api/types";
import { PageHead } from "../layout/Shell";
import { bomCsv, downloadText } from "../lib/csv";
import { bytes, plainName } from "../lib/time";
import {
  Button,
  Card,
  CheckoutBadge,
  Dialog,
  EmptyState,
  errorText,
  FileStateBadge,
  Icon,
  LoadError,
  Notice,
  PartNumber,
  Skeleton,
  StatusBadge,
  Tabs,
  Time,
} from "../ui";

import { EditCardButton, FileActions, FinishRelease, RollbackButton } from "../work/FileWork";

const Viewer = lazy(() => import("../viewer/Viewer"));

type Tab = "preview" | "card" | "history" | "used" | "bom" | "releases";

const KIND_WORDS: Record<string, string> = { part: "Part", assembly: "Assembly", drawing: "Drawing", other: "File" };

function Crumbs({ path }: { path: string }) {
  const parts = path.split("/");
  return (
    <nav className="crumbs" aria-label="Folder">
      <Link to="/browse">Vault</Link>
      {parts.slice(0, -1).map((p, i) => (
        <span key={i} className="crumbs">
          <Icon icon={ChevronRight} />
          <Link to={`/browse/${parts.slice(0, i + 1).map(encodeURIComponent).join("/")}`}>{p}</Link>
        </span>
      ))}
    </nav>
  );
}

function LockLine({ d }: { d: FileDetail }) {
  const me = useMe();
  if (!d.lock) return <span className="muted small">Nobody has this checked out.</span>;
  const mine = d.lock.owner === me.data?.login;
  return (
    <span className="line">
      <CheckoutBadge owner={d.lock.owner} ownerName={d.lock.ownerName} me={me.data?.login} />
      <span className="muted small">
        {mine ? "You have" : `${d.lock.ownerName || d.lock.owner} has`} this checked out <Time value={d.lock.lockedAt} mode="since" />
        {d.lock.source === "web" ? " on the website" : ""}.{d.lock.note ? ` ${d.lock.note}` : ""}
      </span>
    </span>
  );
}

function Preview({ d }: { d: FileDetail }) {
  const oid = d.latest?.lfsOid;
  const glb = oid && d.previews.includes("preview.glb") ? `/api/blobs/${oid}/preview.glb` : null;
  const png = oid && d.previews.includes("preview.png") ? `/api/blobs/${oid}/preview.png` : null;
  const [use2d, setUse2d] = useState(false);
  if (!glb && !png)
    return (
      <EmptyState icon={Image} title="No preview yet">
        A 3D preview is made when someone checks this in from SOLIDWORKS with the 6147 tab.
      </EmptyState>
    );
  if (glb && !use2d)
    return (
      <>
        <Suspense fallback={<Skeleton rows={8} label="Loading the 3D view" />}>
          <Viewer url={glb} pngUrl={png} />
        </Suspense>
        {png && (
          <div className="card-body">
            <Button kind="ghost" icon={Image} onClick={() => setUse2d(true)}>
              Show the picture instead
            </Button>
          </div>
        )}
      </>
    );
  return (
    <div className="card-body stack">
      <img className="viewer-img" src={png ?? ""} alt={`Picture of ${d.file.name}`} />
      {glb && (
        <div>
          <Button kind="ghost" icon={Box} onClick={() => setUse2d(false)}>
            Show in 3D
          </Button>
        </div>
      )}
    </div>
  );
}

function DataCard({ d }: { d: FileDetail }) {
  const props = Object.entries(d.properties ?? {});
  const configs = d.meta?.configurations ?? [];
  const configKeys = [...new Set(configs.flatMap((c) => Object.keys(c.properties ?? {})))].filter((k) => !WEIGHT_KEYS.includes(k));
  const one = configs.length === 1 ? configs[0] : null;
  const mass = d.meta?.mass ?? one?.mass;
  const source = one ? weightSource(one.properties, d.meta?.material) : null;
  return (
    <div className="card-body stack">
      <div className="btn-row">
        <EditCardButton d={d} />
      </div>
      {d.latest?.metaError && (
        <Notice kind="warning" title="The data card has a problem">
          <p>It {d.latest.metaError}. Check the file in again to fix it.</p>
        </Notice>
      )}
      <dl className="facts">
        <dt>Number</dt>
        <dd>
          <PartNumber value={d.file.number} copy />
        </dd>
        <dt>Type</dt>
        <dd>{KIND_WORDS[d.file.kind] ?? d.file.kind}</dd>
        <dt>File</dt>
        <dd className="mono">{d.file.path}</dd>
        {d.meta?.swVersion && (
          <>
            <dt>Saved in</dt>
            <dd>SOLIDWORKS {d.meta.swVersion}</dd>
          </>
        )}
        {d.file.kind !== "drawing" && (
          <>
            <dt>Weight</dt>
            <dd>
              {configs.length > 1 && mass == null ? "See the configurations below" : formatWeight(mass)}
              {mass != null && source && <span className="muted"> ({source})</span>}
              {mass == null && configs.length <= 1 && (
                <p className="muted small">
                  {d.file.kind === "part" && !one?.properties?.Material ? "Pick a material or type the weight with Edit data card. " : "Type the weight with Edit data card. "}
                  SOLIDWORKS measures it the first time it is checked in with the 6147 tab, and then the weight is worked out from the material.
                </p>
              )}
            </dd>
          </>
        )}
        {d.latest?.lfsSize != null && (
          <>
            <dt>Size</dt>
            <dd>{bytes(d.latest.lfsSize)}</dd>
          </>
        )}
        {props.map(([k, v]) => (
          <Fragment key={k}>
            <dt>{k}</dt>
            <dd>{v || <span className="muted">Not filled in</span>}</dd>
          </Fragment>
        ))}
      </dl>
      {configs.length > 0 && (
        <div>
          <h3>Configurations</h3>
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>Weight</th>
                  {configKeys.map((k) => (
                    <th key={k}>{k}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {configs.map((c) => (
                  <tr key={c.name}>
                    <td>{c.name}</td>
                    <td>
                      {formatWeight(c.mass)}
                      {c.mass != null && weightSource(c.properties) && <span className="muted small"> ({weightSource(c.properties)})</span>}
                    </td>
                    {configKeys.map((k) => (
                      <td key={k}>{c.properties?.[k] ?? ""}</td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}

function History({ d }: { d: FileDetail }) {
  const id = d.file.id;
  const q = useHistory(id);
  if (q.isPending) return <Skeleton rows={5} label="Loading history" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0) return <EmptyState icon={Layers} title="No versions yet" />;
  return (
    <div className="table-wrap">
      <table className="table">
        <thead>
          <tr>
            <th>When</th>
            <th>Who</th>
            <th>Comment</th>
            <th>Rev</th>
            <th>
              <span className="visually-hidden">Download</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {q.data.map((v, i) => (
            <tr key={v.id}>
              <td className="nowrap">
                <Time value={v.date} />
              </td>
              <td className="nowrap">{v.author}</td>
              <td>
                {v.comment}
                {v.change === "R" && <span className="muted small"> (moved here)</span>}
                {v.change === "D" && <span className="muted small"> (deleted)</span>}
              </td>
              <td>{v.releasedRevision ? <StatusBadge kind="released">{v.releasedRevision}</StatusBadge> : null}</td>
              <td className="nowrap">
                {v.change !== "D" && (
                  <span className="btn-row">
                    <a className="btn btn--ghost" href={`/api/files/${id}/versions/${v.id}/download`} download>
                      <Icon icon={Download} />
                      {i === 0 ? "Download" : "Download this version"}
                    </a>
                    {i > 0 && !d.file.deleted && d.file.kind !== "other" && <RollbackButton d={d} v={v} />}
                  </span>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function WhereUsed({ id }: { id: number }) {
  const q = useWhereUsed(id);
  const nav = useNavigate();
  if (q.isPending) return <Skeleton rows={3} label="Loading where used" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={Network} title="Not used in any assembly">
        When an assembly uses this file it shows up here.
      </EmptyState>
    );
  return (
    <div className="table-wrap">
      <table className="table">
        <thead>
          <tr>
            <th>Number</th>
            <th>Used in</th>
            <th>Configuration</th>
            <th className="num">Qty</th>
          </tr>
        </thead>
        <tbody>
          {q.data.map((r) => (
            <tr key={`${r.fileId}-${r.configuration}`} className="is-link" onClick={() => nav(`/files/${r.fileId}`)}>
              <td>
                <PartNumber value={r.number} />
              </td>
              <td>
                <Link to={`/files/${r.fileId}`}>{plainName(r.name, r.number)}</Link>
              </td>
              <td>{r.configuration ?? ""}</td>
              <td className="num">{r.quantity ?? 1}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function Bom({ d }: { d: FileDetail }) {
  const q = useBom(d.file.id, true);
  const nav = useNavigate();
  if (q.isPending) return <Skeleton rows={6} label="Loading the BOM" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={ListTree} title="This assembly has no parts yet">
        Parts show up here after the assembly is checked in with them.
      </EmptyState>
    );
  const name = `${d.file.number ?? d.file.name} BOM.csv`;
  return (
    <>
      <div className="card-body btn-row">
        <Button icon={FileDown} onClick={() => downloadText(name, bomCsv(q.data))}>
          Export BOM as CSV
        </Button>
        <span className="muted small">{q.data.length} rows. Total qty counts every level.</span>
      </div>
      <div className="table-wrap">
        <table className="table">
          <thead>
            <tr>
              <th>Number</th>
              <th>Name</th>
              <th className="num">Qty</th>
              <th className="num">Total</th>
              <th>Process</th>
              <th>Material</th>
              <th>State</th>
            </tr>
          </thead>
          <tbody>
            {q.data.map((r, i) => (
              <tr key={i} className={r.fileId ? "is-link" : undefined} onClick={() => r.fileId && nav(`/files/${r.fileId}`)}>
                <td className={`indent-${Math.min(r.level, 5)}`}>
                  <span className="bom-name">
                    {r.level > 1 && <Icon icon={ChevronRight} />}
                    <PartNumber value={r.number} />
                  </span>
                </td>
                <td>{r.fileId ? <Link to={`/files/${r.fileId}`}>{plainName(r.name, r.number)}</Link> : plainName(r.name, r.number)}</td>
                <td className="num">{r.quantity}</td>
                <td className="num">{r.totalQuantity}</td>
                <td>{r.process ?? ""}</td>
                <td>{r.material ?? ""}</td>
                <td className="nowrap">
                  {r.missing ? (
                    <span className="c-warning small">Not on the server</span>
                  ) : r.state === "Released" ? (
                    <StatusBadge kind="released">Rev {r.revision}</StatusBadge>
                  ) : r.state === "Revising" ? (
                    <StatusBadge kind="revising">Revising</StatusBadge>
                  ) : (
                    <StatusBadge kind="wip">In progress</StatusBadge>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

function Releases({ d }: { d: FileDetail }) {
  if (d.releases.length === 0)
    return (
      <EmptyState icon={Layers} title="Never released">
        When it is ready to make, choose More, Release new revision. Anyone on the team can, with a comment.
      </EmptyState>
    );
  return (
    <ul className="list">
      {d.releases.map((r) => (
        <li key={r.id}>
          <div className="grow stack-tight">
            <p className="line">
              <StatusBadge kind={r.revisedAt ? "wip" : "released"}>Rev {r.revision}</StatusBadge>
              <span>{r.comment}</span>
            </p>
            <p className="muted small">
              {r.releasedBy} released this <Time value={r.releasedAt} />.
              {r.revisedAt &&
                (r.revisedReason?.startsWith("Replaced by") ? (
                  <>
                    {" "}
                    {r.revisedReason} <Time value={r.revisedAt} />.
                  </>
                ) : (
                  <>
                    {" "}
                    {r.revisedBy} started a revise <Time value={r.revisedAt} />: {r.revisedReason}
                  </>
                ))}
            </p>
            {r.packageStatus === "NeedsAttention" && <p className="muted small">Some shop files did not upload. Add them again if the shop needs them.</p>}
            {!r.revisedAt && (
              <div><FinishRelease releaseId={r.id} done={r.shopFiles} /></div>
            )}
            {r.shopFiles.length > 0 && (
              <p className="shop-files">
                {r.shopFiles.map((s) => (
                  <a key={s.name} href={`/api/releases/${r.id}/done/${encodeURIComponent(s.name)}`} download>
                    <Icon icon={Download} /> {s.name}
                  </a>
                ))}
              </p>
            )}
          </div>
        </li>
      ))}
    </ul>
  );
}

function DeleteReferences({ id }: { id: number }) {
  const uses = useWhereUsed(id);
  if (uses.isPending) return <p className="muted">Checking what uses it</p>;
  if (uses.isError) return <p className="muted">Any assemblies or drawings using this file may lose their references.</p>;
  if (uses.data.length === 0) return null;
  return (
    <>
      <p>These files reference it and may need to be updated.</p>
      <ul>
        {[...new Set(uses.data.map((row) => row.path))].map((path) => <li key={path}>{path}</li>)}
      </ul>
    </>
  );
}

function DeleteFileDialog({ detail, versionId, open, onClose }: { detail: FileDetail; versionId: number; open: boolean; onClose: () => void }) {
  const qc = useQueryClient();
  const file = detail.file;
  const released = file.state === "Released";
  const remove = useMutation({
    mutationFn: () => api<void>("/files/" + file.id + "?versionId=" + versionId + "&confirmReleased=" + released, { method: "DELETE" }),
    onSuccess: () => {
      onClose();
      const stale = new Set(["activity", "bom", "deleted", "file", "history", "releases", "search", "shop", "tree", "whereUsed"]);
      return qc.invalidateQueries({ predicate: (query) => stale.has(String(query.queryKey[0])) });
    },
  });
  const close = () => { if (!remove.isPending) { remove.reset(); onClose(); } };
  return (
    <Dialog open={open} title="Delete file?" onClose={close}
      footer={<>
        <Button onClick={close} disabled={remove.isPending}>Cancel</Button>
        <Button kind="danger-fill" onClick={() => remove.mutate()} disabled={remove.isPending}>
          {remove.isPending ? "Deleting" : "Delete file"}
        </Button>
      </>}>
      <p>Delete <strong>{file.name}</strong> from the shared vault? It goes to Deleted, where anyone can bring it back.</p>
      {released && <p>Revision {file.revision} and its release files will stay in history.</p>}
      {open && <DeleteReferences id={file.id} />}
      {remove.isError && <p role="alert" className="c-danger">{errorText(remove.error)}</p>}
    </Dialog>
  );
}

function RestoreButton({ id }: { id: number }) {
  const restore = useRestore();
  const nav = useNavigate();
  return (
    <>
      <Button kind="primary" icon={ArchiveRestore} disabled={restore.isPending}
        onClick={() => restore.mutate(id, { onSuccess: (r) => { const f = r.files[0]?.fileId; if (f) nav(`/files/${f}`); } })}>
        {restore.isPending ? "Bringing it back" : "Restore this file"}
      </Button>
      {restore.isError && <span role="alert" className="c-danger small">{errorText(restore.error)}</span>}
    </>
  );
}

export default function FilePage() {
  const { id: raw } = useParams();
  const id = Number(raw);
  const q = useFile(id);
  const [tab, setTab] = useState<Tab>("preview");

  if (!Number.isInteger(id) || id <= 0)
    return <Notice kind="error" title="That is not a file link">Check the address, or search for the file.</Notice>;
  if (q.isPending)
    return (
      <>
        <Skeleton rows={2} label="Loading the file" />
        <Card>
          <Skeleton rows={8} />
        </Card>
      </>
    );
  if (q.isError)
    return (
      <Card>
        <LoadError error={q.error} retry={q.refetch} />
      </Card>
    );

  const d = q.data;
  const current = d.releases.find((r) => !r.revisedAt);
  const tabs: { id: Tab; label: string }[] = [
    { id: "preview", label: "Preview" },
    { id: "card", label: "Data card" },
    { id: "history", label: "History" },
    { id: "used", label: "Where used" },
    ...(d.file.kind === "assembly" ? [{ id: "bom" as Tab, label: "BOM" }] : []),
    { id: "releases", label: `Releases${d.releases.length ? ` (${d.releases.length})` : ""}` },
  ];

  return (
    <>
      <PageHead
        actions={d.file.deleted ? (d.file.kind !== "other" && <RestoreButton id={id} />) : d.latest && (
          <FileActions key={id} d={d} renderDelete={(open, close) => <DeleteFileDialog detail={d} versionId={d.latest!.id} open={open} onClose={close} />} />
        )}
        title={
          <div className="file-head">
            <Crumbs path={d.file.path} />
            <div className="file-title">
              {d.file.number && <PartNumber value={d.file.number} big copy />}
              <h1>{d.file.description ?? d.file.name}</h1>
            </div>
            <div className="file-meta">
              <FileStateBadge file={d.file} revisingBy={d.revisingBy} />
              <span className="muted small">{KIND_WORDS[d.file.kind] ?? "File"}</span>
              {d.latest && (
                <span className="muted small">
                  Last checked in by {d.latest.author} <Time value={d.latest.date} />
                </span>
              )}
            </div>
            <LockLine d={d} />
          </div>
        }
      />
      {d.file.deleted && (
        <Notice kind="warning" title="This file was deleted">
          <p>
            It is kept in history. Choose Restore this file to bring it back, with the files deleted together with it.
          </p>
        </Notice>
      )}
      {d.file.state === "Released" && d.latest && current && d.latest.commit !== current.commit && (
        <Notice title={`Changed since rev ${current.revision}`}>
          <p>The shop still makes rev {current.revision}. Release again when the new version is ready, and it replaces rev {current.revision}.</p>
        </Notice>
      )}
      {d.file.state === "Revising" && (
        <Notice title={`${d.revisingBy} is revising this`}>
          <p>
            Reason: {d.revisingReason}. Only {d.revisingBy} can check it in until the next release.
          </p>
        </Notice>
      )}
      <Card>
        <Tabs tabs={tabs} value={tab} onChange={setTab} label="File details" />
        <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
          {tab === "preview" && <Preview d={d} />}
          {tab === "card" && <DataCard d={d} />}
          {tab === "history" && <History d={d} />}
          {tab === "used" && <WhereUsed id={d.file.id} />}
          {tab === "bom" && <Bom d={d} />}
          {tab === "releases" && <Releases d={d} />}
        </div>
      </Card>
    </>
  );
}
