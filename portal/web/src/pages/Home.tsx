import { Activity as ActivityIcon, BadgeCheck, Hash, Pencil } from "lucide-react";
import { Link } from "react-router";
import { useActivity, useAddin, useLocks, useMe, useRecentReleases } from "../api/hooks";
import type { Activity } from "../api/types";
import { PageHead } from "../layout/Shell";
import { plainName } from "../lib/time";
import { ButtonLink, Card, EmptyState, LoadError, PartNumber, Skeleton, StatusBadge, Time } from "../ui";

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

function MyCheckouts() {
  const me = useMe();
  const q = useLocks();
  if (q.isPending || me.isPending) return <Skeleton rows={3} label="Loading your check outs" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  const mine = q.data.filter((l) => l.owner === me.data?.login);
  if (mine.length === 0)
    return (
      <EmptyState icon={Pencil} title="You have nothing checked out">
        Check out a file in SOLIDWORKS with the 6147 tab when you want to change it.
      </EmptyState>
    );
  return (
    <ul className="list">
      {mine.map((l) => (
        <li key={l.id}>
          <div className="grow">
            <p className="line">
              <PartNumber value={l.number} />
              {l.fileId ? <Link to={`/files/${l.fileId}`}>{plainName(l.name, l.number)}</Link> : <span>{plainName(l.name, l.number)}</span>}
            </p>
            <p className="muted small">
              Checked out <Time value={l.lockedAt} mode="since" />
            </p>
          </div>
        </li>
      ))}
    </ul>
  );
}

function RecentReleases() {
  const q = useRecentReleases(8);
  if (q.isPending) return <Skeleton rows={4} label="Loading releases" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={BadgeCheck} title="Nothing is released yet">
        When a part is ready to make, release it from SOLIDWORKS. It then shows up here and in Shop.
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
  const addin = useAddin();
  const name = me.data?.fullName?.split(" ")[0] || me.data?.login;
  return (
    <>
      <PageHead
        title={name ? `Hi ${name}` : "Home"}
        sub="Your check outs, what the team did lately, and what is ready to make."
        actions={
          <ButtonLink to="/numbers" kind="primary" icon={Hash}>
            Get a part number
          </ButtonLink>
        }
      />
      <div className="grid-main">
        <div className="stack">
          {addin.data?.downloadUrl && (
            <Card title="SOLIDWORKS add-in">
              <a href={addin.data.downloadUrl}>Get 6147 PDM for Windows</a>
            </Card>
          )}
          <Card title="My check outs">
            <MyCheckouts />
          </Card>
          <Card title="Recent activity">
            <ActivityList />
          </Card>
        </div>
        <Card title="Recently released">
          <RecentReleases />
        </Card>
      </div>
    </>
  );
}
