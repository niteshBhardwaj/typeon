const maxBytes = 256 * 1024;

export function guideProxy(origin, resource = "style-guides") {
  if (!["style-guides", "knowledge"].includes(resource)) throw new Error("Unsupported account resource.");
  const prefix = "/api/" + resource + "/";
  const endpoint = new URL(origin);
  if (!(endpoint.protocol === "https:" || (endpoint.protocol === "http:" &&
      ["127.0.0.1", "localhost", "[::1]"].includes(endpoint.hostname))) || endpoint.username ||
      endpoint.password || endpoint.pathname !== "/" || endpoint.search || endpoint.hash) {
    throw new Error("Configure an HTTPS guide origin or a loopback development service.");
  }
  const headers = { "Cache-Control": "no-store", "Content-Type": "application/json; charset=utf-8",
    "X-Content-Type-Options": "nosniff", "Referrer-Policy": "no-referrer" };
  return async (request, response, path) => {
    if (request.method !== "GET") return false;
    if (path === prefix + "config") {
      response.writeHead(200, headers).end("{}");
      return true;
    }
    if (!path.startsWith(prefix + "accounts/")) return false;
    const account = path.slice((prefix + "accounts/").length);
    if (!/^[a-z0-9_-]{1,64}$/.test(account) ||
        !/^Bearer [A-Za-z0-9_-]{43,128}$/.test(request.headers.authorization ?? "")) {
      response.writeHead(401, headers).end();
      return true;
    }
    try {
      const api = new URL("/v1/" + resource + "/" + account, endpoint);
      const reply = await fetch(api, { headers: { Authorization: request.headers.authorization },
        redirect: "error", signal: AbortSignal.timeout(2500) });
      if (!reply.ok) {
        await reply.body?.cancel();
        response.writeHead([401, 403, 404].includes(reply.status) ? reply.status : 503, headers).end();
        return true;
      }
      let size = 0;
      const parts = [];
      for await (const part of reply.body) {
        size += part.length;
        if (size > maxBytes) throw new Error("Oversized account resource.");
        parts.push(part);
      }
      response.writeHead(200, headers).end(Buffer.concat(parts));
    } catch {
      response.writeHead(503, headers).end();
    }
    return true;
  };
}
