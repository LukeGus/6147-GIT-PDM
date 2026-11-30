import { expect, test, type Page } from "@playwright/test";
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { env, num, STATE } from "./env";

// What a normal team member (not an admin) sees, on the seeded test repo.
test.use({ storageState: STATE.student });

async function ready(page: Page) {
  await expect(page.locator("main h1").first()).toBeVisible();
}

async function openFile(page: Page, query: string, pick: RegExp) {
  await page.goto("/");
  await ready(page);
  await page.keyboard.press("/");
  await expect(page.getByRole("combobox", { name: "Search everything" })).toBeFocused();
  await page.keyboard.type(query);
  await page.getByRole("option", { name: pick }).first().click();
  await expect(page).toHaveURL(/\/files\/\d+/);
}

test("home shows my check outs and activity", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Hi Test" })).toBeVisible();
  await expect(page.getByText("Showing test data from")).toBeVisible();
  const mine = page.locator("section", { has: page.getByRole("heading", { name: "My check outs" }) });
  await expect(mine.getByText(num("0100"))).toBeVisible();
  await expect(mine.getByText(/Checked out (for|since)/)).toBeVisible();
  await expect(page.getByRole("heading", { name: "Recently released" })).toHaveCount(0);
  const activity = page.locator("section", { has: page.getByRole("heading", { name: "Recent activity" }) });
  await expect(activity.getByRole("listitem").first()).toBeVisible();
  await expect(activity.getByRole("link", { name: "See all" })).toBeVisible();
});

test("search with the keyboard opens a part", async ({ page }) => {
  await page.goto("/browse");
  await ready(page);
  await page.keyboard.press("/");
  await page.keyboard.type("side plate");
  await expect(page.getByRole("option", { name: new RegExp(num("0101")) }).first()).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/files\/\d+/);
  await expect(page.getByRole("heading", { name: "Side Plate" })).toBeVisible();
  await page.keyboard.press("/");
  await page.keyboard.type("zzzz-nothing");
  await expect(page.getByText('Nothing matches "zzzz-nothing"')).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("listbox")).toHaveCount(0);
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/search\?q=zzzz-nothing/);
  await expect(page.getByText("Try part of a number")).toBeVisible();
});

test("file page: 3D view with fit and section", async ({ page }) => {
  await openFile(page, num("0101"), /Side Plate\.SLDPRT/);
  await expect(page.getByText("Released, rev A")).toBeVisible();
  const viewer = page.locator(".viewer");
  await expect(viewer).toHaveAttribute("data-state", "ready");
  await expect(viewer.locator("canvas")).toBeVisible();
  await page.getByRole("button", { name: "Fit" }).click();

  await page.getByRole("button", { name: "Section" }).click();
  await page.getByRole("combobox", { name: "Cut along axis" }).selectOption("z");
  await page.getByRole("slider", { name: "Where to cut" }).fill("30");
  await page.getByLabel("Flip side").check();
  await page.getByRole("button", { name: "Stop cutting" }).click();

  await page.getByRole("button", { name: "Show the picture instead" }).click();
  await expect(page.getByRole("img", { name: "Picture of" })).toBeVisible();
});

test("file page: data card, history with downloads, where used, releases", async ({ page }) => {
  await openFile(page, num("0101"), /Side Plate\.SLDPRT/);
  await page.getByRole("tab", { name: "Data card" }).click();
  await expect(page.getByText("6061-T6")).toBeVisible();
  await expect(page.getByText("CNC router")).toBeVisible();

  await page.getByRole("tab", { name: "History" }).click();
  const rows = page.locator("tbody tr");
  await expect(rows).toHaveCount(2);
  await expect(rows.first()).toContainText("Thicker side plate");
  const [newest] = await Promise.all([page.waitForEvent("download"), page.getByRole("tabpanel").getByRole("link", { name: "Download", exact: true }).click()]);
  expect(newest.suggestedFilename()).toBe(`${num("0101")} Side Plate.SLDPRT`);
  expect(readFileSync((await newest.path())!).length).toBe(6000);
  const [old] = await Promise.all([page.waitForEvent("download"), page.getByRole("link", { name: "Download this version" }).click()]);
  expect(old.suggestedFilename()).toMatch(new RegExp(`^${num("0101")} Side Plate \\([0-9a-f]{7}\\)\\.SLDPRT$`));

  await page.getByRole("tab", { name: "Where used" }).click();
  await expect(page.getByRole("link", { name: "Intake", exact: true })).toBeVisible();

  await page.getByRole("tab", { name: /Releases/ }).click();
  await expect(page.getByText("Ready to cut on the router")).toBeVisible();
  for (const ext of ["pdf", "dxf", "step", "stl"]) await expect(page.getByRole("link", { name: new RegExp(`Side Plate\\.${ext}$`) })).toBeVisible();
});

test("assembly BOM is indented and exports CSV", async ({ page }) => {
  await openFile(page, num("0100"), /Intake\.SLDASM/);
  await expect(page.getByText("Checked out by you")).toBeVisible();
  await expect(page.getByText(/You have this checked out/)).toBeVisible();
  await page.getByRole("tab", { name: "BOM" }).click();
  const table = page.locator("table");
  await expect(table.getByRole("columnheader", { name: "Process" })).toBeVisible();
  await expect(table.locator("tbody tr")).toHaveCount(4);
  await expect(table.getByRole("row", { name: /Hex Shaft/ })).toContainText("COTS");
  await expect(table.getByRole("row", { name: /Roller/ })).toContainText("Lathe");
  const [dl] = await Promise.all([page.waitForEvent("download"), page.getByRole("button", { name: "Export BOM as CSV" }).click()]);
  expect(dl.suggestedFilename()).toBe(`${num("0100")} BOM.csv`);
  const csv = readFileSync((await dl.path())!, "utf8");
  expect(csv.split("\r\n")[0]).toBe("Level,Number,Name,Configuration,Qty,Total qty,Process,Material,State,Rev,Path");
  expect(csv).toContain(`1,${num("0102")},${num("0102")} Roller.SLDPRT,Default,3,3,Lathe,Polycarbonate,Released,A,`);
});

test("browse walks the vault folders", async ({ page }) => {
  await page.goto("/browse");
  const robot = page.getByRole("region", { name: `${env.season} Robot` });
  await expect(robot.getByRole("link", { name: /Intake/ })).toContainText("6 files");
  await robot.getByRole("link", { name: /Drivetrain/ }).click();
  await expect(page.getByText("This folder is empty")).toBeVisible();
  await expect(page.getByRole("navigation", { name: "All folders" }).getByRole("link", { name: "Drivetrain" })).toHaveAttribute("aria-current", "page");
  await page.getByRole("navigation", { name: "Folder", exact: true }).getByRole("link", { name: "Robot" }).click();
  await expect(page.getByRole("row", { name: /Intake/ })).toContainText("6 files");
  await page.getByRole("table").getByRole("link", { name: "Intake" }).click();
  await expect(page.getByRole("row", { name: /Hex Shaft/ })).toContainText("Checked out by pdm-test-a");
  await expect(page.getByRole("row", { name: /Motor Bracket/ })).toContainText("Released, rev A");
});

test("shop groups by process and remembers made", async ({ page }) => {
  await page.goto("/done");
  for (const p of ["CNC router", "3D print", "Lathe"]) await expect(page.getByRole("heading", { name: p })).toBeVisible();
  const made = page.getByRole("checkbox", { name: `Made ${num("0103")} rev A` });
  await expect(made).not.toBeChecked();
  await made.check();
  await expect(page.getByText(/1 of 3 released parts made/)).toBeVisible();
  await page.reload();
  await expect(page.getByRole("checkbox", { name: `Made ${num("0103")} rev A` })).toBeChecked();
  await expect(page.getByText(/Released by/i).first()).toBeVisible();
  await page.getByRole("checkbox", { name: `Made ${num("0103")} rev A` }).uncheck();
  await expect(page.getByText(/0 of 3 released parts made/)).toBeVisible();
  const [pdf] = await Promise.all([page.waitForEvent("download"), page.getByRole("link", { name: "PDF" }).first().click()]);
  expect(readFileSync((await pdf.path())!, "utf8").startsWith("%PDF-")).toBe(true);
});

test("G12 Shop lists the latest revision and its drawing", async ({ page }) => {
  const number = process.env.PDM_E2E_G12_NUMBER;
  test.skip(!number, "Set PDM_E2E_G12_NUMBER to the rehearsal part number.");
  await page.goto("/done");
  const row = page.getByRole("row").filter({ has: page.getByRole("checkbox", { name: `Made ${number} rev B` }) });
  await expect(row).toHaveCount(1);
  await expect(page.getByRole("checkbox", { name: `Made ${number} rev A` })).toHaveCount(0);
  const [pdf] = await Promise.all([page.waitForEvent("download"), row.getByRole("link", { name: "PDF" }).click()]);
  expect(pdf.suggestedFilename()).toContain(" B Drawing ");
  const text = execFileSync("pdftotext", ["-layout", (await pdf.path())!, "-"], { encoding: "utf8" });
  expect(text).toContain("Revision: B");
  expect(text).toContain(`Number: ${number}`);
});

test("who has what lists check outs, oldest first, with no break button for students", async ({ page }) => {
  await page.goto("/checkouts");
  const rows = page.locator("tbody tr");
  await expect(rows).toHaveCount(2);
  await expect(rows.first()).toContainText("Hex Shaft");
  await expect(rows.first()).toContainText("Checked out by pdm-test-a");
  await expect(rows.nth(1)).toContainText("Checked out by you");
  await expect(page.getByRole("button", { name: "Break check out" })).toHaveCount(0);
});

test("downloads sits in the top bar and Home stays focused on work", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("link", { name: "Get 6147 PDM for Windows" })).toHaveCount(0);
  await page.getByRole("link", { name: "Get the SOLIDWORKS add-in" }).click();
  await expect(page.getByRole("link", { name: "Get 6147 PDM for Windows" })).toBeVisible();
});

test("deleted files show who, when and how to get them back", async ({ page }) => {
  await page.goto("/deleted");
  await expect(page.getByRole("link", { name: "Old Spacer" })).toBeVisible();
  await expect(page.getByText(num("0105"))).toBeVisible();
  await expect(page.getByText(/pdm-test-a deleted it/)).toBeVisible();
  await expect(page.getByText("How to get a file back")).toBeVisible();
  await expect(page.getByText("Git command for admins")).toHaveCount(0);
});

test("admin page and unknown pages say what to do", async ({ page }) => {
  await page.goto("/admin");
  await expect(page.getByText("Only admins can open this page")).toBeVisible();
  await expect(page.getByRole("link", { name: "Admin" })).toHaveCount(0);
  await page.goto("/no/such/page");
  await expect(page.getByText("There is nothing at this address")).toBeVisible();
});

test("theme switch keeps the choice", async ({ page }) => {
  await page.goto("/");
  await expect(page.locator("html")).not.toHaveAttribute("data-theme", "light");
  await page.getByRole("button", { name: "Switch to light mode" }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "light");
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "light");
  await page.getByRole("button", { name: "Switch to dark mode" }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
});

test("a typed weight is saved on the data card", async ({ page }) => {
  await openFile(page, num("0102"), /Roller\.SLDPRT/);
  await page.getByRole("tab", { name: "Data card" }).click();
  await page.getByRole("button", { name: "Edit data card" }).click();
  await page.getByRole("combobox", { name: "Weight" }).first().selectOption("typed");
  await page.getByLabel("Weight (lbs)").first().fill("0.75");
  await page.getByRole("button", { name: "Save data card" }).click();
  await expect(page.getByText("The data card is saved.")).toBeVisible();
  await expect(page.getByText("0.75 lbs").first()).toBeVisible();
  await expect(page.getByText("(typed in)").first()).toBeVisible();
});

test("library finds a part by vendor and opens it", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("link", { name: "Library", exact: true }).first().click();
  await page.getByRole("searchbox", { name: "Search the library" }).fill("ctre kraken");
  const grid = page.getByRole("list", { name: "Parts" });
  await expect(grid.getByRole("listitem")).toHaveCount(1);
  await page.getByRole("navigation", { name: "Categories" }).getByRole("button", { name: /Motors/ }).click();
  await expect(grid.getByRole("link", { name: "Vendor page for Kraken X60" })).toHaveAttribute("href", /ctr-electronics\.com/);
  await grid.getByRole("link", { name: /Kraken X60/ }).first().click();
  await expect(page.getByRole("tab", { name: "Preview" })).toBeVisible();
});
