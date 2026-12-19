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

    await editor.fill("We was ready. Use teh box in order to go.");
    const marks = ["typeon-grammar", "typeon-spelling", "typeon-clarity"];
    await page.waitForFunction(names => names.every(name => CSS.highlights.has(name)), marks);
    const painted = await editor.evaluate((element, names) => names.map(name => {
      const style = getComputedStyle(element, "::highlight(" + name + ")");
      return { text: [...CSS.highlights.get(name)].map(range => range.toString()),
        color: style.textDecorationColor, decoration: style.textDecorationStyle };
    }), marks);
    assert.deepEqual(painted.map(mark => mark.text), [["was"], ["teh"], ["in order to"]]);
    const property = settings.forcedColors === "active" ? "decoration" : "color";
    assert.equal(new Set(painted.map(mark => mark[property])).size, 3, JSON.stringify(painted));
    await page.keyboard.press("Alt+Shift+KeyR");
    for (const label of ["Grammar", "Spelling", "Clarity"]) {
      if (label !== "Grammar") await page.keyboard.press("Alt+Shift+ArrowRight");
      await page.waitForFunction(value => window.reviewFixture.querySelector(".position").textContent.endsWith(value), label);
    }
    await page.keyboard.press("Alt+Shift+KeyD");
    await page.waitForFunction(() => !CSS.highlights.has("typeon-clarity"));
    await page.keyboard.press("Alt+Shift+KeyU");
    await page.waitForFunction(() => CSS.highlights.has("typeon-clarity"));
    console.log("PASS Category ranges, visual distinctions, navigation, dismissal and restore");

    await page.setViewportSize({ width: 240, height: 400 });
    const textarea = page.locator("#lines");
    // Plain text fields offer Copy only. Do not use the computer's clipboard.
    await page.evaluate(() => Object.defineProperty(navigator, "clipboard", {
      value: { async writeText(text) { window.fixtureCopy = text; } },
    }));
    // A word spanning an entire formatting run must stay copy-only.
    await editor.evaluate(field => {
      const bold = document.createElement("strong");
      bold.textContent = "teh";
      field.replaceChildren("Use ", bold, " box.");
      document.getSelection().collapse(bold.firstChild, 1);
      field.dispatchEvent(new InputEvent("input", { bubbles: true }));
    });
    await page.waitForFunction(() => window.reviewFixture?.host.isConnected &&
      window.reviewFixture.querySelector("button[aria-expanded=false]") &&
      CSS.highlights.get("typeon-spelling")?.size === 1 && !CSS.highlights.has("typeon-grammar"));
    await page.keyboard.press("Alt+Shift+KeyR");
    await page.waitForFunction(() => window.reviewFixture.querySelector("button[aria-expanded=true]"));
    assert.ok(await page.evaluate(() =>
      window.reviewFixture.querySelector("[data-testid=typeon-accept-suggestion]").hidden));
    await page.keyboard.press("Alt+Shift+KeyC");
    await page.waitForFunction(() => window.fixtureCopy === "the");
    assert.equal(await editor.innerHTML(), "Use <strong>teh</strong> box.");
    console.log("PASS Formatting boundary offers Copy only and preserves markup");

    const original = await textarea.inputValue();
    await textarea.click();
    assert.ok(await page.evaluate(names => names.every(name => !CSS.highlights.has(name)), marks));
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

async function checkWordAccess(browser, origin) {
  const page = await browser.newPage({ serviceWorkers: "block" });
  try {
    page.setDefaultTimeout(8_000);
    await page.route("**/*", route => new URL(route.request().url()).origin === origin
      ? route.continue() : route.abort());
    for (const platform of ["desktop", "web"]) {
      await page.goto("about:blank");
      await page.goto(origin + "/word/taskpane.html#" + platform);
      await page.locator("#improve").click();
      const apply = page.locator("#apply-passage");
      await apply.waitFor();
      await page.waitForFunction(() => !document.querySelector("#apply-passage").disabled);
      assert.equal(await page.locator("#suggested").textContent(), "We were ready.");
      await page.evaluate(() => { Office.context.document.mode = Office.DocumentMode.ReadOnly; });
      await apply.click();
      await page.locator("#web-review-access").waitFor();
      assert.ok(await apply.isDisabled());
      assert.deepEqual(await page.evaluate(() => Word.lines), ["We was ready."]);
      await page.evaluate(() => { Office.context.document.mode = Office.DocumentMode.ReadWrite; });
      await page.locator("#cancel-passage").click();
      await page.locator("#review").click();
      const accept = page.getByRole("button", { name: "Accept", exact: true });
      await accept.waitFor();
      assert.ok(await accept.isEnabled());
      await page.evaluate(() => { Word.parentControlParagraph = 0; });
      await accept.click();
      const notice = page.locator("#suggestions li .edit-notice");
      await notice.waitFor();
      assert.match(await notice.textContent(), /manual editing/);
      assert.ok(await notice.evaluate(node => node.getBoundingClientRect().bottom <= innerHeight + 1));
      assert.deepEqual(await page.evaluate(() => Word.history), []);
      await page.evaluate(() => { Word.parentControlParagraph = null; });
      if (platform === "web") {
        await page.evaluate(() => { Office.context.document.url = "fixture:other"; });
        await accept.click();
        await page.getByText(/Reopen TypeOn in the current document/).waitFor();
        assert.ok(await page.locator("#review").isDisabled());
        assert.equal(await page.locator("#suggestions").textContent(), "");
        assert.equal(await page.locator("#status").textContent(), "");
        assert.deepEqual(await page.evaluate(() => Word.lines), ["We was ready."]);
        await page.reload();
        await page.locator("#improve").click();
        await apply.waitFor();
        await page.evaluate(() => {
          Office.context.document.url = "fixture:another";
          window.dispatchEvent(new Event("focus"));
        });
        await page.getByText(/Reopen TypeOn in the current document/).waitFor();
        for (const id of ["original", "suggested", "suggestions"])
          assert.equal(await page.locator("#" + id).textContent(), "");
        assert.ok(await apply.isDisabled());
      }
      console.log("PASS Simulated Word", platform, "access loss after preview and return to editing");
    }
    await page.goto("about:blank");
    await page.goto(origin + "/word/taskpane.html#protected");
    await page.waitForFunction(() => globalThis.Word);
    const protect = type => page.evaluate(value => { Word.protectionType = value; }, type);
    const access = page.locator("#web-review-access");
    const accept = page.getByRole("button", { name: "Accept", exact: true });
    await protect("AllowOnlyReading");
    await page.locator("#review").click();
    await accept.waitFor();
    await access.waitFor();
    assert.match(await access.textContent(), /restricts editing/);
    assert.ok(await accept.isDisabled());
    await page.getByRole("button", { name: "Go to text" }).click();
    await page.getByText("Word selected the matching text.").waitFor();
    assert.deepEqual(await page.evaluate(() => Word.selection), { index: 0, start: 3, end: 6 });
    await page.locator("#improve").click();
    const apply = page.locator("#apply-passage");
    await apply.waitFor();
    assert.ok(await apply.isDisabled());
    await protect("NoProtection");
    await page.evaluate(() => window.dispatchEvent(new Event("focus")));
    await access.waitFor({ state: "hidden" });
    assert.ok(await apply.isEnabled());
    await protect("AllowOnlyFormFields");
    await page.evaluate(() => window.dispatchEvent(new Event("focus")));
    await access.waitFor();
    assert.ok(await apply.isDisabled());
    await protect("NoProtection");
    await page.locator("#review").click();
    await access.waitFor({ state: "hidden" });
    await accept.waitFor();
    await protect("AllowOnlyComments");
    await accept.click();
    await access.waitFor();
    assert.ok(await accept.isDisabled());
    assert.deepEqual(await page.evaluate(() => Word.history), []);
    await protect("NoProtection");
    await page.evaluate(() => window.dispatchEvent(new Event("focus")));
    await page.getByText("Editing is available again.").waitFor();
    await accept.click();
    await page.getByText(/Change applied/).waitFor();
    assert.deepEqual(await page.evaluate(() => Word.lines), ["We were ready."]);
    console.log("PASS Simulated Word desktop protection, navigation, preview, late restriction and recovery");
  } finally {
    await page.close();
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
  await checkWordAccess(browser, origin);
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
