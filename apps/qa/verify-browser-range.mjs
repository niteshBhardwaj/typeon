// Isolated desktop range validation. The disposable build cannot dispatch a composer paste.
import { chromium } from "playwright-core";
import { randomUUID } from "node:crypto";
import { execFileSync } from "node:child_process";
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
  const text = prefix + "She sings beautifull. He sings beautifull.";
  await context.route("**/*", route => route.request().url() !== url ? route.abort() :
    route.fulfill({ contentType: "text/html; charset=utf-8", body:
      `<title>${title}</title><div role="textbox" aria-multiline="true" contenteditable="true"
        aria-label="Describe the video you want" style="margin:140px 70px;height:90px">${text}</div><input value="untouched">` }));
  await page.goto(url);
  await page.bringToFront();
  await page.locator("div").click();
  execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-File", probe,
    "-Browser", channel, "-Title", title], { stdio: "inherit", timeout: 100000 });
  const selected = await page.evaluate(() => {
    const range = getSelection().getRangeAt(0);
    return [range.startOffset, range.endOffset, range.toString()];
  });
  assert.deepEqual(selected, [text.lastIndexOf("beautifull"), text.length - 1, "beautifull"]);
  assert.equal(await page.locator("div").textContent(), text);
  assert.equal(await page.locator("input").inputValue(), "untouched");
  console.log("PASS", channel, "second occurrence selected, no edit or clipboard change");
} finally {
  await browser.close();
}
