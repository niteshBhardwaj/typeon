// Test preload for the integration suite. Only the synthetic services bound to
// the IPv4 loopback address may be used. Keep offline-guard.mjs for unit tests.
import { Server, Socket } from "node:net";

function checkHost(host) {
  if (host !== "127.0.0.1") throw new Error("TypeOn integration tests require explicit loopback addresses");
}

const listen = Server.prototype.listen;
Server.prototype.listen = function (...args) {
  checkHost(typeof args[0] === "object" ? args[0]?.host : args[1]);
  return listen.apply(this, args);
};

const connect = Socket.prototype.connect;
Socket.prototype.connect = function (...args) {
  // Node also passes a normalized [options, callback] pair internally.
  const options = Array.isArray(args[0]) ? args[0][0] : args[0];
  checkHost(typeof options === "object" ? options?.host : args[1]);
  return connect.apply(this, args);
};

const request = globalThis.fetch;
globalThis.fetch = (input, init) => {
  checkHost(new URL(input instanceof Request ? input.url : input).hostname);
  return request(input, init);
};
