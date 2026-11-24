import { Trash2 } from "lucide-react";
import { Link } from "react-router";
import { useDeleted, useMe } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { plainName } from "../lib/time";
import { Card, CopyButton, EmptyState, LoadError, Notice, PartNumber, Skeleton, Time } from "../ui";

export function DeletedPage() {
  const q = useDeleted();
  const me = useMe();
  return (
    <>
      <PageHead title="Deleted" sub="Deleted files are never really gone. Each one is kept in history and can come back." />
      <Notice title="How to get a file back">
        <p>1. Ask an admin, or open SOLIDWORKS with the 6147 tab.</p>
        <p>2. At the bottom of the 6147 tab, choose Deleted files, find the file and choose Restore.</p>
        <p>3. Check it in. It is back for everyone with its old history.</p>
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
              </li>
            ))}
          </ul>
        )}
      </Card>
    </>
  );
}
