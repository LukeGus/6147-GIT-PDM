import { expect, test, type APIRequestContext } from "@playwright/test";
import { env, num, STATE } from "./env";

// What an admin sees and can do, on the seeded test repo.
test.use({ storageState: STATE.admin, trace: "off", screenshot: "off" });

const PERSON = "e2e-person";

async function removePerson(request: APIRequestContext) {
  await request.delete(`${env.gitea}api/v1/admin/users/${PERSON}?purge=true`, {
    headers: { Authorization: `token ${env.admin.token}` },
  });
}

test("admins break a check out after a dialog that names it", async ({ page }) => {
  await page.goto("/checkouts");
  const row = page.getByRole("row", { name: /Hex Shaft/ });
  await row.getByRole("button", { name: "Break check out" }).click();
  const dialog = page.getByRole("dialog", { name: "Break this check out?" });
  await expect(dialog).toContainText("pdm-test-a has");
  await expect(dialog).toContainText(`${num("0104")} Hex Shaft.SLDPRT`);
  await expect(dialog).toContainText("Any changes pdm-test-a has not shared stay on their PC.");
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  await expect(row).toBeVisible();

  await row.getByRole("button", { name: "Break check out" }).click();
  await dialog.getByLabel("Why (shown in the activity feed)").fill("E2E test");
  await dialog.getByRole("button", { name: "Break pdm-test-a's check out" }).click();
  await expect(page.getByText(/Broke pdm-test-a's check out/)).toBeVisible();
  await expect(page.getByRole("row", { name: /Hex Shaft/ })).toHaveCount(0);
  await page.goto("/");
  await expect(page.getByText(/broke pdm-test-a's check out/).first()).toBeVisible();
});

test("admins add a person, reset the password, turn them off and on", async ({ page, request }) => {
  await removePerson(request);
  try {
    await page.goto("/admin");
    await page.getByRole("button", { name: "Add a person" }).click();
    const add = page.getByRole("dialog", { name: "Add a person" });
    await add.getByLabel("Name", { exact: true }).fill("Pat Tester");
    await add.getByLabel("User name").fill("Bad Name!");
    await add.getByRole("button", { name: "Add Pat" }).click();
    await expect(add.getByText("User names are 2 to 39")).toBeVisible();
    await add.getByLabel("User name").fill(PERSON);
    await add.getByRole("button", { name: "Add Pat" }).click();

    const pw = page.getByRole("dialog", { name: "Account made" });
    await expect(pw.getByTestId("temp-password")).toHaveText(/^[a-z]+-[a-z]+-[a-z]+-\d{2}$/);
    await expect(pw.getByRole("button", { name: "Copy password" })).toBeVisible();
    await pw.getByRole("button", { name: "I wrote it down" }).click();

    const row = page.getByRole("row", { name: new RegExp(PERSON) });
    await expect(row).toContainText("Team");
    await expect(row).toContainText("Never");

    await row.getByRole("button", { name: "Reset password" }).click();
    await page.getByRole("button", { name: `Reset ${PERSON}'s password` }).click();
    await expect(page.getByRole("dialog", { name: "New temporary password" }).getByTestId("temp-password")).toHaveText(/^[a-z]+-[a-z]+-[a-z]+-\d{2}$/);
    await page.getByRole("button", { name: "I wrote it down" }).click();

    await row.getByRole("button", { name: "Turn off" }).click();
    await expect(page.getByRole("dialog", { name: "Turn off Pat Tester?" })).toContainText("Their files and history stay");
    await page.getByRole("button", { name: `Turn off ${PERSON}` }).click();
    await expect(row).toContainText("Turned off");
    await row.getByRole("button", { name: "Turn on" }).click();
    await expect(row).toContainText("Team");
  } finally {
    await removePerson(request);
  }
});

test("admins change subsystems, which checks in the settings", async ({ page }) => {
  await page.goto("/admin");
  await page.getByRole("tab", { name: "Season and subsystems" }).click();
  const save = page.getByRole("button", { name: /^Save|Ensure season folders/ });
  await expect(save).toHaveText("Ensure season folders");
  await page.getByRole("button", { name: "Add a subsystem" }).click();
  const last = page.locator(".sub-edit:not(.sub-edit--one)").last();
  await last.getByLabel("Code").fill("zz");
  await last.getByLabel("Name").fill("Test Bay");
  await expect(save).toHaveText("Save: add ZZ");
  await save.click();
  await expect(page.getByText("Season settings and folders are up to date.")).toBeVisible();

  await page.goto(`/browse/${env.season}/Robot`);
  await expect(page.getByRole("table").getByRole("link", { name: "ZZ Test Bay" })).toBeVisible();

  await page.goto("/admin");
  await page.getByRole("tab", { name: "Season and subsystems" }).click();
  await page.getByRole("button", { name: "Remove ZZ" }).click();
  await expect(save).toHaveText("Save: remove ZZ");
  await save.click();
  await expect(page.getByText("Season settings and folders are up to date.")).toBeVisible();

  await page.getByRole("button", { name: "Remove IN" }).click();
  await save.click();
  await expect(page.getByText("IN Intake already has part numbers or files, so it cannot be removed.")).toBeVisible();
  await page.getByRole("button", { name: "Undo my edits" }).click();
  await expect(save).toHaveText("Ensure season folders");
});

test("admins see storage, add-in versions and the restore command", async ({ page }) => {
  await page.goto("/admin");
  await page.getByRole("tab", { name: "Storage and test data" }).click();
  await expect(page.getByText(/used of/)).toBeVisible();
  await expect(page.getByRole("meter", { name: "Disk used" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Repo" })).toHaveValue(env.testRepo);
  await page.getByRole("tab", { name: "Add-in versions" }).click();
  await expect(page.getByText(/No add-in has signed in yet|different versions|Everyone is on/)).toBeVisible();
  await page.goto("/deleted");
  await page.getByText("Git command for admins").click();
  await expect(page.locator("code")).toContainText("git restore --source=");
});
