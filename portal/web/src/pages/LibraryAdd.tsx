import { useMutation, useQueryClient } from "@tanstack/react-query";
import { FileBox, RotateCcw, Trash2 } from "lucide-react";
import { useState } from "react";
import { api, currentRepo } from "../api/client";
import { useLibraryCategories, useLibraryRequests, useMe } from "../api/hooks";
import type { LibraryRequest } from "../api/types";
import { Button, Card, Dialog, DropZone, errorText, Icon, Input, Notice, Select, Time } from "../ui";

export const VENDORS = [
  "REV Robotics", "CTRE", "WCP", "AndyMark", "The Thrifty Bot", "Swerve Drive Specialties", "Redux Robotics",
  "Limelight", "VEX Robotics", "Studica", "Swyft Robotics", "McMaster-Carr", "Other",
];

const STEP = /\.(step|stp|zip)$/i;

export function categoryLabel(c: string) {
  return c.replace("/", ", ");
}

type Form = { vendor: string; vendorPn: string; name: string; category: string; material: string; sourcePage: string; url: string };
const EMPTY: Form = { vendor: "", vendorPn: "", name: "", category: "", material: "", sourcePage: "", url: "" };

// Asks for a new library part. The website keeps the file. An add-in in SOLIDWORKS makes it into a part.
export function AddPartDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const cats = useLibraryCategories();
  const qc = useQueryClient();
  const [form, setForm] = useState<Form>(EMPTY);
  const [file, setFile] = useState<File | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const set = (k: keyof Form) => (e: { target: { value: string } }) => setForm((f) => ({ ...f, [k]: e.target.value }));
  const send = useMutation({
    mutationFn: async () => {
      const req = await api<LibraryRequest>("/library/requests", {
        method: "POST",
        json: { repo: currentRepo(), ...form, url: file ? null : form.url.trim() || null },
      });
      if (file) {
        try {
          await api(`/library/requests/${req.id}/file?name=${encodeURIComponent(file.name)}`, { method: "PUT", body: file });
        } catch (e) {
          await api(`/library/requests/${req.id}`, { method: "DELETE" }).catch(() => undefined);
          throw e;
        }
      }
    },
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: ["libraryRequests"] });
      setForm(EMPTY);
      setFile(null);
      onClose();
    },
  });
  const ready = (file || form.url.trim()) && form.vendor.trim() && form.vendorPn.trim() && form.name.trim() && form.category;

  return (
    <Dialog open={open} title="Add a part to the library" onClose={() => { if (!send.isPending) onClose(); }}
      footer={<Button type="submit" form="library-add" kind="primary" disabled={!ready || send.isPending}>
        {send.isPending ? "Sending" : "Add part"}
      </Button>}>
      <form id="library-add" className="form" onSubmit={(e) => { e.preventDefault(); if (ready && !send.isPending) send.mutate(); }}>
        <p className="muted small">
          Download the STEP file from the vendor's product page, then add it here. Someone with SOLIDWORKS and the 6147 tab
          turns it into a part. You get a notice when it is in the library. Vendor CAD is for team use only.
        </p>
        {file ? (
          <div className="line">
            <span className="inline-row"><Icon icon={FileBox} /> {file.name}</span>
            <Button kind="ghost" onClick={() => setFile(null)}>Pick another file</Button>
          </div>
        ) : (
          <DropZone title="Drop the STEP or ZIP file here" accept=".step,.stp,.zip" onFiles={(files) => {
            const f = files[0];
            if (!STEP.test(f.name)) setFileError("Pick a .step, .stp or .zip file.");
            else { setFileError(null); setFile(f); }
          }}>
            Or paste a direct download link below.
          </DropZone>
        )}
        {fileError && <Notice kind="error">{fileError}</Notice>}
        {!file && <Input label="Download link (optional)" type="url" placeholder="https://" value={form.url} onChange={set("url")} />}
        <Input label="Vendor" list="library-vendors" value={form.vendor} onChange={set("vendor")} required maxLength={60} />
        <datalist id="library-vendors">{VENDORS.map((v) => <option key={v} value={v} />)}</datalist>
        <Input label="Vendor part number" value={form.vendorPn} onChange={set("vendorPn")} required maxLength={40}
          help="Letters, numbers, dots and dashes, like REV-21-1650." />
        <Input label="Name" value={form.name} onChange={set("name")} required maxLength={60} help="Short and plain, like NEO Vortex." />
        <Select label="Category" value={form.category} onChange={set("category")} required>
          <option value="">Pick a category</option>
          {(cats.data ?? []).map((c) => <option key={c} value={c}>{categoryLabel(c)}</option>)}
        </Select>
        <Input label="Material (optional)" value={form.material} onChange={set("material")} placeholder="Mixed" maxLength={60} />
        <Input label="Product page (optional)" type="url" placeholder="https://" value={form.sourcePage} onChange={set("sourcePage")} />
        {send.isError && <Notice kind="error">{errorText(send.error)}</Notice>}
      </form>
    </Dialog>
  );
}

const WORDS: Record<string, string> = {
  upload: "Uploading",
  waiting: "Waiting for SOLIDWORKS",
  working: "Being made",
  failed: "Could not be made",
};

// Parts people asked for that are not in the library yet.
export function LibraryRequests() {
  const q = useLibraryRequests();
  const me = useMe();
  const qc = useQueryClient();
  const act = useMutation({
    mutationFn: ({ id, retry }: { id: number; retry: boolean }) =>
      api(`/library/requests/${id}${retry ? "/retry" : ""}`, { method: retry ? "POST" : "DELETE" }),
    onSettled: () => qc.invalidateQueries({ queryKey: ["libraryRequests"] }),
  });
  const open = (q.data ?? []).filter((r) => r.status !== "done");
  if (!open.length) return null;
  const mine = (r: LibraryRequest) => r.requestedBy === me.data?.login || me.data?.admin;
  return (
    <Card title="Waiting to be added">
      <ul className="list" aria-label="Waiting to be added">
        {open.map((r) => (
          <li key={r.id} className="line lib-request">
            <span className="stack-tight">
              <strong>{r.name}</strong>
              <span className="muted small">
                {r.vendor} {r.vendorPn}, {categoryLabel(r.category)}. Asked by {r.requestedBy} <Time value={r.requestedAt} />.
              </span>
              <span className={"small " + (r.status === "failed" ? "c-danger" : "muted")}>
                {WORDS[r.status]}{r.status === "working" && r.claimedBy ? ` by ${r.claimedBy}` : ""}{r.error ? `: ${r.error}` : ""}
              </span>
            </span>
            {mine(r) && (
              <span className="lib-actions">
                {r.status === "failed" && (
                  <Button kind="ghost" iconOnly icon={RotateCcw} label={`Try ${r.name} again`} disabled={act.isPending}
                    onClick={() => act.mutate({ id: r.id, retry: true })} />
                )}
                {r.status !== "working" && (
                  <Button kind="ghost" iconOnly icon={Trash2} label={`Cancel ${r.name}`} disabled={act.isPending}
                    onClick={() => act.mutate({ id: r.id, retry: false })} />
                )}
              </span>
            )}
          </li>
        ))}
      </ul>
      {act.isError && <Notice kind="error">{errorText(act.error)}</Notice>}
    </Card>
  );
}
