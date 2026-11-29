import { Download, Pencil, Undo2 } from "lucide-react";
import { useState } from "react";
import { useCheckOut, useUndoCheckOut } from "../api/hooks";
import type { Kind } from "../api/types";
import { Button, Dialog, errorText, Icon, useToast } from "../ui";

type FileLike = { id: number; name: string; kind: Kind };

// Assemblies and drawings come with every file they use, in vault folders.
export function editDownload(f: FileLike) {
  return f.kind === "assembly" || f.kind === "drawing"
    ? { href: `/api/files/${f.id}/download-set`, label: f.kind === "assembly" ? "Download with its parts" : "Download with its model" }
    : { href: `/api/files/${f.id}/download`, label: "Download to edit" };
}

export function DownloadToEdit({ file, primary }: { file: FileLike; primary?: boolean }) {
  const d = editDownload(file);
  return (
    <a className={"btn" + (primary ? " btn--primary" : "")} href={d.href} download>
      <Icon icon={Download} /> {d.label}
    </a>
  );
}

// One click: check out, then the download starts.
export function CheckOutButton({ file, primary = true }: { file: FileLike; primary?: boolean }) {
  const co = useCheckOut();
  const toast = useToast();
  const go = () =>
    co.mutate({ id: file.id }, {
      onSuccess: () => {
        const d = editDownload(file);
        const a = document.createElement("a");
        a.href = d.href;
        a.download = "";
        a.click();
        toast(`${file.name} is yours. It is downloading. Edit it in SOLIDWORKS, save, then use Check in.`);
      },
      onError: (e) => toast(errorText(e), "error"),
    });
  return (
    <Button kind={primary ? "primary" : "secondary"} icon={Pencil} disabled={co.isPending} onClick={go}>
      {co.isPending ? "Checking out" : "Check out and download"}
    </Button>
  );
}

export function UndoCheckOutButton({ file, label = "Undo check out" }: { file: FileLike; label?: string }) {
  const [open, setOpen] = useState(false);
  const undo = useUndoCheckOut();
  const toast = useToast();
  const close = () => !undo.isPending && setOpen(false);
  return (
    <>
      <Button icon={Undo2} onClick={() => { undo.reset(); setOpen(true); }}>
        {label}
      </Button>
      <Dialog
        open={open}
        title={`Undo your check out of ${file.name}?`}
        onClose={close}
        footer={
          <>
            <Button onClick={close} disabled={undo.isPending}>Cancel</Button>
            <Button
              kind="danger-fill"
              disabled={undo.isPending}
              onClick={() =>
                undo.mutate(file.id, {
                  onSuccess: () => {
                    setOpen(false);
                    toast(`${file.name} is free again.`);
                  },
                })
              }
            >
              {undo.isPending ? "Undoing" : "Undo check out"}
            </Button>
          </>
        }
      >
        <p>The server keeps the last checked in version. Changes you saved on your computer are not sent.</p>
        {undo.isError && <p role="alert" className="c-danger">{errorText(undo.error)}</p>}
      </Dialog>
    </>
  );
}
