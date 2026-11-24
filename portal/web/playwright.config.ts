import { defineConfig, devices } from "@playwright/test";
import { env } from "./e2e/env";

// Runs against the deployed portal. Use: bash portal/web/e2e/run.sh (seeds the test repo and passes the passwords).
const baseURL = env.portal;

export default defineConfig({
  testDir: "e2e",
  outputDir: "e2e/.out",
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  reporter: [["list"]],
  use: {
    baseURL,
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
    colorScheme: "dark",
  },
  projects: [
    { name: "setup", testMatch: /auth\.setup\.ts/, use: { trace: "off", screenshot: "off" } },
    {
      name: "desktop",
      // Files are numbered so the student checks run before the admin breaks a check out.
      testMatch: /\d-(student|admin|speed)\.spec\.ts/,
      dependencies: ["setup"],
      use: { ...devices["Desktop Chrome"], viewport: { width: 1280, height: 860 } },
    },
    {
      name: "phone",
      testMatch: /phone\.spec\.ts/,
      dependencies: ["setup"],
      use: { ...devices["Pixel 7"] },
    },
    {
      name: "screens",
      testMatch: /screens\.spec\.ts/,
      dependencies: ["setup"],
      use: { ...devices["Desktop Chrome"], viewport: { width: 1280, height: 860 } },
    },
  ],
});
