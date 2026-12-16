// @ts-check
const { randomUUID } = require("node:crypto");
const { setTimeout: delay } = require("node:timers/promises");
const { DatabaseSync } = require("node:sqlite");
const { test, expect, startProcess, apiDll } = require("./app.fixture");

const demoMonth = "2026-11";

test.use({ actionTimeout: 10_000 });

/** @param {import("@playwright/test").APIResponse} response @param {number} status */
async function json(response, status = 200) {
  const body = await response.text();
  expect(response.status(), body).toBe(status);
  return JSON.parse(body);
}

/**
 * @param {import("@playwright/test").APIRequestContext} request
 * @param {{apiUrl: string, webUrl: string}} app
 * @param {string} role
 */
async function session(request, app, role) {
  const origin = { Origin: app.webUrl };
  const data = await json(await request.post(`${app.apiUrl}/api/dev/session`, { headers: origin, data: { role } }));
  return {
    get: (/** @type {string} */ path) => request.get(`${app.apiUrl}/api${path}`),
    post: (/** @type {string} */ path, /** @type {object} */ body, key = "") =>
      request.post(`${app.apiUrl}/api${path}`, {
        data: body,
        headers: { ...origin, "X-CSRF-Token": data.csrfToken, ...(key ? { "Idempotency-Key": key } : {}) },
      }),
  };
}

/** @param {Awaited<ReturnType<typeof session>>} api */
async function demoTenant(api) {
  const tenants = await json(await api.get("/tenants"));
  const tenant = tenants.find((/** @type {{code:string}} */ item) => item.code === "hokusei-hq");
  return json(await api.get(`/tenants/${tenant.id}`));
}

test("usage does not double count and monthly close serializes with a late batch", async ({ app, request }) => {
  const api = await session(request, app, "Operations");
  const tenant = await demoTenant(api);
  const insight = tenant.subscriptions.find((/** @type {{serviceCode:string}} */ item) => item.serviceCode === "INSIGHT");
  const flow = tenant.subscriptions.find((/** @type {{serviceCode:string}} */ item) => item.serviceCode === "FLOW");
  const instant = "2026-11-15T10:00:00+09:00";
  const conditions = { subscriptionId: insight.id, from: instant, to: instant, seed: 22, eventCount: 6, userCount: 3 };
  const key = randomUUID();
  const path = "/dev/usage-batches";
  const first = await json(await api.post(path, conditions, key));
  expect(await json(await api.post(path, conditions, key))).toEqual(first);
  expect((await json(await api.post(path, { ...conditions, seed: 23 }, key), 409)).code).toBe("idempotency_conflict");

  const previewPath = `/tenants/${tenant.id}/billing-preview?month=2026-11`;
  const preview = await json(await api.get(previewPath));
  expect(preview.total).toBe(40425);
  expect(preview.lines.find((/** @type {{serviceCode:string}} */ line) => line.serviceCode === "INSIGHT"))
    .toMatchObject({ eventCount: 16, quantity: 3, amount: 2400 });

  const late = { ...conditions, subscriptionId: flow.id, eventCount: 2, userCount: 1 };
  const closePath = `/tenants/${tenant.id}/billing-periods/2026-11/close`;
  const [closed, registered] = await Promise.all([api.post(closePath, {}), api.post(path, late, randomUUID())]);
  const invoice = await json(closed);
  if (registered.ok()) expect(invoice.total).toBe(40428);
  else {
    expect((await json(registered, 409)).code).toBe("billing_period_closed");
    expect(invoice.total).toBe(40425);
  }
  expect((await json(await api.post(path, late, randomUUID()), 409)).code).toBe("billing_period_closed");
  expect(await json(await api.get(`/invoices/${invoice.id}`))).toEqual(invoice);
});

test("published revisions require explicit scheduling and cannot alter the fixed invoice", async ({ app, request }) => {
  const api = await session(request, app, "Admin");
  const tenant = await demoTenant(api);
  const catalog = await json(await api.get("/services"));
  const doc = catalog.find((/** @type {{code:string}} */ item) => item.code === "DOC");
  const contract = tenant.subscriptions.find((/** @type {{serviceCode:string}} */ item) => item.serviceCode === "DOC");
  const today = new Date(Date.now() + 9 * 3600000);
  const month = (/** @type {number} */ offset) => new Date(Date.UTC(today.getUTCFullYear(), today.getUTCMonth() + offset, 1))
    .toISOString().slice(0, 7);
  const tenantPath = `/tenants/${tenant.id}`;
  const invoice = await json(await api.post(`${tenantPath}/billing-periods/2026-11/close`, {}));
  const preview = `${tenantPath}/billing-preview?month=${month(1)}`;

  const draft = await json(await api.post(`/services/${doc.id}/price-plan-versions`, {
    availableMonth: month(1), name: "翌月適用", unitLabel: "ページ",
    definition: { kind: "Block", baseAmount: "50", unitPrice: "350", blockSize: 200, tiers: [] },
  }), 201);
  expect(draft.definition).toMatchObject({ baseAmount: "50", unitPrice: "350", blockSize: 200 });
  const changePath = `/subscriptions/${contract.id}/price-changes`;
  const change = { pricePlanVersionId: draft.id, month: month(1), version: contract.version };
  expect(await json(await api.post(changePath, change), 409)).toHaveProperty("code", "price_plan_unavailable");
  await json(await api.post(`/price-plan-versions/${draft.id}/publish`, {}));
  const docLine = (/** @type {{lines: {serviceCode: string, amount: number}[]}} */ view) =>
    view.lines.find(item => item.serviceCode === "DOC");
  expect(docLine(await json(await api.get(preview)))?.amount).toBe(0);
  const scheduled = await json(await api.post(changePath, change));
  expect(docLine(await json(await api.get(preview)))?.amount).toBe(50);
  const terminate = `/subscriptions/${contract.id}/termination`;
  expect(await json(await api.post(terminate, { month: month(1), version: scheduled.version }), 409))
    .toHaveProperty("code", "price_change_after_termination");
  await json(await api.post(terminate, { month: month(2), version: scheduled.version }));
  expect(docLine(await json(await api.get(`${tenantPath}/billing-preview?month=${month(2)}`)))).toBeUndefined();
  expect(await json(await api.get(`/invoices/${invoice.id}`))).toEqual(invoice);
});

test("production OpenAPI does not expose development mutations", async () => {
  const api = startProcess("Production API", "dotnet", [apiDll, "--urls", "http://127.0.0.1:0"], {
    env: { ...process.env, DOTNET_ENVIRONMENT: "Production", ASPNETCORE_ENVIRONMENT: "Production",
      Demo__Enabled: "false", Logging__LogLevel__Microsoft: "Information" },
  });
  try {
    const url = await api.waitFor(() => api.output().match(/Now listening on:\s+(http:\/\/127\.0\.0\.1:\d+)/)?.[1]);
    const response = await fetch(`${url}/openapi/v1.json`);
    expect(response.ok).toBe(true);
    const { paths } = await response.json();
    expect(paths).toHaveProperty("/api/session");
    expect(paths).not.toHaveProperty("/api/dev/session");
    expect(paths).not.toHaveProperty("/api/dev/usage-batches");
  } finally {
    await api.stop();
  }
});

test("close rolls back on audit failure and finalized records cannot be rewritten", async ({ app, request }) => {
  const api = await session(request, app, "Operations");
  const tenant = await demoTenant(api);
  const db = new DatabaseSync(app.databasePath);
  try {
    const close = `/tenants/${tenant.id}/billing-periods/2026-11/close`;
    db.exec(`CREATE TRIGGER test_audit_failure BEFORE INSERT ON audit_logs
      WHEN NEW.operation = 'CloseBillingPeriod' BEGIN SELECT RAISE(ABORT, 'test audit failure'); END;`);
    await json(await api.post(close, {}), 409);
    expect(await json(await api.get(`/tenants/${tenant.id}/billing-preview?month=2026-11`)))
      .toMatchObject({ state: "Open", total: 40425 });
    expect(await json(await api.get(`/tenants/${tenant.id}/invoices`))).toEqual([]);
    db.exec("DROP TRIGGER test_audit_failure");
    const invoice = await json(await api.post(close, {}));
    expect(() => db.prepare("UPDATE invoices SET closed_at = CURRENT_TIMESTAMP WHERE id = ?").run(invoice.id))
      .toThrow("Billing history is immutable");
    expect(() => db.prepare("DELETE FROM invoice_lines WHERE invoice_id = ?").run(invoice.id))
      .toThrow("Billing history is immutable");
    expect(await json(await api.get(`/invoices/${invoice.id}`))).toEqual(invoice);
  } finally {
    db.close();
  }
});

test("SQLite rejects overlapping history and accepts adjacent half-open periods", async ({ app, request }) => {
  const api = await session(request, app, "Operations");
  const tenant = await demoTenant(api);
  const flow = tenant.subscriptions.find((/** @type {{serviceCode:string}} */ item) => item.serviceCode === "FLOW");
  const db = new DatabaseSync(app.databasePath);
  const start = "2026-11-01T00:00:00.0000000+00:00";
  const next = "2026-12-01T00:00:00.0000000+00:00";
  try {
    const state = db.prepare("INSERT INTO tenant_state_history VALUES (?, 'Active', ?, ?)");
    expect(() => state.run(tenant.id, start, next)).toThrow("tenant_state_overlap");
    db.prepare("UPDATE tenant_state_history SET ended_at = ? WHERE tenant_id = ? AND ended_at IS NULL").run(next, tenant.id);
    state.run(tenant.id, next, null);
    expect(() => db.prepare("UPDATE tenant_state_history SET ended_at = ? WHERE tenant_id = ? AND started_at = ?")
      .run("2026-12-01T00:00:00.0000001+00:00", tenant.id, start)).toThrow("tenant_state_overlap");

    const assignment = db.prepare(`INSERT INTO subscription_price_assignments
      SELECT subscription_id, price_plan_version_id, ?, NULL
      FROM subscription_price_assignments WHERE subscription_id = ? AND starts_at = ?`);
    expect(() => assignment.run(next, flow.id, start)).toThrow("assignment_overlap");
    db.prepare("UPDATE subscription_price_assignments SET ends_at = ? WHERE subscription_id = ?").run(next, flow.id);
    assignment.run(next, flow.id, start);
    expect(() => db.prepare("UPDATE subscription_price_assignments SET ends_at = NULL WHERE subscription_id = ? AND starts_at = ?")
      .run(flow.id, start)).toThrow("assignment_overlap");
  } finally {
    db.close();
  }
});

test("demo portfolio shows varied work and preserves existing changes on reseed", async ({ app, request }) => {
  const api = await session(request, app, "Admin");
  expect(await json(await api.get("/dashboard")))
    .toMatchObject({ pendingOrders: 12, unprovisioned: 6, missingAdministrators: 2, awaitingActivation: 2 });
  expect(await json(await api.get("/customers"))).toHaveLength(13);
  const tenants = await json(await api.get("/tenants"));
  expect(tenants).toHaveLength(21);
  expect(new Set(tenants.map((/** @type {{state:string}} */ tenant) => tenant.state)))
    .toEqual(new Set(["Active", "Suspended", "Provisioned"]));

  const tenant = tenants.find((/** @type {{code:string}} */ item) => item.code === "kohaku-hq");
  const path = `/tenants/${tenant.id}`;
  const invoices = await json(await api.get(`${path}/invoices`));
  expect(invoices).toHaveLength(2);
  const invoice = await json(await api.get(`/invoices/${invoices[0].id}`));
  expect(invoice).toMatchObject({ state: "Closed", canClose: false });
  expect(invoice.total).toBeGreaterThan(13200);
  const usagePath = `${path}/usage?month=${invoice.month}`;
  const usage = await json(await api.get(usagePath));
  expect(usage.lines.find((/** @type {{serviceCode:string}} */ line) => line.serviceCode === "FLOW").eventCount)
    .toBeGreaterThan(0);
  const audits = await json(await api.get("/audit-logs"));
  expect(audits).toEqual(expect.arrayContaining([
    expect.objectContaining({ actor: "demo:seed", operation: "CloseBillingPeriod", entityId: invoice.id }),
  ]));

  const db = new DatabaseSync(app.databasePath);
  try {
    db.prepare("UPDATE tenants SET name = ?, code = 'custom-kohaku-hq' WHERE id = ?").run("運用で変更した名称", tenant.id);
    db.prepare("UPDATE customers SET code = 'CUSTOM-KOHAKU' WHERE id = ?").run(tenant.customerId);
    db.exec("UPDATE customers SET code = 'C0001' WHERE code = 'C0002'");
  } finally {
    db.close();
  }
  await app.seed();
  expect(await json(await api.get(`${path}/invoices`))).toEqual(invoices);
  expect(await json(await api.get(usagePath))).toEqual(usage);
  const updatedTenant = await json(await api.get(path));
  const updatedCustomer = await json(await api.get(`/customers/${tenant.customerId}`));
  expect(updatedTenant).toMatchObject({ name: "運用で変更した名称", code: "custom-kohaku-hq" });
  expect(updatedCustomer).toHaveProperty("code", "CUSTOM-KOHAKU");
  await app.seed();
  expect(await json(await api.get(path))).toEqual(updatedTenant);
  expect(await json(await api.get(`/customers/${tenant.customerId}`))).toEqual(updatedCustomer);
  expect(await json(await api.get(`${path}/invoices`))).toEqual(invoices);
  expect(await json(await api.get(usagePath))).toEqual(usage);
  expect(await json(await api.get("/audit-logs"))).toEqual(audits);
});

test("suspension preserves fixed charges and rejects usage by event time", async ({ app, request }) => {
  const api = await session(request, app, "Operations");
  const tenant = await demoTenant(api);
  const flow = tenant.subscriptions.find((/** @type {{serviceCode:string}} */ item) => item.serviceCode === "FLOW");
  const path = `/tenants/${tenant.id}`;
  const suspended = await json(await api.post(`${path}/suspend`, { version: tenant.version, reason: "検証用停止" }));
  await delay(10);
  const now = new Date();
  const month = new Date(now.valueOf() + 9 * 3600000).toISOString().slice(0, 7);
  const duringSuspension = { subscriptionId: flow.id, from: now.toISOString(), to: now.toISOString(),
    seed: 33, eventCount: 1, userCount: 1 };
  const generate = "/dev/usage-batches";
  expect(await json(await api.post(generate, duringSuspension, randomUUID()), 409))
    .toHaveProperty("code", "tenant_not_active_during_usage");
  const earlier = "2026-11-18T10:00:00+09:00";
  await json(await api.post(generate, { ...duringSuspension, from: earlier, to: earlier }, randomUUID()));
  const preview = await json(await api.get(`${path}/billing-preview?month=${month}`));
  expect(preview.total).toBe(13200);
  await json(await api.post(`${path}/resume`, { version: suspended.version }));
  expect(await json(await api.post(generate, duringSuspension, randomUUID()), 409))
    .toHaveProperty("code", "tenant_not_active_during_usage");
});

test("Operations records usage, reviews the invoice, closes the month and reopens the final bill", async ({ app, page }) => {
  await page.goto(`${app.webUrl}/#/usage`);
  await page.getByRole("combobox", { name: "ロール", exact: true }).selectOption("Operations");
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  await page.getByRole("combobox", { name: "テナント", exact: true })
    .selectOption({ label: "北星商事 本社 (hokusei-hq)" });
  await page.getByLabel("対象月").fill(demoMonth);
  await page.getByRole("button", { name: "利用実績を検索" }).click();
  const contracts = page.getByRole("combobox", { name: "対象サービス契約" });
  const flow = contracts.locator("option").filter({ hasText: "Aoba Flow" });
  await expect(flow).toHaveCount(1);
  await contracts.selectOption({ label: await flow.innerText() });
  await page.getByLabel("開始日時").fill(`${demoMonth}-18T10:00:00`);
  await page.getByLabel("終了日時").fill(`${demoMonth}-18T10:00:00`);
  await page.getByLabel("シード値").fill("17");
  await page.getByLabel("イベント数").fill("2");
  await page.getByLabel("疑似ユーザー数").fill("1");
  await page.getByRole("button", { name: "利用実績を生成", exact: true }).click();
  await expect(page.getByText("利用実績を生成しました。")).toBeVisible();
  await expect(page.locator("dl.facts").filter({ hasText: "バッチ ID" })).toContainText(/イベント数\s*2/);
  await page.getByRole("button", { name: "前回の条件で再送" }).click();
  await expect(page.getByText("同じ条件とキーで再送しました。新たなバッチは追加されません。")).toBeVisible();

  await page.goto(`${app.webUrl}/#/billing`);
  await page.getByRole("combobox", { name: "テナント", exact: true })
    .selectOption({ label: "北星商事 本社 (hokusei-hq)" });
  await page.getByLabel("対象月").fill(demoMonth);
  await page.getByRole("button", { name: "請求プレビューを表示" }).click();
  await expect(page.getByRole("table", { name: "請求明細" }).getByText("Aoba Flow")).toBeVisible();
  await expect(page.getByRole("table", { name: "請求明細" })).toContainText("21,753 円");
  await expect(page.getByText("40,428 円")).toBeVisible();
  await page.getByRole("checkbox", { name: "内容を確認し、この月の請求を確定する" }).check();
  await page.getByRole("button", { name: "月次締めを実行" }).click();
  await page.getByRole("link", { name: "確定請求を表示" }).click();
  await expect(page.getByRole("heading", { name: "2026-11 の確定請求" })).toBeVisible();
  await expect(page.getByText("40,428 円")).toBeVisible();
  await page.reload();
  await expect(page.getByRole("heading", { name: "2026-11 の確定請求" })).toBeVisible();
  await expect(page.getByText("40,428 円")).toBeVisible();
});
