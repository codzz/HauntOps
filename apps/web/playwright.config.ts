import { defineConfig, devices } from "@playwright/test";

// Runs against a live stack, for example `docker compose up -d` with HAUNTOPS_PROFILE=demo.
// Override the address with E2E_BASE_URL.
export default defineConfig({
  testDir: "./e2e",
  timeout: 30_000,
  retries: 0,
  reporter: [["list"]],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? "http://127.0.0.1:3000",
    trace: "retain-on-failure",
    // Fixed browser time zone, so local times typed into forms in tests mean the same instant everywhere.
    timezoneId: "UTC",
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
});
