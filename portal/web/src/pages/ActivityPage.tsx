import { useInfiniteQuery } from "@tanstack/react-query";
import { Activity as ActivityIcon } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { api, withRepo } from "../api/client";
import { useMe } from "../api/hooks";
import type { Activity } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, Card, EmptyState, LoadError, Select, Skeleton, Time } from "../ui";

const TYPES: { id: string; label: string }[] = [
  { id: "", label: "Everything" },
  { id: "push", label: "Check ins" },
  { id: "checkout", label: "Check outs" },
  { id: "release", label: "Releases" },
  { id: "number", label: "New numbers" },
  { id: "shop", label: "Done list" },
  { id: "lock", label: "Broken check outs" },
  { id: "warning", label: "Problems" },
];

const PAGE = 50;

export function ActivityPage() {
  const me = useMe();
  const [type, setType] = useState("");
  const [mine, setMine] = useState(false);
  const user = mine ? me.data?.login : undefined;
  const q = useInfiniteQuery({
    queryKey: ["activity", "all", type, user ?? ""],
    initialPageParam: null as number | null,
    queryFn: ({ pageParam }) => {
      const p = new URLSearchParams({ limit: String(PAGE) });
      if (pageParam) p.set("before", String(pageParam));
      if (type) p.set("type", type);
      if (user) p.set("user", user);
      return api<Activity[]>(withRepo(`/activity?${p}`));
    },
    getNextPageParam: (last) => (last.length === PAGE ? last[last.length - 1].id : null),
  });
  const rows = q.data?.pages.flat() ?? [];
  return (
    <>
      <PageHead title="Activity" sub="Everything the team did, newest first." />
      <Card>
        <div className="card-body btn-row">
          <div className="filter">
            <Select label="Show" value={type} onChange={(e) => setType(e.target.value)}>
              {TYPES.map((t) => (
                <option key={t.id} value={t.id}>{t.label}</option>
              ))}
            </Select>
          </div>
          <label className="line">
            <input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} />
            Only mine
          </label>
        </div>
        {q.isPending ? (
          <Skeleton rows={8} label="Loading activity" />
        ) : q.isError ? (
          <LoadError error={q.error} retry={q.refetch} />
        ) : rows.length === 0 ? (
          <EmptyState icon={ActivityIcon} title="Nothing matches">Pick Everything to see all activity.</EmptyState>
        ) : (
          <>
            <ul className="list">
              {rows.map((a) => (
                <li key={a.id}>
                  <div className="grow">
                    <p>{a.fileId ? <Link to={`/files/${a.fileId}`}>{a.text}</Link> : a.text}</p>
                    <p className="muted small"><Time value={a.time} /></p>
                  </div>
                </li>
              ))}
            </ul>
            {q.hasNextPage && (
              <div className="card-body center">
                <Button onClick={() => q.fetchNextPage()} disabled={q.isFetchingNextPage}>
                  {q.isFetchingNextPage ? "Loading" : "Show older"}
                </Button>
              </div>
            )}
          </>
        )}
      </Card>
    </>
  );
}
