import assert from "node:assert/strict";
import test from "node:test";
import "./policy.js";
import { connectPopup } from "./popup.mjs";
import { removeRevokedOrigins } from "./sites.mjs";

const origin = "https://editor.example:4040";
const other = "https://editor.example:5050";

async function openPopup(options = {}) {
  const tab = { id: 7, url: origin + "/draft" };
  const settings = { desktopExcluded: true, allowedOrigins: [other], excludedOrigins: [], ...options.local };
  const managed = { ...options.managed };
  const controls = Object.fromEntries(["desktop", "enable", "exclude", "retry", "status", "origin"].map(name =>
    [name, { addEventListener(type, handler) { this[type] = handler; } }]));
  let changed;
  const calls = [];
  const api = {
    tabs: { query: async () => [{ ...tab }], sendMessage: async () => new URL(tab.url).origin },
    permissions: {
      getAll: async () => ({ origins: options.grants ?? [] }),
      onRemoved: { addListener(handler) { this.fire = handler; } },
      contains: async () => true,
      request: async ({ origins }) => { calls.push(["request", ...origins]); return true; },
    },
    scripting: {
      getRegisteredContentScripts: async () => [],
      registerContentScripts: async scripts => { calls.push(["register", scripts[0].matches[0]]); },
      insertCSS: async () => { calls.push(["styles"]); },
      executeScript: async () => { calls.push(["scripts"]); },
    },
    storage: {
      local: {
        get: async () => {
          if (options.failRead) throw new Error("unavailable");
          return structuredClone(settings);
        },
        set: async patch => {
          if (options.failWrite) throw new Error("storage full");
          Object.assign(settings, patch);
          changed(patch, "local");
        },
      },
      managed: { get: async () => structuredClone(managed) },
      onChanged: { addListener(handler) { changed = handler; } },
    },
  };
  if (options.firefox) api.runtime = { getManifest: () => ({ browser_specific_settings: { gecko: {} } }) };
  await connectPopup(api, { querySelector: selector => controls[selector.slice(1)] }, options.timeoutMs);
  return { ...controls, api, calls, settings, managed, changed, tab };
}

test("the popup requests access directly on click and enables only the selected origin", async () => {
  const p = await openPopup({ local: { excludedOrigins: [origin] } });
  const pending = p.enable.click();
  assert.deepEqual(p.calls, [["request", "https://editor.example/*"]]);
  assert.ok(p.desktop.disabled && p.enable.disabled && p.exclude.disabled);
  p.enable.click();
  await pending;
  assert.equal(p.calls.length, 4);
  assert.deepEqual(p.settings.allowedOrigins, [other, origin]);
  assert.deepEqual(p.settings.excludedOrigins, []);
  assert.match(p.status.textContent, /enabled/);
  await p.exclude.click();
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.deepEqual(p.settings.excludedOrigins, [origin]);
});

test("a host grant without a saved site explains how to finish without automatically enabling a port", async () => {
  const p = await openPopup({ grants: ["https://editor.example/*"] });
  assert.match(p.status.textContent, /Browser access granted.*Enable this site/);
  assert.equal(p.enable.disabled, false);
  assert.deepEqual(p.calls, []);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  await p.enable.click();
  assert.deepEqual(p.settings.allowedOrigins, [other, origin]);
  assert.match(p.status.textContent, /enabled/);
});

test("a saved site requires a live top-frame checker and can reconnect explicitly", async () => {
  const p = await openPopup({ firefox: true, local: { allowedOrigins: [origin] }, grants: ["https://editor.example/*"] });
  for (const reply of [async () => { throw Error("No receiver"); }, async () => other]) {
    p.api.tabs.sendMessage = async (...args) => {
      assert.deepEqual(args, [7, { type: "typeon-ready" }, { frameId: 0 }]);
      return reply();
    };
    await p.changed({ allowedOrigins: {} }, "local");
    assert.equal(p.enable.textContent, "Reconnect checker");
    assert.match(p.status.textContent, /unavailable in this tab/);
    assert.equal(p.enable.disabled, false);
    assert.deepEqual(p.calls, []);
  }
  p.api.tabs.sendMessage = async () => origin;
  await p.enable.click();
  assert.deepEqual(p.calls.map(([name]) => name), ["register", "styles", "scripts"]);
  assert.equal(p.status.textContent, "Checking is enabled on this site.");
  assert.equal(p.enable.disabled, true);
  assert.deepEqual(p.settings.allowedOrigins, [origin]);
});

test("a stalled tab cannot block exclusion, and excluded sites receive no readiness probe", async () => {
  const p = await openPopup({ timeoutMs: 30, local: { allowedOrigins: [origin] } });
  let probes = 0;
  p.api.tabs.sendMessage = () => { probes++; return new Promise(() => {}); };
  await p.changed({ allowedOrigins: {} }, "local");
  assert.equal(p.enable.textContent, "Reconnect checker");
  assert.equal(p.exclude.disabled, false);
  await p.exclude.click();
  assert.equal(p.status.textContent, "This site is excluded.");
  assert.equal(probes, 1);
});

test("Firefox can finish opt-in after the permission prompt closed the first popup", async () => {
  const p = await openPopup({ firefox: true, grants: ["https://editor.example/*"] });
  assert.match(p.enable.textContent, /Finish enabling/);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  await p.enable.click();
  assert.ok(!p.calls.some(([name]) => name === "request"));
  assert.deepEqual(p.settings.allowedOrigins, [other, origin]);
  assert.match(p.status.textContent, /Checking is enabled/);
  await p.exclude.click();
  assert.equal(p.status.textContent, "This site is excluded.");
  assert.equal(p.enable.textContent, "Enable this site");
  const revoked = await openPopup({ firefox: true, grants: ["https://editor.example/*"] });
  revoked.api.permissions.contains = async () => false;
  await revoked.enable.click();
  assert.deepEqual(revoked.calls, []);
  assert.deepEqual(revoked.settings.allowedOrigins, [other]);
});

test("the Chromium popup forwards the current click once and handles worker decisions", async () => {
  const p = await openPopup();
  const requests = [];
  let outcome = "declined";
  p.api.runtime = {
    getManifest: () => ({ background: { service_worker: "background.mjs" } }),
    sendMessage: async message => { requests.push(message); return outcome; },
  };
  const pending = p.enable.click();
  assert.deepEqual(requests, [{ type: "typeon-enable", origin, tabId: 7, excluded: false }]);
  await pending;
  assert.match(p.status.textContent, /declined/);
  outcome = "changed";
  await p.enable.click();
  assert.match(p.status.textContent, /changed/);
  outcome = "failed";
  await p.enable.click();
  assert.match(p.status.textContent, /Couldn't enable/);
  assert.equal(p.enable.disabled, false);
  assert.deepEqual(p.calls, []);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
});

test("a declined permission leaves existing decisions intact and the button usable", async () => {
  const p = await openPopup();
  p.api.permissions.request = async () => false;
  await p.enable.click();
  assert.deepEqual(p.calls, []);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.match(p.status.textContent, /declined/);
  assert.equal(p.enable.disabled, false);
});

test("managed policy and desktop exclusion block the permission prompt", async () => {
  for (const options of [{ managed: { excludedDomains: ["editor.example"] } }, { local: { desktopExcluded: false } }]) {
    const p = await openPopup(options);
    assert.ok(p.enable.disabled);
    await p.enable.click();
    assert.deepEqual(p.calls, []);
  }
});

test("navigation during the permission prompt cancels activation before injection", async () => {
  const p = await openPopup();
  p.api.permissions.request = async () => { p.tab.url = other; return true; };
  await p.enable.click();
  assert.deepEqual(p.calls, []);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.match(p.status.textContent, /changed/);
});

test("an exclusion applied while scripts load wins over the pending activation", async () => {
  const p = await openPopup();
  p.api.scripting.executeScript = async () => p.api.storage.local.set({ excludedOrigins: [origin] });
  await p.enable.click();
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.deepEqual(p.settings.excludedOrigins, [origin]);
  assert.ok(p.exclude.disabled);
});

test("a policy change or permission loss stops an activation even before its event arrives", async () => {
  for (const change of ["managed", "permission", "desktop", "exclusion"]) {
    const p = await openPopup();
    p.api.scripting.executeScript = async () => {
      if (change === "managed") p.managed.block = true;
      if (change === "permission") p.api.permissions.contains = async () => false;
      if (change === "desktop") p.settings.desktopExcluded = false;
      if (change === "exclusion") p.settings.excludedOrigins.push(origin);
    };
    await p.enable.click();
    assert.deepEqual(p.settings.allowedOrigins, [other], change);
  }
});

test("settings read failures are retryable and failed writes show the actual state", async () => {
  const options = { failRead: true, failWrite: true, local: { allowedOrigins: [origin] } };
  const p = await openPopup(options);
  assert.ok(p.enable.disabled && p.desktop.disabled && !p.retry.hidden);
  options.failRead = false;
  await p.retry.click();
  assert.equal(p.retry.hidden, true);
  await p.exclude.click();
  assert.match(p.status.textContent, /may still be on/);
  assert.equal(p.exclude.disabled, false);
  p.desktop.checked = false;
  await p.desktop.change();
  assert.equal(p.desktop.checked, true);
  assert.match(p.status.textContent, /Couldn't save/);
});

test("revocation cleanup does not re-add a removed origin or lose a new one", async () => {
  const removed = "https://unavailable.example";
  const added = "https://new.example";
  const p = await openPopup({ local: { allowedOrigins: [origin, removed] } });
  p.api.permissions.contains = async ({ origins }) => {
    p.settings.allowedOrigins = [removed, added];
    return origins[0] !== removed + "/*";
  };
  await removeRevokedOrigins(p.api);
  assert.deepEqual(p.settings.allowedOrigins, [added]);
});

test("an exclusion during the host prompt wins even if storage notifications arrive late", async () => {
  const p = await openPopup();
  p.api.permissions.request = async () => { p.settings.excludedOrigins.push(origin); return true; };
  await p.enable.click();
  assert.deepEqual(p.calls, []);
  assert.deepEqual(p.settings.excludedOrigins, [origin]);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.ok(p.exclude.disabled);
  assert.match(p.status.textContent, /changed/);
});

test("an open popup follows desktop, policy and host permission changes", async () => {
  const p = await openPopup({ local: { allowedOrigins: [origin] } });
  assert.match(p.status.textContent, /enabled/);
  p.api.permissions.contains = async () => false;
  await p.api.permissions.onRemoved.fire({ origins: ["https://editor.example/*"] });
  assert.equal(p.enable.disabled, false);
  p.managed.block = true;
  await p.changed({ block: {} }, "managed");
  assert.ok(p.enable.disabled);
  assert.match(p.status.textContent, /organization policy/);
  p.managed.block = false;
  p.settings.desktopExcluded = false;
  await p.changed({ desktopExcluded: {} }, "local");
  assert.ok(p.enable.disabled);
  assert.equal(p.desktop.checked, false);
  assert.match(p.status.textContent, /Windows first/);
});

test("a failed enable does not display success and can be retried", async () => {
  const options = { failWrite: true };
  const p = await openPopup(options);
  await p.enable.click();
  assert.match(p.status.textContent, /Couldn't enable/);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.equal(p.enable.disabled, false);
  options.failWrite = false;
  await p.enable.click();
  assert.match(p.status.textContent, /enabled/);
  assert.deepEqual(p.settings.allowedOrigins, [other, origin]);
});

test("a stalled popup read can be retried and a late reply cannot replace the selected site", { timeout: 2000 }, async () => {
  for (const [owner, method] of [["tabs", "query"], ["permissions", "contains"]]) {
    const p = await openPopup({ timeoutMs: 20, local: { allowedOrigins: [origin] } });
    const original = p.api[owner][method];
    let finish;
    p.api[owner][method] = () => new Promise(resolve => { finish = resolve; });
    await p.changed({ allowedOrigins: {} }, "local");
    assert.ok(!p.retry.hidden && p.enable.disabled && p.exclude.disabled);
    p.api[owner][method] = original;
    p.tab.url = other;
    await p.retry.click();
    finish(owner === "tabs" ? [{ id: 7, url: origin }] : true);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(p.origin.textContent, other);
    assert.ok(p.retry.hidden && !p.enable.disabled);
    await p.enable.click();
    assert.deepEqual(p.settings.allowedOrigins, [origin, other]);
  }
});

test("abandoned site activation cannot resume after a stalled extension call", { timeout: 2000 }, async () => {
  const p = await openPopup({ timeoutMs: 20 });
  let finish;
  p.api.scripting.getRegisteredContentScripts = () => new Promise(resolve => { finish = resolve; });
  await p.enable.click();
  assert.ok(!p.enable.disabled);
  assert.match(p.status.textContent, /Couldn't enable/);
  finish([]);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(p.calls, [["request", "https://editor.example/*"]]);
  assert.deepEqual(p.settings.allowedOrigins, [other]);
});

test("a timed-out exclusion read cannot overwrite newer site decisions", { timeout: 2000 }, async () => {
  const p = await openPopup({ timeoutMs: 20, local: { allowedOrigins: [origin] } });
  const get = p.api.storage.local.get;
  const snapshot = await get();
  let finish;
  p.api.storage.local.get = () => new Promise(resolve => { finish = resolve; });
  const pending = p.exclude.click();
  p.api.storage.local.get = get;
  await pending;
  assert.match(p.status.textContent, /may still be on/);
  assert.equal(p.exclude.disabled, false);
  p.settings.allowedOrigins.push(other);
  finish(snapshot);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(p.settings.allowedOrigins, [origin, other]);
  await p.exclude.click();
  assert.deepEqual(p.settings.allowedOrigins, [other]);
  assert.deepEqual(p.settings.excludedOrigins, [origin]);
});
