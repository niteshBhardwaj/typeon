// Preload only in the isolated Node suite. Fail before a web request or a
// TCP listener if a test changes names or a fixture loses its mock.
import { Server, Socket } from "node:net";

function blocked() {
  throw new Error("Network access is disabled for the offline TypeOn checks");
}
globalThis.fetch = blocked;
Server.prototype.listen = blocked;
Socket.prototype.connect = blocked;
