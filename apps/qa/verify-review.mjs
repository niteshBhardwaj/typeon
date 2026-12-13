// Run the packaged interfaces in a temporary Chromium profile. No installed
// extension, user profile, document, account or external service is involved.
import assert from "node:assert/strict";
import { once } from "node:events";
import { chromium } from "playwright-core";
import { server } from "./serve-review.mjs";

async function checkReview(browser, origin, settings) {
  const context = await browser.newContext({ ...settings, serviceWorkers: "block" });
  const errors = [];
  try {
    await context.route("**/*", route => {
      if (new URL(route.request().url()).origin === origin) return route.continue();
      errors.push("Unexpected off-origin request");
      return route.abort();
    });
    const page = await context.newPage();
    page.on("pageerror", error => errors.push(error.message));
    page.setDefaultTimeout(12_000);
    await page.goto(origin + "/#keyboard");
    await page.getByRole("button", { name: "Run checks" }).click();
    await page.getByText("Finished", { exact: true }).waitFor({ timeout: 60_000 });
    const lines = await page.locator("#log li").allTextContents();
    console.log(settings, lines);
    assert.deepEqual(lines.filter(line => line.startsWith("FAIL")), []);
    assert.equal(lines.filter(line => line.startsWith("PASS")).length, 5);

    // Use trusted keystrokes in the same formatted editor after the native Undo test.
    const editor = page.locator("#editor");
    await editor.focus();
    await page.keyboard.press("Home");
    await page.waitForFunction(() => window.reviewFixture?.host.isConnected &&
      window.reviewFixture.querySelector("button[aria-expanded=false]"));
    await page.keyboard.press("Alt+Shift+KeyR");
    await page.waitForFunction(() => window.reviewFixture.querySelector("button[aria-expanded=true]"));
    const motion = await page.evaluate(() => {
      const card = window.reviewFixture.querySelector("section");
      return getComputedStyle(card).animationName;
    });
    assert.equal(motion, settings.reducedMotion === "reduce" || settings.forcedColors === "active" ? "none" : "appear");
    await page.keyboard.press("Alt+Shift+KeyD");
    await page.waitForFunction(() => window.reviewFixture.querySelector("[data-testid=typeon-accept-suggestion]").hidden);
    await page.keyboard.press("Alt+Shift+KeyU");
    await page.waitForFunction(() => !window.reviewFixture.querySelector("[data-testid=typeon-accept-suggestion]").hidden);
    await page.keyboard.press("Alt+Shift+Enter");
    await page.locator("#editor > strong", { hasText: "We were ready." }).waitFor();
    assert.equal(await editor.textContent(), "We were ready. Today.");
    assert.equal(await editor.evaluate(element => element === document.activeElement), true);
    await page.keyboard.press("Control+z");
    await page.locator("#editor > strong", { hasText: "We was ready." }).waitFor();
    assert.equal(await editor.textContent(), "We was ready. Today.");
    console.log("PASS Keyboard review, dismiss, restore, accept and Undo retained emphasis and focus");

    await page.setViewportSize({ width: 240, height: 400 });
    const textarea = page.locator("#lines");
    // Plain text fields offer Copy only. Do not use the computer's clipboard.
    await page.evaluate(() => Object.defineProperty(navigator, "clipboard", {
      value: { async writeText(text) { window.fixtureCopy = text; } },
    }));
    const original = await textarea.inputValue();
    await textarea.click();
    await page.keyboard.press("Control+End");
    await page.waitForFunction(() => window.reviewFixture?.host.isConnected &&
      window.reviewFixture.querySelector("button[aria-expanded=false]"));
    await page.keyboard.press("Alt+Shift+KeyR");
    await page.waitForFunction(() => window.reviewFixture.querySelector("button[aria-expanded=true]"));
    const fits = await page.evaluate(() => {
      const card = window.reviewFixture.querySelector("section");
      const box = card.getBoundingClientRect();
      return box.left >= 0 && box.top >= 0 && box.right <= innerWidth && box.bottom <= innerHeight &&
        card.scrollWidth <= card.clientWidth + 1;
    });
    assert.ok(fits, "The browser card must fit a narrow viewport");
    assert.equal(await page.evaluate(() =>
      window.reviewFixture.querySelector("[data-testid=typeon-accept-suggestion]").hidden), true);
    await page.keyboard.press("Alt+Shift+KeyC");
    await page.waitForFunction(() => window.fixtureCopy === "were");
    await page.keyboard.press("Control+Home");
    await page.waitForFunction(() => window.reviewFixture?.host.isConnected &&
      window.reviewFixture.querySelector("button[aria-expanded=false]"));
    await page.keyboard.press("Alt+Shift+KeyR");
    await page.keyboard.press("Alt+Shift+KeyC");
    await page.waitForFunction(() => window.fixtureCopy === "received");
    assert.equal(await textarea.inputValue(), original);
    assert.deepEqual(errors, []);
    console.log("PASS Motion preference, narrow card and copy-only suggestions on the focused line");
  } finally {
    await context.close();
  }
}

let browser;
try {
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const origin = "http://127.0.0.1:" + server.address().port;
  browser = await chromium.launch({
    channel: process.env.TYPEON_BROWSER || "chrome",
    chromiumSandbox: true,
    headless: true,
    args: ["--disable-background-networking", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"],
  });
  for (const settings of [
    { colorScheme: "light", reducedMotion: "no-preference" },
    { colorScheme: "dark", reducedMotion: "reduce" },
    { forcedColors: "active", reducedMotion: "no-preference" },
  ]) await checkReview(browser, origin, settings);
} finally {
  server.close();
  server.closeAllConnections();
  await browser?.close();
}
