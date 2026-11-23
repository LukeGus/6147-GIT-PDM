import type { BomRow } from "../api/types";

// RFC 4180 style: quote a cell when it has a comma, quote or line break.
export function csvCell(v: string | number | null | undefined) {
  const s = v == null ? "" : String(v);
  return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

export function toCsv(rows: (string | number | null | undefined)[][]) {
  return rows.map((r) => r.map(csvCell).join(",")).join("\r\n") + "\r\n";
}

export function bomCsv(rows: BomRow[]) {
  const head = ["Level", "Number", "Name", "Configuration", "Qty", "Total qty", "Process", "Vendor", "Material", "State", "Rev", "Path"];
  return toCsv([
    head,
    ...rows.map((r) => [
      r.level,
      r.number,
      r.name,
      r.configuration,
      r.quantity,
      r.totalQuantity,
      r.process,
      r.vendor,
      r.material,
      r.missing ? "Missing" : stateWords(r.state),
      r.revision,
      r.path,
    ]),
  ]);
}

function stateWords(s: BomRow["state"]) {
  if (s === "Released") return "Released";
  if (s === "Revising") return "Revising";
  if (s === "WorkInProgress") return "Work in progress";
  return "";
}

export function downloadText(name: string, text: string, type = "text/csv") {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
