const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");

const web = path.resolve(__dirname, "../../web");
const versionSource = readFileSync(path.join(web, "layout/version.js"), "utf8");
const bridgeSource = readFileSync(path.join(web, "desktop/desktop-bridge.js"), "utf8");
const manifest = JSON.parse(readFileSync(path.join(web, "version.json"), "utf8"));

function setup({ desktop, metadata = manifest, missing = false } = {}) {
  let listener, requestedUrl;
  const requests = [];
  const window = desktop ? { chrome: { webview: {
    addEventListener: (_, callback) => { listener = callback; },
    postMessage(request) {
      requests.push(request.method);
      const result = request.method === "app.getInfo" ? desktop : { pong: true };
      queueMicrotask(() => listener({ data: { id: request.id, type: "response", success: true, result } }));
    }
  } } } : {};
  const context = vm.createContext({ URL, window, document: { baseURI: "https://streambridge.example/web/index.html" },
    fetch: async url => { requestedUrl = url.href; return { ok: !missing, json: async () => metadata }; },
    setTimeout, clearTimeout, crypto: require("node:crypto").webcrypto });
  vm.runInContext(versionSource, context);
  const version = vm.runInContext("streamBridgeVersion", context);
  vm.runInContext(bridgeSource, context);
  return { version, bridge: window.StreamBridge, requests, manifestUrl: () => requestedUrl };
}

test("SemVer compares beta, stable, numeric identifiers and build metadata", () => {
  const { version } = setup();
  assert.equal(version.compare("0.1.0-beta.2", "0.1.0-beta.10"), -1);
  assert.equal(version.compare("0.1.0-alpha.1", "0.1.0-beta.1"), -1);
  assert.equal(version.compare("0.1.0-beta.1", "0.1.0"), -1);
  assert.equal(version.compare("0.1.0", "0.1.0-beta.1"), 1);
  assert.equal(version.compare("1.0.0+build.1", "1.0.0+build.2"), 0);
  assert.equal(version.compare("1.0.0-1", "1.0.0-alpha"), -1);
  assert.equal(version.compare("1.0.0-beta", "1.0.0-beta.1"), -1);
  for (const invalid of ["0.1", "00.1.0", "0.1.0-beta.01", "0.1.0-beta..1", "0.1.0\n", "v0.1.0"])
    assert.throws(() => version.compare(invalid, "0.1.0"), /SemVer/);
});

test("compatible Web loads its local manifest and can invoke Desktop methods", async () => {
  const { bridge, requests, manifestUrl } = setup({ desktop: {
    version: manifest.minimumDesktopVersion, protocolVersion: manifest.protocolVersion, capabilities: ["app.ping"]
  } });
  await bridge.ready();
  assert.equal(bridge.status, "connected");
  assert.equal(manifestUrl(), "https://streambridge.example/web/version.json");
  assert.equal((await bridge.invoke("app.ping")).pong, true);
  assert.deepEqual(requests, ["app.getInfo", "app.ping"]);
});

test("incompatible or invalid versions never reach a privileged method", async () => {
  const base = { version: manifest.minimumDesktopVersion, protocolVersion: manifest.protocolVersion, capabilities: ["app.ping"] };
  for (const [settings, code, state] of [
    [{ desktop: { ...base, version: "0.1.0-beta.0" } }, "INCOMPATIBLE_DESKTOP", "incompatible"],
    [{ desktop: { ...base, protocolVersion: base.protocolVersion + 1 } }, "INCOMPATIBLE_PROTOCOL", "incompatible"],
    [{ desktop: { ...base, version: "0.01.0" } }, "INVALID_DESKTOP_VERSION", "unavailable"],
    [{ desktop: base, metadata: { ...manifest, protocolVersion: 0 } }, "INVALID_WEB_VERSION", "unavailable"],
    [{ desktop: base, metadata: { ...manifest, version: "beta" } }, "INVALID_WEB_VERSION", "unavailable"],
    [{ desktop: base, missing: true }, "INVALID_WEB_VERSION", "unavailable"]
  ]) {
    const { bridge, requests } = setup(settings);
    await assert.rejects(bridge.invoke("app.ping"), { code });
    assert.equal(bridge.status, state);
    assert.equal(bridge.hasCapability("app.ping"), false);
    assert.deepEqual(requests, ["app.getInfo"]);
  }
});

test("standalone Web stays independent of Desktop availability", async () => {
  const { bridge, version } = setup({ missing: true });
  await assert.rejects(version.load());
  assert.equal(await bridge.ready(), null);
  assert.equal(bridge.status, "web");
});
