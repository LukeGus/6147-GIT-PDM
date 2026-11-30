import { expect, test } from "@playwright/test";
import { num, STATE } from "./env";

// Every page must be usable in under 1 second on the tailnet. Timed from navigation start to the main content.
test.use({ storageState: STATE.student });

const LIMIT_MS = 1000;

test("every page is ready in under 1 second", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("combobox", { name: "Search everything" }).fill(num("0100"));
  await page.getByRole("option", { name: /Intake\.SLDASM/ }).first().click();
  const fileUrl = page.url();

  const pages: [string, () => Promise<void>][] = [
    ["/", () => page.locator("section", { has: page.getByRole("heading", { name: "Recent activity" }) }).getByRole("listitem").first().waitFor()],
    ["/browse", () => page.getByRole("main").getByRole("link", { name: "Library", exact: true }).waitFor()],
    ["/library", () => page.getByRole("link", { name: /Kraken X60/ }).first().waitFor()],
    ["/done", () => page.getByRole("heading", { name: "CNC router" }).waitFor()],
    ["/checkouts", () => page.locator("tbody tr").first().waitFor()],
    ["/downloads", () => page.getByRole("link", { name: "Get 6147 PDM for Windows" }).waitFor()],
    ["/deleted", () => page.getByRole("link", { name: "Old Spacer" }).waitFor()],
    [fileUrl, () => page.getByRole("tab", { name: "BOM" }).waitFor()],
  ];
  const times: string[] = [];
  for (const [url, ready] of pages) {
    const t0 = Date.now();
    await page.goto(url);
    await ready();
    const ms = Date.now() - t0;
    times.push(`${new URL(url, "http://x").pathname} ${ms} ms`);
    expect(ms, `${url} took ${ms} ms`).toBeLessThan(LIMIT_MS);
  }
  console.log("Page times: " + times.join(", "));
});
