// @ts-check
const { randomUUID } = require("node:crypto");
const { DatabaseSync } = require("node:sqlite");
const { test, expect } = require("./app.fixture");

test.use({ actionTimeout: 10_000 });

/** @param {string} databasePath */
function insertAuditData(databasePath) {
  const db = new DatabaseSync(databasePath);
  try {
    const insert = db.prepare(`INSERT INTO audit_logs
      (id, actor, operation, entity, entity_id, occurred_at, correlation_id)
      VALUES (?, ?, ?, 'test', ?, ?, ?)`);
    const add = (/** @type {string} */ actor, /** @type {string} */ operation,
      /** @type {string} */ instant, /** @type {string} */ correlation) =>
      insert.run(randomUUID(), actor, operation, randomUUID(), instant, correlation);
    for (let index = 0; index < 52; index++) {
      add("demo:AuditTest", `match-${String(index).padStart(2, "0")}`,
        `2026-12-16T00:00:${String(index).padStart(2, "0")}.0000000+00:00`, "audit-exact");
    }
    add("demo:AuditTest", "before-start", "2026-12-15T14:59:59.9999999+00:00", "outside-before");
    add("demo:AuditTest", "at-start", "2026-12-15T15:00:00.0000000+00:00", "boundary-start");
    add("demo:AuditTest", "before-end", "2026-12-16T14:59:59.9999999+00:00", "boundary-end");
    add("demo:AuditTest", "at-end", "2026-12-16T15:00:00.0000000+00:00", "outside-end");
    add("demo:Other", "other-actor", "2026-12-16T12:00:00.0000000+00:00", "audit-exact-prefix");
  } finally {
    db.close();
  }
}

/** @param {import("@playwright/test").Page} page @param {string} webUrl @param {string} role */
async function login(page, webUrl, role) {
  await page.goto(webUrl);
  await page.getByRole("combobox", { name: "ロール" }).selectOption(role);
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  await expect(page.getByRole("heading", { name: "ダッシュボード" })).toBeVisible();
}

test("Admin searches exact correlation and actor with JST dates, pages and clears", async ({ app, page }) => {
  insertAuditData(app.databasePath);
  await login(page, app.webUrl, "Admin");
  await page.getByRole("link", { name: "監査ログ", exact: true }).click();
  await expect(page.getByRole("region", { name: "監査ログ" })).toBeVisible();
  const table = page.getByRole("region", { name: "監査ログ" });
  const pager = page.getByRole("navigation", { name: "ページ移動" });
  await pager.getByRole("button", { name: "次のページ" }).click();
  await expect(pager).toContainText("2 ページ");

  await page.getByLabel("相関 ID").fill("audit-exact");
  await page.getByRole("button", { name: "検索", exact: true }).click();
  await expect(pager).toContainText("1 ページ");
  await expect(table.getByRole("cell", { name: "audit-exact", exact: true })).toHaveCount(50);
  await expect(table.getByRole("cell", { name: "audit-exact-prefix", exact: true })).toHaveCount(0);
  await pager.getByRole("button", { name: "次のページ" }).click();
  await expect(pager).toContainText("2 ページ");
  await expect(table.getByRole("cell", { name: "audit-exact", exact: true })).toHaveCount(2);
  await expect(table.getByRole("cell", { name: "match-01", exact: true })).toBeVisible();

  await page.getByLabel("相関 ID").fill("");
  await page.getByLabel("操作者").fill("demo:AuditTest");
  await page.getByLabel("開始日").fill("2026-12-16");
  await page.getByLabel("終了日").fill("2026-12-16");
  await page.getByRole("button", { name: "検索", exact: true }).click();
  await expect(pager).toContainText("1 ページ");
  await expect(table.getByRole("cell", { name: "before-end", exact: true })).toBeVisible();
  await expect(table.getByRole("cell", { name: "other-actor", exact: true })).toHaveCount(0);
  await expect(table.getByRole("cell", { name: "at-end", exact: true })).toHaveCount(0);
  await pager.getByRole("button", { name: "次のページ" }).click();
  await expect(pager).toContainText("2 ページ");
  await expect(table.getByRole("cell", { name: "at-start", exact: true })).toBeVisible();
  await expect(table.getByRole("cell", { name: "before-start", exact: true })).toHaveCount(0);
  await page.getByRole("button", { name: "クリア" }).click();
  await expect(pager).toContainText("1 ページ");
  await expect(table.getByRole("cell", { name: "at-end", exact: true })).toBeVisible();
  await expect(page.getByLabel("操作者")).toHaveValue("");
  await expect(page.getByLabel("開始日")).toHaveValue("");
  await expect(page.getByLabel("終了日")).toHaveValue("");
});

test("Admin distinguishes empty results, invalid dates and empty dates", async ({ app, page }) => {
  insertAuditData(app.databasePath);
  await login(page, app.webUrl, "Admin");
  await page.getByRole("link", { name: "監査ログ", exact: true }).click();
  await expect(page.getByRole("cell", { name: "at-end", exact: true })).toBeVisible();
  /** @type {string[]} */
  const requests = [];
  page.on("request", request => {
    if (new URL(request.url()).pathname === "/api/audit-logs") requests.push(request.url());
  });
  await page.getByLabel("相関 ID").fill("not-present");
  await page.getByRole("button", { name: "検索", exact: true }).click();
  await expect(page.getByText("該当する監査ログはありません")).toBeVisible();
  await expect(page.getByText("失敗した操作は監査ログに残らない場合があります")).toBeVisible();
  await expect(page.getByRole("alert")).toHaveCount(0);
  const count = requests.length;
  for (const [start, end, message] of [
    ["2026/12/16", "", "開始日は YYYY-MM-DD 形式の実在する日付を入力してください。"],
    ["", "2026-02-30", "終了日は YYYY-MM-DD 形式の実在する日付を入力してください。"],
    ["2026-12-17", "2026-12-16", "終了日は開始日以降にしてください。"],
  ]) {
    await page.getByLabel("開始日").fill(start);
    await page.getByLabel("終了日").fill(end);
    await page.getByRole("button", { name: "検索", exact: true }).click();
    await expect(page.getByRole("alert")).toHaveText(message);
    await expect(page.getByText("該当する監査ログはありません")).toBeVisible();
    expect(requests).toHaveLength(count);
  }
  await page.getByLabel("開始日").fill("");
  await page.getByLabel("終了日").fill("");
  await page.getByLabel("相関 ID").fill("");
  const response = page.waitForResponse(response => new URL(response.url()).pathname === "/api/audit-logs");
  await page.getByRole("button", { name: "検索", exact: true }).click();
  const url = new URL((await response).url());
  expect(url.searchParams.has("startDate")).toBe(false);
  expect(url.searchParams.has("endDate")).toBe(false);
  await expect(page.getByRole("alert")).toHaveCount(0);
  await expect(page.getByRole("cell", { name: "at-end", exact: true })).toBeVisible();
});

for (const role of ["Sales", "Operations"]) {
  test(`${role} cannot see the audit form or results even by direct navigation`, async ({ app, page }) => {
    insertAuditData(app.databasePath);
    await login(page, app.webUrl, role);
    await expect(page.getByRole("link", { name: "監査ログ", exact: true })).toHaveCount(0);
    await page.goto(`${app.webUrl}/#/audit`);
    await expect(page.getByText("監査ログを参照する権限がありません。")).toBeVisible();
    await expect(page.getByRole("form", { name: "監査ログを検索" })).toHaveCount(0);
    await expect(page.getByRole("region", { name: "監査ログ" })).toHaveCount(0);
  });
}
