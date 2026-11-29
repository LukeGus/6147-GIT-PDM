import { ArchiveRestore, Trash2 } from "lucide-react";
import { Link, useNavigate } from "react-router";
import { useDeleted, useMe, useRestore } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { plainName } from "../lib/time";
import { Button, Card, CopyButton, EmptyState, errorText, LoadError, Notice, PartNumber, Skeleton, Time } from "../ui";

function Restore({ id }: { id: number }) {
  const restore = useRestore();
  const nav = useNavigate();
  return (
    <div className="stack-tight">
      <Button icon={ArchiveRestore} disabled={restore.isPending}
        onClick={() => restore.mutate(id, { onSuccess: (r) => { const f = r.files[0]?.fileId; if (f) nav(`/files/${f}`); } })}>
        {restore.isPending ? "Bringing it back" : "Restore"}
      </Button>
      {restore.isError && <span role="alert" className="c-danger small">{errorText(restore.error)}</span>}
    </div>
  );
}

export function DeletedPage() {
  const q = useDeleted();
  const me = useMe();
  return (
    <>
      <PageHead title="Deleted" sub="Deleted files are never really gone. Each one is kept in history and can come back." />
      <Notice title="How to get a file back">
        <p>Choose Restore next to the file. It comes back for everyone with its old history, together with the files deleted at the same time.</p>
        <p className="muted small">In SOLIDWORKS you can also use Deleted files at the bottom of the 6147 tab.</p>
      </Notice>
      <Card>
        {q.isPending ? (
          <Skeleton rows={5} label="Loading deleted files" />
        ) : q.isError ? (
          <LoadError error={q.error} retry={q.refetch} />
        ) : q.data.length === 0 ? (
          <EmptyState icon={Trash2} title="Nothing has been deleted">
            Files someone deletes show up here.
          </EmptyState>
        ) : (
          <ul className="list">
            {q.data.map((d) => (
              <li key={d.fileId}>
                <div className="grow stack-tight">
                  <p className="line">
                    <PartNumber value={d.number} />
                    <Link to={`/files/${d.fileId}`}>{plainName(d.path.split("/").pop(), d.number)}</Link>
                  </p>
                  <p className="muted small">
                    {d.deletedBy} deleted it <Time value={d.deletedAt} />. It was in {d.path.split("/").slice(0, -1).join("/") || "the vault"}.
                  </p>
                  {me.data?.admin && (
                    <details>
                      <summary className="small muted">Git command for admins</summary>
                      <p className="line">
                        <code>{d.restoreCommand}</code>
                        <CopyButton text={d.restoreCommand} label="Copy the command" />
                      </p>
                    </details>
                  )}
                </div>
                <Restore id={d.fileId} />
              </li>
            ))}
          </ul>
        )}
      </Card>
    </>
  );
}
