import { ChevronRight, Download, FilePlus, Folder, FolderOpen, FolderPlus, Package, Upload } from "lucide-react";
import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, currentRepo } from "../api/client";
import { Link, useNavigate, useParams } from "react-router";
import { useMe, useTree } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { Button, ButtonLink, Card, CheckoutBadge, Dialog, EmptyState, errorText, FileStateBadge, Icon, Input, LoadError, PartNumber, Skeleton, Time } from "../ui";

function browseUrl(path: string) {
  return "/browse" + (path ? "/" + path.split("/").map(encodeURIComponent).join("/") : "");
}

export function BrowsePage() {
  const params = useParams();
  const path = (params["*"] ?? "").replace(/\/+$/, "");
  const q = useTree(path);
  const me = useMe();
  const nav = useNavigate();
  const parts = path ? path.split("/") : [];
  const canCreate = /^20\d{2}\/(Robot|Field|KoP|Offseason)(\/|$)/i.test(path) && q.data?.path === path;
  const qc = useQueryClient();
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState("");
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

  return (
    <>
      <PageHead
        actions={<>
          {/^Library(\/|$)/i.test(path) && <ButtonLink to="/library" icon={Package}>Search the library</ButtonLink>}
          {path && (q.data?.files.length ?? 0) + (q.data?.folders.length ?? 0) > 0 && (
            <a className="btn" href={`/api/tree/download?path=${encodeURIComponent(path)}${currentRepo() ? `&repo=${encodeURIComponent(currentRepo()!)}` : ""}`} download>
              <Icon icon={Download} /> Download folder
            </a>
          )}
          {path && (
            <>
              <ButtonLink to={`/new?folder=${encodeURIComponent(path)}`} icon={FilePlus}>New file</ButtonLink>
              <ButtonLink to={`/check-in?folder=${encodeURIComponent(path)}`} icon={Upload}>Upload files</ButtonLink>
            </>
          )}
          {canCreate && <Button icon={FolderPlus} onClick={() => {
            create.reset();
            setName("");
            setCreating(true);
          }}>New folder</Button>}
        </>}
        title={parts.length ? parts[parts.length - 1] : "Vault"}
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
      <Card>
        {q.isPending ? (
          <Skeleton rows={8} label="Loading the folder" />
        ) : q.isError ? (
          <LoadError error={q.error} retry={q.refetch} />
        ) : q.data.folders.length === 0 && q.data.files.length === 0 ? (
          <EmptyState icon={FolderOpen} title="This folder is empty">
            Files show up here after someone checks them in, from SOLIDWORKS or the website.
          </EmptyState>
        ) : (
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
                {q.data.folders.map((f) => (
                  <tr key={f.path} className="is-link folder-row" onClick={() => nav(browseUrl(f.path))}>
                    <td>
                      <Link to={browseUrl(f.path)} onClick={(e) => e.stopPropagation()}>
                        <span className="c-muted inline-row">
                          <Icon icon={Folder} />
                        </span>
                        {f.name}
                      </Link>
                    </td>
                    <td className="muted small">{f.files === 0 ? "No files yet" : f.files === 1 ? "1 file" : `${f.files} files`}</td>
                    <td className="hide-narrow" />
                    <td />
                  </tr>
                ))}
                {q.data.files.map(({ file, checkedOutBy, checkedOutByName }) => (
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
                        {checkedOutBy && <CheckoutBadge owner={checkedOutBy} ownerName={checkedOutByName} me={me.data?.login} />}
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
        )}
      </Card>
    </>
  );
}
