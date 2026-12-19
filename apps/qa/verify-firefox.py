"""Run the built Firefox companion on synthetic text in a disposable WebDriver profile."""
import argparse
import json
import os
import shutil
import tempfile
import threading
from html import escape
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from selenium import webdriver
from selenium.common.exceptions import TimeoutException, WebDriverException
from selenium.webdriver.common.action_chains import ActionChains
from selenium.webdriver.common.keys import Keys
from selenium.webdriver.firefox.service import Service
from selenium.webdriver.support.ui import WebDriverWait

BUNDLE = Path(__file__).resolve().parents[1] / "browser/dist/firefox"
CASES = {
    "/": ("Today. Do she like music?", "Today. Does she like music?"),
    "/spelling": ("Use teh box.", "Use the box."),
    "/clarity": ("We left in order to rest.", "We left to rest."),
}


class Fixture(BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header("Content-Type", "text/html")
        self.end_headers()
        text = CASES.get(self.path, ("", ""))[0]
        body = escape(text)
        if self.path == "/repeated":
            body = "\U0001f600 <em>Use teh box.</em> <strong>Use teh box.</strong>"
        self.wfile.write(f"""<!doctype html><html lang="en"><meta charset="utf-8">
            <title>TypeOn local test</title>
            <style>
            :root {{ color-scheme: light dark; font: 18px/1.5 system-ui }}
            body {{ max-width: 42rem; margin: 4vh auto; padding: 1rem }}
            #test {{ border: 1px solid GrayText; border-radius: .5rem; padding: 1rem; margin-top: 1rem }}
            #test:focus {{ outline: 3px solid Highlight }}
            button {{ font: inherit; margin: .5rem .5rem 0 0 }}
            </style>
            <main><h1>TypeOn local test</h1>
            <div id="test" aria-label="Sample sentence" contenteditable="true">{body}</div>
            </main></html>""".encode())

    def log_message(self, *args):
        pass


def test_copy(folder, site):
    shutil.copytree(BUNDLE, folder)
    manifest = folder / "manifest.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    data["host_permissions"] = ["http://127.0.0.1/*"]
    del data["optional_host_permissions"]
    manifest.write_text(json.dumps(data), encoding="utf-8")
    # Firefox WebDriver cannot interact with the toolbar. Exercise the actual
    # activation path in the temporary copy with permission for loopback only.
    with (folder / "background.mjs").open("a", encoding="utf-8") as script:
        script.write("""
(async () => {
  const [tab] = await browser.tabs.query({active: true, currentWindow: true});
  const origin = SITE;
  const report = value => browser.scripting.executeScript({
    target: {tabId: tab.id}, func: s => { document.title = s; }, args: [value]
  });
  // Render the packaged extension page while leaving the fixture tab active.
  // A new frame per visit models the toolbar losing its previous document.
  async function popup(action) {
    const frame = document.createElement("iframe");
    frame.src = browser.runtime.getURL("popup.html");
    const loaded = new Promise(resolve => frame.onload = resolve);
    document.body.append(frame);
    try {
      await loaded;
      const control = id => frame.contentDocument.getElementById(id);
      async function waitFor(test) {
        for (let attempt = 0; attempt < 100; attempt++) {
          if (test()) return;
          await new Promise(resolve => setTimeout(resolve, 40));
        }
        throw Error(action + ": " + control("status").textContent);
      }
      await waitFor(() => !control("desktop").disabled);
      if (control("origin").textContent !== origin) throw Error("Unexpected popup site");
      if (action === "desktop") {
        if (control("desktop").checked || !control("enable").disabled)
          throw Error("Unexpected initial desktop state");
        control("desktop").click();
        await waitFor(() => !control("enable").disabled);
      } else {
        const enabling = action !== "exclude";
        const button = control(enabling ? "enable" : "exclude");
        const label = action === "repair" ? "Reconnect checker" : "Finish enabling this site";
        const expected = enabling ? "Checking is enabled on this site." : "This site is excluded.";
        if (!control("desktop").checked || button.disabled ||
            (enabling && button.textContent !== label) ||
            (!enabling && control("status").textContent !== "Checking is enabled on this site."))
          throw Error("Unexpected popup state: " + control("status").textContent);
        button.click();
        await waitFor(() => control("status").textContent === expected);
      }
    } finally { frame.remove(); }
  }
  try {
    const action = browser.runtime.getManifest().action;
    if (action.default_area !== "navbar" || action.default_icon !== browser.runtime.getURL("typeon.svg"))
      throw Error("Unexpected Firefox toolbar action");
    const icon = new Image();
    icon.src = action.default_icon;
    await icon.decode();
    if (!icon.naturalWidth) throw Error("Invalid TypeOn toolbar icon");
    const commands = await browser.commands.getAll();
    if (!commands.some(command => command.name === "_execute_action" && command.shortcut === "Alt+Shift+Y"))
      throw Error("Missing Firefox popup shortcut: " + JSON.stringify(commands));
    await popup("desktop");
    await popup("enable");
    browser.tabs.onUpdated.addListener(async (id, change) => {
      if (id !== tab.id || !change.url) return;
      try {
        if (change.url === origin + "/#disconnect") {
          await browser.scripting.unregisterContentScripts();
          return await report("disconnected");
        }
        if (change.url === origin + "/#repair") {
          await popup("repair");
          return await report("reconnected");
        }
        if (change.url !== origin + "/#exclude") return;
        await popup("exclude");
        if (allowed(origin, await readSettings(browser))) throw Error("Exclusion was not saved");
        await report("excluded");
      } catch (error) { await report("error " + error.message); }
    });
    await report("enabled");
  } catch (error) { await report("error " + error.message); }
})();
""".replace("SITE", json.dumps(site)))


def confirm_toolbar(browser, enable, *, fixture=False):
    action = "Enable this site" if enable else "Exclude this site"
    instructions = (
        "First exclude Firefox in TypeOn for Windows or close the desktop app. "
        "Tick the checkbox above Enable this site to unlock the button. "
        if enable else ""
    )
    verify = ("Allow only 127.0.0.1 if prompted. Reopen TypeOn if needed. "
              "Choose 'Finish enabling this site' or 'Reconnect checker' if offered."
              if enable else "Check that the popup says 'This site is excluded'.")
    message = (f"Click the blue T beside the Firefox address bar to open TypeOn Companion. "
               f"If hidden, use Extensions > TypeOn Companion. {instructions}Choose {action}. "
               f"{verify} Close the popup and click the sample sentence. The test continues automatically.")
    if not fixture:
        print(message, flush=True)
    browser.execute_script("""
        document.title = "TypeOn local test - " + arguments[0];
        const section = document.createElement("section");
        section.id = "instructions";
        const prompt = document.createElement("p");
        prompt.textContent = arguments[1];
        section.append(prompt);
        const help = document.createElement("details");
        const summary = document.createElement("summary");
        summary.textContent = "Report a problem and end the test";
        help.append(summary);
        section.append(help);
        for (const label of ["Toolbar button missing", "Popup did not open",
                             "Permission declined or unavailable", "Popup reported an error"]) {
            const button = document.createElement("button");
            button.textContent = label;
            button.onclick = () => { section.dataset.answer = label; };
            help.append(button);
        }
        const status = document.createElement("p");
        status.setAttribute("role", "status");
        status.id = "progress";
        section.append(status);
        const field = document.getElementById("test");
        field.before(section);
        field.addEventListener("click", () => { section.dataset.returned = "yes"; }, {once: true});
        field.focus();
    """, action, message)
    if fixture and not enable:
        browser.find_element("id", "test").click()
    try:
        timeout = 12 if fixture else 900
        previous = None

        def observed(driver):
            nonlocal previous
            state = driver.execute_script("""
            const section = document.getElementById("instructions");
            const focused = document.hasFocus() && document.activeElement?.id === "test";
            const active = !!document.querySelector("[data-typeon-companion]");
            const marked = CSS.highlights.get("typeon-grammar")?.size === 1;
            const clicked = !!section.dataset.returned;
            const status = document.getElementById("progress");
            const label = !focused ? "Waiting for focus on the sample sentence." :
                arguments[0] ? (active ? "Checking the grammar underline…" : "Waiting for the TypeOn badge…") :
                active ? "Checking is still active." : "Click the sample sentence to verify exclusion.";
            if (status.textContent !== label) status.textContent = label;
            return {focused, active, marked, clicked, answer: section.dataset.answer || ""};
            """, enable)
            if state != previous:
                print("Firefox editor", state, flush=True)
                previous = state
            if state["answer"]:
                return state["answer"]
            if not state["focused"]:
                return False
            if enable:
                return state["active"] and state["marked"]
            # Blur alone hides the badge. Require a click and a separate reload check.
            return state["clicked"] and not state["active"] and not state["marked"]

        answer = WebDriverWait(browser, timeout).until(observed)
    except TimeoutException:
        raise RuntimeError(f"{action}: no matching editor state within {timeout} seconds. "
                           "Check the popup status and editor focus.") from None
    if answer is not True:
        raise RuntimeError(f"{action}: operator reported {answer}")
    browser.execute_script("document.querySelector('#instructions').remove()")


def verify_exclusion_after_reload(browser):
    # Losing focus also clears the badge. Give the reloaded editor time to
    # schedule another check before claiming that exclusion persisted.
    browser.refresh()
    field = browser.find_element("id", "test")
    field.click()
    WebDriverWait(browser, 5).until(lambda d: d.execute_script(
        "return document.hasFocus() && document.activeElement === arguments[0]", field))
    try:
        WebDriverWait(browser, 3, poll_frequency=0.1).until(lambda d: d.execute_script("""
            return !document.hasFocus() || document.activeElement !== arguments[0] ||
                !!document.querySelector('[data-typeon-companion]') ||
                !!CSS.highlights.get('typeon-grammar')?.size;
        """, field))
    except TimeoutException:
        if field.text != CASES["/"][0]:
            raise AssertionError("The excluded fixture changed after reload")
        print("PASS Exclusion persisted after reload in the focused editor")
        return
    raise AssertionError("Checker returned or editor lost focus during exclusion check")


def run(browser, folder, site):
    browser.get(site)
    if folder is None:
        # Keep the disposable toolbar test on the primary display even if
        # Windows last placed a browser on another monitor.
        browser.set_window_rect(x=20, y=20, width=960, height=680)
        browser.maximize_window()
        browser.switch_to.window(browser.current_window_handle)
        print("Firefox toolbar test window", browser.get_window_rect(), flush=True)
    original = browser.install_web_extension(str(BUNDLE), permanent=False)
    browser.find_element("id", "test").click()
    browser.refresh()
    if browser.find_elements("css selector", "[data-typeon-companion]"):
        raise AssertionError("Unexpected checker before opt-in")
    print("PASS Firefox loaded the unmodified temporary extension")
    wait = WebDriverWait(browser, 12)
    if folder is None:
        confirm_toolbar(browser, True)
        print("PASS Firefox toolbar opt-in activated the original extension")
    else:
        browser.uninstall_web_extension(original)
        browser.install_web_extension(str(folder), permanent=False)
        result = wait.until(lambda d: d.title if d.title != "TypeOn local test" else False)
        if result != "enabled":
            raise RuntimeError(result)
        print("PASS Firefox accepted the navbar action, decoded the toolbar icon and registered Alt+Shift+Y")
        print("PASS Packaged popup desktop checkbox and activation with existing loopback grant")
        confirm_toolbar(browser, True, fixture=True)

    def shortcut(key):
        (ActionChains(browser).key_down(Keys.ALT).key_down(Keys.SHIFT).send_keys(key)
         .key_up(Keys.SHIFT).key_up(Keys.ALT).perform())

    for path, key in [("/", Keys.ENTER), ("/", Keys.RETURN), ("/spelling", Keys.RETURN), ("/clarity", Keys.RETURN)]:
        original, corrected = CASES[path]
        category = path[1:] or "grammar"
        name = "NumpadEnter" if key == Keys.ENTER else "Enter"
        if key == Keys.RETURN:
            if path == "/":
                browser.refresh()
            else:
                browser.get(site + path)
        field = browser.find_element("id", "test")
        field.click()
        wait.until(lambda d: d.find_elements("css selector", "[data-typeon-companion]"))
        wait.until(lambda d: d.execute_script(
            "return CSS.highlights.get(arguments[0])?.size === 1", "typeon-" + category))
        shortcut("r")
        shortcut(key)
        wait.until(lambda d: field.text == corrected)
        field.send_keys(Keys.CONTROL, "z")
        wait.until(lambda d: field.text == original)
        print("PASS", category, name, "highlight, correction and native Undo")

    browser.get(site + "/repeated")
    field = browser.find_element("id", "test")
    field.click()
    field.send_keys(Keys.CONTROL, Keys.HOME)
    wait.until(lambda d: d.execute_script("return CSS.highlights.get('typeon-spelling')?.size === 2"))
    shortcut("r")
    shortcut(Keys.ARROW_RIGHT)
    shortcut(Keys.RETURN)
    wait.until(lambda d: field.text == "\U0001f600 Use teh box. Use the box.")
    if field.find_element("tag name", "em").text != "Use teh box." or field.find_element(
            "tag name", "strong").text != "Use the box.":
        raise RuntimeError("Second correction changed emphasis")
    if not browser.execute_script("""
        const selection = document.getSelection();
        const range = document.createRange();
        range.selectNodeContents(arguments[0]);
        range.setEnd(selection.focusNode, selection.focusOffset);
        return document.activeElement === arguments[0] && selection.isCollapsed &&
            range.toString() === '\\u{1f600} Use teh box. Use the';
    """, field):
        raise RuntimeError("Unexpected caret after second correction")
    field.send_keys(Keys.CONTROL, "z")
    wait.until(lambda d: field.text == "\U0001f600 Use teh box. Use teh box.")
    if field.find_element("tag name", "strong").text != "Use teh box.":
        raise RuntimeError("Undo lost emphasis")
    print("PASS Second typo after emoji, emphasis, caret and native Undo")

    def trigger(action, expected):
        browser.get(site + "/#" + action)
        result = wait.until(lambda d: d.title if d.title == expected or d.title.startswith("error ") else False)
        if result != expected:
            raise RuntimeError(result)
        # Do not replay the command on reload. In particular a second repair
        # would hide a failure to persist the restored script registration.
        browser.execute_script("history.replaceState(null, '', '/')")

    browser.get(site)
    if folder is not None:
        trigger("disconnect", "disconnected")
        browser.refresh()
        browser.find_element("id", "test").click()
        trigger("repair", "reconnected")
        wait.until(lambda d: d.execute_script("return CSS.highlights.get('typeon-grammar')?.size === 1"))
        field = browser.find_element("id", "test")
        shortcut("r")
        shortcut(Keys.RETURN)
        wait.until(lambda d: field.text == CASES["/"][1])
        field.send_keys(Keys.CONTROL, "z")
        wait.until(lambda d: field.text == CASES["/"][0])
        browser.refresh()
        browser.find_element("id", "test").click()
        wait.until(lambda d: d.execute_script("return CSS.highlights.get('typeon-grammar')?.size === 1"))
        print("PASS Reconnect restored correction, native Undo and highlights across reload")
        browser.get(site)
    field = browser.find_element("id", "test")
    field.click()
    wait.until(lambda d: d.find_elements("css selector", "[data-typeon-companion]"))
    if folder is None:
        confirm_toolbar(browser, False)
    else:
        trigger("exclude", "excluded")
        confirm_toolbar(browser, False, fixture=True)
    wait.until(lambda d: not d.find_elements("css selector", "[data-typeon-companion]"))
    if field.text != CASES["/"][0]:
        raise AssertionError("Exclusion changed the editor")
    print("PASS Exclusion removed the active checker without editing the draft")
    verify_exclusion_after_reload(browser)


def show_result(driver, site, passed):
    # An automatic window close used to look the same for a timeout and a pass.
    if driver.current_url != site + "/":
        driver.get(site)
    driver.execute_script("""
        const title = arguments[0] ? "Passed" : "Test incomplete";
        document.title = title + " — TypeOn local test";
        const heading = document.createElement("h1");
        heading.textContent = title;
        const status = document.createElement("p");
        status.setAttribute("role", "status");
        status.textContent = arguments[0] ?
            "Grammar, spelling, clarity, Undo and exclusion after reload passed." :
            "One or more checks did not finish. See the test log for the last observed step.";
        const close = document.createElement("button");
        close.textContent = "Close test";
        close.onclick = () => { document.body.dataset.done = "yes"; };
        document.body.replaceChildren(heading, status, close);
        close.focus();
    """, passed)
    try:
        WebDriverWait(driver, 20).until(lambda d: d.execute_script("return document.body.dataset.done"))
    except TimeoutException:
        pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--toolbar", action="store_true",
                        help="Wait for real site opt-in and removal in an isolated Firefox window")
    args = parser.parse_args()
    options = webdriver.FirefoxOptions()
    options.binary_location = os.environ["FIREFOX_BINARY"]
    if not args.toolbar:
        options.add_argument("-headless")
    options.set_preference("network.proxy.type", 1)
    for protocol in ("http", "ssl"):
        options.set_preference("network.proxy." + protocol, "127.0.0.1")
        options.set_preference("network.proxy." + protocol + "_port", 1)
    options.set_preference("network.proxy.no_proxies_on", "127.0.0.1")
    options.set_preference("datareporting.healthreport.uploadEnabled", False)
    with tempfile.TemporaryDirectory() as tmp, ThreadingHTTPServer(("127.0.0.1", 0), Fixture) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            site = f"http://127.0.0.1:{server.server_port}"
            folder = None
            if not args.toolbar:
                folder = Path(tmp) / "addon"
                test_copy(folder, site)
            service = Service(executable_path=os.environ["GECKODRIVER"])
            with webdriver.Firefox(options=options, service=service) as driver:
                print("Firefox", driver.capabilities["browserVersion"])
                passed = False
                try:
                    run(driver, folder, site)
                    passed = True
                finally:
                    if args.toolbar:
                        try:
                            show_result(driver, site, passed)
                        except WebDriverException:
                            print("Firefox closed before the result could be displayed.")
        finally:
            server.shutdown()
