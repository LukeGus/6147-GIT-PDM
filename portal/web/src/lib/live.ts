import type { QueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";

// Which lists to reload for each live event type.
const RELOAD: Record<string, string[]> = {
  lock: ["locks", "tree", "file", "mine", "notifications"],
  push: ["activity", "tree", "search", "file", "history", "bom", "whereUsed", "deleted", "locks", "releases", "shop", "mine", "myNumbers"],
  notify: ["notifications"],
  release: ["activity", "releases", "shop", "file", "history", "tree"],
  revise: ["activity", "releases", "shop", "file", "tree"],
  shop: ["shop", "activity"],
  package: ["shop", "file", "releases"],
  number: ["myNumbers"],
  settings: ["subsystems", "settings", "tree", "activity"],
  library: ["libraryRequests", "tree", "activity", "notifications"],
};

// Listens to /api/events and reloads what changed. Bursts of events are merged into one reload.
export function useLiveUpdates(qc: QueryClient, enabled: boolean) {
  const [connected, setConnected] = useState(true);
  useEffect(() => {
    if (!enabled || typeof EventSource === "undefined") return;
    let es: EventSource | null = null;
    let retry: ReturnType<typeof setTimeout> | undefined;
    let flush: ReturnType<typeof setTimeout> | undefined;
    let wait = 1000;
    const pending = new Set<string>();

    const queue = (type: string) => {
      for (const k of RELOAD[type] ?? []) pending.add(k);
      clearTimeout(flush);
      flush = setTimeout(() => {
        const keys = [...pending];
        pending.clear();
        qc.invalidateQueries({ predicate: (q) => keys.includes(String(q.queryKey[0])) });
      }, 300);
    };

    const open = () => {
      es = new EventSource("/api/events");
      es.addEventListener("hello", () => {
        setConnected(true);
        wait = 1000;
      });
      for (const type of Object.keys(RELOAD)) es.addEventListener(type, () => queue(type));
      es.onerror = () => {
        es?.close();
        setConnected(false);
        retry = setTimeout(open, wait);
        wait = Math.min(wait * 2, 30_000);
      };
    };
    open();
    return () => {
      es?.close();
      clearTimeout(retry);
      clearTimeout(flush);
    };
  }, [qc, enabled]);
  return connected;
}
