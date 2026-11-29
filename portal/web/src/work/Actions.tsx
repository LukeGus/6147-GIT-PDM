import { Download, Pencil, Undo2 } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { useCardRules, useCheckOut, useUndoCheckOut } from "../api/hooks";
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

// Where to save the download, in plain steps. Shown after a check out and on the check in page.
export function SaveSteps({ kind }: { kind: Kind }) {
  const rules = useCardRules();
  const vault = rules.data?.vaultPath || "C:\\6147 Vault";
  return (
    <ol className="steps">
      {kind === "part" ? (
        <li>Save the download anywhere, for example in Documents.</li>
      ) : (
        <li>
          Unzip it into <span className="mono">{vault}</span> if you can. If not, unzip it into Documents. Keep the folders, so SOLIDWORKS finds every part.
        </li>
      )}
      <li>Open it in SOLIDWORKS and make your changes.</li>
      <li>
        Press Save{kind === "assembly" ? " (File, Save All for an assembly)" : ""}. Keep the same file name. Do not use Save As with a new name.
      </li>
      <li>
        Come back and choose <Link to="/check-in">Check in</Link>.
      </li>
    </ol>
  );
}

export function CheckOutButton({ file, primary = true }: { file: FileLike; primary?: boolean }) {
  const [open, setOpen] = useState(false);
  const [done, setDone] = useState(false);
  const co = useCheckOut();
  const close = () => {
    if (co.isPending) return;
    setOpen(false);
    setDone(false);
    co.reset();
  };
  return (
    <>
      <Button kind={primary ? "primary" : "secondary"} icon={Pencil} onClick={() => setOpen(true)}>
        Check out
      </Button>
      <Dialog
        open={open}
        title={done ? `${file.name} is checked out to you` : `Check out ${file.name}?`}
        onClose={close}
        footer={
          done ? (
            <>
              <Button onClick={close}>Close</Button>
              <DownloadToEdit file={file} primary />
            </>
          ) : (
            <>
              <Button onClick={close} disabled={co.isPending}>
                Cancel
              </Button>
              <Button
                kind="primary"
                disabled={co.isPending}
                onClick={() => co.mutate({ id: file.id }, { onSuccess: () => setDone(true) })}
              >
                {co.isPending ? "Checking out" : "Check out"}
              </Button>
            </>
          )
        }
      >
        {done ? (
          <SaveSteps kind={file.kind} />
        ) : (
          <p>Nobody else can change it until you check it in or undo the check out.</p>
        )}
        {co.isError && <p role="alert" className="c-danger">{errorText(co.error)}</p>}
      </Dialog>
    </>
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
