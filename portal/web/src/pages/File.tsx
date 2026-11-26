import { Box, ChevronRight, Download, FileDown, Image, Layers, ListTree, Network, Trash2 } from "lucide-react";
import { formatWeight } from "../lib/weight";
import { Fragment, lazy, Suspense, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api } from "../api/client";
import { useBom, useFile, useHistory, useMe, useWhereUsed } from "../api/hooks";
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
        {mine ? "You have" : `${d.lock.ownerName || d.lock.owner} has`} this checked out <Time value={d.lock.lockedAt} mode="since" />.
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
        The add-in makes a 3D preview each time someone checks this file in from SOLIDWORKS.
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
  const configKeys = [...new Set(configs.flatMap((c) => Object.keys(c.properties ?? {})))];
  return (
    <div className="card-body stack">
      {d.latest?.metaError && (
        <Notice kind="warning" title="The data card has a problem">
          <p>It {d.latest.metaError}. Check the file in again from SOLIDWORKS to fix it.</p>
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
            <dd>{formatWeight(d.meta?.mass)}</dd>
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
                    <td>{formatWeight(c.mass)}</td>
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

function History({ id }: { id: number }) {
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
                  <a className="btn btn--ghost" href={`/api/files/${id}/versions/${v.id}/download`} download>
                    <Icon icon={Download} />
                    {i === 0 ? "Download" : "Download this version"}
                  </a>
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
              <th>Vendor</th>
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
                <td>{r.vendor ?? ""}</td>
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
        Release it from SOLIDWORKS when it is ready to make. Anyone on the team can, with a comment.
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
            {r.packageStatus && <p className="muted small">{
              { Pending: "Exports pending", NeedsAttention: "Exports need attention", Ready: "Exports ready" }[r.packageStatus]
            }</p>}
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
  if (uses.isPending) return <p className="muted">Checking references?</p>;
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

function DeleteFileButton({ detail, versionId }: { detail: FileDetail; versionId: number }) {
  const [target, setTarget] = useState<{ versionId: number; released: boolean } | null>(null);
  const open = target !== null;
  const qc = useQueryClient();
  const file = detail.file;
  const remove = useMutation({
    mutationFn: ({ versionId, released }: NonNullable<typeof target>) =>
      api<void>("/files/" + file.id + "?versionId=" + versionId + "&confirmReleased=" + released, { method: "DELETE" }),
    onSuccess: () => {
      setTarget(null);
      const stale = new Set(["activity", "bom", "deleted", "file", "history", "releases", "search", "shop", "tree", "whereUsed"]);
      return qc.invalidateQueries({ predicate: (query) => stale.has(String(query.queryKey[0])) });
    },
  });
  const blocked = detail.lock ? "Check in this file before deleting it." :
    file.state === "Revising" ? "Check in the active revision before deleting this file." : undefined;
  const close = () => { if (!remove.isPending) setTarget(null); };
  return (
    <>
      <Button icon={Trash2} kind="danger" title={blocked} disabled={Boolean(blocked) || remove.isPending}
        onClick={() => { remove.reset(); setTarget({ versionId, released: file.state === "Released" }); }}>Delete file</Button>
      <Dialog open={open} title="Delete file?" onClose={close}
        footer={<>
          <Button onClick={close} disabled={remove.isPending}>Cancel</Button>
          <Button kind="danger-fill" onClick={() => { if (target) remove.mutate(target); }} disabled={Boolean(blocked) || remove.isPending}>
            {remove.isPending ? "Deleting" : "Delete file"}
          </Button>
        </>}>
        <p>Delete <strong>{file.name}</strong> from the shared vault? It will appear under Deleted with restore instructions.</p>
        {file.state === "Released" && <p>Revision {file.revision} and its release files will stay in history.</p>}
        {open && <DeleteReferences id={file.id} />}
        {remove.isError && <p role="alert">{errorText(remove.error)}</p>}
      </Dialog>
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
        actions={!d.file.deleted && d.latest && <>
          <a className="btn" href={"/api/files/" + id + "/download"} download>
            <Icon icon={Download} /> Download CAD
          </a>
          {d.file.kind !== "other" && <DeleteFileButton key={id} detail={d} versionId={d.latest.id} />}
        </>}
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
            It is kept in history. See <Link to="/deleted">Deleted</Link> for how to get it back.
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
          {tab === "history" && <History id={d.file.id} />}
          {tab === "used" && <WhereUsed id={d.file.id} />}
          {tab === "bom" && <Bom d={d} />}
          {tab === "releases" && <Releases d={d} />}
        </div>
      </Card>
    </>
  );
}
