import { allowsAuthorship } from "./managed-authorship.mjs";

export function managedAuthorshipLookup(origin, fetchPolicy = fetch) {
  const endpoint = new URL(origin);
  if (!(endpoint.protocol === "https:" || (endpoint.protocol === "http:" &&
      ["localhost", "127.0.0.1", "[::1]"].includes(endpoint.hostname))) || endpoint.username ||
      endpoint.password || endpoint.pathname !== "/" || endpoint.search || endpoint.hash) {
    throw new Error("Configure an HTTPS managed policy origin or isolated loopback service.");
  }
  return async authorization => {
    const credentials = /^Bearer ([a-z0-9_-]{1,64})\.([A-Za-z0-9_-]{43,128})$/.exec(authorization ?? "");
    if (!credentials) return null;
    const [, account, key] = credentials;
    const reply = await fetchPolicy(new URL("/v1/managed-policy/" + account, endpoint), {
      headers: { Authorization: "Bearer " + key }, redirect: "error", signal: AbortSignal.timeout(2500),
    });
    if (reply.status >= 500) throw new Error("Work policy unavailable.");
    if (!reply.ok) {
      await reply.body?.cancel();
      return null;
    }
    const policy = await reply.json();
    return allowsAuthorship(policy, account) ? policy : null;
  };
}
