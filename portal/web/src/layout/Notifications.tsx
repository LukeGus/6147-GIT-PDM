import { Bell, BellRing } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { Link } from "react-router";
import { useMarkRead, useNotifications } from "../api/hooks";
import { Button, Icon, Time } from "../ui";

// The bell in the top bar: requests to check in, broken check outs.
export function Notifications() {
  const q = useNotifications();
  const read = useMarkRead();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const unread = q.data?.filter((n) => !n.read).length ?? 0;

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => {
      if (box.current && !box.current.contains(e.target as Node)) setOpen(false);
    };
    const esc = (e: KeyboardEvent) => e.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", close);
    document.addEventListener("keydown", esc);
    return () => {
      document.removeEventListener("mousedown", close);
      document.removeEventListener("keydown", esc);
    };
  }, [open]);

  const label = unread ? `${unread} new ${unread === 1 ? "message" : "messages"}` : "Messages";
  return (
    <div className="menu" ref={box}>
      <button
        type="button"
        className="btn btn--ghost btn--icon bell"
        title={label}
        aria-label={label}
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
      >
        <Icon icon={unread ? BellRing : Bell} />
        {unread > 0 && <span className="count count--dot">{unread}</span>}
      </button>
      {open && (
        <div className="menu-list menu-list--wide card" role="dialog" aria-label="Messages">
          <div className="menu-head">
            <strong>Messages</strong>
            {unread > 0 && (
              <Button kind="ghost" onClick={() => read.mutate()} disabled={read.isPending}>
                Mark all read
              </Button>
            )}
          </div>
          {!q.data?.length ? (
            <p className="muted small menu-empty">No messages. When a teammate asks you to check something in, it shows up here.</p>
          ) : (
            <ul className="list">
              {q.data.slice(0, 15).map((n) => (
                <li key={n.id} className={n.read ? "is-read" : undefined}>
                  <div className="grow stack-tight">
                    <p>{n.fileId ? <Link to={`/files/${n.fileId}`} onClick={() => setOpen(false)}>{n.text}</Link> : n.text}</p>
                    <p className="muted small">
                      <Time value={n.createdAt} />
                    </p>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}
