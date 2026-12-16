// @ts-check
const { test, expect } = require("./app.fixture");

const demoMonth = "2026-11";

test.use({ actionTimeout: 10_000, navigationTimeout: 15_000 });

/** @param {import("@playwright/test").APIResponse} response @param {number} status */
async function json(response, status = 200) {
  expect(response.status(), `${response.url()}\n${await response.text()}`).toBe(status);
  return response.json();
}

/** @param {import("@playwright/test").APIResponse} response */
async function problem(response, /** @type {number} */ status, /** @type {string} */ code) {
  const body = await json(response, status);
  expect(response.headers()["content-type"]).toContain("application/problem+json");
  expect(body).toMatchObject({
    status,
    code,
    correlationId: response.headers()["x-correlation-id"],
  });
  expect(response.headers()["x-correlation-id"]).toBeTruthy();
}

/**
 * @param {import("@playwright/test").APIRequestContext} request
 * @param {{apiUrl: string, webUrl: string}} app
 */
function client(request, { apiUrl, webUrl }) {
  /** @type {string | null} */
  let token = null;
  const get = (/** @type {string} */ path, /** @type {Record<string, string>} */ headers = {}) =>
    request.get(`${apiUrl}/api${path}`, { headers });
  const post = (
    /** @type {string} */ path,
    /** @type {object} */ data = {},
    /** @type {Record<string, string>} */ headers = {},
  ) => request.post(`${apiUrl}/api${path}`, {
    data,
    headers: {
      Origin: webUrl,
      ...(token ? { "X-CSRF-Token": token } : {}),
      ...headers,
    },
  });

  return {
    get,
    post,
    async login(/** @type {"Sales" | "Operations" | "Admin"} */ role) {
      const session = await json(await post("/dev/session", { role }));
      expect(session).toEqual({ role, csrfToken: expect.any(String) });
      expect(session.csrfToken).toBeTruthy();
      token = session.csrfToken;
      return session;
    },
  };
}

/** @param {ReturnType<typeof client>} api */
async function demoTenant(api) {
  const tenants = await json(await api.get("/tenants"));
  const tenant = tenants.find((/** @type {{code: string}} */ item) => item.code === "hokusei-hq");
  expect(tenant, "demo seed should supply the Hokusei tenant").toBeDefined();
  return tenant;
}

test("browser opens a fresh tenant and activates a confirmed order", async ({ app, page }) => {
  await page.goto(app.webUrl);
  await expect(page.getByRole("heading", { name: "模擬ログイン" })).toBeVisible();
  await page.getByRole("combobox", { name: "ロール" }).selectOption("Sales");
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  await expect(page.getByRole("heading", { name: "ダッシュボード" })).toBeVisible();

  await page.getByRole("link", { name: "顧客", exact: true }).click();
  await page.getByLabel("顧客コード").fill("E2E-BROWSER");
  await page.getByLabel("顧客名").fill("ブラウザー検証商事");
  await page.getByRole("button", { name: "顧客を登録" }).click();
  await expect(page.getByText("顧客を登録しました。")).toBeVisible();
  await page.getByRole("link", { name: "ブラウザー検証商事" }).click();
  await page.getByRole("link", { name: "この顧客の受注を作成" }).click();

  await page.getByLabel("受注番号").fill("E2E-BROWSER-001");
  await page.getByRole("combobox", { name: "サービス", exact: true }).selectOption({ label: "Aoba TeamHub (TEAM)" });
  await page.getByLabel("希望開始日").fill(`${demoMonth}-01`);
  await page.getByRole("combobox", { name: "料金プラン版" }).selectOption({ label: "TeamHub 標準 v1 (2026-01〜)" });
  await page.getByRole("button", { name: "受注を登録" }).click();
  await expect(page.getByRole("heading", { name: "受注 E2E-BROWSER-001" })).toBeVisible();
  await page.getByRole("button", { name: "受注を確定" }).click();
  await expect(page.getByText("確定済み", { exact: true })).toBeVisible();
  const openOrder = async () => {
    await page.getByRole("link", { name: "受注", exact: true }).click();
    await page.getByRole("link", { name: "E2E-BROWSER-001", exact: true }).click();
    await expect(page.getByRole("heading", { name: "受注 E2E-BROWSER-001" })).toBeVisible();
  };

  await page.getByRole("button", { name: "ロール変更" }).click();
  await page.getByRole("combobox", { name: "ロール" }).selectOption("Operations");
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  await page.getByRole("link", { name: "同じ顧客のテナントを作成" }).click();
  await page.getByRole("combobox", { name: "所属顧客" }).selectOption({ label: "ブラウザー検証商事 (E2E-BROWSER)" });
  await page.getByLabel("テナントコード").fill("e2e-browser");
  await page.getByLabel("テナント名").fill("ブラウザー検証テナント");
  await page.getByRole("button", { name: "テナントを作成" }).click();
  await expect(page.getByRole("heading", { name: "ブラウザー検証テナント", exact: true })).toBeVisible();

  await openOrder();
  await page.getByRole("combobox", { name: "テナント", exact: true }).selectOption({ label: "ブラウザー検証テナント (e2e-browser)" });
  await page.getByRole("button", { name: "テナントを紐付け" }).click();
  const activation = page.getByRole("button", { name: "サービスを有効化" });
  await expect(activation).toBeDisabled();
  await expect(page.getByText("テナントをアクティベーションしてください。")).toBeVisible();

  await page.getByRole("link", { name: "ブラウザー検証テナント", exact: true }).click();
  await page.getByRole("button", { name: "テナントをアクティベーション" }).click();
  await expect(page.getByText("テナントをアクティベーションしました。", { exact: true })).toBeVisible();
  await openOrder();
  await expect(activation).toBeDisabled();
  await expect(page.getByText("有効なテナント管理者を設定してください。")).toBeVisible();

  await page.getByRole("link", { name: "ブラウザー検証テナント", exact: true }).click();
  await page.getByLabel("管理者氏名").fill("テスト管理者");
  await page.getByLabel("管理者メールアドレス").fill("browser@example.test");
  await page.getByRole("button", { name: "管理者を設定" }).click();
  await expect(page.getByRole("cell", { name: "browser@example.test" })).toBeVisible();

  await openOrder();
  await expect(activation).toBeEnabled();
  await page.getByRole("button", { name: "サービスを有効化" }).click();
  await expect(page.getByText("1 / 1 件")).toBeVisible();
  await page.reload();
  await expect(page.getByText("完了", { exact: true })).toBeVisible();
  await expect(page.getByRole("cell", { name: "有効化済み", exact: true })).toBeVisible();
});

test("dashboard remains usable with keyboard scrolling on a narrow screen", async ({ app, page }) => {
  await page.setViewportSize({ width: 320, height: 844 });
  await page.goto(app.webUrl);
  await page.getByRole("combobox", { name: "ロール" }).selectOption("Admin");
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  const table = page.getByRole("region", { name: "受注", exact: true });
  await expect(table).toBeVisible();
  const sizes = await table.evaluate(element => ({
    width: element.clientWidth, scrollWidth: element.scrollWidth,
    documentWidth: document.documentElement.scrollWidth, viewportWidth: innerWidth,
  }));
  expect(sizes.scrollWidth).toBeGreaterThan(sizes.width);
  expect(sizes.documentWidth).toBe(sizes.viewportWidth);
  await page.keyboard.press("Tab");
  await table.focus();
  expect(await table.evaluate(element => getComputedStyle(element).outlineStyle)).not.toBe("none");
  await page.keyboard.press("ArrowRight");
  await expect.poll(() => table.evaluate(element => element.scrollLeft)).toBeGreaterThan(0);
});

test("workspace scrolls independently while navigation and header stay in place", async ({ app, page }) => {
  await page.goto(app.webUrl);
  await page.getByRole("combobox", { name: "ロール" }).selectOption("Admin");
  await page.getByRole("button", { name: "ログイン", exact: true }).click();
  const workspace = page.locator(".workspace");
  const sidebar = page.locator(".sidebar");
  const header = page.locator(".site-header");
  for (const width of [1280, 375]) {
    await page.setViewportSize({ width, height: 600 });
    await page.goto(`${app.webUrl}/#/dashboard`);
    await expect(page.getByRole("heading", { name: "ダッシュボード" })).toBeVisible();
    await expect(page.getByRole("region", { name: "受注", exact: true })).toBeVisible();
    const sidebarY = (await sidebar.boundingBox())?.y;
    const headerY = (await header.boundingBox())?.y;
    const bounds = await workspace.boundingBox();
    expect(bounds).not.toBeNull();
    await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await page.mouse.wheel(0, 800);
    await expect.poll(() => workspace.evaluate(element => element.scrollTop)).toBeGreaterThan(0);
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    expect((await sidebar.boundingBox())?.y).toBe(sidebarY);
    expect((await header.boundingBox())?.y).toBe(headerY);
    await workspace.evaluate(element => { element.scrollTop = 0; });
    await page.locator("main").focus();
    await page.keyboard.press("PageDown");
    await expect.poll(() => workspace.evaluate(element => element.scrollTop)).toBeGreaterThan(0);
    await workspace.evaluate(element => { element.scrollTop = element.scrollHeight; });
    await expect(page.locator(".site-footer")).toBeInViewport();
    await page.getByRole("link", { name: "顧客", exact: true }).click();
    await expect(page.getByRole("heading", { name: "顧客一覧" })).toBeVisible();
    await expect(page.getByRole("region", { name: "顧客", exact: true })).toBeVisible();
    await expect(page.locator("main")).toBeFocused();
    await expect.poll(() => workspace.evaluate(element => element.scrollTop)).toBeLessThan(48);
  }
  await page.setViewportSize({ width: 375, height: 300 });
  await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
  await expect(page.locator(".site-footer")).toBeInViewport();
});

test("API enforces cookie roles, trusted Origin and session-bound CSRF", async ({ app, request }) => {
  const api = client(request, app);
  const customer = { code: "E2E-AUTH", name: "アクセス検証商事" };

  expect(await json(await api.get("/session"))).toEqual({ role: null, csrfToken: null });
  await problem(await api.get("/customers", { "X-Role": "Admin" }), 401, "unauthenticated");
  await problem(await api.post("/dev/session", { role: "Sales" }, {
    Origin: "http://localhost:5173",
  }), 403, "invalid_origin");

  const sales = await api.login("Sales");
  expect(await json(await api.get("/session"))).toEqual(sales);
  await problem(await api.post("/customers", customer, { "X-CSRF-Token": "" }), 403, "invalid_csrf");
  await problem(await api.post("/customers", customer, { Origin: "http://localhost:5173" }), 403, "invalid_origin");
  const created = await json(await api.post("/customers", customer), 201);
  expect(created).toMatchObject(customer);
  await problem(await api.get("/audit-logs", { "X-Role": "Admin" }), 403, "forbidden");

  await api.login("Operations");
  await problem(await api.post("/customers", { code: "E2E-DENIED", name: customer.name }), 403, "forbidden");

  await api.login("Admin");
  await problem(await api.post("/customers", { code: "E2E-DENIED", name: customer.name }, {
    "X-CSRF-Token": sales.csrfToken,
  }), 403, "invalid_csrf");
  const audit = await json(await api.get("/audit-logs"));
  expect(audit).toContainEqual(expect.objectContaining({
    actor: "demo:Sales", operation: "customer.create", entityId: created.id,
  }));
  const customers = await json(await api.get("/customers"));
  expect(customers.map((/** @type {{code: string}} */ item) => item.code)).not.toContain("E2E-DENIED");
});

test("API previews and concurrently closes the seeded November invoice only once", async ({ app, request }) => {
  const api = client(request, app);
  await api.login("Operations");
  const tenant = await demoTenant(api);
  const base = `/tenants/${tenant.id}`;
  const totals = { subtotal: 36_750, tax: 3_675, total: 40_425 };
  const preview = await json(await api.get(`${base}/billing-preview?month=${demoMonth}`));
  expect(preview).toMatchObject({ month: demoMonth, state: "Open", canClose: true, ...totals });
  expect(Object.fromEntries(preview.lines.map((/** @type {{serviceCode: string, amount: number}} */ line) =>
    [line.serviceCode, line.amount],
  ))).toEqual({ TEAM: 12_000, FLOW: 21_750, INSIGHT: 2_400, DOC: 600 });
  expect(await json(await api.get(`${base}/invoices`))).toEqual([]);

  const close = () => api.post(`${base}/billing-periods/${demoMonth}/close`).then((response) => json(response));
  const [first, second] = await Promise.all([close(), close()]);
  expect(first).toMatchObject({ ...totals, tenantId: tenant.id, month: demoMonth, state: "Closed", canClose: false });
  expect(first.lines).toEqual(preview.lines);
  expect(second).toEqual(first);
  expect(await json(await api.get(`${base}/invoices`))).toEqual([
    expect.objectContaining({ id: first.id, month: demoMonth, ...totals }),
  ]);
  expect(await json(await api.get(`/invoices/${first.id}`))).toEqual(first);
});

test("API rejects cross-customer attachment and activates a fresh line once despite parallel requests", async ({ app, request }) => {
  const api = client(request, app);
  await api.login("Sales");
  const customer = await json(await api.post("/customers", { code: "E2E-NEW", name: "新規テナント検証商事" }), 201);
  const seedTenant = await demoTenant(api);
  const services = await json(await api.get("/services"));
  const service = services.find((/** @type {{code: string}} */ item) => item.code === "TEAM");
  expect(service).toBeDefined();
  const plan = service.pricePlanVersions.find((/** @type {{state: string}} */ item) => item.state === "Published");
  expect(plan).toBeDefined();
  const order = await json(await api.post("/orders", {
    customerId: customer.id,
    tenantId: null,
    number: "E2E-API-001",
    lines: [{ serviceId: service.id, pricePlanVersionId: plan.id, desiredStart: `${demoMonth}-01` }],
  }), 201);
  const orderPath = `/orders/${order.id}`;
  const confirmed = await json(await api.post(`${orderPath}/confirm`, { version: order.version }));
  expect(confirmed.state).toBe("Confirmed");
  await problem(await api.post(`${orderPath}/confirm`, { version: order.version }), 409, "version_conflict");

  await api.login("Operations");
  const activate = () => api.post(`/order-lines/${confirmed.lines[0].id}/activate`);
  await problem(await activate(), 409, "tenant_required");
  await problem(await api.post(`${orderPath}/tenant`, { version: confirmed.version, tenantId: seedTenant.id }), 409, "tenant_customer_mismatch");
  const tenant = await json(await api.post("/tenants", {
    customerId: customer.id, code: "e2e-new", name: "新規検証テナント",
  }), 201);
  const tenantPath = `/tenants/${tenant.id}`;
  const attached = await json(await api.post(`${orderPath}/tenant`, {
    version: confirmed.version, tenantId: tenant.id,
  }));
  expect(attached.tenantId).toBe(tenant.id);
  await json(await api.post(`${tenantPath}/activate`, { version: tenant.version }));
  await problem(await activate(), 409, "administrator_required");
  await json(await api.post(`${tenantPath}/administrators`, { name: "テスト管理者", email: "api@example.test" }), 201);

  const [left, right] = await Promise.all([activate().then((response) => json(response)), activate().then((response) => json(response))]);
  expect(left).toMatchObject({
    id: expect.any(String), tenantId: tenant.id, orderLineId: confirmed.lines[0].id, serviceId: service.id, state: "Active",
  });
  expect(right).toEqual(left);
  const stored = await json(await api.get(orderPath));
  expect(stored).toMatchObject({ state: "Fulfilled", activatedLineCount: 1, lines: [{ subscriptionId: left.id }] });
  const provisioned = await json(await api.get(tenantPath));
  expect(provisioned.subscriptions).toEqual([left]);
});
