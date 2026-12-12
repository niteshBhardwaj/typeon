(() => {
  const maxLength = 4096;
  const maxMarkupNodes = 256;
  const maxMarkupDepth = 24;
  const protectedAutocomplete = /(?:password|one-time-code|^cc-|^transaction-)/;
  const ignored = "[inert],[hidden],[aria-hidden=true],[aria-readonly=true],[aria-disabled=true],[data-typeon-ignore]";
  const paragraphTags = new Set(["P", "DIV", "LI", "BLOCKQUOTE", "H1", "H2", "H3", "H4", "H5", "H6"]);
  const inlineTags = new Set(["A", "B", "CODE", "EM", "I", "MARK", "S", "SMALL", "SPAN", "STRONG", "SUB", "SUP", "U"]);
  const visibilityOptions = { opacityProperty: true, visibilityProperty: true, contentVisibilityAuto: true };
  const contentTypes = new Set(["text", "search"]);
  const gmailBody = '[contenteditable="true"][role="textbox"][aria-multiline="true"][g_editable="true"][aria-label="Message Body"]';
  const gmailExcluded = '[data-smartmail="gmail_signature"],.gmail_signature,.gmail_quote,.gmail_quote_container,' +
    '.gmail_attr,blockquote[type="cite"]';
  const gmailConfidential = '[data-confidential="true"],[data-confidential-mode="true"],[data-confidential-mode="enabled"],' +
    '[aria-pressed="true"][aria-label*="confidential mode" i],[aria-pressed="true"][data-tooltip*="confidential mode" i],.gmail_confidential';
  const slackInput = '[data-qa="message_input"]';
  const slackExcluded = '[contenteditable="false"],[data-mention-id],[data-qa="mention"],' +
    '[data-stringify-type="mention"],[data-stringify-type="emoji"],.ql-mention-blot,.ql-emoji-blot,img[data-emoji]';
  const scopeAttributes = ["data-draft-id", "data-message-id", "data-channel-id", "data-thread-ts",
    "aria-labelledby", "aria-controls", "id"];
  const settingKeys = ["desktopExcluded", "allowedOrigins", "excludedOrigins"];
  const managedKeys = ["excludedDomains", "redact", "block"];
  const blockedPolicy = { blocked: true, domains: [], redact: [], key: "blocked" };
  const patterns = {
    // Consume a whole candidate even without a valid domain. This avoids
    // retrying the same long token at every character on the editor thread.
    Email: /[\p{L}\p{N}!#$%&'*+/=?^_`{|}~.\-]+(@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+)?/gu,
    Phone: /(?<![\p{L}\p{N}])(?:\+[1-9](?:[ .-]?[0-9]){7,14}|(?:\+?1[ .-]?)?(?:\([0-9]{3}\)[ .-]?|[0-9]{3}[ .-]?)[0-9]{3}[ .-]?[0-9]{4})(?![\p{L}\p{N}])/gu,
    PaymentCard: /(?<![0-9])(?:[0-9][ \-\u00a0]?){12,18}[0-9](?![ \-\u00a0]?[0-9])/gu,
    UsSsn: /(?<![0-9])[0-9]{3}-[0-9]{2}-[0-9]{4}(?![0-9])/gu,
  };

  function getOrigin(url) {
    try {
      const value = new URL(url);
      return ["http:", "https:"].includes(value.protocol) && !value.username && !value.password ? value.origin : null;
    } catch {
      return null;
    }
  }

  function validSites({ allowedOrigins = [], excludedOrigins = [] }) {
    const list = sites => Array.isArray(sites) && sites.every(site => typeof site === "string");
    return list(allowedOrigins) && list(excludedOrigins);
  }

  function allowed(origin, settings) {
    return !!origin && managedAllows(origin, settings.managed) && settings.desktopExcluded === true &&
      validSites(settings) && settings.allowedOrigins?.includes(origin) === true && !settings.excludedOrigins?.includes(origin);
  }

  function canonicalDomain(name) {
    if (!/^[\p{L}\p{M}0-9.\u3002\uff0e\uff61-]+$/u.test(name)) throw new Error("Invalid domain rule.");
    const host = new URL("https://" + name).hostname.replace(/\.+$/, "");
    if (host.length > 253 || !/^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*$/.test(host))
      throw new Error("Invalid domain rule.");
    return host;
  }

  function managedPolicy(settings) {
    try {
      const { excludedDomains = [], redact = [], block = false } = settings;
      if (!Array.isArray(excludedDomains) || excludedDomains.length > 512 ||
          !Array.isArray(redact) || redact.some(item => typeof item !== "string" || !Object.hasOwn(patterns, item)) ||
          typeof block !== "boolean")
        return blockedPolicy;
      const domains = [...new Set(excludedDomains.map(value => {
        const rule = value.trim();
        return rule.startsWith("*.") ? "*." + canonicalDomain(rule.slice(2)) : canonicalDomain(rule);
      }))].sort();
      const kinds = [...new Set(redact)].sort();
      return { blocked: block, domains, redact: kinds, key: JSON.stringify([block, domains, kinds]) };
    } catch {
      return blockedPolicy;
    }
  }

  function managedAllows(origin, policy) {
    if (!policy) return true;
    if (policy.blocked) return false;
    if (!policy.domains.length) return true;
    try {
      const host = canonicalDomain(new URL(origin).hostname);
      return !policy.domains.some(rule => rule.startsWith("*.") ? host.endsWith(rule.slice(1)) : host === rule);
    } catch {
      return false;
    }
  }

  // A lost extension response must not keep review controls locked. This
  // limits the wait only. Callers must still guard writes after an await.
  async function withDeadline(pending, timeoutMs = 15_000) {
    let timeout;
    try {
      return await Promise.race([
        pending,
        new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error("No response")), timeoutMs); }),
      ]);
    } finally {
      clearTimeout(timeout);
    }
  }

  async function readSettings(api) {
    const local = await api.storage.local.get(settingKeys);
    if (!validSites(local)) throw new Error("Invalid site preferences");
    let raw = {};
    try {
      raw = await api.storage.managed.get(managedKeys);
    } catch (error) {
      // Firefox reports the absence of any managed-storage configuration as this error.
      if (error?.message !== "Managed storage manifest not found") return { ...local, managed: blockedPolicy };
    }
    return { ...local, managed: managedPolicy(raw) };
  }

  function redactText(text, kinds) {
    if (!kinds?.length) return { text, ranges: [] };
    const marked = new Uint8Array(text.length);
    for (const kind of kinds) {
      if (kind === "Email" && !text.includes("@")) continue;
      for (const match of text.matchAll(patterns[kind])) {
        if (kind === "Email" && !match[1]) continue;
        marked.fill(1, match.index, match.index + match[0].length);
      }
    }
    const ranges = [];
    const parts = [];
    let last = 0;
    for (let start = marked.indexOf(1); start >= 0;) {
      const next = marked.indexOf(0, start);
      const end = next < 0 ? text.length : next;
      ranges.push({ start, end });
      parts.push(text.slice(last, start), "█".repeat(end - start));
      last = end;
      start = marked.indexOf(1, end);
    }
    parts.push(text.slice(last));
    return { text: parts.join(""), ranges };
  }

  function safeSuggestions(result, original, ranges) {
    if (!Array.isArray(result?.suggestions)) return [];
    return result.suggestions.filter(item =>
      Number.isInteger(item?.start) && Number.isInteger(item.end) && item.start >= 0 &&
      item.end > item.start && item.end <= original.length &&
      characterBoundary(original, item.start) && characterBoundary(original, item.end) &&
      !ranges.some(range => item.start < range.end && item.end > range.start) &&
      original.slice(item.start, item.end) === item.original &&
      Array.isArray(item.replacements) && typeof item.replacements[0] === "string" &&
      !item.replacements[0].includes("█"))
      .map(item => ({ ...item, replacements: [...new Set(item.replacements.filter(value =>
        typeof value === "string" && value !== item.original && value.length <= maxLength &&
        !/[█\p{Cc}\p{Cs}\u2028\u2029]/u.test(value)))] }))
      .filter(item => item.replacements.length > 0);
  }

  function characterBoundary(text, index) {
    const before = text.charCodeAt(index - 1);
    const after = text.charCodeAt(index);
    return !(before >= 0xd800 && before <= 0xdbff && after >= 0xdc00 && after <= 0xdfff);
  }

  function hasProtectedAutocomplete(element) {
    return (element.getAttribute("autocomplete") ?? "").toLowerCase().split(/\s+/)
      .some(value => protectedAutocomplete.test(value));
  }

  function eligible(field) {
    if (!field?.isConnected || field.closest(ignored) || field.disabled || field.readOnly ||
        field.matches?.(":disabled") || hasProtectedAutocomplete(field) ||
        field.checkVisibility?.(visibilityOptions) === false)
      return false;
    if (field.tagName === "INPUT") return contentTypes.has(field.type);
    if (field.tagName === "TEXTAREA") return true;
    return field.isContentEditable && field.matches("[contenteditable]") &&
      !field.closest("[contenteditable=false]");
  }

  function editableMarkup(element, field) {
    return element.isContentEditable && !element.closest(ignored) && !hasProtectedAutocomplete(element) &&
      (element === field || !element.matches("[contenteditable]"));
  }

  function composerScope(document, origin, field) {
    const page = new URL(document.URL ?? origin);
    if (page.origin !== origin) return null;

    // Use the DNS name only to identify special hosts. Opt-ins still require
    // the exact serialized origin, including any trailing dot and port.
    const hostname = page.hostname.replace(/\.+$/, "");
    if (hostname === "mail.google.com") {
      if (page.protocol !== "https:" || !page.pathname.startsWith("/mail/") ||
          page.hash.startsWith("#settings") || !field.matches(gmailBody)) return null;
      const compose = field.closest('[data-draft-id],[role="dialog"]');
      if (!compose || compose === field || field.closest(gmailExcluded) ||
          compose.closest(gmailConfidential) || compose.querySelector(gmailConfidential))
        return null;
      const anchor = document.getSelection()?.focusNode;
      const anchorElement = anchor?.nodeType === 3 ? anchor.parentElement : anchor;
      if (!anchor || !field.contains(anchor) || anchorElement?.closest?.(gmailExcluded))
        return null;
      return { field, host: "gmail", compose, page: page.href, identity: composerIdentity(field, compose),
        excluded: gmailExcluded, manual: true };
    }

    if (hostname === "slack.com" || hostname.endsWith(".slack.com")) {
      if (page.origin !== "https://app.slack.com" || !page.pathname.startsWith("/client/") ||
          !field.matches('[contenteditable="true"][role="textbox"],.ql-editor[contenteditable="true"]'))
        return null;
      const compose = field.closest(slackInput);
      if (!compose || field.closest('[data-qa="message_editor"],[data-qa="message_edit"],.c-message_editor'))
        return null;
      return { field, host: "slack", compose, page: page.href, identity: composerIdentity(field, compose),
        excluded: slackExcluded };
    }

    return { field };
  }

  function composerIdentity(field, compose) {
    // Keep host identifiers inside this tab. Only the approved text is sent to the checker.
    const identifiers = [];
    let outer = 0;
    for (let element = field; element; element = element.parentElement) {
      for (const attribute of scopeAttributes) {
        const value = element.getAttribute(attribute);
        if (value) identifiers.push([attribute, value]);
      }
      if (element === compose || outer > 0) outer++;
      if (outer === 8) break;
    }
    return JSON.stringify(identifiers);
  }

  function reviewScope(document, origin, settings) {
    if (document.hidden || !document.hasFocus() || !allowed(origin, settings)) return null;
    const field = document.activeElement;
    if (!eligible(field) || field === document.documentElement) return null;
    return composerScope(document, origin, field);
  }

  function sameScope(before, after) {
    return !!before && !!after && before.field === after.field && before.host === after.host &&
      before.compose === after.compose && before.page === after.page && before.identity === after.identity;
  }

  function focusedRuns(document, scope, anchor) {
    const { field, excluded } = scope;
    let paragraph = anchor.parentElement;
    if (excluded && paragraph?.closest(excluded)) return null;
    while (paragraph && paragraph !== field && !paragraphTags.has(paragraph.tagName))
      paragraph = paragraph.parentElement;
    if (!paragraph || !field.contains(paragraph) || paragraph.checkVisibility?.(visibilityOptions) !== true)
      return null;
    for (let ancestor = paragraph; ancestor !== field; ancestor = ancestor.parentElement)
      if (!editableMarkup(ancestor, field)) return null;

    // First validate the structure without touching character data. A protected or unknown
    // descendant makes the block ineligible instead of joining text on either side of it.
    const nodes = [];
    let visited = 0;
    function scan(element, depth) {
      if (depth >= maxMarkupDepth) return false;
      for (const child of element.childNodes) {
        if (++visited > maxMarkupNodes) return false;
        if (child.nodeType === 3) {
          nodes.push(child);
          continue;
        }
        if (child.nodeType !== 1) return false;
        if (excluded && child.matches(excluded)) {
          nodes.push(null);
          continue;
        }
        if (!editableMarkup(child, field)) return false;
        if (child.tagName === "BR") {
          nodes.push(null);
          continue;
        }
        if (!inlineTags.has(child.tagName) || child.checkVisibility?.(visibilityOptions) !== true ||
            document.defaultView.getComputedStyle(child).display !== "inline" ||
            !scan(child, depth + 1))
          return false;
      }
      return true;
    }
    if (!scan(paragraph, 0)) return null;
    const caret = nodes.indexOf(anchor);
    if (caret < 0) return null;
    const first = caret === 0 ? 0 : nodes.lastIndexOf(null, caret - 1) + 1;
    const next = nodes.indexOf(null, caret);
    const line = nodes.slice(first, next < 0 ? undefined : next);
    let length = 0;
    const runs = [];
    for (const node of line) {
      const start = length;
      length += node.length;
      if (length > maxLength) return null;
      if (length > start) runs.push({ node, parent: node.parentElement, start, end: length });
    }
    return { ...scope, paragraph, runs, text: runs.map(run => run.node.data).join("") };
  }

  // Validate the current focus and opt-in before accessing any text property.
  function capture(document, origin, settings, requestedDraft = null) {
    const scope = reviewScope(document, origin, settings);
    if (!scope || scope.manual && !sameScope(requestedDraft, scope)) return null;
    const { field } = scope;

    if (field.tagName === "INPUT" || field.tagName === "TEXTAREA") {
      const value = field.value;
      if (value.length > maxLength || field.selectionStart === null) return null;
      const caret = field.selectionStart;
      const start = caret === 0 ? 0 : value.lastIndexOf("\n", caret - 1) + 1;
      const next = value.indexOf("\n", caret);
      return { ...scope, text: value.slice(start, next < 0 ? undefined : next), start };
    }

    const anchor = document.getSelection()?.focusNode;
    if (!anchor || anchor.nodeType !== 3 || !field.contains(anchor)) return null;
    return focusedRuns(document, scope, anchor);
  }

  function sameSnapshot(before, after) {
    if (!sameScope(before, after) || before.text !== after.text ||
        before.paragraph !== after.paragraph || before.start !== after.start)
      return false;
    return !before.runs || before.runs.length === after.runs?.length && before.runs.every((run, index) => {
      const next = after.runs[index];
      return run.node === next.node && run.parent === next.parent && run.start === next.start && run.end === next.end;
    });
  }

  function suggestionRange(document, snapshot, { start, end }) {
    const first = snapshot.runs?.find(run => start >= run.start && start < run.end);
    const last = snapshot.runs?.find(run => end > run.start && end <= run.end);
    if (!first || !last) return null;
    const range = document.createRange();
    range.setStart(first.node, start - first.start);
    range.setEnd(last.node, end - last.start);
    return range;
  }

  function nativeEditRange(document, snapshot, issue) {
    // Editing across runs or at a formatting boundary risks inheriting the neighboring style.
    const wording = issue.replacements[0];
    if (typeof wording !== "string" || issue.end <= issue.start ||
        (snapshot.host && snapshot.host !== "gmail") || snapshot.field.editContext ||
        /[\p{Cc}\u2028\u2029]/u.test(wording) ||
        !document.queryCommandSupported?.(wording === "" ? "delete" : "insertText"))
      return null;
    const run = snapshot.runs?.find(item => issue.start >= item.start && issue.end <= item.end);
    if (!run || run.parent.closest("a,code,[role=button],[role=link]")) return null;
    const plain = snapshot.runs.length === 1 && run.parent === snapshot.paragraph;
    if (!plain && (issue.start === run.start || issue.end === run.end)) return null;
    return suggestionRange(document, snapshot, issue);
  }

  globalThis.TypeOnBrowserPolicy = Object.freeze({
    allowed, capture, getOrigin, maxLength, settingKeys, managedKeys, managedPolicy, managedAllows,
    readSettings, withDeadline, redactText, safeSuggestions, reviewScope, sameScope, sameSnapshot, suggestionRange, nativeEditRange,
  });
})();
