// Times in plain words: "just now", "3 hours ago", "since Tuesday".

const DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

function plural(n: number, word: string) {
  return `${n} ${word}${n === 1 ? "" : "s"}`;
}

function startOfDay(d: Date) {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
}

function dayDiff(then: Date, now: Date) {
  return Math.round((startOfDay(now) - startOfDay(then)) / 86_400_000);
}

export function shortDate(then: Date, now = new Date()) {
  const s = `${MONTHS[then.getMonth()]} ${then.getDate()}`;
  return then.getFullYear() === now.getFullYear() ? s : `${s}, ${then.getFullYear()}`;
}

// "3 hours ago", "yesterday", "on Tuesday", "on Nov 3".
export function ago(iso: string | Date, now = new Date()) {
  const then = typeof iso === "string" ? new Date(iso) : iso;
  const sec = Math.max(0, Math.round((now.getTime() - then.getTime()) / 1000));
  if (sec < 60) return "just now";
  const min = Math.round(sec / 60);
  if (min < 60) return `${plural(min, "minute")} ago`;
  const hours = Math.round(min / 60);
  const days = dayDiff(then, now);
  if (days === 0) return `${plural(hours, "hour")} ago`;
  if (days === 1) return "yesterday";
  if (days < 7) return `on ${DAYS[then.getDay()]}`;
  return `on ${shortDate(then, now)}`;
}

// "since 3 hours ago" reads badly, so: "for 3 hours", "since yesterday", "since Tuesday", "since Nov 3".
export function since(iso: string | Date, now = new Date()) {
  const then = typeof iso === "string" ? new Date(iso) : iso;
  const min = Math.max(0, Math.round((now.getTime() - then.getTime()) / 60_000));
  const days = dayDiff(then, now);
  if (min < 1) return "since just now";
  if (days === 0) return min < 60 ? `for ${plural(min, "minute")}` : `for ${plural(Math.round(min / 60), "hour")}`;
  if (days === 1) return "since yesterday";
  if (days < 7) return `since ${DAYS[then.getDay()]}`;
  return `since ${shortDate(then, now)}`;
}

// How long, for the Who has what list: "40 minutes", "5 hours", "3 days".
export function age(hours: number) {
  if (hours < 1) return plural(Math.max(1, Math.round(hours * 60)), "minute");
  if (hours < 48) return plural(Math.round(hours), "hour");
  return plural(Math.round(hours / 24), "day");
}

export function fullDate(iso: string | Date) {
  const d = typeof iso === "string" ? new Date(iso) : iso;
  return d.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}

export function bytes(n: number) {
  if (n < 1024) return plural(n, "byte");
  const units = ["KB", "MB", "GB", "TB"];
  let v = n / 1024;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024;
    i++;
  }
  return `${v < 10 ? v.toFixed(1) : Math.round(v)} ${units[i]}`;
}

// "6147-27-DT-0104 Bracket.SLDPRT" shown next to its number reads as "Bracket".
export function plainName(fileName: string | null | undefined, number: string | null | undefined) {
  let n = (fileName ?? "").replace(/\.[^.]+$/, "");
  if (number && n.toLowerCase().startsWith(number.toLowerCase())) n = n.slice(number.length).trim();
  return n || fileName || "";
}
