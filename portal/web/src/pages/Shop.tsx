import { Download, Factory } from "lucide-react";
import { useEffect, useState } from "react";
import { Link } from "react-router";
import { useMe, useSetMade, useShop, useShopArchive } from "../api/hooks";
import type { ShopItem } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, Card, Dialog, EmptyState, Icon, LoadError, PartNumber, Skeleton, Time, errorText, useToast } from "../ui";

const ORDER = ["pdf", "dxf", "dwg", "step", "stp", "stl", "3mf", "zip"];

function ext(name: string) {
  return name.slice(name.lastIndexOf(".") + 1).toLowerCase();
}

function Files({ item }: { item: ShopItem }) {
  if (item.packageStatus === "Pending") return <span className="muted small">Exports pending</span>;
  if (item.packageStatus === "NeedsAttention") return <span className="muted small">Exports need attention</span>;
  if (item.files.length === 0) return <span className="muted small">No manufacturing files</span>;
  const files = [...item.files].sort((a, b) => ORDER.indexOf(ext(a.name)) - ORDER.indexOf(ext(b.name)));
  return (
    <span className="shop-files">
      {item.packageStatus === "Ready" && <span className="muted small">Ready</span>}
      {files.map((f) => (
        <a key={f.name} href={`/api/releases/${item.releaseId}/done/${encodeURIComponent(f.name)}`} download title={f.name}>
          <span className="inline-row">
            <Icon icon={Download} />
            {ext(f.name).toUpperCase()}
          </span>
        </a>
      ))}
    </span>
  );
}

function MadeBox({ item }: { item: ShopItem }) {
  const set = useSetMade();
  const toast = useToast();
  // Local copy so the box changes the moment it is tapped.
  const [checked, setChecked] = useState(item.made);
  useEffect(() => setChecked(item.made), [item.made]);
  return (
    <label className="check" title={item.made && item.madeBy ? `Marked by ${item.madeBy}` : undefined}>
      <input
        type="checkbox"
        checked={checked}
        disabled={item.packageStatus === "Pending" || item.packageStatus === "NeedsAttention"}
        onChange={(e) => {
          const made = e.target.checked;
          setChecked(made);
          set.mutate(
            { releaseId: item.releaseId, made },
            {
              onError: (err) => {
                setChecked(!made);
                toast(`Could not save "made" for ${item.number}. ${errorText(err)}`, "error");
              },
            },
          );
        }}
        aria-label={`Made ${item.number} rev ${item.revision}`}
      />
      <span className="hide-narrow">Made</span>
    </label>
  );
}

export function ShopPage() {
  const [archived, setArchived] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const q = useShop(archived);
  const admin = useMe().data?.admin;
  const archive = useShopArchive();
  const toast = useToast();
  const changeArchive = (id?: number) => archive.mutate(id, {
    onSuccess: () => setConfirming(false),
    onError: (err) => toast(errorText(err), "error"),
  });
  const total = q.data?.reduce((n, g) => n + g.items.length, 0) ?? 0;
  const made = q.data?.reduce((n, g) => n + g.items.filter((i) => i.made).length, 0) ?? 0;

  return (
    <>
      <PageHead
        title={archived ? "Done history" : "Done"}
        sub={q.data && total > 0 ? `${made} of ${total} released parts made.` : "Released parts and their manufacturing files."}
        actions={
          <>
            <Button onClick={() => setArchived(!archived)}>{archived ? "Released parts" : "Done history"}</Button>
            {admin && !archived && <Button disabled={made === 0} onClick={() => setConfirming(true)}>Archive completed</Button>}
          </>
        }
      />
      <Dialog open={confirming} title="Archive completed jobs?" onClose={() => setConfirming(false)}
        footer={<><Button onClick={() => setConfirming(false)}>Cancel</Button>
          <Button kind="primary" disabled={archive.isPending} onClick={() => changeArchive()}>Archive completed</Button></>}>
        <p>Move {made} completed jobs to Done history. Their made marks stay with the release.</p>
      </Dialog>
      {q.isPending ? (
        <Card>
          <Skeleton rows={8} label="Loading released parts" />
        </Card>
      ) : q.isError ? (
        <Card>
          <LoadError error={q.error} retry={q.refetch} />
        </Card>
      ) : total === 0 ? (
        <Card>
          <EmptyState icon={Factory} title={archived ? "No archived jobs" : "Nothing to make yet"}>
            Parts show up here when they are released from SOLIDWORKS.
          </EmptyState>
        </Card>
      ) : (
        q.data.map((g) => {
          const items = g.items;
          const left = g.items.filter((i) => !i.made).length;
          return (
            <Card key={g.process} title={<h2>{g.process}</h2>} actions={<span className="muted small">{left === 0 ? "All made" : `${left} to make`}</span>}>
              {items.length === 0 ? (
                <EmptyState icon={Factory} title="All made" />
              ) : (
                <div className="table-wrap">
                  <table className={archived ? "table shop-table shop-table--history" : "table shop-table"}>
                    <thead>
                      <tr>
                        <th>Made</th>
                        <th>Number</th>
                        <th>Name</th>
                        <th>Rev</th>
                        <th className="hide-narrow">Material</th>
                        <th>Files</th>
                        <th>Released by</th>
                      </tr>
                    </thead>
                    <tbody>
                      {items.map((i) => (
                        <tr key={i.releaseId} className={i.made ? "made-row" : undefined}>
                          <td>
                            {archived ? (
                              <div className="shop-history-controls">
                                <span title={i.madeAt ?? undefined}>Made by {i.madeBy}</span>
                                {admin && i.canReopen && (
                                  <Button disabled={archive.isPending} onClick={() => changeArchive(i.releaseId)}>Reopen</Button>
                                )}
                              </div>
                            ) : <MadeBox item={i} />}
                          </td>
                          <td>
                            <PartNumber value={i.number} />
                          </td>
                          <td>{i.fileId ? <Link to={`/files/${i.fileId}`}>{i.description ?? i.name}</Link> : i.name}</td>
                          <td data-label="Rev">{i.revision}</td>
                          <td className="hide-narrow">{i.material ?? ""}</td>
                          <td>
                            <Files item={i} />
                          </td>
                          <td className="muted small" data-label="Released by">
                            {i.releasedBy}, <Time value={i.releasedAt} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </Card>
          );
        })
      )}
    </>
  );
}
