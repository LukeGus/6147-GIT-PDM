import { expect, test } from "@playwright/test";
import { env, num, STATE } from "./env";

// A phone in the shop: menu button, big tap targets, no sideways scrolling.
test.use({ storageState: STATE.student });

async function noSideScroll(page: import("@playwright/test").Page) {
  const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(wide).toBeLessThanOrEqual(0);
}

test("the menu opens and closes and every page fits the screen", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("link", { name: "Browse" })).toBeHidden();
  await page.getByRole("button", { name: "Open menu" }).click();
  await page.getByRole("link", { name: "Done", exact: true }).click();
  await expect(page).toHaveURL(/\/done$/);
  await expect(page.getByRole("heading", { name: "Done", exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Browse" })).toBeHidden();
  for (const path of ["/", "/done", "/checkouts", "/downloads", "/deleted", "/browse", `/browse/${env.season}/Robot/Intake`]) {
    await page.goto(path);
    await page.locator("main h1").first().waitFor();
    await noSideScroll(page);
  }
});

test("tap targets are at least 44 pixels high", async ({ page }) => {
  await page.goto("/done");
  await expect(page.getByRole("checkbox").first()).toBeVisible();
  for (const loc of [page.getByRole("button", { name: "Open menu" }), page.locator("label.check").first(), page.getByRole("combobox", { name: "Search everything" })]) {
    const box = await loc.boundingBox();
    expect(box!.height).toBeGreaterThanOrEqual(44);
  }
});

test("a part opens with its 3D view on a phone", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("combobox", { name: "Search everything" }).fill(num("0101"));
  await page.getByRole("option", { name: /Side Plate\.SLDPRT/ }).first().click();
  await expect(page.locator(".viewer")).toHaveAttribute("data-state", "ready");
  await noSideScroll(page);
});

test("phone screenshots for the docs", async ({ page }) => {
  const out = env.screenshots;
  await page.goto("/");
  await expect(page.locator("section", { has: page.getByRole("heading", { name: "Recent activity" }) }).getByRole("listitem").first()).toBeVisible();
  await page.screenshot({ path: `${out}/phone-home-dark.png`, fullPage: true });
  await page.goto("/done");
  await expect(page.getByRole("heading", { name: "CNC router" })).toBeVisible();
  await page.screenshot({ path: `${out}/phone-shop-dark.png`, fullPage: true });
  await page.getByRole("button", { name: "Open menu" }).click();
  await page.screenshot({ path: `${out}/phone-menu-dark.png` });
});
