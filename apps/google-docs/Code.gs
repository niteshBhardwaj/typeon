/** @OnlyCurrentDoc */

const MAX_SELECTION = 4096;

function onOpen() {
  DocumentApp.getUi().createMenu("TypeOn").addItem("Review selected text", "showTypeOnReview").addToUi();
}

function showTypeOnReview() {
  const sidebar = HtmlService.createHtmlOutputFromFile("Sidebar").setTitle("TypeOn Review");
  DocumentApp.getUi().showSidebar(sidebar);
}

function readTypeOnSelection() {
  const scope = currentSelection_();
  if (!scope.text?.trim()) return { status: scope.status ?? "empty" };
  return { status: "ready", text: scope.text, review: reviewScope_(scope, scope.start, scope.end, scope.text) };
}

function selectTypeOnCorrection(review, activeKey, start, end) {
  const target = checkedCorrection_(review, activeKey, start, end);
  return target.status ? { status: target.status } : selectCorrection_(target, "selected");
}

function prepareTypeOnCorrection(review, activeKey, start, end, replacement) {
  const target = prepareTarget_(review, activeKey, start, end, replacement);
  return target.status ? { status: target.status } : selectCorrection_(target, "prepared");
}

function typeOnDocumentTarget() {
  return activeDocumentTarget_()?.identity ?? null;
}

function prepareTypeOnNativeCorrection(review, activeKey, start, end, replacement) {
  const target = prepareTarget_(review, activeKey, start, end, replacement);
  if (target.status) return { status: target.status };
  const { scope, from, to } = target;
  const result = selectCorrection_(target, "prepared");
  return { ...result, edit: {
    document: scope.document.getId(), tab: scope.tab.getId(), path: scope.path, from, to,
    inserted: replacement.length, before: digest_(scope.elementText),
    after: digest_(scope.elementText.slice(0, from) + replacement + scope.elementText.slice(to)),
    formatting: formattingDigest_(scope.element, from - 1),
  } };
}

function verifyTypeOnNativeSelection(edit, key) {
  const scope = currentSelection_();
  if (!scope.text || !validNativeEdit_(edit) || !nativeIdentityMatches_(edit, scope.document, scope.tab) ||
      JSON.stringify(scope.path) !== JSON.stringify(edit.path) || scope.start !== edit.from || scope.end !== edit.to ||
      reviewScope_(scope, scope.start, scope.end, scope.text).key !== key || digest_(scope.elementText) !== edit.before ||
      !supportsNativeCorrection_({ scope, from: edit.from, to: edit.to }) ||
      formattingDigest_(scope.element, edit.from - 1) !== edit.formatting)
    return { status: "changed" };
  return { status: "ready" };
}

function confirmTypeOnNativeCorrection(edit) {
  const target = activeDocumentTarget_();
  if (!validNativeEdit_(edit) || !target || !nativeIdentityMatches_(edit, target.document, target.tab))
    return { status: "changed" };
  let element = target.tab.asDocumentTab().getBody();
  for (const index of edit.path) {
    if (typeof element.getNumChildren !== "function" || index >= element.getNumChildren())
      return { status: "changed" };
    element = element.getChild(index);
  }
  if (element.getType() !== DocumentApp.ElementType.TEXT) return { status: "changed" };
  element = element.asText();
  const elementText = element.getText();
  const digest = digest_(elementText);
  if (digest === edit.before) return { status: "pending" };
  if (digest !== edit.after ||
      !supportsNativeCorrection_({ scope: { element, elementText }, from: edit.from, to: edit.from + edit.inserted }) ||
      formattingDigest_(element, edit.from - 1) !== edit.formatting)
    return { status: "changed" };
  return { status: "applied" };
}

function prepareTarget_(review, activeKey, start, end, replacement) {
  if (typeof replacement !== "string" || replacement.length > MAX_SELECTION ||
      /[\p{Cc}\p{Cs}\u2028\u2029]/u.test(replacement))
    return { status: "invalid" };
  const target = checkedCorrection_(review, activeKey, start, end);
  if (target.status) return { status: target.status };
  if (replacement === target.text) return { status: "invalid" };
  if (!supportsNativeCorrection_(target)) return { status: "formatting" };
  return target;
}

function activeDocumentTarget_() {
  const document = DocumentApp.getActiveDocument();
  const tab = document && document.getActiveTab();
  return tab && { document, tab, identity: { documentId: document.getId(), docsTab: tab.getId() } };
}

function nativeIdentityMatches_(edit, document, tab) {
  return edit.document === document.getId() && edit.tab === tab.getId();
}

function validNativeEdit_(edit) {
  return edit && typeof edit.document === "string" && typeof edit.tab === "string" &&
    Array.isArray(edit.path) && edit.path.length > 0 && edit.path.length <= 32 &&
    edit.path.every(index => Number.isSafeInteger(index) && index >= 0) &&
    validSpan_(edit.from, edit.to, Number.MAX_SAFE_INTEGER) && edit.from > 0 &&
    Number.isSafeInteger(edit.inserted) && edit.inserted >= 0 && edit.inserted <= MAX_SELECTION &&
    [edit.before, edit.after, edit.formatting].every(validSelectionKey_);
}

function formattingDigest_(element, offset) {
  const style = element.getAttributes(offset);
  return digest_(JSON.stringify(Object.keys(style).sort().map(name => [name, style[name]])));
}

function checkedCorrection_(review, activeKey, start, end) {
  if (!review || typeof review !== "object" || !validSelectionKey_(review.key) || !validSelectionKey_(activeKey) ||
      !validSpan_(review.start, review.end, Number.MAX_SAFE_INTEGER) || review.end - review.start > MAX_SELECTION ||
      !validSpan_(start, end, review.end - review.start))
    return { status: "invalid" };

  const scope = currentSelection_();
  if (!scope.text || review.end > scope.elementText.length ||
      (review.key !== activeKey && (scope.start < review.start || scope.end > review.end)))
    return { status: "changed" };
  const original = scope.elementText.slice(review.start, review.end);
  if (reviewScope_(scope, scope.start, scope.end, scope.text).key !== activeKey ||
      reviewScope_(scope, review.start, review.end, original).key !== review.key ||
      !utf16Boundary_(original, start) || !utf16Boundary_(original, end))
    return { status: "changed" };

  const from = review.start + start;
  const to = review.start + end;
  return { scope, from, to, text: original.slice(start, end) };
}

function supportsNativeCorrection_({ scope, from, to }) {
  // Keep a character of the same formatting on both sides of the native edit.
  return from > 0 && to < scope.elementText.length &&
    !/[\r\n\u2028\u2029]/.test(scope.elementText.slice(from - 1, to + 1)) &&
    !scope.element.getLinkUrl(from) &&
    !scope.element.getTextAttributeIndices().some(index => index >= from && index <= to);
}

function selectCorrection_({ scope, from, to, text }, status) {
  const range = scope.tab.asDocumentTab().newRange().addElement(scope.element, from, to - 1).build();
  scope.document.setSelection(range);
  return { status, key: reviewScope_(scope, from, to, text).key };
}

function currentSelection_() {
  const document = DocumentApp.getActiveDocument();
  const tab = document && document.getActiveTab();
  const selection = tab && document.getSelection();
  if (!selection) return { status: "empty" };
  const ranges = selection.getRangeElements();
  if (ranges.length !== 1) return { status: "unsupported" };

  const range = ranges[0];
  let element = range.getElement();
  const types = DocumentApp.ElementType;
  if (!range.isPartial() && (element.getType() === types.PARAGRAPH || element.getType() === types.LIST_ITEM) &&
      element.getNumChildren() === 1)
    element = element.getChild(0);
  if (element.getType() !== types.TEXT) return { status: "unsupported" };
  element = element.asText();
  if (![types.PARAGRAPH, types.LIST_ITEM].includes(element.getParent()?.getType()))
    return { status: "unsupported" };

  const path = bodyPath_(element, types);
  if (!path) return { status: "unsupported" };
  const partial = range.isPartial();
  const start = partial ? range.getStartOffset() : 0;
  const endOffset = partial ? range.getEndOffsetInclusive() + 1 : null;
  if (partial && !validSpan_(start, endOffset, Number.MAX_SAFE_INTEGER)) return { status: "unsupported" };
  if (partial && endOffset - start > MAX_SELECTION) return { status: "too_long" };

  const elementText = element.getText();
  const end = endOffset ?? elementText.length;
  if (end === start) return { status: "empty" };
  if (end - start > MAX_SELECTION) return { status: "too_long" };
  if (!validSpan_(start, end, elementText.length) || !utf16Boundary_(elementText, start) || !utf16Boundary_(elementText, end))
    return { status: "unsupported" };
  const text = elementText.slice(start, end);
  return { document, tab, element, elementText, path, start, end, text };
}

function bodyPath_(element, types) {
  const containers = new Set([types.PARAGRAPH, types.LIST_ITEM, types.TABLE_CELL, types.TABLE_ROW, types.TABLE, types.BODY_SECTION]);
  const path = [];
  for (let ancestor = element.getParent(); ancestor; ancestor = element.getParent()) {
    const type = ancestor.getType();
    if (!containers.has(type)) return null;
    const index = ancestor.getChildIndex(element);
    if (index < 0) return null;
    path.push(index);
    if (type === types.BODY_SECTION) return path.reverse();
    element = ancestor;
  }
  return null;
}

function reviewScope_(scope, start, end, text) {
  const identity = JSON.stringify([scope.document.getId(), scope.tab.getId(), scope.path, start, end, text]);
  return { start, end, key: digest_(identity) };
}

function digest_(value) {
  const digest = Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, value, Utilities.Charset.UTF_8);
  return Utilities.base64EncodeWebSafe(digest).replace(/=+$/, "");
}

function validSelectionKey_(key) {
  return typeof key === "string" && /^[A-Za-z0-9_-]{43}$/.test(key);
}

function validSpan_(start, end, length) {
  return Number.isSafeInteger(start) && Number.isSafeInteger(end) && start >= 0 && end > start && end <= length;
}

function utf16Boundary_(text, index) {
  return index === 0 || index === text.length ||
    !(text.charCodeAt(index - 1) >= 0xD800 && text.charCodeAt(index - 1) <= 0xDBFF &&
      text.charCodeAt(index) >= 0xDC00 && text.charCodeAt(index) <= 0xDFFF);
}
