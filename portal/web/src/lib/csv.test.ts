import { describe, expect, it } from "vitest";
import type { BomRow } from "../api/types";
import { bomCsv, csvCell } from "./csv";

const row = (over: Partial<BomRow>): BomRow => ({
  level: 1,
  fileId: 1,
  path: "2027/Robot/DT Drivetrain/a.SLDPRT",
  number: "6147-27-DT-0101",
  name: "Plate",
  configuration: "Default",
  quantity: 2,
  totalQuantity: 2,
  process: "CNC router",
  vendor: null,
  material: "6061-T6",
  state: "Released",
  revision: "A",
  missing: false,
  ...over,
});

describe("csv", () => {
  it("quotes only when needed", () => {
    expect(csvCell("plain")).toBe("plain");
    expect(csvCell("a,b")).toBe('"a,b"');
    expect(csvCell('say "hi"')).toBe('"say ""hi"""');
    expect(csvCell(null)).toBe("");
    expect(csvCell(3)).toBe("3");
  });

  it("writes a BOM with a header and plain states", () => {
    const text = bomCsv([
      row({}),
      row({ level: 2, name: "Bolt, 10-32", state: "WorkInProgress", revision: null }),
      row({ missing: true, state: null }),
    ]);
    const lines = text.trimEnd().split("\r\n");
    expect(lines[0]).toBe("Level,Number,Name,Configuration,Qty,Total qty,Process,Vendor,Material,State,Rev,Path");
    expect(lines[1]).toContain(",Released,A,");
    expect(lines[2]).toContain('"Bolt, 10-32"');
    expect(lines[2]).toContain("Work in progress");
    expect(lines[3]).toContain("Missing");
  });
});
