import { Search } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { useLocation, useNavigate } from "react-router";
import { useSearch } from "../api/hooks";
import { FileStateBadge, Icon, PartNumber } from "../ui";

function useDebounced(value: string, ms: number) {
  const [v, setV] = useState(value);
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms);
    return () => clearTimeout(t);
  }, [value, ms]);
  return v;
}

// The search box in the top bar. "/" jumps here, Esc closes the list, arrows and Enter pick a result.
export function SearchBox() {
  const [text, setText] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const closeTimer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const nav = useNavigate();
  const loc = useLocation();
  const q = useDebounced(text.trim(), 150);
  const { data, isFetching, isError } = useSearch(q);
  const hits = q ? (data ?? []).slice(0, 8) : [];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement;
      const typing = t.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(t.tagName);
      if (e.key === "/" && !typing && !e.ctrlKey && !e.metaKey && !e.altKey) {
        e.preventDefault();
        input.current?.focus();
        input.current?.select();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  useEffect(() => setOpen(false), [loc.pathname, loc.search]);
  useEffect(() => setActive(0), [q]);

  const go = (to: string, clear = false) => {
    setOpen(false);
    if (clear) setText("");
    input.current?.blur();
    nav(to);
  };

  const onKey = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === "Escape") {
      // Search fields clear themselves on Escape. First Escape only closes the list.
      e.preventDefault();
      if (open && text) setOpen(false);
      else {
        setText("");
        input.current?.blur();
      }
    } else if (e.key === "ArrowDown") {
      e.preventDefault();
      setOpen(true);
      setActive((a) => Math.min(a + 1, hits.length));
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      setActive((a) => Math.max(a - 1, 0));
    } else if (e.key === "Enter" && text.trim()) {
      e.preventDefault();
      // Only open a result if the list is showing results for exactly what is typed.
      const fresh = open && q === text.trim() && !isFetching;
      if (fresh && active < hits.length && hits[active]) go(`/files/${hits[active].file.id}`, true);
      else go(`/search?q=${encodeURIComponent(text.trim())}`);
    }
  };

  const showList = open && q.length > 0;
  return (
    <div className="search" role="search">
      <span className="search-icon muted">
        <Icon icon={Search} />
      </span>
      <input
        ref={input}
        className="input search-input"
        type="search"
        placeholder="Search"
        aria-label="Search everything"
        aria-expanded={showList}
        aria-controls="search-results"
        aria-autocomplete="list"
        role="combobox"
        value={text}
        onChange={(e) => {
          setText(e.target.value);
          setOpen(true);
        }}
        onFocus={() => {
          // A close left over from the last blur must not shut the list on a new search.
          clearTimeout(closeTimer.current);
          setOpen(true);
        }}
        onBlur={() => {
          closeTimer.current = setTimeout(() => setOpen(false), 150);
        }}
        onKeyDown={onKey}
      />
      <kbd className="search-kbd" aria-hidden="true">
        /
      </kbd>
      {showList && (
        <ul className="search-list card" id="search-results" role="listbox" aria-label="Search results">
          {isError && <li className="search-msg">Search is not working right now. Try again in a minute.</li>}
          {!isError && hits.length === 0 && (
            <li className="search-msg">{isFetching ? "Searching" : `Nothing matches "${q}". Try part of a number or a name.`}</li>
          )}
          {hits.map((h, i) => (
            <li
              key={h.file.id}
              role="option"
              aria-selected={i === active}
              className="search-item"
              onMouseDown={(e) => e.preventDefault()}
              onMouseEnter={() => setActive(i)}
              onClick={() => go(`/files/${h.file.id}`, true)}
            >
              <span className="search-item-main">
                <PartNumber value={h.file.number} />
                <span className="search-name">{h.file.description ?? h.file.name}</span>
              </span>
              <span className="search-item-sub muted small">
                <span className="search-path">{h.file.path}</span>
                <FileStateBadge file={h.file} />
              </span>
            </li>
          ))}
          {hits.length > 0 && (
            <li
              role="option"
              aria-selected={active === hits.length}
              className="search-item search-all"
              onMouseDown={(e) => e.preventDefault()}
              onMouseEnter={() => setActive(hits.length)}
              onClick={() => go(`/search?q=${encodeURIComponent(q)}`)}
            >
              See all results for "{q}"
            </li>
          )}
        </ul>
      )}
    </div>
  );
}
