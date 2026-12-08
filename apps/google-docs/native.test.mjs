import assert from "node:assert/strict";
import test from "node:test";
import { createNativeDocs } from "./native/native-docs.mjs";

function browserFixture() {
  const commands = [];
  const storage = {};
  const documentId = "synthetic-doc";
  const docsTab = "t.synthetic";
  const tab = { id: 17, windowId: 15, url: `https://docs.google.com/document/d/${documentId}/edit?tab=${docsTab}` };
  const sender = { tab, frameId: 2, documentId: "sidebar-document",
    origin: "https://sandbox-script.googleusercontent.com", url: "https://sandbox-script.googleusercontent.com/userCodeAppPanel" };
  const state = { clock: 100_000, focused: true, windowFocused: true, tab,
    onAttach: () => {}, onCommand: () => {} };
  let next = 0;
  const api = {
    runtime: { id: "abcdefghijklmnopabcdefghijklmnop" },
    tabs: { query: async () => [state.tab] },
    windows: { get: async () => ({ focused: state.windowFocused }) },
    storage: { session: {
      get: async key => ({ [key]: storage[key] }),
      set: async values => { Object.assign(storage, values); },
    } },
    scripting: { executeScript: async () => [{ result: state.focused }] },
    debugger: {
      attach: async ({ tabId }) => { commands.push(["attach", tabId]); state.onAttach(); },
      sendCommand: async ({ tabId }, command, params) => { commands.push([command, tabId, params]); state.onCommand(); },
      detach: async ({ tabId }) => { commands.push(["detach", tabId]); },
    },
  };
  const options = { now: () => state.clock, randomToken: () => (++next).toString(16).padStart(32, "0") };
  const native = createNativeDocs(api, options);
  const connect = async () => {
    const code = (await native.pair()).code.split(".")[1];
    const response = await native.message({ type: "connect", documentId, code }, sender);
    assert.equal(response.status, "connected");
    return { type: "apply", token: response.token, documentId, docsTab, id: "f".repeat(32),
      issuedAt: state.clock, text: "were" };
  };
  return { api, native, options, commands, state, sender, connect };
}

test("a paired correction submits one native insert in the exact Docs tab and cannot be replayed", async () => {
  const { api, native, options, commands, sender, connect } = browserFixture();
  const request = await connect();
  assert.equal((await native.message(request, sender)).status, "dispatched");
  const restarted = createNativeDocs(api, options);
  assert.equal((await restarted.message(request, sender)).status, "unavailable");
  assert.deepEqual(commands, [["attach", 17], ["Input.insertText", 17, { text: "were" }], ["detach", 17]]);
});

test("unpaired frames, changed Docs tabs, background windows, and stale corrections cannot write", async () => {
  const { native, commands, sender, state, connect } = browserFixture();
  const request = await connect();
  const blocked = [
    [request, { ...sender, documentId: "different-sidebar" }],
    [request, { ...sender, frameId: 0 }],
    [request, { ...sender, origin: "https://example.test", url: "https://example.test" }],
    [{ ...request, token: "wrong" }, sender],
    [{ ...request, docsTab: "t.other" }, sender],
    [{ ...request, documentId: "other-doc" }, sender],
    [{ ...request, issuedAt: 0 }, sender],
    [{ ...request, text: "were\n" }, sender],
  ];
  for (const [input, source] of blocked)
    assert.equal((await native.message(input, source)).status, "unavailable");
  state.windowFocused = false;
  assert.equal((await native.message(request, sender)).status, "unavailable");
  assert.deepEqual(commands, []);
});

test("a focus change during attachment detaches before it can type into the other editor", async () => {
  const { native, commands, state, sender, connect } = browserFixture();
  const request = await connect();
  state.onAttach = () => { state.focused = false; };
  assert.equal((await native.message(request, sender)).status, "focus-changed");
  assert.deepEqual(commands, [["attach", 17], ["detach", 17]]);
});

test("removal sends one native Delete and a failed input is reported without a retry", async () => {
  const deletion = browserFixture();
  const request = { ...await deletion.connect(), text: "" };
  assert.equal((await deletion.native.message(request, deletion.sender)).status, "dispatched");
  assert.deepEqual(deletion.commands.map(item => [item[0], item[2]?.type]), [
    ["attach", undefined], ["Input.dispatchKeyEvent", "rawKeyDown"],
    ["Input.dispatchKeyEvent", "keyUp"], ["detach", undefined],
  ]);

  const failure = browserFixture();
  const other = await failure.connect();
  failure.state.onCommand = () => { throw new Error("Native edit timing unknown"); };
  assert.equal((await failure.native.message(other, failure.sender)).status, "unconfirmed");
  assert.equal((await failure.native.message(other, failure.sender)).status, "unavailable");
  assert.deepEqual(failure.commands.map(item => item[0]), ["attach", "Input.insertText", "detach"]);
});
