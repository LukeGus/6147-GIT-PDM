import { describe, expect, it } from "vitest";
import { age, ago, bytes, since } from "./time";

// Tuesday Nov 24 2026, 3 pm local time.
const now = new Date(2026, 10, 24, 15, 0, 0);
const at = (d: number, h: number, m = 0) => new Date(2026, 10, d, h, m);

describe("time words", () => {
  it("says how long ago", () => {
    expect(ago(new Date(now.getTime() - 20_000), now)).toBe("just now");
    expect(ago(at(24, 14, 59), now)).toBe("1 minute ago");
    expect(ago(at(24, 12), now)).toBe("3 hours ago");
    expect(ago(at(23, 9), now)).toBe("yesterday");
    expect(ago(at(19, 9), now)).toBe("on Thursday");
    expect(ago(at(3, 9), now)).toBe("on Nov 3");
    expect(ago(new Date(2025, 0, 5), now)).toBe("on Jan 5, 2025");
  });

  it("says since when", () => {
    expect(since(at(24, 14, 20), now)).toBe("for 40 minutes");
    expect(since(at(24, 9), now)).toBe("for 6 hours");
    expect(since(at(23, 9), now)).toBe("since yesterday");
    expect(since(at(22, 9), now)).toBe("since Sunday");
    expect(since(at(10, 9), now)).toBe("since Nov 10");
  });

  it("says how long in the Who has what list", () => {
    expect(age(0.2)).toBe("12 minutes");
    expect(age(1)).toBe("1 hour");
    expect(age(30)).toBe("30 hours");
    expect(age(80)).toBe("3 days");
  });

  it("says sizes", () => {
    expect(bytes(1)).toBe("1 byte");
    expect(bytes(2048)).toBe("2.0 KB");
    expect(bytes(50 * 1024 * 1024)).toBe("50 MB");
  });

  it("never uses long dashes", () => {
    const long = [0x2013, 0x2014].map((c) => String.fromCharCode(c));
    for (const s of [ago(at(3, 9), now), since(at(22, 9), now), age(80)]) for (const d of long) expect(s).not.toContain(d);
  });
});

describe("plain names", () => {
  it("drops the number and the file type", async () => {
    const { plainName } = await import("./time");
    expect(plainName("6147-27-DT-0104 Bracket.SLDPRT", "6147-27-DT-0104")).toBe("Bracket");
    expect(plainName("Bracket.SLDPRT", null)).toBe("Bracket");
    expect(plainName(null, "x")).toBe("");
  });
});
