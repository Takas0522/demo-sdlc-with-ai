// @ts-check
const os = require("node:os");
const { Client } = require("pg");
const { test, expect } = require("./app.fixture");

test.skip(() => process.env.SAAS_PERFORMANCE !== "1", "Run explicitly on the documented measurement environment");

test("development performance targets with 100,000 monthly events", async ({ app, request }) => {
  const db = new Client({ connectionString: app.databaseUri });
  await db.connect();
  let addedEvents;
  try {
    await db.query(`
      INSERT INTO customers(id,code,name)
        SELECT md5('perf-customer-' || n)::uuid, 'PERF-C-' || n, '検証用顧客 ' || n
        FROM generate_series(1,100 - (SELECT count(*)::int FROM customers)) n;
      INSERT INTO tenants(id,customer_id,code,name,state)
        SELECT md5('perf-tenant-' || n)::uuid, md5('perf-customer-1')::uuid,
               'PERF-T-' || n, '検証用テナント ' || n, 'Provisioned'
        FROM generate_series(1,200 - (SELECT count(*)::int FROM tenants)) n;
      INSERT INTO tenant_state_history(tenant_id,state,started_at)
        SELECT id,state,now() FROM tenants WHERE code LIKE 'PERF-T-%';
      INSERT INTO usage_generation_batches(id,subscription_id,idempotency_key,request_hash,conditions,result)
        SELECT id,md5('demo-contract-FLOW')::uuid,id,'benchmark','{}','{}'
        FROM (SELECT md5('perf-batch-' || n)::uuid AS id FROM generate_series(0,8) n) batches;
      INSERT INTO usage_events(id,batch_id,subscription_id,external_id,occurred_at,metric,quantity)
        SELECT md5('perf-event-' || n)::uuid,md5('perf-batch-' || ((n-1)/10000))::uuid,
               md5('demo-contract-FLOW')::uuid,'perf-' || n,'2026-11-16T00:00:00Z'::timestamptz,
               'workflow_execution',1 FROM generate_series(1,100000 - (
                 SELECT count(*)::int FROM usage_events
                 WHERE occurred_at >= '2026-11-01T00:00:00+09' AND occurred_at < '2026-12-01T00:00:00+09'
               )) n;
      ANALYZE;
    `);
    const { rows: [counts] } = await db.query(`
      SELECT (SELECT count(*)::int FROM customers) AS customers,
             (SELECT count(*)::int FROM tenants) AS tenants,
             count(*)::int AS events,
             count(*) FILTER (WHERE external_id LIKE 'perf-%')::int AS added
      FROM usage_events WHERE occurred_at >= '2026-11-01T00:00:00+09' AND occurred_at < '2026-12-01T00:00:00+09'
    `);
    expect(counts).toMatchObject({ customers: 100, tenants: 200, events: 100000 });
    addedEvents = counts.added;
  } finally {
    await db.end();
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
