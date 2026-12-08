import { createHash, timingSafeEqual } from "node:crypto";

export const accountId = /^[a-z0-9_-]{1,64}$/;

export function wordAccounts(accounts) {
  const hashes = new Map(Object.entries(accounts).map(([id, hash]) => {
    if (!accountId.test(id) || !/^[0-9a-f]{64}$/i.test(hash)) throw new Error("Invalid Word account configuration.");
    return [id, Buffer.from(hash, "hex")];
  }));

  function identity(authorization) {
    const match = /^Bearer ([a-z0-9_-]{1,64})\.([A-Za-z0-9_-]{43,128})$/.exec(authorization ?? "");
    if (!match) return null;
    const expected = hashes.get(match[1]);
    const digest = createHash("sha256").update(match[2]).digest();
    return expected && timingSafeEqual(digest, expected) ? match[1] : null;
  }

  return { hashes, identity };
}
