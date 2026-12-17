// Loopback fixture for Test-Sync.ps1. Never store or log submitted text.
import { createServer } from "node:http";

const key = process.env.TYPEON_TEST_PROVIDER_KEY;
if (!key) throw new Error("Missing test key");
let calls = 0;
const server = createServer(async (request, response) => {
    if (request.headers.authorization !== "Bearer " + key) return response.writeHead(401).end();
    if (request.method === "GET" && request.url === "/count")
        return response.writeHead(200, { "Content-Type": "application/json" }).end(String(calls));
    calls++;
    try {
        let body = "";
        request.setEncoding("utf8");
        for await (const chunk of request) {
            body += chunk;
            if (body.length > 32768) return response.writeHead(413).end();
        }
        const { schemaVersion, contextId, requestId, revision, operation, passage, instruction } = JSON.parse(body);
        if (request.method !== "POST" || request.url !== "/preview" || operation !== "chat" ||
            passage !== "" || instruction !== "Contact " + "\u2588".repeat("writer@example.org".length))
            return response.writeHead(400).end();
        response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify({
            schemaVersion, contextId, requestId, revision, alternatives: ["Synthetic reply"]
        }));
    } catch {
        response.writeHead(400).end();
    }
});
server.listen(0, "127.0.0.1", () => console.log("http://127.0.0.1:" + server.address().port));
