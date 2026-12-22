// Desktop integration only. A disposable browser renders synthetic pages with
// intercepted requests. Only the opt-in paste test uses an empty clipboard.
import { chromium } from "playwright-core";
import { randomUUID } from "node:crypto";
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import assert from "node:assert/strict";

const probe = fileURLToPath(new URL("../windows/qa/Test-BrowserWriter.ps1", import.meta.url));
const channel = process.env.TYPEON_BROWSER || "msedge";
const compact = process.env.TYPEON_VERIFY_COMPACT === "1";
const scroll = process.env.TYPEON_VERIFY_SCROLL === "1";
const resize = process.env.TYPEON_VERIFY_RESIZE === "1";
const typing = process.env.TYPEON_VERIFY_TYPING === "1";
const bottom = process.env.TYPEON_VERIFY_FRAMES === "bottom";
const frames = bottom || process.env.TYPEON_VERIFY_FRAMES === "1";
const stale = process.env.TYPEON_VERIFY_SOURCE_LOSS === "1";
const repeat = process.env.TYPEON_VERIFY_REOPEN === "1";
assert.ok(["chrome", "msedge"].includes(channel));
const browser = await chromium.launch({ channel, headless: false,
  args: ["--force-renderer-accessibility", "--disable-background-networking",
    ...(bottom ? ["--start-maximized"] : compact ? ["--window-size=1024,576"] : [])] });
try {
  const context = await browser.newContext({ serviceWorkers: "block", viewport: null });
  const page = await context.newPage();
  const title = "TypeOn-fixture-" + randomUUID();
  const localized = process.env.TYPEON_VERIFY_LOCALES === "1";
  const resume = process.env.TYPEON_VERIFY_RESUME === "1";
  const paste = process.env.TYPEON_VERIFY_PASTE === "1";
  const outside = process.env.TYPEON_VERIFY_OUTSIDE === "1";
  assert.ok([localized, resume, paste, outside, stale, typing, repeat].filter(Boolean).length <= 1);
  const pages = new Map([
    ["https://flow.google.com/create", '<div contenteditable="true" role="textbox" aria-multiline="true" aria-label="Describe the video you want" style="height: 33px"><br></div>'],
    ["https://flow.google.com/", '<textarea aria-label="Ask anything"></textarea>'],
    ["https://labs.google/fx/tools/flow/project/fixture", '<div contenteditable="true" role="textbox" aria-multiline="true"><br></div>'],
    ["https://labs.google/fx/tools/other?name=flow", "<textarea></textarea>"],
    ["https://mail.google.com/mail/u/0/", '<div contenteditable="true" role="textbox" aria-multiline="true"><br></div>']
  ]);
  if (frames && !localized) {
    const url = "https://flow.google.com/create";
    pages.set(url, pages.get(url).replace("Describe the video you want", "Describe the video that you want"));
  }
  if (scroll) {
    assert.ok(compact && frames && !bottom && !localized && !paste);
    const url = "https://flow.google.com/create";
    if (process.env.TYPEON_VERIFY_RTL === "1")
      pages.set(url, pages.get(url).replace("<div ", '<div dir="rtl" '));
  }
  if (localized) {
    const create = pages.get("https://flow.google.com/create");
    pages.clear();
    const labels = JSON.parse(readFileSync(new URL("../../fixtures/flow-labels.json", import.meta.url), "utf8"));
    for (const {locale, video, rtl} of labels) {
      const editor = create.replace("Describe the video you want", video);
      pages.set("https://flow.google.com/" + locale + "/create",
        rtl ? editor.replace("<div ", '<div dir="rtl" ') : editor);
    }
    const home = labels.find(entry => entry.locale === "fr").home;
    pages.set("https://flow.google.com/fr/home", create.replace("Describe the video you want", home));
    pages.set("https://flow.google.com/es/search", '<textarea aria-label="Buscar vídeos"></textarea>');
  }
  await context.route("**/*", route => {
    const html = pages.get(route.request().url());
    if (!html) return route.abort();
    return route.fulfill({ contentType: "text/html; charset=utf-8", body: '<title>' + title +
      '</title><style>div, textarea {margin:150px 80px;width:600px;height:190px;border:1px solid black}</style>' +
      (compact ? '<button title="Upload" style="position:absolute;left:44px;top:148px;width:42px;height:42px">+</button>' : '') +
      html + '<input value="untouched">' });
  });
  for (const [url, editor] of pages) {
    if ((resume || paste || outside || stale || resize || typing || frames || repeat) && !url.endsWith("/create")) continue;
    await page.goto(url);
    await page.bringToFront();
    const field = page.locator("textarea, [contenteditable]");
    if (frames) await page.addStyleTag({ content: "body { background: #508fbb } div[contenteditable] {padding: 16px 36px; line-height: 20px;}" +
      (bottom ? "div[contenteditable] { margin-top: calc(100vh - 90px) } button[title=Upload] { top: calc(100vh - 92px) !important }" : "") });
    if (resize) await page.addStyleTag({ content: "div[contenteditable] { margin-inline: auto }" });
    if (compact) {
      await page.evaluate(() => {
        document.body.style.height = "2000px";
        window.scrollTo(0, 45);
      });
      console.log("Browser dimensions", await page.evaluate(() => [outerWidth, outerHeight, innerWidth, innerHeight, devicePixelRatio]));
    }
    if (scroll) await page.evaluate(() => {
      const start = scrollY;
      window.scrollChecks = [];
      const stops = [start - 45, start, start + 78, start, start + 240, start];
      addEventListener("keydown", event => {
        if (event.key !== "F8") return;
        event.preventDefault();
        scrollTo(0, stops.shift());
        window.scrollChecks.push(scrollY - start);
      });
    });
    await field.click();
    await expectUnchanged();
    if (repeat || outside) await page.evaluate(() => {
      window.hostPointerEvents = [];
      for (const name of ["pointerdown", "mousedown", "pointerup", "mouseup", "click", "dblclick"])
        document.addEventListener(name, () => window.hostPointerEvents.push(name), true);
    });
    if (frames && compact) await field.evaluate(el => {
      const tile = document.createElement("button");
      const bounds = el.getBoundingClientRect();
      const x = el.dir === "rtl" ? bounds.right - 84 : bounds.left;
      tile.textContent = "Add a reference";
      tile.style.cssText = `position:fixed;left:${x}px;top:${bounds.top - 100}px;width:84px;height:84px`;
      document.body.appendChild(tile);
      window.uploadEvents = [];
      for (const button of [tile, document.querySelector("button[title=Upload]")])
        for (const type of ["pointerenter", "click", "focus"])
          button.addEventListener(type, () => window.uploadEvents.push([button.textContent, type]));
    });
    if (typing) await field.evaluate(el => {
      window.typingChecks = [];
      el.addEventListener("input", () => window.typingChecks.push(el.textContent));
    });
    if (stale) await field.evaluate(el => window.addEventListener("keydown", event => {
      if (event.key === "Escape") el.remove();
    }));
    if (paste) {
      await field.evaluate(el => {
        window.pasteChecks = [];
        for (const type of ["paste", "input", "blur"]) {
          el.addEventListener(type, event => {
            if (type !== "paste" && !window.pasteChecks.length) return;
            window.pasteChecks.push([type, event.inputType, document.hasFocus() && document.activeElement === el]);
          });
        }
      });
    }
    if (localized) console.log("Checking synthetic locale", url.split("/")[3], url.split("/")[4]);
    try {
      execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-File", probe,
      "-Browser", channel, "-Title", title, "-Scenario", url.includes("/flow/") || url.endsWith("/create") ? "Flow" :
        url.includes("mail.google.com") ? "Mail" : "Other", ...(resume ? ["-Resume"] : []), ...(paste ? ["-Paste"] : []),
        ...(frames ? ["-Frames"] : []), ...(bottom ? ["-BottomField"] : []), ...(repeat ? ["-Reopen"] : []),
        ...(scroll ? ["-Scroll"] : []), ...(resize ? ["-Resize"] : []), ...(typing ? ["-Typing"] : []), ...(outside ? ["-Outside"] : []),
        ...(stale ? ["-SourceLoss"] : []), ...(editor.includes('dir="rtl"') ? ["-Rtl"] : [])],
        { stdio: "inherit", timeout: repeat ? 120000 : 60000 });
    } finally {
      if (repeat || outside) {
        const events = await page.evaluate(() => window.hostPointerEvents);
        console.log(channel, "host pointer events", events);
        assert.deepEqual(events, outside ? ["pointerdown", "mousedown", "pointerup", "mouseup", "click"] : []);
      }
    }
    if (scroll) {
      const offsets = await page.evaluate(() => window.scrollChecks);
      assert.equal(offsets.length, 6);
      for (const [i, expected] of [-45, 0, 78, 0, 240, 0].entries())
        assert.ok(Math.abs(offsets[i] - expected) <= 1, "Unexpected page scroll " + offsets);
    }
    if (stale) {
      assert.equal(await field.count(), 0);
      assert.equal(await page.locator("input").inputValue(), "untouched");
      continue;
    }
    if (outside) assert.equal(await field.evaluate(el => el === document.activeElement), true);
    if (frames && compact) {
      assert.deepEqual(await page.evaluate(() => window.uploadEvents), []);
      console.log("PASS", channel, "no upload or reference tile hover, focus or click");
    }
    if (typing) assert.deepEqual(await page.evaluate(() => window.typingChecks), ["a", ""]);
    if (paste) {
      const events = await page.evaluate(() => window.pasteChecks);
      assert.deepEqual(events, [["paste", undefined, true], ["input", "insertFromPaste", true]]);
      assert.equal(await page.evaluate(() => document.hasFocus()), true);
      console.log("PASS", channel, "editor focused during paste and input, no blur before Undo");
      assert.equal(await page.locator("input").inputValue(), "untouched");
      assert.equal(await field.evaluate(el => el === document.activeElement), true);
      assert.equal(await field.innerText(), "TypeOn fixture " + title + " — café 🎥");
      await page.keyboard.press("Control+z");
      await page.waitForFunction(() => document.querySelector("[contenteditable]").textContent === "");
      assert.deepEqual(await page.evaluate(() => window.pasteChecks.slice(2)), [["input", "historyUndo", true]]);
      assert.equal(await field.evaluate(el => el === document.activeElement), true);
    }
    await expectUnchanged();
    if (paste) console.log("PASS", channel, "exact Unicode paste, editor focus, neighboring input and single Undo");
    async function expectUnchanged() {
      assert.equal(await page.locator("input").inputValue(), "untouched");
      assert.equal(await field.evaluate(el => el.outerHTML), editor);
      assert.equal(await field.evaluate(el => el.value ?? el.textContent), "");
    }
  }
} finally {
  await browser.close();
}
