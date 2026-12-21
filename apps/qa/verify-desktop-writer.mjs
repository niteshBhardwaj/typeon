// Desktop integration only. A disposable browser renders synthetic pages with
// intercepted requests. No credentials, navigation to a service, or clipboard.
import { chromium } from "playwright-core";
import { randomUUID } from "node:crypto";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import assert from "node:assert/strict";

const probe = fileURLToPath(new URL("../windows/qa/Test-BrowserWriter.ps1", import.meta.url));
const channel = process.env.TYPEON_BROWSER || "msedge";
assert.ok(["chrome", "msedge"].includes(channel));
const browser = await chromium.launch({ channel, headless: false,
  args: ["--force-renderer-accessibility", "--disable-background-networking"] });
try {
  const context = await browser.newContext({ serviceWorkers: "block", viewport: null });
  const page = await context.newPage();
  const title = "TypeOn-fixture-" + randomUUID();
  const pages = new Map([
    ["https://flow.google.com/create", '<div contenteditable="true" role="textbox" aria-multiline="true" aria-label="Describe the video you want" style="height: 33px"><br></div>'],
    ["https://flow.google.com/", '<textarea aria-label="Ask anything"></textarea>'],
    ["https://labs.google/fx/tools/flow/project/fixture", '<div contenteditable="true" role="textbox" aria-multiline="true"><br></div>'],
    ["https://labs.google/fx/tools/other?name=flow", "<textarea></textarea>"],
    ["https://mail.google.com/mail/u/0/", '<div contenteditable="true" role="textbox" aria-multiline="true"><br></div>']
  ]);
  await context.route("**/*", route => {
    const html = pages.get(route.request().url());
    if (!html) return route.abort();
    return route.fulfill({ contentType: "text/html", body: '<title>' + title +
      '</title><style>div, textarea {margin:150px 80px;width:600px;height:190px;border:1px solid black}</style>' +
      html + '<input value="untouched">' });
  });
  for (const [url, editor] of pages) {
    const resume = process.env.TYPEON_VERIFY_RESUME === "1";
    if (resume && !url.endsWith("/create")) continue;
    await page.goto(url);
    await page.bringToFront();
    const field = page.locator("textarea, [contenteditable]");
    await field.click();
    await expectUnchanged();
    execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-File", probe,
      "-Browser", channel, "-Title", title, "-Scenario", url.includes("/flow/") || url.endsWith("/create") ? "Flow" :
        url.includes("mail.google.com") ? "Mail" : "Other", ...(resume ? ["-Resume"] : [])],
        { stdio: "inherit", timeout: 60000 });
    await expectUnchanged();
    async function expectUnchanged() {
      assert.equal(await page.locator("input").inputValue(), "untouched");
      assert.equal(await field.evaluate(el => el.outerHTML), editor);
      assert.equal(await field.evaluate(el => el.value ?? el.textContent), "");
    }
  }
} finally {
  await browser.close();
}
