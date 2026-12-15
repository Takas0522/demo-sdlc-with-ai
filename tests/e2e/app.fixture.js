// @ts-check
const { spawn } = require("node:child_process");
const { access } = require("node:fs/promises");
const { createServer } = require("node:net");
const { resolve } = require("node:path");
const { setTimeout: delay } = require("node:timers/promises");
const { stripVTControlCharacters } = require("node:util");
const { test: base, expect } = require("@playwright/test");
const { PostgreSqlContainer } = require("@testcontainers/postgresql");

const root = resolve(__dirname, "../..");
const apiDll = resolve(root, "src/api/bin/Debug/net10.0/Saas.Api.dll");
const webDirectory = resolve(root, "src/web");
const host = "127.0.0.1";
const dynamicApiUrl = `http://${host}:0`;
const npm = process.platform === "win32" ? "npm.cmd" : "npm";

/** @param {string} name @param {string} command @param {string[]} args @param {import("node:child_process").SpawnOptions} options */
function startProcess(name, command, args, options) {
  const grouped = process.platform !== "win32";
  const child = spawn(command, args, { ...options, detached: grouped, stdio: ["ignore", "pipe", "pipe"] });
  let log = "";
  /** @type {string | undefined} */
  let failure;
  const append = (/** @type {string} */ text) => { log = (log + text).slice(-16_000); };
  for (const stream of [child.stdout, child.stderr]) {
    stream?.setEncoding("utf8").on("data", append);
  }
  const closed = new Promise((resolve) => {
    child.once("error", (error) => { failure = error.message; });
    child.once("exit", (code, signal) => { failure = signal ?? `exit code ${code}`; });
    child.once("close", resolve);
  });
  const diagnostic = () => log.trim() || "(no process output)";

  function signal(/** @type {NodeJS.Signals} */ value) {
    try {
      if (grouped && child.pid) process.kill(-child.pid, value);
      else if (!failure && child.pid) child.kill(value);
    } catch (error) {
      if (/** @type {NodeJS.ErrnoException} */ (error).code !== "ESRCH") throw error;
    }
  }

  const killOnExit = () => signal("SIGKILL");
  process.once("exit", killOnExit);

  return {
    async complete() {
      if (await Promise.race([closed, delay(30_000, "timeout", { ref: false })]) !== 0) {
        throw new Error(`${name} failed (${failure ?? "timed out"}):\n${diagnostic()}`);
      }
    },
    /** @template T @param {() => Promise<T | undefined> | T | undefined} probe */
    async waitFor(probe) {
      const deadline = Date.now() + 30_000;
      while (Date.now() < deadline) {
        if (failure) throw new Error(`${name} stopped (${failure}):\n${diagnostic()}`);
        const ready = await probe();
        if (ready !== undefined) return ready;
        await delay(100);
      }
      throw new Error(`${name} did not become ready:\n${diagnostic()}`);
    },
    output: () => stripVTControlCharacters(log),
    async stop() {
      signal("SIGTERM");
      await Promise.race([closed, delay(3_000, undefined, { ref: false })]);
      // npm starts Vite in a child; clean up the whole process group even if npm already exited.
      signal("SIGKILL");
      if (await Promise.race([closed, delay(3_000, "timeout", { ref: false })]) === "timeout") {
        throw new Error(`Could not stop ${name}:\n${diagnostic()}`);
      }
      process.removeListener("exit", killOnExit);
    },
  };
}

async function reserveWebPort() {
  const socket = createServer();
  await new Promise((resolve, reject) => {
    socket.once("error", reject);
    socket.listen({ host, port: 0 }, () => resolve(undefined));
  });
  const address = socket.address();
  if (!address || typeof address === "string") throw new Error("Could not reserve a loopback port for Vite");
  return {
    port: address.port,
    async release() {
      if (socket.listening) await new Promise((resolve, reject) => {
        socket.close((error) => error ? reject(error) : resolve(undefined));
      });
    },
  };
}

/** @param {string} url */
async function readyStatus(url) {
  try {
    const response = await fetch(url, { signal: AbortSignal.timeout(1_000) });
    if (response.ok) return await response.json();
  } catch {
    // The service can refuse connections while its process is starting.
  }
}

/** @param {string} value */
const quote = (value) => `"${value.replaceAll('"', '""')}"`;

/** @typedef {{apiUrl: string, webUrl: string, databaseUri: string, seed: () => Promise<void>}} App */
/** @type {import("@playwright/test").TestType<{app: App} & import("@playwright/test").PlaywrightTestArgs & import("@playwright/test").PlaywrightTestOptions, import("@playwright/test").PlaywrightWorkerArgs & import("@playwright/test").PlaywrightWorkerOptions>} */
const test = base.extend({
  app: [async ({}, use) => {
    await access(apiDll).catch((cause) => {
      throw new Error("Build the API before Playwright: dotnet build src/api", { cause });
    });
    await access(resolve(webDirectory, "node_modules/vite/bin/vite.js")).catch((cause) => {
      throw new Error("Install the Web dependencies before Playwright: npm ci --prefix src/web", { cause });
    });

    /** @type {(() => Promise<unknown>)[]} */
    const cleanup = [];
    try {
      const database = await new PostgreSqlContainer("postgres:16").withDatabase("saas_e2e").start();
      cleanup.push(() => database.stop());
      const web = await reserveWebPort();
      cleanup.push(web.release);
      const webUrl = `http://${host}:${web.port}`;
      const env = {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: "Development",
        DOTNET_ENVIRONMENT: "Development",
        Demo__Origin: webUrl,
        ConnectionStrings__Saas: [
          `Host=${quote(database.getHost())}`,
          `Port=${database.getPort()}`,
          `Database=${quote(database.getDatabase())}`,
          `Username=${quote(database.getUsername())}`,
          `Password=${quote(database.getPassword())}`,
        ].join(";"),
        "Logging__LogLevel__Microsoft.Hosting.Lifetime": "Information",
      };
      const apiOptions = { cwd: resolve(root, "src/api"), env };

      const databaseCommand = async (/** @type {string} */ command) => {
        const operation = startProcess(`API ${command}`, "dotnet", [apiDll, command], apiOptions);
        try {
          await operation.complete();
        } finally {
          await operation.stop();
        }
      };
      await databaseCommand("migrate");
      await databaseCommand("seed");

      const api = startProcess("API", "dotnet", [apiDll, "--urls", dynamicApiUrl], apiOptions);
      cleanup.push(api.stop);
      const apiUrl = await api.waitFor(() => api.output().match(/Now listening on:\s+(http:\/\/127\.0\.0\.1:\d+)/)?.[1]);
      await api.waitFor(async () => (await readyStatus(`${apiUrl}/health/ready`))?.status === "ready" ? true : undefined);

      await web.release();
      const vite = startProcess("Vite", npm, [
        "exec", "--no", "--", "vite", "--host", host, "--port", String(web.port), "--strictPort",
      ], { cwd: webDirectory, env: { ...process.env, API_PROXY_TARGET: apiUrl } });
      cleanup.push(vite.stop);
      await vite.waitFor(async () => {
        if (!vite.output().includes(`${webUrl}/`)) return;
        const session = await readyStatus(`${webUrl}/api/session`);
        return session?.role === null && session.csrfToken === null ? true : undefined;
      });

      await use({ apiUrl, webUrl, databaseUri: database.getConnectionUri(), seed: () => databaseCommand("seed") });
    } finally {
      const errors = [];
      for (const dispose of cleanup.reverse()) {
        try { await dispose(); } catch (error) { errors.push(error); }
      }
      if (errors.length) throw new AggregateError(errors, "Could not tear down the isolated app");
    }
  }, { timeout: 180_000 }],
});

module.exports = { test, expect, startProcess, apiDll };
