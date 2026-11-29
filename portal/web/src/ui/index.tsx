import { Check, ChevronDown, Copy, Info, TriangleAlert, Upload, X, type LucideIcon } from "lucide-react";
import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useId,
  useRef,
  useState,
  type ButtonHTMLAttributes,
  type InputHTMLAttributes,
  type ReactNode,
  type SelectHTMLAttributes,
  type TextareaHTMLAttributes,
} from "react";
import { Link } from "react-router";
import { ago, fullDate, since } from "../lib/time";

export { StatusBadge, FileStateBadge, CheckoutBadge } from "./Status";

export function Icon({ icon: I, label }: { icon: LucideIcon; label?: string }) {
  return <I className="icon" strokeWidth={1.75} aria-hidden={label ? undefined : true} aria-label={label} role={label ? "img" : undefined} />;
}

type ButtonKind = "primary" | "secondary" | "ghost" | "danger" | "danger-fill";

export function Button({
  kind = "secondary",
  icon,
  iconOnly,
  label,
  children,
  className,
  ...rest
}: ButtonHTMLAttributes<HTMLButtonElement> & { kind?: ButtonKind; icon?: LucideIcon; iconOnly?: boolean; label?: string }) {
  const cls = ["btn", kind !== "secondary" && `btn--${kind}`, iconOnly && "btn--icon", className].filter(Boolean).join(" ");
  return (
    <button type="button" className={cls} title={iconOnly ? label : rest.title} aria-label={iconOnly ? label : rest["aria-label"]} {...rest}>
      {icon && <Icon icon={icon} />}
      {iconOnly ? null : children}
    </button>
  );
}

export function ButtonLink({ to, kind = "secondary", icon, children }: { to: string; kind?: ButtonKind; icon?: LucideIcon; children: ReactNode }) {
  return (
    <Link to={to} className={`btn${kind !== "secondary" ? ` btn--${kind}` : ""}`}>
      {icon && <Icon icon={icon} />}
      {children}
    </Link>
  );
}

function Field({ id, label, help, error, children }: { id: string; label: string; help?: ReactNode; error?: string | null; children: ReactNode }) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {children}
      {error ? (
        <span className="error" id={id + "-msg"} role="alert">
          {error}
        </span>
      ) : help ? (
        <span className="help" id={id + "-msg"}>
          {help}
        </span>
      ) : null}
    </div>
  );
}

export function Input({ label, help, error, ...rest }: InputHTMLAttributes<HTMLInputElement> & { label: string; help?: ReactNode; error?: string | null }) {
  const id = useId();
  return (
    <Field id={id} label={label} help={help} error={error}>
      <input id={id} className="input" aria-invalid={error ? true : undefined} aria-describedby={help || error ? id + "-msg" : undefined} {...rest} />
    </Field>
  );
}

export function TextArea({ label, help, error, ...rest }: TextareaHTMLAttributes<HTMLTextAreaElement> & { label: string; help?: ReactNode; error?: string | null }) {
  const id = useId();
  return (
    <Field id={id} label={label} help={help} error={error}>
      <textarea id={id} className="input" aria-invalid={error ? true : undefined} aria-describedby={help || error ? id + "-msg" : undefined} {...rest} />
    </Field>
  );
}

export function Select({
  label,
  help,
  error,
  children,
  ...rest
}: SelectHTMLAttributes<HTMLSelectElement> & { label: string; help?: ReactNode; error?: string | null }) {
  const id = useId();
  return (
    <Field id={id} label={label} help={help} error={error}>
      <select id={id} className="select" aria-describedby={help || error ? id + "-msg" : undefined} {...rest}>
        {children}
      </select>
    </Field>
  );
}

export function Card({ title, actions, children, className }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <section className={"card" + (className ? " " + className : "")}>
      {(title || actions) && (
        <header className="card-head">
          {typeof title === "string" ? <h2>{title}</h2> : title}
          {actions}
        </header>
      )}
      {children}
    </section>
  );
}

export function EmptyState({ icon, title, children }: { icon: LucideIcon; title: string; children?: ReactNode }) {
  return (
    <div className="empty">
      <Icon icon={icon} />
      <strong>{title}</strong>
      {children && <p>{children}</p>}
    </div>
  );
}

export function Skeleton({ rows = 4, label = "Loading" }: { rows?: number; label?: string }) {
  return (
    <div className="skeleton-rows" aria-busy="true" aria-label={label}>
      {Array.from({ length: rows }, (_, i) => (
        <span key={i} className="skeleton" style={{ width: `${90 - ((i * 17) % 40)}%` }} />
      ))}
    </div>
  );
}

export function Notice({ kind = "info", title, children }: { kind?: "info" | "error" | "warning"; title?: string; children?: ReactNode }) {
  return (
    <div className={`notice${kind !== "info" ? ` notice--${kind}` : ""}`} role={kind === "error" ? "alert" : undefined}>
      <span className={kind === "error" ? "c-danger" : kind === "warning" ? "c-warning" : "c-info"}>
        <Icon icon={kind === "info" ? Info : TriangleAlert} />
      </span>
      <div>
        {title && <p>
          <strong>{title}</strong>
        </p>}
        {children}
      </div>
    </div>
  );
}

// For a failed query: says what happened and offers a retry.
export function LoadError({ error, retry }: { error: unknown; retry?: () => void }) {
  const msg = error instanceof Error ? error.message : "Something went wrong.";
  return (
    <div className="card-body">
      <Notice kind="error" title="Could not load this">
        <p>{msg}</p>
        {retry && (
          <p>
            <Button onClick={retry}>Try again</Button>
          </p>
        )}
      </Notice>
    </div>
  );
}

export function PartNumber({ value, big, copy }: { value: string | null | undefined; big?: boolean; copy?: boolean }) {
  if (!value) return <span className="muted">No number</span>;
  return (
    <span className="inline-row">
      <span className={"pn" + (big ? " pn--big" : "")}>{value}</span>
      {copy && <CopyButton text={value} label={`Copy ${value}`} />}
    </span>
  );
}

export function CopyButton({ text, label = "Copy", withText }: { text: string; label?: string; withText?: boolean }) {
  const [done, setDone] = useState(false);
  const toast = useToast();
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setDone(true);
      setTimeout(() => setDone(false), 1500);
    } catch {
      toast("Could not copy. Select the text and copy it by hand.", "error");
    }
  };
  return withText ? (
    <Button icon={done ? Check : Copy} onClick={copy}>
      {done ? "Copied" : label}
    </Button>
  ) : (
    <Button kind="ghost" iconOnly icon={done ? Check : Copy} label={done ? "Copied" : label} onClick={copy} />
  );
}

export function Time({ value, mode = "ago" }: { value: string; mode?: "ago" | "since" }) {
  return (
    <time dateTime={value} title={fullDate(value)}>
      {mode === "ago" ? ago(value) : since(value)}
    </time>
  );
}

export function Tabs<T extends string>({ tabs, value, onChange, label }: { tabs: { id: T; label: string }[]; value: T; onChange: (t: T) => void; label: string }) {
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  const onKey = (e: React.KeyboardEvent, i: number) => {
    const n = e.key === "ArrowRight" ? i + 1 : e.key === "ArrowLeft" ? i - 1 : e.key === "Home" ? 0 : e.key === "End" ? tabs.length - 1 : null;
    if (n === null) return;
    e.preventDefault();
    const j = (n + tabs.length) % tabs.length;
    onChange(tabs[j].id);
    refs.current[j]?.focus();
  };
  return (
    <div className="tabs" role="tablist" aria-label={label}>
      {tabs.map((t, i) => (
        <button
          key={t.id}
          ref={(el) => {
            refs.current[i] = el;
          }}
          type="button"
          role="tab"
          id={`tab-${t.id}`}
          aria-selected={t.id === value}
          aria-controls={`panel-${t.id}`}
          tabIndex={t.id === value ? 0 : -1}
          className="tab"
          onClick={() => onChange(t.id)}
          onKeyDown={(e) => onKey(e, i)}
        >
          {t.label}
        </button>
      ))}
    </div>
  );
}

// Native <dialog>: Esc closes, focus is kept inside and goes back after.
export function Dialog({ open, title, onClose, children, footer }: { open: boolean; title: string; onClose: () => void; children: ReactNode; footer?: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const d = ref.current;
    if (!d) return;
    if (open && !d.open) d.showModal();
    if (!open && d.open) d.close();
  }, [open]);
  return (
    <dialog
      ref={ref}
      className="dialog"
      aria-labelledby="dialog-title"
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClick={(e) => {
        if (e.target === ref.current) onClose();
      }}
    >
      {open && (
        <>
          <header className="dialog-head">
            <h2 id="dialog-title">{title}</h2>
            <Button kind="ghost" iconOnly icon={X} label="Close" onClick={onClose} />
          </header>
          <div className="dialog-body">{children}</div>
          {footer && <footer className="dialog-foot">{footer}</footer>}
        </>
      )}
    </dialog>
  );
}

type ToastKind = "info" | "error";
type ToastItem = { id: number; text: string; kind: ToastKind };
const ToastContext = createContext<(text: string, kind?: ToastKind) => void>(() => {});

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const remove = useCallback((id: number) => setItems((l) => l.filter((t) => t.id !== id)), []);
  const show = useCallback(
    (text: string, kind: ToastKind = "info") => {
      const id = Date.now() + Math.random();
      setItems((l) => [...l.slice(-3), { id, text, kind }]);
      setTimeout(() => remove(id), 5000);
    },
    [remove],
  );
  return (
    <ToastContext.Provider value={show}>
      {children}
      <div className="toasts" role="status" aria-live="polite">
        {items.map((t) => (
          <div key={t.id} className="toast">
            <span className={t.kind === "error" ? "c-danger" : "c-success"}>
              <Icon icon={t.kind === "error" ? TriangleAlert : Check} />
            </span>
            <p>{t.text}</p>
            <Button kind="ghost" iconOnly icon={X} label="Close message" onClick={() => remove(t.id)} />
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}

export const useToast = () => useContext(ToastContext);

export function errorText(e: unknown) {
  return e instanceof Error ? e.message : "Something went wrong. Try again.";
}

// Drop files here or pick them. The input stays real, so keyboard and screen readers can use it.
export function DropZone({ onFiles, accept, title, children, disabled }: {
  onFiles: (files: File[]) => void; accept?: string; title: string; children?: ReactNode; disabled?: boolean;
}) {
  const id = useId();
  const [over, setOver] = useState(false);
  return (
    <div
      className={"dropzone" + (over ? " is-over" : "") + (disabled ? " is-disabled" : "")}
      onDragOver={(e) => {
        if (disabled) return;
        e.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={(e) => {
        e.preventDefault();
        setOver(false);
        if (!disabled && e.dataTransfer.files.length) onFiles([...e.dataTransfer.files]);
      }}
    >
      <Icon icon={Upload} />
      <strong>{title}</strong>
      {children && <p className="muted small">{children}</p>}
      <label htmlFor={id} className={"btn" + (disabled ? " is-disabled" : "")}>
        Pick files
      </label>
      <input
        id={id}
        type="file"
        multiple
        accept={accept}
        disabled={disabled}
        className="visually-hidden"
        onChange={(e) => {
          if (e.target.files?.length) onFiles([...e.target.files]);
          e.target.value = "";
        }}
      />
    </div>
  );
}

export type MenuItem = { label: string; icon?: LucideIcon; onSelect: () => void; danger?: boolean; disabled?: boolean; title?: string };

// A small list of less used actions behind one button. Esc and a click outside close it.
export function Menu({ label, items }: { label: string; items: MenuItem[] }) {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => {
      if (box.current && !box.current.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("mousedown", close);
    refs.current.find((b) => b && !b.disabled)?.focus();
    return () => document.removeEventListener("mousedown", close);
  }, [open]);
  const onKey = (e: React.KeyboardEvent) => {
    if (e.key === "Escape") {
      setOpen(false);
      return;
    }
    if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
    e.preventDefault();
    const live = refs.current.filter((b): b is HTMLButtonElement => !!b && !b.disabled);
    const i = live.indexOf(document.activeElement as HTMLButtonElement);
    live[(i + (e.key === "ArrowDown" ? 1 : -1) + live.length) % live.length]?.focus();
  };
  return (
    <div className="menu" ref={box} onKeyDown={onKey}>
      <Button icon={ChevronDown} aria-haspopup="menu" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {label}
      </Button>
      {open && (
        <div className="menu-list card" role="menu">
          {items.map((it, i) => (
            <button
              key={it.label}
              ref={(el) => {
                refs.current[i] = el;
              }}
              type="button"
              role="menuitem"
              className={"menu-item" + (it.danger ? " c-danger" : "")}
              disabled={it.disabled}
              title={it.title}
              onClick={() => {
                setOpen(false);
                it.onSelect();
              }}
            >
              {it.icon && <Icon icon={it.icon} />}
              {it.label}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
