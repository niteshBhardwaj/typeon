"""Run the built Firefox companion on synthetic text in a disposable WebDriver profile."""
import json
import os
import shutil
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from selenium import webdriver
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
        self.wfile.write(f'<div id="test" contenteditable="true">{text}</div>'.encode())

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
  try {
    await browser.storage.local.set({desktopExcluded: true});
    if (!await enableOrigin(browser, origin, tab.id, false, () => true))
      throw Error("Activation failed " + JSON.stringify(await readSettings(browser)));
    browser.tabs.onUpdated.addListener(async (id, change) => {
      if (id !== tab.id || change.url !== origin + "/#exclude") return;
      const { excludeOrigin } = await import("./sites.mjs");
      await excludeOrigin(browser, origin);
      if (!allowed(origin, await readSettings(browser))) await report("excluded");
    });
    await report("enabled");
  } catch (error) { await report("error " + error.message); }
})();
""".replace("SITE", json.dumps(site)))


def run(browser, folder, site):
    browser.get(site)
    original = browser.install_web_extension(str(BUNDLE), permanent=False)
    browser.find_element("id", "test").click()
    browser.refresh()
    if browser.find_elements("css selector", "[data-typeon-companion]"):
        raise AssertionError("Unexpected checker before opt-in")
    browser.uninstall_web_extension(original)
    print("PASS Firefox loaded the unmodified temporary extension")
    browser.install_web_extension(str(folder), permanent=False)
    wait = WebDriverWait(browser, 12)
    result = wait.until(lambda d: d.title)
    if result != "enabled":
        raise RuntimeError(result)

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

    browser.get(site)
    field = browser.find_element("id", "test")
    field.click()
    wait.until(lambda d: d.find_elements("css selector", "[data-typeon-companion]"))
    browser.get(site + "/#exclude")
    wait.until(lambda d: d.title == "excluded")
    wait.until(lambda d: not d.find_elements("css selector", "[data-typeon-companion]"))
    if field.text != CASES["/"][0]:
        raise AssertionError("Exclusion changed the editor")
    print("PASS Exclusion removed the active checker without editing the draft")


if __name__ == "__main__":
    options = webdriver.FirefoxOptions()
    options.binary_location = os.environ["FIREFOX_BINARY"]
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
            folder = Path(tmp) / "addon"
            test_copy(folder, site)
            service = Service(executable_path=os.environ["GECKODRIVER"])
            with webdriver.Firefox(options=options, service=service) as driver:
                print("Firefox", driver.capabilities["browserVersion"])
                run(driver, folder, site)
        finally:
            server.shutdown()
