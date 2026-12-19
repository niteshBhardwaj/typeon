// Real extension worker, isolated profiles and synthetic pages only.
import assert from "node:assert/strict";
import { copyFile, mkdtempDisposable, readFile, readdir, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright-core";

const bundle = fileURLToPath(new URL("../browser/dist/chromium/", import.meta.url));
const pattern = "http://127.0.0.1/*";
const site = "http://127.0.0.1:43174";
const otherPort = "http://127.0.0.1:43175";
const interactive = process.argv.includes("--interactive");
const declineFirst = process.argv.includes("--decline-first");
if (declineFirst && !interactive) throw new Error("--decline-first requires --interactive");
const html = '<!doctype html><meta charset="utf-8"><div contenteditable="true" id="test">Today. Do she like music?</div>';

async function withExtension(folder, test) {
  const channel = process.env.TYPEON_BROWSER || "msedge";
  // Chrome no longer loads unpacked extensions from command-line paths.
  // Use Playwright's private pipe in this disposable profile only.
  const extensionArgs = channel === "chrome"
    ? ["--enable-unsafe-extension-debugging"]
    : ["--disable-extensions-except=" + folder, "--load-extension=" + folder];
  const context = await chromium.launchPersistentContext("", {
    channel,
    ignoreDefaultArgs: ["--disable-extensions"],
    headless: !interactive,
    chromiumSandbox: true,
    args: ["--disable-background-networking", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
      ...extensionArgs],
  });
  try {
    context.setDefaultTimeout(10_000);
    await context.route(/^https?:/, route =>
      [site + "/", otherPort + "/"].includes(route.request().url())
        ? route.fulfill({ contentType: "text/html", body: html }) : route.abort());
    if (channel === "chrome") {
      const session = await context.browser().newBrowserCDPSession();
      try {
        await session.send("Extensions.loadUnpacked", { path: folder });
      } finally {
        await session.detach();
      }
    }
    const worker = context.serviceWorkers()[0] ?? await context.waitForEvent("serviceworker");
    assert.equal(await worker.evaluate(() => chrome.runtime.getManifest().name), "TypeOn Companion");
    await test(context, worker);
  } finally {
    await context.close();
  }
}

// Verify that the real package requests no access on install.
await withExtension(bundle, async (context, worker) => {
  const defaults = await worker.evaluate(async () => ({
    origins: (await chrome.permissions.getAll()).origins,
    scripts: await chrome.scripting.getRegisteredContentScripts(),
    settings: await chrome.storage.local.get(null),
  }));
  assert.deepEqual(defaults, { origins: [], scripts: [], settings: {} });
  console.log("PASS Unmodified unpacked companion starts with no granted sites, scripts or settings");
  if (!interactive) return;
  const page = context.pages()[0] ?? await context.newPage();
  await page.goto(site);
  await page.bringToFront();
  await page.locator("#test").click();
  assert.equal(await page.locator("[data-typeon-companion]").count(), 0);
  // The disposable profile is isolated from the Windows assistant.
  await worker.evaluate(() => chrome.storage.local.set({ desktopExcluded: true }));
  // Observe the toolbar message without responding or changing its permission decision.
  await worker.evaluate(({ origin, observeDecision }) => {
    if (observeDecision) {
      const request = chrome.permissions.request;
      chrome.permissions.request = async options => {
        const approved = await request.call(chrome.permissions, options);
        globalThis.qaDecision = approved;
        return approved;
      };
    }
    chrome.runtime.onMessage.addListener((message, sender) => {
      if (message?.type === "typeon-enable" && message.origin === origin &&
          sender.url === chrome.runtime.getURL("popup.html")) globalThis.qaEnableClicked = true;
    });
  }, { origin: site, observeDecision: declineFirst });
  await page.evaluate(() => {
    document.title = "TypeOn local test";
    const instructions = document.createElement("section");
    instructions.style.cssText = "max-width:560px;margin:40px 24px;font:18px/1.5 system-ui";
    instructions.innerHTML = "<h1>TypeOn local test</h1><p role='status'></p><small>Only this disposable profile is used. Keep this browser in front until it closes.</small>";
    document.body.prepend(instructions);
  });
  const status = page.getByRole("status");
  const report = async message => {
    console.log(message);
    await status.evaluate((element, text) => { element.textContent = text; }, message);
  };
  await report("Open Extensions → TypeOn Companion and click Enable this site once." +
    (declineFirst ? " Decline the first request." : ""));
  let deadline = Date.now() + 900_000;
  let awaitingDenial = declineFirst;
  let requested = false;
  let grantedAt;
  while (true) {
    const granted = await worker.evaluate(async () => ({
      requested: globalThis.qaEnableClicked === true,
      decision: globalThis.qaDecision,
      origins: (await chrome.permissions.getAll()).origins,
      sites: (await chrome.storage.local.get("allowedOrigins")).allowedOrigins,
    }));
    if (!requested && granted.requested) {
      requested = true;
      deadline = Date.now() + 900_000;
      await report(awaitingDenial ? "Decline the first request for 127.0.0.1." :
        "Enable clicked. Look for the browser’s additional permissions dialog for 127.0.0.1 near the toolbar. Do not click Enable again.");
    }
    if (awaitingDenial && granted.decision !== undefined) {
      assert.equal(granted.decision, false, "Expected the first permission request to be declined");
      assert.deepEqual(granted.origins, []);
      assert.deepEqual(granted.sites ?? [], []);
      assert.deepEqual(await worker.evaluate(() => chrome.scripting.getRegisteredContentScripts()), []);
      assert.equal(await page.locator("[data-typeon-companion]").count(), 0);
      console.log("PASS Decline left no grant, saved site, registered script or checker");
      await worker.evaluate(() => { globalThis.qaEnableClicked = false; delete globalThis.qaDecision; });
      awaitingDenial = requested = false;
      deadline = Date.now() + 900_000;
      await report("Decline verified. Reopen TypeOn Companion, click Enable this site and allow 127.0.0.1.");
      continue;
    }
    if (granted.sites?.length) {
      assert.ok(!awaitingDenial, "Missing denial before activation");
      assert.deepEqual(granted.sites, [site]);
      assert.deepEqual(granted.origins, [pattern]);
      break;
    }
    if (granted.origins.includes(pattern) && !grantedAt) {
      grantedAt = Date.now();
      await report("Browser granted loopback access. Waiting for TypeOn to save the exact site.");
    }
    if (grantedAt && Date.now() - grantedAt > 15_000)
      throw new Error("Browser granted access but the first Enable click did not save the site.");
    if (Date.now() >= deadline) throw new Error(requested
      ? "No browser grant within 15 minutes of Enable." : "No Enable message observed within 15 minutes.");
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  await page.bringToFront();
  await report("Site enabled. Checking correction and Undo…");
  await checkAccess(worker, true);
  await verifyCorrection(page);
  console.log("PASS Real site opt-in, native correction and Undo");
  await verifyReload(page, worker);
  await page.goto(otherPort);
  await page.locator("#test").click();
  await checkAccess(worker, false);
  assert.equal(await page.locator("[data-typeon-companion]").count(), 0);
  console.log("PASS Real permission isolated to the enabled port");
  // Revoke only the loopback grant in this temporary profile. Verify that
  // the worker retires the saved opt-in even if no editor is focused.
  assert.equal(await worker.evaluate(origin => chrome.permissions.remove({ origins: [origin] }), pattern), true);
  const revokedBy = Date.now() + 10_000;
  while ((await worker.evaluate(() => chrome.storage.local.get("allowedOrigins"))).allowedOrigins?.length) {
    if (Date.now() > revokedBy) throw new Error("Revoked host still has a saved site");
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  assert.deepEqual(await worker.evaluate(async () => (await chrome.permissions.getAll()).origins), []);
  console.log("PASS Revoking loopback access removed the saved site");
});

if (!interactive) await verifyStaticGrant();

async function verifyStaticGrant() {
  // A headless run cannot answer the interactive browser permission prompt.
  // Give only the disposable copy a static loopback grant. Use the same built
  // scripts, popup and Wasm, and never modify the packaged manifest.
  await using fixture = await mkdtempDisposable(join(tmpdir(), "typeon-companion-"));
  const manifest = JSON.parse(await readFile(join(bundle, "manifest.json"), "utf8"));
  delete manifest.optional_host_permissions;
  manifest.host_permissions = [pattern];
  for (const entry of await readdir(bundle, { withFileTypes: true })) {
    if (entry.isFile() && entry.name !== "manifest.json")
      await copyFile(join(bundle, entry.name), join(fixture.path, entry.name));
  }
  await writeFile(join(fixture.path, "manifest.json"), JSON.stringify(manifest));

  await withExtension(fixture.path, async (context, worker) => {
    const page = context.pages()[0] ?? await context.newPage();
    await page.goto(site);
    const popup = await context.newPage();
    await page.bringToFront();
    await popup.goto(new URL("popup.html", worker.url()).href);
    assert.equal(await popup.locator("#origin").textContent(), site);
    // The toolbar starts with a tiny viewport before measuring the document.
    await popup.setViewportSize({ width: 88, height: 600 });
    const width = await popup.locator("main").evaluate(main => main.offsetWidth);
    assert.ok(width >= 300 && width <= 400, "Popup collapsed during toolbar sizing");
    await popup.setViewportSize({ width, height: 600 });
    assert.ok(await popup.evaluate(() => document.documentElement.scrollWidth <= innerWidth &&
      document.documentElement.scrollHeight <= innerHeight &&
      [...document.querySelectorAll("button, label")].every(el => el.scrollWidth <= el.clientWidth + 1)),
    "Site preferences must fit the toolbar without clipping");
    assert.ok(await popup.locator("#enable").isDisabled());
    await popup.locator("#desktop").check();
    await popup.getByText(/Browser access granted/).waitFor();
    assert.equal((await worker.evaluate(() => chrome.storage.local.get("allowedOrigins"))).allowedOrigins, undefined);
    await popup.locator("#enable").click();
    await popup.getByText("Checking is enabled on this site.", { exact: true }).waitFor();

    // Query the actual worker from the injected script's world. A missing
    // script or a failed message must not look like a successful denial.
    await checkAccess(worker, true);
    await verifyCorrection(page);
    console.log("PASS Extension popup, site opt-in, worker, Wasm, native correction and Undo");
    await verifyReload(page, worker);
    // Simulate a lost dynamic registration while retaining the site's decision.
    await worker.evaluate(() => chrome.scripting.unregisterContentScripts());
    await page.reload();
    await popup.reload();
    await popup.getByText(/checker is unavailable in this tab/).waitFor();
    assert.equal(await page.locator("[data-typeon-companion]").count(), 0);
    await popup.getByRole("button", { name: "Reconnect checker" }).click();
    await popup.getByText("Checking is enabled on this site.", { exact: true }).waitFor();
    await verifyCorrection(page);
    await verifyReload(page, worker);
    console.log("PASS Reconnect restored checking, correction and Undo after lost registration");
    await verifyRepeatedWord(page);
    const field = page.locator("#test");
    const badge = page.locator("[data-typeon-companion]");
    await page.goto(otherPort);
    await field.click();
    await checkAccess(worker, false);
    assert.equal(await badge.count(), 0);
    await page.goto(site);
    await field.click();
    await badge.waitFor();
    await popup.locator("#exclude").click();
    await popup.getByText("This site is excluded.", { exact: true }).waitFor();
    await badge.waitFor({ state: "detached" });
    await checkAccess(worker, false);
    const saved = await worker.evaluate(() => chrome.storage.local.get(null));
    assert.deepEqual(saved.allowedOrigins, []);
    assert.deepEqual(saved.excludedOrigins, [site]);
    console.log("PASS Checking stays off on a different port and stops on exclusion");

    // In the disposable worker, hold the real permission result until the
    // popup has gone away. Do not synthesize a grant or alter the package.
    await worker.evaluate(() => {
      const request = chrome.permissions.request;
      const gate = new Promise(resolve => { globalThis.releaseDecision = resolve; });
      chrome.permissions.request = async options => {
        const approved = await request.call(chrome.permissions, options);
        globalThis.decisionPending = true;
        await gate;
        return approved;
      };
    });
    await popup.locator("#enable").click();
    const deadline = Date.now() + 5_000;
    while (!await worker.evaluate(() => globalThis.decisionPending)) {
      if (Date.now() >= deadline) throw new Error("Activation did not reach the worker");
      await new Promise(resolve => setTimeout(resolve, 50));
    }
    await popup.close();
    assert.deepEqual((await worker.evaluate(() => chrome.storage.local.get("allowedOrigins"))).allowedOrigins, []);
    await worker.evaluate(() => globalThis.releaseDecision());
    await field.click();
    await badge.waitFor();
    await checkAccess(worker, true);
    await verifyReload(page, worker);
    console.log("PASS Site activation completed after the popup closed");
  });
}

async function verifyReload(page, worker) {
  await page.reload();
  await page.locator("#test").click();
  await page.locator("[data-typeon-companion]").waitFor();
  await checkAccess(worker, true);
  assert.deepEqual((await worker.evaluate(() => chrome.storage.local.get("allowedOrigins"))).allowedOrigins, [site]);
  console.log("PASS Saved site and injected checker survived page reload");
}

async function checkAccess(worker, expected) {
  const decision = await worker.evaluate(async () => {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    const [reply] = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: async () => {
        if (!globalThis.typeOnCompanionRunning) return "script missing";
        const settings = await globalThis.TypeOnBrowserPolicy.readSettings(chrome);
        return chrome.runtime.sendMessage({ type: "typeon-access", policyKey: settings.managed.key });
      },
    });
    return reply.result;
  });
  assert.equal(decision, expected);
}

async function verifyRepeatedWord(page) {
  const original = "\u{1f600} Use teh box. Use teh box.";
  const start = original.lastIndexOf("teh");
  const corrected = original.slice(0, start) + "the" + original.slice(start + 3);
  await page.route(site + "/", route => route.fulfill({
    contentType: "text/html",
    body: '<!doctype html><meta charset="utf-8"><div id="test" contenteditable="true">' +
      '\u{1f600} <em>Use teh box.</em> <strong>Use teh box.</strong></div><textarea>Keep teh note.</textarea>',
  }), { times: 1 });
  await page.reload();
  const editor = page.locator("#test");
  await editor.focus();
  await page.keyboard.press("Control+Home");
  await page.locator("[data-typeon-companion]").waitFor();
  await page.keyboard.press("Alt+Shift+KeyR");
  await page.keyboard.press("Alt+Shift+ArrowRight");
  await page.keyboard.press("Alt+Shift+Enter");
  await page.waitForFunction(text => document.querySelector("#test").textContent === text, corrected);
  const assertFields = async (text, word) => {
    assert.equal(await editor.textContent(), text);
    assert.equal(await editor.locator("em").textContent(), "Use teh box.");
    assert.equal(await editor.locator("strong").textContent(), "Use " + word + " box.");
    assert.equal(await page.locator("textarea").inputValue(), "Keep teh note.");
    assert.ok(await editor.evaluate(el => el === document.activeElement));
  };
  await assertFields(corrected, "the");
  assert.equal(await editor.evaluate(el => {
    const selection = document.getSelection();
    if (!selection.isCollapsed || !el.contains(selection.focusNode)) return -1;
    const prefix = document.createRange();
    prefix.selectNodeContents(el);
    prefix.setEnd(selection.focusNode, selection.focusOffset);
    return prefix.toString().length;
  }), start + 3);
  await page.keyboard.press("Control+z");
  await assertFields(original, "teh");
  console.log("PASS Second typo after emoji, emphasis, caret, adjacent field and one Undo");
}

async function verifyCorrection(page) {
  const field = page.locator("#test");
  const badge = page.locator("[data-typeon-companion]");
  await field.click();
  await badge.waitFor();
  await page.keyboard.press("Alt+Shift+KeyR");
  await page.keyboard.press("Alt+Shift+Enter");
  await page.getByText("Today. Does she like music?", { exact: true }).waitFor();
  await page.keyboard.press("Control+z");
  await page.getByText("Today. Do she like music?", { exact: true }).waitFor();
  await badge.waitFor();
}
