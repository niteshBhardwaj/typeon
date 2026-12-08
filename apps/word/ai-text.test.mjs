import assert from "node:assert/strict";
import test from "node:test";
import { checkAiText } from "./ai-text-pane.mjs";

test("checks the permitted tier before reading Word or sending a document snapshot", async () => {
  const controller = new AbortController();
  const calls = [];
  const denied = async (method, route) => {
    calls.push([method, route]);
    throw new Error("Restricted");
  };
  await assert.rejects(checkAiText("test", controller.signal, () => assert.fail("Word must not be read"),
    () => assert.fail("Reading phase must not start"), denied), /Restricted/);
  assert.deepEqual(calls, [["GET", "access"]]);
});

test("sends only the captured paragraph text and excludes verified deleted text", async () => {
  const controller = new AbortController();
  const scope = { paragraphs: [{ id: "3", text: "Keep removed here", deleted: { start: 5, end: 13 } }],
    skipped: 1, truncated: true };
  const request = async (method, route, authorization, signal, paragraphs) => {
    assert.equal(authorization, "test");
    assert.equal(signal, controller.signal);
    if (route === "access") return { tier: "individual" };
    assert.equal(method, "POST");
    assert.deepEqual(paragraphs, ["Keep  here"]);
    return { label: "abstained" };
  };
  const result = await checkAiText("test", controller.signal, current => {
    assert.equal(current(), true);
    return scope;
  }, () => {}, request);
  assert.equal(result.scope, scope);
  assert.deepEqual(result.result, { label: "abstained" });
});

test("abandoned permission checks and late estimates cannot publish results", async () => {
  for (const when of ["access", "estimate"]) {
    const controller = new AbortController();
    const request = async (_, route) => {
      if (route === when) controller.abort();
      return { label: "stronger" };
    };
    await assert.rejects(checkAiText("test", controller.signal, () => {
      assert.equal(when, "estimate");
      return { paragraphs: [{ text: "Sample" }] };
    }, () => {}, request), { name: "AbortError" });
  }
});
