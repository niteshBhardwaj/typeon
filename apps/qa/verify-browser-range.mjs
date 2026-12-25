// Isolated desktop range validation. The disposable build cannot dispatch a composer paste.
import { chromium } from "playwright-core";
import { randomUUID } from "node:crypto";
import { execFile } from "node:child_process";
import { existsSync, writeFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import assert from "node:assert/strict";

const probe = fileURLToPath(new URL("../windows/qa/Test-BrowserRange.ps1", import.meta.url));
const channel = process.env.TYPEON_BROWSER || "msedge";
assert.ok(["chrome", "msedge"].includes(channel));
const browser = await chromium.launch({ channel, headless: false,
  args: ["--force-renderer-accessibility", "--disable-background-networking", "--window-size=1024,576"] });
try {
  const context = await browser.newContext({ serviceWorkers: "block", viewport: null });
  const page = await context.newPage();
  const title = "TypeOn-range-" + randomUUID();
  const url = "https://flow.google.com/create";
  const prefix = process.env.TYPEON_RANGE_EMOJI === "1" ? "🎤 " : "";
  const ask = process.env.TYPEON_RANGE_POPUP === "ask";
  const translate = process.env.TYPEON_RANGE_POPUP === "translate";
  const staleAsk = ask && process.env.TYPEON_RANGE_ASK_CHANGED === "1";
  const rephrase = process.env.TYPEON_RANGE_POPUP === "rephrase";
  const staleRephrase = rephrase && process.env.TYPEON_RANGE_BLOCK === "edited";
  const popup = ask || translate || rephrase || ["fixes", "improve"].includes(process.env.TYPEON_RANGE_POPUP);
  const padding = process.env.TYPEON_RANGE_POPUP === "improve" ? " " : "";
  const suffix = ask || translate || rephrase ? " Keep this too." : padding ? "Keep this too." : "";
  // The second spelling repair exposes a duplicate, then a clarity phrase.
  const fixes = process.env.TYPEON_RANGE_POPUP === "fixes";
  const passage = rephrase
    ? "We need to make a decision about the launch date by Friday so we can let the team know."
    : ask || translate ? "Deliver 12 units before Friday." : (fixes
    ? "We was ready. Use teh the the the box at teh the present time."
    : "We was ready. Use teh box in order to go.") + padding;
  const corrected = rephrase
    ? "To keep the team informed, we need to set a launch date by Friday."
    : fixes ? "We were ready. Use the box now." : "We were ready. Use the box to go." + padding;
  const text = prefix + (popup ? "Keep this. " + passage + suffix : "She sings beautifull. He sings beautifull.");
  await context.route("**/*", route => route.request().url() !== url ? route.abort() :
    route.fulfill({ contentType: "text/html; charset=utf-8", body:
      `<title>${title}</title><div role="textbox" aria-multiline="true" contenteditable="true"
        aria-label="Describe the video you want" style="margin:140px 70px;height:90px">${text}</div><input value="untouched">${translate ? '<section style="height:1800px"></section>' : ''}` }));
  await page.goto(url);
  await page.bringToFront();
  await page.locator("div").click();
  if (popup) {
    assert.equal(process.env.TYPEON_RANGE_SIMULATE, "1");
    await page.locator("div").evaluate((field, [start, end]) => {
      const node = field.firstChild;
      getSelection().setBaseAndExtent(node, start, node, end);
    }, [text.indexOf(passage), text.length - suffix.length]);
  }
  const blocked = ["zero", "changed"].includes(process.env.TYPEON_RANGE_BLOCK) ||
    (popup && process.env.TYPEON_RANGE_BLOCK === "unconfirmed");
  const simulate = !ask && !translate && !blocked && process.env.TYPEON_RANGE_SIMULATE === "1";
  const scrollPosition = await page.evaluate(() => window.scrollY);
  const readRange = () => page.evaluate(() => {
    const range = getSelection().getRangeAt(0);
    return [range.startOffset, range.endOffset, range.toString()];
  });
  const original = await readRange();
  if (popup) assert.deepEqual(original, [text.indexOf(passage), text.length - suffix.length, passage]);
  else assert.equal(original[0], original[1]);
  const marker = new URL(`../../evidence/build/${title}/bin/confirmed.txt`, import.meta.url);
  let finished = false;
  const result = new Promise(resolve => {
    const child = execFile("powershell.exe", ["-NoProfile", "-NonInteractive", "-File", probe,
      "-Browser", channel, "-Title", title], { timeout: 100000 }, error => {
        finished = true;
        resolve(error);
      });
    child.stdout.pipe(process.stdout);
    child.stderr.pipe(process.stderr);
  });
  async function verifyRange() {
    if (staleRephrase) {
      const ready = new URL("rephrase-ready.txt", marker);
      while (!finished && !existsSync(ready)) await delay(20);
      if (finished) throw await result || Error("Rephrase did not reach the pre-replacement check");
      // Keep the original offsets and selection length. Text must be checked too.
      const edited = text.replace("Friday", "Monday");
      await page.locator("div").evaluate((field, [start, end]) => {
        const node = field.firstChild;
        node.replaceData(node.data.indexOf("Friday"), 6, "Monday");
        getSelection().setBaseAndExtent(node, start, node, end);
      }, original.slice(0, 2));
      writeFileSync(new URL("rephrase-edited.txt", marker), "edited", { flag: "wx" });
      assert.ifError(await result);
      assert.equal(await page.locator("div").textContent(), edited);
      assert.equal(await page.locator("input").inputValue(), "untouched");
      assert.equal(existsSync(marker), false);
      console.log("PASS", channel, "Rephrase rejected a same-length source edit before replacement");
      return;
    }
    if (staleAsk) {
      const ready = new URL("ask-ready.txt", marker);
      while (!finished && !existsSync(ready)) await delay(20);
      if (finished) throw await result || Error("Ask did not reach the pre-send check");
      await page.locator("div").evaluate(field => {
        field.firstChild.replaceData(field.textContent.indexOf("12 units"), 2, "24");
      });
      writeFileSync(new URL("ask-changed.txt", marker), "changed", { flag: "wx" });
      assert.ifError(await result);
      assert.equal(await page.locator("div").textContent(), text.replace("12 units", "24 units"));
      assert.equal(await page.locator("input").inputValue(), "untouched");
      console.log("PASS", channel, "Ask rejected changed source before sending");
      return;
    }
    if (simulate) {
      while (!finished && !existsSync(marker)) await delay(15);
      if (finished) throw await result || Error("Missing range marker");
      const delayMs = Number(process.env.TYPEON_RANGE_DELAY_MS ?? 180);
      assert.ok(Number.isInteger(delayMs) && delayMs >= 0 && delayMs <= 2000);
      await delay(delayMs);
    } else {
      assert.ifError(await result);
    }
    const selected = await readRange();
    assert.deepEqual(selected, blocked || popup ? original : [text.lastIndexOf("beautifull"), text.length - 1, "beautifull"]);
    assert.equal(await page.locator("div").textContent(), text);
    assert.equal(await page.locator("input").inputValue(), "untouched");
    if (simulate) {
      assert.ok(await page.evaluate(() => document.hasFocus() && document.activeElement === document.querySelector("div")));
      await page.keyboard.insertText(popup ? corrected : "beautifully");
      assert.ifError(await result);
      assert.equal(await page.locator("div").textContent(), text.slice(0, selected[0]) +
        (popup ? corrected : "beautifully") + text.slice(selected[1]));
      await page.keyboard.press("Control+z");
      assert.equal(await page.locator("div").textContent(), text);
      assert.equal(await page.locator("input").inputValue(), "untouched");
      console.log("PASS", channel, "delayed browser edit and one Undo, no clipboard dispatch");
    } else if (translate) {
      assert.equal(await page.evaluate(() => window.scrollY), scrollPosition);
      assert.ok(await page.evaluate(() => document.hasFocus() && document.activeElement === document.querySelector("div")));
      console.log("PASS", channel, "Translate preserved page position, selection, focus and both fields");
    } else if (ask) {
      assert.ok(await page.evaluate(() => document.hasFocus() && document.activeElement === document.querySelector("div")));
      console.log("PASS", channel, "Ask preserved exact selection, focus, editor and neighboring input");
    } else if (blocked) {
      console.log("PASS", channel, "original range, editor and neighboring input unchanged");
    } else {
      console.log("PASS", channel, "second occurrence selected, no edit");
    }
  }
  try {
    await verifyRange();
  } finally {
    // Let the disposable process check the clipboard sequence and clean up even on assertion failure.
    await result;
  }
} finally {
  await browser.close();
}
