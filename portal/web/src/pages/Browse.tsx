import { ChevronRight, Folder, FolderOpen } from "lucide-react";
import { Link, useNavigate, useParams } from "react-router";
import { useMe, useTree } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { Card, CheckoutBadge, EmptyState, FileStateBadge, Icon, LoadError, PartNumber, Skeleton, Time } from "../ui";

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

  return (
    <>
      <PageHead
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
      <Card>
        {q.isPending ? (
          <Skeleton rows={8} label="Loading the folder" />
        ) : q.isError ? (
          <LoadError error={q.error} retry={q.refetch} />
        ) : q.data.folders.length === 0 && q.data.files.length === 0 ? (
          <EmptyState icon={FolderOpen} title="This folder is empty">
            Files show up here after someone checks them in from SOLIDWORKS.
          </EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>State</th>
                  <th className="hide-narrow">Changed</th>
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
                  </tr>
                ))}
                {q.data.files.map(({ file, checkedOutBy }) => (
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
                        {checkedOutBy && <CheckoutBadge owner={checkedOutBy} me={me.data?.login} />}
                      </span>
                    </td>
                    <td className="hide-narrow muted small nowrap">
                      <Time value={file.updatedAt} />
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
