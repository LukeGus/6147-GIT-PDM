import { Activity as ActivityIcon, FilePlus, MessageSquare, Pencil, Upload } from "lucide-react";
import { Link } from "react-router";
import { useActivity, useLocks, useMe, useNotifications } from "../api/hooks";
import type { Activity, Lock } from "../api/types";
import { PageHead } from "../layout/Shell";
import { plainName } from "../lib/time";
import { ButtonLink, Card, EmptyState, LoadError, PartNumber, Skeleton, Time } from "../ui";
import { DownloadToEdit, UndoCheckOutButton } from "../work/Actions";

function fileLink(a: Pick<Activity, "fileId" | "path">) {
  return a.fileId ? `/files/${a.fileId}` : null;
}

export function ActivityList({ limit = 15 }: { limit?: number }) {
  const q = useActivity(limit);
  if (q.isPending) return <Skeleton rows={6} label="Loading activity" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={ActivityIcon} title="Nothing has happened yet">
        Check-ins, releases and new numbers show up here as they happen.
      </EmptyState>
    );
  return (
    <ul className="list">
      {q.data.map((a) => {
        const to = fileLink(a);
        return (
          <li key={a.id}>
            <div className="grow">
              <p>{to ? <Link to={to}>{a.text}</Link> : a.text}</p>
              <p className="muted small">
                <Time value={a.time} />
              </p>
            </div>
          </li>
        );
      })}
    </ul>
  );
}

function CheckoutRow({ l }: { l: Lock }) {
  const old = l.ageHours >= 72;
  const file = l.fileId && l.kind ? { id: l.fileId, name: l.name ?? l.path, kind: l.kind } : null;
  return (
    <li>
      <div className="grow stack-tight">
        <p className="line">
          <PartNumber value={l.number} />
          {l.fileId ? <Link to={`/files/${l.fileId}`}>{plainName(l.name, l.number)}</Link> : <span>{plainName(l.name, l.number)}</span>}
        </p>
        <p className={"small " + (old ? "c-warning" : "muted")}>
          Checked out <Time value={l.lockedAt} mode="since" />
          {l.source === "web" ? " on the website" : ""}
          {old ? ". Check it in or undo it so others can work on it." : ""}
          {l.note ? `. ${l.note}` : ""}
        </p>
      </div>
      {file && (
        <div className="btn-row hide-phone">
          <DownloadToEdit file={file} />
          <UndoCheckOutButton file={file} label="Undo" />
        </div>
      )}
    </li>
  );
}

function MyCheckouts({ mine }: { mine: Lock[] }) {
  if (mine.length === 0)
    return (
      <EmptyState icon={Pencil} title="You have nothing checked out">
        Open a file and choose Check out when you want to change it. You can also use the 6147 tab in SOLIDWORKS.
      </EmptyState>
    );
  return (
    <ul className="list">
      {mine.map((l) => (
        <CheckoutRow key={l.id} l={l} />
      ))}
    </ul>
  );
}

function Requests() {
  const q = useNotifications();
  const asks = q.data?.filter((n) => !n.read) ?? [];
  if (asks.length === 0) return null;
  return (
    <Card title="Messages for you">
      <ul className="list">
        {asks.map((n) => (
          <li key={n.id}>
            <div className="grow stack-tight">
              <p className="line">
                <span className="c-info">
                  <MessageSquare className="icon" strokeWidth={1.75} aria-hidden="true" />
                </span>
                {n.fileId ? <Link to={`/files/${n.fileId}`}>{n.text}</Link> : n.text}
              </p>
              <p className="muted small">
                <Time value={n.createdAt} />
              </p>
            </div>
          </li>
        ))}
      </ul>
    </Card>
  );
}

export function HomePage() {
  const me = useMe();
  const locks = useLocks();
  const name = me.data?.fullName?.split(" ")[0] || me.data?.login;
  const mine = (locks.data ?? []).filter((l) => l.owner === me.data?.login).sort((a, b) => b.ageHours - a.ageHours);
  return (
    <>
      <PageHead
        title={name ? `Hi ${name}` : "Home"}
        sub="What you have checked out and what the team did lately."
        actions={
          mine.length > 0 ? (
            <>
              <ButtonLink to="/new" icon={FilePlus}>New file</ButtonLink>
              <ButtonLink to="/check-in" kind="primary" icon={Upload}>
                {mine.length === 1 ? "Check in 1 file" : `Check in ${mine.length} files`}
              </ButtonLink>
            </>
          ) : (
            <ButtonLink to="/new" kind="primary" icon={FilePlus}>New file</ButtonLink>
          )
        }
      />
      <div className="stack">
        <Requests />
        <div className="grid-2">
          <Card title="My check outs">
            {locks.isPending || me.isPending ? (
              <Skeleton rows={3} label="Loading your check outs" />
            ) : locks.isError ? (
              <LoadError error={locks.error} retry={locks.refetch} />
            ) : (
              <MyCheckouts mine={mine} />
            )}
          </Card>
          <Card title="Recent activity" actions={<Link to="/activity" className="small">See all</Link>}>
            <ActivityList limit={10} />
          </Card>
        </div>
      </div>
    </>
  );
}
