import { Box, Download, ExternalLink, Plus, Search } from "lucide-react";
import { useMemo, useState } from "react";
import { Link, useSearchParams } from "react-router";
import { currentRepo } from "../api/client";
import { useLibrary } from "../api/hooks";
import type { LibraryItem } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, Card, EmptyState, FileStateBadge, Icon, LoadError, PartNumber, Skeleton } from "../ui";
import { AddPartDialog, LibraryRequests } from "./LibraryAdd";

const ALL = "";
const RECENT = "recent";
const RECENT_KEY = "pdm-library-recent";

export function recentIds(): number[] {
  try {
    const v = JSON.parse(localStorage.getItem(RECENT_KEY) ?? "[]");
    return Array.isArray(v) ? v.filter((n): n is number => typeof n === "number") : [];
  } catch {
    return [];
  }
}

// Library parts this person opened or downloaded last, newest first. Kept in this browser only.
export function rememberPart(id: number) {
  try {
    localStorage.setItem(RECENT_KEY, JSON.stringify([id, ...recentIds().filter((n) => n !== id)].slice(0, 8)));
  } catch {
    // Some private windows block storage. Recent just stays empty.
  }
}

function folderOf(path: string) {
  return path.slice(0, path.lastIndexOf("/"));
}

function words(item: LibraryItem) {
  const f = item.file;
  return [item.name, f.description, f.name, f.number, item.vendor, item.vendorPn, item.category, item.group].join(" ").toLowerCase();
}

export function matches(item: LibraryItem, q: string) {
  const text = words(item);
  return q.toLowerCase().split(/\s+/).filter(Boolean).every((w) => text.includes(w));
}

export function Thumb({ oid, name }: { oid: string | null; name: string }) {
  const [failed, setFailed] = useState(false);
  if (!oid || failed) {
    return (
      <div className="lib-thumb lib-thumb--empty" aria-hidden="true">
        <Icon icon={Box} />
      </div>
    );
  }
  return <img className="lib-thumb" src={`/api/blobs/${oid}/preview.png`} alt={name} loading="lazy" onError={() => setFailed(true)} />;
}

export function LibraryPage() {
  const q = useLibrary();
  const [params, setParams] = useSearchParams();
  const [adding, setAdding] = useState(false);
  const search = params.get("q") ?? "";
  const category = params.get("c") ?? ALL;
  const vendor = params.get("v") ?? ALL;
  const set = (key: string, value: string) => {
    const next = new URLSearchParams(params);
    if (value) next.set(key, value);
    else next.delete(key);
    setParams(next, { replace: true });
  };

  const items = q.data ?? [];
  const groups = useMemo(() => {
    const out = new Map<string, Map<string, number>>();
    for (const i of items) {
      const g = out.get(i.group) ?? new Map<string, number>();
      g.set(i.category, (g.get(i.category) ?? 0) + 1);
      out.set(i.group, g);
    }
    return out;
  }, [items]);
  const vendors = useMemo(() => [...new Set(items.map((i) => i.vendor).filter((v): v is string => !!v))].sort(), [items]);
  const recent = recentIds();
  const inCategory = (i: LibraryItem) =>
    !category || (category === RECENT ? recent.includes(i.file.id) : `${i.group}/${i.category}` === category);
  let shown = items.filter((i) => inCategory(i) && (!vendor || i.vendor === vendor) && matches(i, search));
  if (category === RECENT) shown = [...shown].sort((a, b) => recent.indexOf(a.file.id) - recent.indexOf(b.file.id));
  const folders = [...new Set(shown.map((i) => folderOf(i.file.path)))];
  const repo = currentRepo();
  const categoryName = category.slice(category.indexOf("/") + 1);
  const recentCount = items.filter((i) => recent.includes(i.file.id)).length;

  return (
    <>
      <PageHead
        title="Library"
        sub="Motors, gearboxes, hardware and other bought parts. Open one to see it in 3D, download it, or insert it from the 6147 tab in SOLIDWORKS."
        actions={<>
          {category && category !== RECENT && folders.length === 1 && (
            <a className="btn" href={`/api/tree/download?path=${encodeURIComponent(folders[0])}${repo ? `&repo=${encodeURIComponent(repo)}` : ""}`} download>
              <Icon icon={Download} /> Download {categoryName}
            </a>
          )}
          <Button kind="primary" icon={Plus} onClick={() => setAdding(true)}>Add a part</Button>
        </>}
      />
      <AddPartDialog open={adding} onClose={() => setAdding(false)} />
      <div className="lib">
        <nav className="lib-side" aria-label="Categories">
          <button type="button" className={"lib-cat" + (!category ? " is-on" : "")} onClick={() => set("c", ALL)}>
            <span>All parts</span>
            <span className="muted small">{items.length}</span>
          </button>
          {recentCount > 0 && (
            <button type="button" className={"lib-cat" + (category === RECENT ? " is-on" : "")} aria-pressed={category === RECENT}
              onClick={() => set("c", category === RECENT ? ALL : RECENT)}>
              <span>Recent</span>
              <span className="muted small">{recentCount}</span>
            </button>
          )}
          {[...groups].map(([group, cats]) => (
            <div key={group} className="lib-group">
              <div className="side-title">{group}</div>
              {[...cats].map(([cat, n]) => {
                const key = `${group}/${cat}`;
                return (
                  <button type="button" key={cat} className={"lib-cat" + (category === key ? " is-on" : "")}
                    aria-pressed={category === key} onClick={() => set("c", category === key ? ALL : key)}>
                    <span>{cat}</span>
                    <span className="muted small">{n}</span>
                  </button>
                );
              })}
            </div>
          ))}
        </nav>
        <div className="stack">
          <LibraryRequests />
          <div className="lib-tools">
            <div className="search">
              <span className="search-icon c-muted"><Icon icon={Search} /></span>
              <input className="input search-input" type="search" placeholder="Search by name, part number or vendor"
                aria-label="Search the library" value={search} onChange={(e) => set("q", e.target.value)} />
            </div>
            <select className="select filter" aria-label="Vendor" value={vendor} onChange={(e) => set("v", e.target.value)}>
              <option value="">All vendors</option>
              {vendors.map((v) => <option key={v} value={v}>{v}</option>)}
            </select>
          </div>
          {q.isPending ? (
            <Card><Skeleton rows={8} label="Loading the library" /></Card>
          ) : q.isError ? (
            <Card><LoadError error={q.error} retry={q.refetch} /></Card>
          ) : shown.length === 0 ? (
            <Card>
              <EmptyState icon={Box} title={items.length ? "No parts match" : "The library is empty"}>
                {items.length ? "Try fewer words or pick All parts. Not in the library yet? Use Add a part." : "Use Add a part to bring in a STEP file from a vendor."}
              </EmptyState>
            </Card>
          ) : (
            <ul className="lib-grid" aria-label="Parts">
              {shown.map((i) => {
                const name = i.name ?? i.file.description ?? i.file.name;
                return (
                  <li key={i.file.id} className="lib-card">
                    <Link to={`/files/${i.file.id}`} className="lib-open" onClick={() => rememberPart(i.file.id)}>
                      <Thumb oid={i.previewOid} name={name} />
                      <strong className="lib-name">{name}</strong>
                    </Link>
                    <span className="muted small ellipsis">{[i.vendor, i.vendorPn].filter(Boolean).join(" ") || i.category}</span>
                    <span className="lib-foot">
                      <PartNumber value={i.file.number} copy />
                      <FileStateBadge file={i.file} />
                      <span className="lib-actions">
                        {i.source && (
                          <a className="btn btn--ghost btn--icon" href={i.source} target="_blank" rel="noreferrer"
                            title="Vendor page" aria-label={`Vendor page for ${name}`}>
                            <Icon icon={ExternalLink} />
                          </a>
                        )}
                        <a className="btn btn--ghost btn--icon" href={`/api/files/${i.file.id}/download`} download
                          title="Download CAD" aria-label={`Download ${name}`} onClick={() => rememberPart(i.file.id)}>
                          <Icon icon={Download} />
                        </a>
                      </span>
                    </span>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      </div>
    </>
  );
}
