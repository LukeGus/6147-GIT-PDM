import { expect, test } from "@playwright/test";
import { num, STATE } from "./env";

test.use({ storageState: STATE.student });

const bytes = (n: number, seed: number) => Buffer.from(Array.from({ length: n }, (_, i) => (i * 31 + seed) % 251));

// The whole website flow a student without the add-in uses: new file, check in, check out, change, check in.
test("check out and check in from the website", async ({ page }) => {
  const seq = String(1000 + (Math.floor(Date.now() / 1000) % 8000)).padStart(4, "0");
  const name = `${num(seq)} Web Flow Plate.SLDPRT`;

  await page.goto("/check-in");
  await page.locator(".dropzone input[type=file]").setInputFiles({ name, mimeType: "application/octet-stream", buffer: bytes(4096, 1) });
  await expect(page.locator(".check-head").getByText("New file")).toBeVisible();
  await expect(page.getByText(`The name starts with the number ${num(seq)}.`)).toBeVisible();
  await page.getByLabel("What did you change?").fill("New plate from the website");
  await page.getByRole("button", { name: "Check in 1 file" }).click();
  await expect(page.getByText("Checked in 1 file")).toBeVisible({ timeout: 30_000 });
  await page.getByRole("link", { name }).click();
  await expect(page).toHaveURL(/\/files\/\d+/);

  await page.getByRole("button", { name: "Check out" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Check out" }).click();
  await expect(page.getByRole("heading", { name: `${name} is checked out to you` })).toBeVisible();
  await expect(page.getByRole("dialog").getByRole("link", { name: "Download to edit" })).toBeVisible();
  await page.getByRole("dialog").getByRole("button", { name: "Close" }).first().click();
  await expect(page.getByText("Checked out by you")).toBeVisible();

  await page.goto("/check-in");
  await page.locator(".dropzone input[type=file]").setInputFiles({ name, mimeType: "application/octet-stream", buffer: bytes(4200, 7) });
  await expect(page.locator(".check-head").getByText("Changes to your check out")).toBeVisible();
  await expect(page.getByText("It has your changes.")).toBeVisible();
  await page.getByLabel("Notes (optional)").fill("Changed on the website");
  await page.getByLabel("What did you change?").fill("Wider plate");
  await page.getByRole("button", { name: "Check in 1 file" }).click();
  await expect(page.getByText("Checked in 1 file")).toBeVisible({ timeout: 30_000 });

  await page.getByRole("link", { name }).click();
  await page.getByRole("tab", { name: "History" }).click();
  await expect(page.locator("tbody tr")).toHaveCount(2);
  await expect(page.locator("tbody tr").first()).toContainText("Wider plate");
  await expect(page.getByText("Nobody has this checked out.")).toBeVisible();
});
