import { expect, test, type Locator, type Page } from "@playwright/test";
import { env, num, STATE } from "./env";

// Screenshots for docs/STATE.md. Saved to docs/screenshots/g6, dark and light. Phone shots are in phone.spec.ts.
const OUT = env.screenshots;

async function fileId(page: Page, n: string, name: RegExp) {
  await page.goto("/");
  await page.getByRole("combobox", { name: "Search everything" }).fill(n);
  await page.getByRole("option", { name }).first().click();
  await page.waitForURL(/\/files\/\d+/);
  return page.url();
}

async function theme(page: Page, t: "dark" | "light") {
  await page.evaluate((v) => localStorage.setItem("pdm.theme", v), t);
}

async function shoot(page: Page, name: string, ready: () => Promise<unknown>, mask: Locator[] = []) {
  await ready();
  await page.locator(".who").waitFor();
  await page.mouse.move(0, 0);
  await page.screenshot({ path: `${OUT}/${name}.png`, fullPage: true, mask });
}

test.describe("admin screens", () => {
  test.use({ storageState: STATE.admin });

  test("desktop dark and light", async ({ page }) => {
    const part = await fileId(page, num("0101"), /Side Plate\.SLDPRT/);
    const asm = await fileId(page, num("0100"), /Intake\.SLDASM/);
    for (const t of ["dark", "light"] as const) {
      await theme(page, t);
      await page.goto("/");
      await shoot(page, `home-${t}`, () => expect(page.locator("section", { has: page.getByRole("heading", { name: "Recent activity" }) }).getByRole("listitem").first()).toBeVisible());
      await page.goto(part);
      await shoot(page, `file-preview-${t}`, () => expect(page.locator(".viewer")).toHaveAttribute("data-state", "ready"));
      await page.goto(asm);
      await page.getByRole("tab", { name: "BOM" }).click();
      await shoot(page, `file-bom-${t}`, () => expect(page.getByRole("button", { name: "Export BOM as CSV" })).toBeVisible());
      await page.goto("/done");
      await shoot(page, `shop-${t}`, () => expect(page.getByRole("heading", { name: "CNC router" })).toBeVisible());
      await page.goto("/checkouts");
      await shoot(page, `checkouts-${t}`, () => expect(page.locator("tbody tr").first()).toBeVisible());
    }
    await theme(page, "dark");
    await page.goto(part);
    await page.getByRole("tab", { name: "History" }).click();
    await shoot(page, "file-history-dark", () => expect(page.locator("tbody tr").first()).toBeVisible());
    await page.goto("/browse");
    await shoot(page, "browse-home-dark", () => expect(page.getByRole("region", { name: /Robot$/ }).getByRole("link", { name: /Intake/ })).toBeVisible());
    await page.getByRole("region", { name: /Robot$/ }).getByRole("link", { name: /Intake/ }).click();
    await shoot(page, "browse-dark", () => expect(page.getByRole("row", { name: /Hex Shaft/ })).toBeVisible());
    await page.goto("/downloads");
    await shoot(page, "downloads-dark", () => expect(page.getByRole("link", { name: "Get 6147 PDM for Windows" })).toBeVisible());
    await page.goto("/deleted");
    await shoot(page, "deleted-dark", () => expect(page.getByRole("link", { name: "Old Spacer" })).toBeVisible());
    await page.goto("/admin");
    // The repo is public, so hide real names.
    await shoot(page, "admin-people-dark", () => expect(page.getByText(/system and test accounts/)).toBeVisible(), [page.locator("tbody td:first-child")]);
    await page.getByRole("tab", { name: "Storage and test data" }).click();
    await shoot(page, "admin-storage-dark", () => expect(page.getByRole("meter")).toBeVisible());
    await page.goto("/checkouts");
    await page.getByRole("button", { name: "Break check out" }).first().click();
    await page.getByRole("dialog").waitFor();
    await page.screenshot({ path: `${OUT}/break-dialog-dark.png` });
    await page.keyboard.press("Escape");
  });
});
