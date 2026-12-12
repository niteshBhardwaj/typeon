const pair = document.getElementById("pair");
const code = document.getElementById("code");
const copy = document.getElementById("copy");
const panel = document.getElementById("code-panel");
const status = document.getElementById("status");
let expires = 0;

function expire() {
  if (!expires || expires > Date.now()) return;
  const moveFocus = panel.contains(document.activeElement);
  expires = 0;
  code.value = "";
  panel.hidden = true;
  pair.hidden = false;
  status.textContent = "This code expired. Get a new code to connect.";
  if (moveFocus) pair.focus();
}

pair.addEventListener("click", async () => {
  if (pair.disabled || expires) return;
  pair.disabled = true;
  status.textContent = "Getting a code for this document…";
  try {
    const result = await chrome.runtime.sendMessage({ type: "typeon-docs-pair" });
    if (result?.status === "code" && result.code && result.expires > Date.now()) {
      expires = result.expires;
      code.value = result.code;
      pair.hidden = true;
      panel.hidden = false;
      copy.disabled = false;
      code.focus();
      code.select();
      status.textContent = "Paste this code into Connect one-click Accept in the TypeOn sidebar within two minutes.";
      setTimeout(expire, expires - Date.now() + 1);
    } else {
      status.textContent = result?.status === "busy" ? "Wait for the current correction to finish." :
        "Open an editable Google Doc before pairing.";
    }
  } catch {
    status.textContent = "TypeOn couldn't create a pairing code. Try again.";
  } finally {
    pair.disabled = false;
  }
});

copy.addEventListener("click", async () => {
  expire();
  if (!expires || copy.disabled) return;
  const current = code.value;
  copy.disabled = true;
  try {
    await navigator.clipboard.writeText(current);
    if (code.value === current)
      status.textContent = "Code copied. Paste it into Connect one-click Accept in the TypeOn sidebar.";
  } catch {
    if (code.value !== current) return;
    code.focus();
    code.select();
    status.textContent = "Copy the selected code with Ctrl+C or Command+C, then paste it into the TypeOn sidebar.";
  } finally {
    copy.disabled = false;
    expire();
  }
});
