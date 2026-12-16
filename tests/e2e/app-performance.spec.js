// @ts-check
const os = require("node:os");
const { createHash } = require("node:crypto");
const { DatabaseSync } = require("node:sqlite");
const { test, expect } = require("./app.fixture");

test.skip(() => process.env.SAAS_PERFORMANCE !== "1", "Run explicitly on the documented measurement environment");

test("development performance targets with 100,000 monthly events", async ({ app, request }) => {
  const db = new DatabaseSync(app.databasePath);
  let addedEvents;
  try {
    const flow = createHash("md5").update("demo-contract-FLOW").digest("hex")
      .replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, "$1-$2-$3-$4-$5");
    db.exec("BEGIN IMMEDIATE");
    db.exec(`
      WITH RECURSIVE seq(n) AS (
        VALUES (1) UNION ALL SELECT n + 1 FROM seq WHERE n < 100 - (SELECT count(*) FROM customers)
      )
      INSERT INTO customers(id,code,name)
        SELECT printf('00000000-0000-4000-8000-%012x', n), 'PERF-C-' || n, '検証用顧客 ' || n FROM seq;
      WITH RECURSIVE seq(n) AS (
        VALUES (1) UNION ALL SELECT n + 1 FROM seq WHERE n < 200 - (SELECT count(*) FROM tenants)
      )
      INSERT INTO tenants(id,customer_id,code,name,state)
        SELECT printf('00000000-0000-4001-8000-%012x', n), '00000000-0000-4000-8000-000000000001',
               'PERF-T-' || n, '検証用テナント ' || n, 'Provisioned' FROM seq;
      INSERT INTO tenant_state_history(tenant_id,state,started_at)
        SELECT id, state, strftime('%Y-%m-%dT%H:%M:%f0000+00:00', 'now') FROM tenants WHERE code LIKE 'PERF-T-%';
    `);
    db.prepare(`
      WITH RECURSIVE batches(n) AS (VALUES (0) UNION ALL SELECT n + 1 FROM batches WHERE n < 8)
      INSERT INTO usage_generation_batches(id,subscription_id,idempotency_key,request_hash,conditions,result)
        SELECT printf('00000000-0000-4002-8000-%012x', n), ?, printf('00000000-0000-4002-8000-%012x', n),
               'benchmark', '{}', '{}' FROM batches
    `).run(flow);
    const from = "2026-10-31T15:00:00.0000000+00:00";
    const to = "2026-11-30T15:00:00.0000000+00:00";
    db.prepare(`
      WITH RECURSIVE seq(n) AS (
        VALUES (1) UNION ALL SELECT n + 1 FROM seq WHERE n < 100000 - (
          SELECT count(*) FROM usage_events WHERE occurred_at >= ? AND occurred_at < ?
        )
      )
      INSERT INTO usage_events(id,batch_id,subscription_id,external_id,occurred_at,metric,quantity)
        SELECT printf('00000000-0000-4003-8000-%012x', n), printf('00000000-0000-4002-8000-%012x', (n-1)/10000),
               ?, 'perf-' || n, '2026-11-16T00:00:00.0000000+00:00', 'workflow_execution', 1 FROM seq
    `).run(from, to, flow);
    db.exec("ANALYZE; COMMIT;");
    const counts = db.prepare(`
      SELECT (SELECT count(*) FROM customers) AS customers, (SELECT count(*) FROM tenants) AS tenants,
             count(*) AS events, count(*) FILTER (WHERE external_id LIKE 'perf-%') AS added
      FROM usage_events WHERE occurred_at >= ? AND occurred_at < ?
    `).get(from, to);
    expect(counts).toMatchObject({ customers: 100, tenants: 200, events: 100000 });
    addedEvents = Number(counts?.added);
  } finally {
    db.close();
  }

  const origin = { Origin: app.webUrl };
  const login = await request.post(`${app.apiUrl}/api/dev/session`, { headers: origin, data: { role: "Operations" } });
  expect(login.ok(), await login.text()).toBe(true);
  const { csrfToken } = await login.json();
  const tenants = `${app.apiUrl}/api/tenants`;
  const customers = `${app.apiUrl}/api/customers`;
  const samples = { [tenants]: [], [customers]: [] };
  /** @param {string} url @param {boolean} measure */
  async function list(url, measure) {
    const start = performance.now();
    const res = await request.get(`${url}?pageSize=50`);
    const data = await res.json();
    const elapsed = performance.now() - start;
    expect(res.ok(), JSON.stringify(data)).toBe(true);
    expect(data).toHaveLength(50);
    if (measure) samples[url].push(elapsed);
  }

  for (const url of [customers, tenants]) {
    await Promise.all(Array.from({ length: 5 }, () => list(url, false)));
    await Promise.all(Array.from({ length: 5 }, async () => {
      for (let n = 0; n < 20; n++) await list(url, true);
    }));
  }
  const p95 = (/** @type {number[]} */ times) => times.sort((a, b) => a - b)[Math.ceil(times.length * 0.95) - 1];
  const pages = await Promise.all([1, 2].map(async page => {
    const response = await request.get(`${tenants}?pageSize=100&page=${page}`);
    expect(response.ok(), await response.text()).toBe(true);
    return response.json();
  }));
  const tenant = pages.flat().find((/** @type {{code:string}} */ item) => item.code === "hokusei-hq");
  expect(tenant).toBeDefined();
  const start = performance.now();
  const close = await request.post(`${tenants}/${tenant.id}/billing-periods/2026-11/close`, {
    headers: { ...origin, "X-CSRF-Token": csrfToken }, data: {},
  });
  const invoice = await close.json();
  const elapsed = performance.now() - start;
  expect(close.ok(), JSON.stringify(invoice)).toBe(true);
  const expectedSubtotal = 36750 + Math.floor(addedEvents * 1.5);
  expect(invoice.total).toBe(expectedSubtotal + Math.floor(expectedSubtotal / 10));
  const results = { customersP95ms: p95(samples[customers]), tenantsP95ms: p95(samples[tenants]), closeMs: elapsed };
  console.log({ availableParallelism: os.availableParallelism(), availableMemoryMiB: Math.round(os.totalmem() / 2 ** 20), ...results });
  expect(results.customersP95ms).toBeLessThanOrEqual(1000);
  expect(results.tenantsP95ms).toBeLessThanOrEqual(1000);
  expect(results.closeMs).toBeLessThanOrEqual(5000);
});
