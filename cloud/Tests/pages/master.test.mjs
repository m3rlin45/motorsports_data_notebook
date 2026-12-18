// The master tool's page script (cloud/Master/pages/master.js) outside a browser. A page loads it
// as a plain script, so it is read here as text into a context of its own, with no document: its
// functions are defined and nothing is wired. Run by `just cloud-pages-test` and by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const source = readFileSync(new URL("../../Master/pages/master.js", import.meta.url), "utf8");
const page = vm.createContext({ crypto: globalThis.crypto });
vm.runInContext(source, page, { filename: "master.js" });

// Authenticator data of 37 bytes: 32 of the relying party's hash, the flags, a counter of 4.
const data = (flags) => {
  const bytes = new Uint8Array(37);
  bytes[32] = flags;
  return bytes.buffer;
};

test("the flags are read from the byte after the relying party's hash", () => {
  assert.deepEqual({ ...page.flagsOf(data(0x01 | 0x04)) }, { userPresent: true, userVerified: true, backupEligible: false, backedUp: false });
  assert.deepEqual({ ...page.flagsOf(data(0x01 | 0x08 | 0x10)) }, { userPresent: true, userVerified: false, backupEligible: true, backedUp: true });
});

test("the credential is this host's, a hardware key's, with the user verified and nothing kept on the key", () => {
  const options = page.creationOptions("master-1.asia-northeast1.run.app");
  assert.equal(options.rp.id, "master-1.asia-northeast1.run.app");
  assert.equal(options.authenticatorSelection.userVerification, "required");
  assert.equal(options.authenticatorSelection.authenticatorAttachment, "cross-platform");
  assert.equal(options.authenticatorSelection.residentKey, "discouraged");
  assert.equal(options.authenticatorSelection.requireResidentKey, false);
  assert.equal(options.attestation, "none");
  assert.equal(options.challenge.length, 32);
});

test("each check has a challenge and a user of its own", () => {
  const one = page.creationOptions("h");
  const two = page.creationOptions("h");
  assert.notDeepEqual([...one.challenge], [...two.challenge]);
  assert.notDeepEqual([...one.user.id], [...two.user.id]);
});

// The page stores nothing and sends nothing: no storage, cookie or request of any kind is named.
test("the script names no storage, no cookie and no request", () => {
  for (const word of ["localStorage", "sessionStorage", "indexedDB", "document.cookie", "fetch(", "XMLHttpRequest", "sendBeacon", "WebSocket", "EventSource"]) {
    assert.ok(!source.includes(word), "master.js names " + word);
  }
});
