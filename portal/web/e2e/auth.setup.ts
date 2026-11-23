import { expect, test as setup, type Page } from "@playwright/test";
import { env, STATE } from "./env";

// Signs in through the real Gitea page, like a student would, and saves the session for the other tests.
async function signIn(page: Page, login: string, password: string, file: string) {
  await page.goto("/api/auth/login?returnUrl=/");
  await page.waitForURL(/\/user\/login/);
  await page.locator("#user_name").fill(login);
  await page.locator("#password").fill(password);
  await page.locator("form", { has: page.locator("#user_name") }).getByRole("button", { name: "Sign In" }).click();
  await page.waitForURL((u) => !u.pathname.startsWith("/user/login"));
  // Gitea asks once per person to allow the portal.
  if (page.url().includes("/login/oauth/authorize")) {
    await page.locator("#authorize-app, button[name=granted][value=true], form button.primary").first().click();
  }
  await page.waitForURL(env.portal);
  await expect(page.getByRole("link", { name: "6147 PDM home" })).toBeVisible();
  await page.evaluate((repo) => localStorage.setItem("pdm.repo", repo), env.testRepo);
  await page.context().storageState({ path: file });
}

setup("student signs in through Gitea", async ({ page }) => {
  await signIn(page, env.student.login, env.student.password, STATE.student);
});

setup("admin signs in through Gitea", async ({ page }) => {
  await signIn(page, env.admin.login, env.admin.password, STATE.admin);
});
