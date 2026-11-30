import { ChevronDown, ChevronRight, Clock, Download, FilePlus, Folder, FolderOpen, FolderPlus, LayoutGrid, List, Lock, Package, Upload } from "lucide-react";
import { useEffect, useMemo, useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, currentRepo } from "../api/client";
import { Link, useNavigate, useParams } from "react-router";
import { useMe, useTree, useTreeOverview } from "../api/hooks";
import type { OverviewFolder, Tree, TreeOverview } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, ButtonLink, Card, CheckoutBadge, Dialog, EmptyState, errorText, FileStateBadge, Icon, Input, LoadError, PartNumber, Skeleton, Time } from "../ui";
import { Thumb } from "./Library";

const RECENT_KEY = "pdm-browse-recent";
const VIEW_KEY = "pdm-browse-view";

export function browseUrl(path: string) {
  return "/browse" + (path ? "/" + path.split("/").map(encodeURIComponent).join("/") : "");
}

const nameOf = (path: string) => path.slice(path.lastIndexOf("/") + 1);
const parentOf = (path: string) => (path.includes("/") ? path.slice(0, path.lastIndexOf("/")) : "");
const fileCount = (n: number) => (n === 0 ? "No files yet" : n === 1 ? "1 file" : `${n} files`);

function readList(key: string): string[] {
  try {
    const v = JSON.parse(localStorage.getItem(key) ?? "[]");
    return Array.isArray(v) ? v.filter((s): s is string => typeof s === "string") : [];
  } catch {
    return [];
  }
}

export function recentFolders() {
  return readList(RECENT_KEY);
}

// Folders this person opened last, newest first. Kept in this browser only.
export function rememberFolder(path: string) {
  try {
    localStorage.setItem(RECENT_KEY, JSON.stringify([path, ...recentFolders().filter((p) => p !== path)].slice(0, 4)));
  } catch {
    // Some private windows block storage.
  }
}

function useView(): ["list" | "grid", (v: "list" | "grid") => void] {
  const [view, setView] = useState<"list" | "grid">(() => {
    try {
      return localStorage.getItem(VIEW_KEY) === "grid" ? "grid" : "list";
    } catch {
      return "list";
    }
  });
  return [view, (v) => {
    setView(v);
    try {
      localStorage.setItem(VIEW_KEY, v);
    } catch {
      // Falls back to list next time.
    }
  }];
}

export function BrowsePage() {
  const params = useParams();
  const path = (params["*"] ?? "").replace(/\/+$/, "");
  return path ? <FolderPage path={path} /> : <BrowseHome />;
}

function LastChange({ f }: { f: OverviewFolder | undefined }) {
  if (!f?.lastAt) return <>Nothing checked in yet</>;
  return <>{f.lastBy ? `${f.lastBy} changed a file ` : "Changed "}<Time value={f.lastAt} /></>;
}

function FolderTile({ path, label, icon = Folder, sub, to }: { path: string; label: string; icon?: typeof Folder; sub: string; to?: string }) {
  return (
    <li>
      <Link to={to ?? browseUrl(path)} className="tile tile--small">
        <span className="c-muted"><Icon icon={icon} /></span>
        <span className="tile-text">
          <strong className="ellipsis">{label}</strong>
          <span className="muted small">{sub}</span>
        </span>
      </Link>
    </li>
  );
}

function BrowseHome() {
  const q = useTreeOverview();
  return (
    <>
      <PageHead
        title="Vault"
        sub="Pick a subsystem to see its files. Every folder is also in the list on the left of each folder page."
        actions={<>
          <ButtonLink to="/new" icon={FilePlus}>New file</ButtonLink>
          <ButtonLink to="/check-in" icon={Upload}>Upload files</ButtonLink>
        </>}
      />
      {q.isPending ? (
        <Card><Skeleton rows={6} label="Loading the vault" /></Card>
      ) : q.isError ? (
        <Card><LoadError error={q.error} retry={q.refetch} /></Card>
      ) : (
        <HomeSections data={q.data} />
      )}
    </>
  );
}

function HomeSections({ data }: { data: TreeOverview }) {
  const byPath = useMemo(() => new Map(data.folders.map((f) => [f.path.toLowerCase(), f])), [data]);
  const get = (p: string) => byPath.get(p.toLowerCase());
  const kids = (p: string) => data.folders.filter((f) => parentOf(f.path).toLowerCase() === p.toLowerCase());
  const season = data.season != null && get(String(data.season)) ? String(data.season) : null;
  const robot = season ? `${season}/Robot` : null;
  const named = new Map(data.subsystems.map((s) => [s.path.toLowerCase(), s]));
  const subs = robot && get(robot)
    ? kids(robot).map((f) => ({ f, sub: named.get(f.path.toLowerCase()) }))
      .sort((a, b) => (a.sub ? data.subsystems.indexOf(a.sub) : 999) - (b.sub ? data.subsystems.indexOf(b.sub) : 999) || a.f.path.localeCompare(b.f.path))
    : [];
  const seasonOther = season ? kids(season).filter((f) => f.path.toLowerCase() !== robot?.toLowerCase()) : [];
  const other = kids("").filter((f) => f.path !== season);
  const recent = recentFolders().filter((p) => get(p));

  if (data.folders.length === 0) {
    return (
      <Card>
        <EmptyState icon={FolderOpen} title="The vault is empty">Ask an admin to set up the season folders.</EmptyState>
      </Card>
    );
  }
  return (
    <div className="stack browse-home">
      {recent.length > 0 && (
        <nav className="recent-row" aria-label="Recent folders">
          <span className="c-muted" title="Recent folders"><Icon icon={Clock} label="Recent folders" /></span>
          {recent.map((p) => (
            <Link key={p} to={browseUrl(p)} className="chip" title={p}>
              <Icon icon={Folder} />
              {nameOf(p)}
            </Link>
          ))}
        </nav>
      )}
      {subs.length > 0 && robot && (
        <section className="stack-tight" aria-labelledby="robot-title">
          <div className="section-head">
            <h2 id="robot-title">{season} Robot</h2>
            <Link to={browseUrl(robot)} className="small">Open folder</Link>
          </div>
          <ul className="tile-grid">
            {subs.map(({ f, sub }) => (
              <li key={f.path}>
                <Link to={browseUrl(f.path)} className="tile">
                  <span className="tile-top">
                    {sub && <span className="code-chip">{sub.code}</span>}
                    <strong className="ellipsis">{sub?.name ?? nameOf(f.path)}</strong>
                  </span>
                  <span className="tile-meta">
                    <span>{fileCount(f.files)}</span>
                    {f.checkedOut > 0 && (
                      <span className="badge c-danger"><Icon icon={Lock} />{f.checkedOut} checked out</span>
                    )}
                  </span>
                  <span className="tile-foot"><LastChange f={f} /></span>
                </Link>
              </li>
            ))}
          </ul>
        </section>
      )}
      {seasonOther.length > 0 && (
        <section className="stack-tight" aria-labelledby="season-title">
          <h2 id="season-title">{season} season</h2>
          <ul className="tile-grid tile-grid--small">
            {seasonOther.map((f) => <FolderTile key={f.path} path={f.path} label={nameOf(f.path)} sub={fileCount(f.files)} />)}
          </ul>
        </section>
      )}
      {other.length > 0 && (
        <section className="stack-tight" aria-labelledby="other-title">
          <h2 id="other-title">{season ? "Other folders" : "Folders"}</h2>
          <ul className="tile-grid tile-grid--small">
            {other.map((f) => /^library$/i.test(f.path)
              ? <FolderTile key={f.path} path={f.path} label={nameOf(f.path)} icon={Package} to="/library"
                sub={f.files === 1 ? "1 bought part" : `${f.files} bought parts`} />
              : <FolderTile key={f.path} path={f.path} label={nameOf(f.path)} sub={fileCount(f.files)} />)}
          </ul>
        </section>
      )}
    </div>
  );
}

type Node = { path: string; files: number; kids: Node[] };

function buildTree(folders: OverviewFolder[]): Node[] {
  const nodes = new Map<string, Node>();
  const roots: Node[] = [];
  for (const f of folders) nodes.set(f.path.toLowerCase(), { path: f.path, files: f.files, kids: [] });
  for (const n of nodes.values()) {
    const parent = nodes.get(parentOf(n.path).toLowerCase());
    (parent ? parent.kids : roots).push(n);
  }
  return roots;
}

function ancestors(path: string) {
  const out: string[] = [];
  for (let p = path; p; p = parentOf(p)) out.push(p.toLowerCase());
  return out;
}

function FolderTree({ path }: { path: string }) {
  const q = useTreeOverview();
  const [shown, setShown] = useState(false);
  useEffect(() => setShown(false), [path]);
  const roots = useMemo(() => buildTree(q.data?.folders ?? []), [q.data]);
  const [open, setOpen] = useState<Set<string>>(() => new Set(ancestors(path)));
  useEffect(() => {
    setOpen((s) => new Set([...s, ...ancestors(path)]));
  }, [path]);
  const toggle = (p: string) => setOpen((s) => {
    const next = new Set(s);
    if (!next.delete(p.toLowerCase())) next.add(p.toLowerCase());
    return next;
  });
  const here = path.toLowerCase();
  const render = (list: Node[]) => (
    <ul>
      {list.map((n) => {
        const key = n.path.toLowerCase();
        const isOpen = open.has(key);
        return (
          <li key={n.path}>
            <div className={"tree-row" + (key === here ? " is-on" : "")}>
              {n.kids.length > 0 ? (
                <button type="button" className="tree-twist" aria-expanded={isOpen}
                  aria-label={`${isOpen ? "Close" : "Open"} ${nameOf(n.path)}`} title={isOpen ? "Close" : "Open"} onClick={() => toggle(n.path)}>
                  <Icon icon={isOpen ? ChevronDown : ChevronRight} />
                </button>
              ) : <span className="tree-twist" />}
              <Link to={browseUrl(n.path)} className="tree-link" aria-current={key === here ? "page" : undefined} title={n.path}>
                <span className="ellipsis">{nameOf(n.path)}</span>
                {n.files > 0 && <span className="muted small">{n.files}</span>}
              </Link>
            </div>
            {isOpen && n.kids.length > 0 && render(n.kids)}
          </li>
        );
      })}
    </ul>
  );
  return (
    <nav className={"card folder-tree" + (shown ? " is-open" : "")} aria-label="All folders">
      <Button className="tree-toggle" icon={shown ? ChevronDown : ChevronRight} aria-expanded={shown} onClick={() => setShown(!shown)}>
        All folders
      </Button>
      <div className="tree-body">
        <Link to="/browse" className="tree-home">Vault</Link>
        {q.isPending ? <Skeleton rows={6} label="Loading folders" /> : q.isError ? null : render(roots)}
      </div>
    </nav>
  );
}

function FolderPage({ path }: { path: string }) {
  const q = useTree(path);
  const me = useMe();
  const nav = useNavigate();
  const [view, setView] = useView();
  const parts = path.split("/");
  const loaded = q.data?.path === path;
  const canCreate = /^20\d{2}\/(Robot|Field|KoP|Offseason)(\/|$)/i.test(path) && loaded;
  const qc = useQueryClient();
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState("");
  useEffect(() => {
    if (loaded) rememberFolder(path);
  }, [loaded, path]);
  const create = useMutation({
    mutationFn: () => api<{ path: string }>("/folders", {
      method: "POST", json: { repo: currentRepo(), parent: path, name: name.trim() },
    }),
    onSuccess: async (folder) => {
      setCreating(false);
      await qc.invalidateQueries({ queryKey: ["tree"] });
      nav(browseUrl(folder.path));
    },
  });
  const count = (q.data?.files.length ?? 0) + (q.data?.folders.length ?? 0);

  return (
    <div className="browse">
      <FolderTree path={path} />
      <div className="stack">
        <PageHead
          actions={<>
            <span className="seg" role="group" aria-label="View">
              <Button kind="ghost" icon={List} iconOnly label="List" aria-pressed={view === "list"} onClick={() => setView("list")} />
              <Button kind="ghost" icon={LayoutGrid} iconOnly label="Grid" aria-pressed={view === "grid"} onClick={() => setView("grid")} />
            </span>
            {/^Library(\/|$)/i.test(path) && <ButtonLink to="/library" icon={Package}>Search the library</ButtonLink>}
            {count > 0 && (
              <a className="btn" href={`/api/tree/download?path=${encodeURIComponent(path)}${currentRepo() ? `&repo=${encodeURIComponent(currentRepo()!)}` : ""}`} download>
                <Icon icon={Download} /> Download folder
              </a>
            )}
            <ButtonLink to={`/new?folder=${encodeURIComponent(path)}`} icon={FilePlus}>New file</ButtonLink>
            <ButtonLink to={`/check-in?folder=${encodeURIComponent(path)}`} icon={Upload}>Upload files</ButtonLink>
            {canCreate && <Button icon={FolderPlus} onClick={() => {
              create.reset();
              setName("");
              setCreating(true);
            }}>New folder</Button>}
          </>}
          title={parts[parts.length - 1]}
          sub={
            <nav className="crumbs" aria-label="Folder">
              <Link to="/browse">Vault</Link>
              {parts.map((p, i) => (
                <span key={i} className="crumbs">
                  <Icon icon={ChevronRight} />
                  {i === parts.length - 1 ? <span>{p}</span> : <Link to={browseUrl(parts.slice(0, i + 1).join("/"))}>{p}</Link>}
                </span>
              ))}
            </nav>
          }
        />
        <Dialog open={creating} title="New folder" onClose={() => { if (!create.isPending) setCreating(false); }}
          footer={<Button type="submit" form="new-vault-folder" kind="primary" disabled={!name.trim() || create.isPending}>
            {create.isPending ? "Creating" : "Create folder"}
          </Button>}>
          <form id="new-vault-folder" onSubmit={(e) => { e.preventDefault(); if (name.trim() && !create.isPending) create.mutate(); }}>
            <Input label="Folder name" value={name} onChange={(e) => setName(e.target.value)} maxLength={120} required autoFocus
              error={create.isError ? errorText(create.error) : null} />
          </form>
        </Dialog>
        {q.isPending ? (
          <Card><Skeleton rows={8} label="Loading the folder" /></Card>
        ) : q.isError ? (
          <Card><LoadError error={q.error} retry={q.refetch} /></Card>
        ) : count === 0 ? (
          <Card>
            <EmptyState icon={FolderOpen} title="This folder is empty">
              Files show up here after someone checks them in, from SOLIDWORKS or the website.
            </EmptyState>
          </Card>
        ) : view === "grid" ? (
          <FolderGrid data={q.data} me={me.data?.login} />
        ) : (
          <Card><FolderTable data={q.data} me={me.data?.login} /></Card>
        )}
      </div>
    </div>
  );
}

function FolderTable({ data, me }: { data: Tree; me?: string }) {
  const nav = useNavigate();
  return (
    <div className="table-wrap">
      <table className="table">
        <thead>
          <tr>
            <th>Name</th>
            <th>State</th>
            <th className="hide-narrow">Changed</th>
            <th aria-label="Download" />
          </tr>
        </thead>
        <tbody>
          {data.folders.map((f) => (
            <tr key={f.path} className="is-link folder-row" onClick={() => nav(browseUrl(f.path))}>
              <td>
                <Link to={browseUrl(f.path)} onClick={(e) => e.stopPropagation()}>
                  <span className="c-muted inline-row">
                    <Icon icon={Folder} />
                  </span>
                  {f.name}
                </Link>
              </td>
              <td className="muted small">{fileCount(f.files)}</td>
              <td className="hide-narrow" />
              <td />
            </tr>
          ))}
          {data.files.map(({ file, checkedOutBy, checkedOutByName }) => (
            <tr key={file.id} className="is-link" onClick={() => nav(`/files/${file.id}`)}>
              <td>
                <span className="line">
                  <PartNumber value={file.number} />
                  <Link to={`/files/${file.id}`} onClick={(e) => e.stopPropagation()}>
                    {file.description ?? file.name}
                  </Link>
                </span>
              </td>
              <td>
                <span className="line">
                  <FileStateBadge file={file} />
                  {checkedOutBy && <CheckoutBadge owner={checkedOutBy} ownerName={checkedOutByName} me={me} />}
                </span>
              </td>
              <td className="hide-narrow muted small nowrap">
                <Time value={file.updatedAt} />
              </td>
              <td>
                <a className="btn btn--ghost btn--icon" href={`/api/files/${file.id}/download`} download
                  aria-label={`Download ${file.name}`} title="Download CAD" onClick={(e) => e.stopPropagation()}>
                  <Icon icon={Download} />
                </a>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function FolderGrid({ data, me }: { data: Tree; me?: string }) {
  return (
    <ul className="lib-grid" aria-label="Folders and files">
      {data.folders.map((f) => (
        <li key={f.path} className="lib-card">
          <Link to={browseUrl(f.path)} className="lib-open">
            <div className="lib-thumb lib-thumb--empty" aria-hidden="true"><Icon icon={Folder} /></div>
            <strong className="lib-name">{f.name}</strong>
          </Link>
          <span className="muted small">{fileCount(f.files)}</span>
        </li>
      ))}
      {data.files.map(({ file, checkedOutBy, checkedOutByName, previewOid }) => {
        const name = file.description ?? file.name;
        return (
          <li key={file.id} className="lib-card">
            <Link to={`/files/${file.id}`} className="lib-open">
              <Thumb oid={file.kind === "drawing" ? null : previewOid ?? null} name={name} />
              <strong className="lib-name">{name}</strong>
            </Link>
            <span className="lib-foot">
              <PartNumber value={file.number} />
              <span className="lib-actions">
                <a className="btn btn--ghost btn--icon" href={`/api/files/${file.id}/download`} download
                  title="Download CAD" aria-label={`Download ${file.name}`}>
                  <Icon icon={Download} />
                </a>
              </span>
            </span>
            <span className="line">
              <FileStateBadge file={file} />
              {checkedOutBy && <CheckoutBadge owner={checkedOutBy} ownerName={checkedOutByName} me={me} />}
            </span>
          </li>
        );
      })}
    </ul>
  );
}
