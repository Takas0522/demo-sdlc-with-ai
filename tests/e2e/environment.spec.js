// @ts-check
const { test, expect } = require("@playwright/test");
const { PostgreSqlContainer } = require("@testcontainers/postgresql");
const { Client } = require("pg");

test("Chromium and an isolated PostgreSQL container are available", async ({ page }) => {
  const database = await new PostgreSqlContainer("postgres:16")
    .withDatabase("saas_e2e")
    .start();

  try {
    const client = new Client({ connectionString: database.getConnectionUri() });
    await client.connect();
    try {
      const result = await client.query("SELECT current_database() AS name");
      expect(result.rows[0].name).toBe("saas_e2e");
    } finally {
      await client.end();
    }

    await page.setContent("<h1>Development environment ready</h1>");
    await expect(page.getByRole("heading")).toHaveText("Development environment ready");
  } finally {
    await database.stop();
  }
});
