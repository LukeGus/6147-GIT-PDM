import { LockOpen, Unlock } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { useBreakLock, useLocks, useMe } from "../api/hooks";
import type { Lock } from "../api/types";
import { PageHead } from "../layout/Shell";
import { age, plainName } from "../lib/time";
import { Button, Card, CheckoutBadge, Dialog, EmptyState, LoadError, Notice, PartNumber, Skeleton, TextArea, Time, errorText, useToast } from "../ui";

function BreakDialog({ lock, onClose }: { lock: Lock | null; onClose: () => void }) {
  const [reason, setReason] = useState("");
  const brk = useBreakLock();
  const toast = useToast();
  // The file name already starts with the number.
  const what = lock ? (lock.name ?? lock.path) : "";
  const close = () => {
    setReason("");
    brk.reset();
    onClose();
  };
  return (
    <Dialog
      open={lock != null}
      title="Break this check out?"
      onClose={close}
      footer={
        <>
          <Button onClick={close}>Cancel</Button>
          <Button
            kind="danger-fill"
            icon={Unlock}
            disabled={brk.isPending}
            onClick={() =>
              lock &&
              brk.mutate(
                { id: lock.id, reason: reason.trim() },
                {
                  onSuccess: () => {
                    toast(`Broke ${lock.ownerName || lock.owner}'s check out of ${what}.`);
                    close();
                  },
                },
              )
            }
          >
            {brk.isPending ? "Breaking" : `Break ${lock?.ownerName || lock?.owner}'s check out`}
          </Button>
        </>
      }
    >
      {lock && (
        <>
          <p>
            <strong>{lock.ownerName || lock.owner}</strong> has <strong>{what}</strong> checked out <Time value={lock.lockedAt} mode="since" />.
          </p>
          <Notice kind="warning">
            <p>Any changes {lock.ownerName || lock.owner} has not shared stay on their PC. Ask them to check in first if you can.</p>
          </Notice>
          <TextArea label="Why (shown in the activity feed)" value={reason} onChange={(e) => setReason(e.target.value)} placeholder="Cayden is away this week" />
          {brk.isError && (
            <Notice kind="error" title="Could not break it">
              <p>{errorText(brk.error)}</p>
            </Notice>
          )}
        </>
      )}
    </Dialog>
  );
}

export function CheckoutsPage() {
  const q = useLocks();
  const me = useMe();
  const [breaking, setBreaking] = useState<Lock | null>(null);
  const locks = [...(q.data ?? [])].sort((a, b) => b.ageHours - a.ageHours);
  const admin = me.data?.admin;

  return (
    <>
      <PageHead title="Who has what" sub="Every file that is checked out right now, oldest first." />
      <Card>
        {q.isPending ? (
          <Skeleton rows={6} label="Loading check outs" />
        ) : q.isError ? (
          <LoadError error={q.error} retry={q.refetch} />
        ) : locks.length === 0 ? (
          <EmptyState icon={LockOpen} title="Nothing is checked out">
            Everyone has checked their work in.
          </EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>File</th>
                  <th>Who</th>
                  <th>How long</th>
                  {admin && (
                    <th>
                      <span className="visually-hidden">Actions</span>
                    </th>
                  )}
                </tr>
              </thead>
              <tbody>
                {locks.map((l) => (
                  <tr key={l.id}>
                    <td>
                      <span className="line">
                        <PartNumber value={l.number} />
                        {l.fileId ? <Link to={`/files/${l.fileId}`}>{plainName(l.name, l.number)}</Link> : <span className="mono">{l.path}</span>}
                      </span>
                      {(l.note || l.source === "web") && (
                        <span className="muted small">{[l.source === "web" ? "On the website" : null, l.note].filter(Boolean).join(". ")}</span>
                      )}
                    </td>
                    <td>
                      <CheckoutBadge owner={l.owner} ownerName={l.ownerName} me={me.data?.login} />
                    </td>
                    <td className={`nowrap${l.ageHours >= 72 ? " c-warning" : ""}`} title={new Date(l.lockedAt).toLocaleString()}>
                      {age(l.ageHours)}
                    </td>
                    {admin && (
                      <td className="nowrap">
                        <Button kind="danger" icon={Unlock} onClick={() => setBreaking(l)}>
                          Break check out
                        </Button>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
      {admin && <BreakDialog lock={breaking} onClose={() => setBreaking(null)} />}
    </>
  );
}
