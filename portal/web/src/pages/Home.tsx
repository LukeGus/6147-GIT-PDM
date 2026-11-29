import { Activity as ActivityIcon, BadgeCheck, FilePlus, MessageSquare, Pencil, Upload } from "lucide-react";
import { Link } from "react-router";
import { useActivity, useLocks, useMe, useMyNumbers, useNotifications, useRecentReleases } from "../api/hooks";
import type { Activity, Lock } from "../api/types";
import { PageHead } from "../layout/Shell";
import { plainName } from "../lib/time";
import { ButtonLink, Card, EmptyState, LoadError, PartNumber, Skeleton, StatusBadge, Time } from "../ui";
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

const SHOW_NUMBERS = 5;

function MyNumbers() {
  const q = useMyNumbers();
  const now = Date.now();
  const open = q.data?.filter((n) => !n.usedAt && new Date(n.expiresAt).getTime() > now) ?? [];
  if (q.isPending || open.length === 0) return null;
  return (
    <Card title="Numbers you have not used yet">
      <ul className="list">
        {open.slice(0, SHOW_NUMBERS).map((n) => (
          <li key={n.number}>
            <div className="grow stack-tight">
              <p className="line">
                <PartNumber value={n.number} copy />
                <span>{n.description ?? n.kind}</span>
              </p>
              <p className="muted small">
                Goes back <Time value={n.expiresAt} /> if no file uses it.
              </p>
            </div>
          </li>
        ))}
      </ul>
      {open.length > SHOW_NUMBERS && <p className="card-body muted small">And {open.length - SHOW_NUMBERS} more.</p>}
    </Card>
  );
}

function RecentReleases() {
  const q = useRecentReleases(5);
  if (q.isPending) return <Skeleton rows={4} label="Loading releases" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={BadgeCheck} title="Nothing is released yet">
        When a part is ready to make, release it from its page or from SOLIDWORKS. It then shows up here and in Done.
      </EmptyState>
    );
  return (
    <ul className="list">
      {q.data.map((r) => (
        <li key={r.release.id}>
          <div className="grow">
            <p className="line">
              <PartNumber value={r.release.number} />
              {r.fileId ? <Link to={`/files/${r.fileId}`}>{r.description ?? r.name}</Link> : <span>{r.name}</span>}
            </p>
            <p className="muted small">
              {r.release.releasedBy} released rev {r.release.revision} <Time value={r.release.releasedAt} />
            </p>
          </div>
          {r.current ? <StatusBadge kind="released">Rev {r.release.revision}</StatusBadge> : <span className="muted small">Replaced</span>}
        </li>
      ))}
    </ul>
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
        sub="Your work, what the team did lately, and what is ready to make."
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
      <div className="grid-main">
        <div className="stack">
          <Requests />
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
            <ActivityList limit={6} />
          </Card>
        </div>
        <div className="stack">
          <MyNumbers />
          <Card title="Recently released">
            <RecentReleases />
          </Card>
          <Card title="No add-in on this computer?">
            <div className="card-body stack-tight">
              <p>You can do everything here: check out, download, edit in SOLIDWORKS, then check in.</p>
              <p className="muted small">On your own laptop the SOLIDWORKS add-in is quicker. Get it with the download button at the top.</p>
            </div>
          </Card>
        </div>
      </div>
    </>
  );
}
