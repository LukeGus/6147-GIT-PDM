import { BadgeCheck, Check, CircleDashed, CloudDownload, FilePen, Lock, Pencil, RotateCcw, Trash2, type LucideIcon } from "lucide-react";
import type { FileSummary } from "../api/types";

// Same icon, color and words as the add-in. See docs/UI.md, section 4.
export type StatusKind = "mine" | "theirs" | "outdated" | "modified" | "wip" | "released" | "revising" | "deleted" | "made";

export const STATUS: Record<StatusKind, { icon: LucideIcon; color: string }> = {
  mine: { icon: Pencil, color: "c-link" },
  theirs: { icon: Lock, color: "c-danger" },
  outdated: { icon: CloudDownload, color: "c-warning" },
  modified: { icon: FilePen, color: "c-info" },
  wip: { icon: CircleDashed, color: "c-muted" },
  released: { icon: BadgeCheck, color: "c-success" },
  revising: { icon: RotateCcw, color: "c-warning" },
  deleted: { icon: Trash2, color: "c-muted" },
  made: { icon: Check, color: "c-success" },
};

export function StatusBadge({ kind, children, title }: { kind: StatusKind; children: React.ReactNode; title?: string }) {
  const { icon: Icon, color } = STATUS[kind];
  return (
    <span className={`badge ${color}`} title={title}>
      <Icon className="icon" strokeWidth={1.75} aria-hidden="true" />
      <span>{children}</span>
    </span>
  );
}

// The workflow state of a file in words.
export function FileStateBadge({ file, revisingBy }: { file: Pick<FileSummary, "state" | "revision" | "deleted">; revisingBy?: string | null }) {
  if (file.deleted) return <StatusBadge kind="deleted">Deleted</StatusBadge>;
  if (file.state === "Released") return <StatusBadge kind="released">Released, rev {file.revision}</StatusBadge>;
  if (file.state === "Revising")
    return <StatusBadge kind="revising">{revisingBy ? `Being revised by ${revisingBy}` : "Being revised"}</StatusBadge>;
  return <StatusBadge kind="wip">Work in progress</StatusBadge>;
}

export function CheckoutBadge({ owner, me, ownerName }: { owner: string; me: string | undefined; ownerName?: string | null }) {
  return owner === me ? (
    <StatusBadge kind="mine">Checked out by you</StatusBadge>
  ) : (
    <StatusBadge kind="theirs">Checked out by {ownerName || owner}</StatusBadge>
  );
}
