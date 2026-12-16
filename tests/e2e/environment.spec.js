// @ts-check
const { test, expect } = require("@playwright/test");
const { mkdtemp, rm } = require("node:fs/promises");
const { tmpdir } = require("node:os");
const { join } = require("node:path");
const { DatabaseSync } = require("node:sqlite");

test("Chromium and isolated SQLite file storage are available", async ({ page }) => {
  const directory = await mkdtemp(join(tmpdir(), "saas-smoke-"));
  try {
    const db = new DatabaseSync(join(directory, "smoke.sqlite"));
    try {
      db.exec("CREATE TABLE smoke (id INTEGER PRIMARY KEY); INSERT INTO smoke VALUES (1);");
      expect(db.prepare("SELECT id FROM smoke").get()?.id).toBe(1);
    } finally {
      db.close();
    }

    await page.setContent("<h1>Development environment ready</h1>");
    await expect(page.getByRole("heading")).toHaveText("Development environment ready");
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
});
