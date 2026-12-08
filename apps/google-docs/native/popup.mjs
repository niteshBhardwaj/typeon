const pair = document.getElementById("pair");
const code = document.getElementById("code");
const panel = document.getElementById("code-panel");
const status = document.getElementById("status");

pair.addEventListener("click", async () => {
  pair.disabled = true;
  code.value = "";
  panel.hidden = true;
  try {
    const result = await chrome.runtime.sendMessage({ type: "typeon-docs-pair" });
    if (result?.status === "code") {
      code.value = result.code;
      panel.hidden = false;
      code.focus();
      code.select();
      status.textContent = "Copy this code into Connect one-click Accept in the TypeOn sidebar within two minutes.";
    } else {
      status.textContent = result?.status === "busy" ? "Wait for the current correction to finish." :
        "Open an editable Google Doc before pairing.";
    }
  } catch {
    status.textContent = "TypeOn couldn’t create a pairing code. Try again.";
  } finally {
    pair.disabled = false;
  }
});
