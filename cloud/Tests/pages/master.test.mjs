// The master tool's page script (cloud/Master/pages/master.js) outside a browser. A page loads it
// as a plain script, so it is read here as text into a context of its own, with no document: its
// functions are defined and nothing is wired. Run by `just cloud-pages-test` and by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const source = readFileSync(new URL("../../Master/pages/master.js", import.meta.url), "utf8");
const page = vm.createContext({ atob, btoa });
vm.runInContext(source, page, { filename: "master.js" });
const plain = (value) => JSON.parse(JSON.stringify(value));

test("the break-glass's form sends the hours as a number to open, and the team and the person alone to end", () => {
  const fields = { team: "t", supportPerson: "p", hours: "4", reason: "Looking into a report of abuse" };
  assert.deepEqual(plain(page.breakGlassBody(fields, false)), { team: "t", supportPerson: "p", hours: 4, reason: "Looking into a report of abuse" });
  assert.deepEqual(plain(page.breakGlassBody(fields, true)), { team: "t", supportPerson: "p" });
});

test("a select's choices are each item's id, and its name, status and id as text", () => {
  assert.deepEqual(plain(page.choicesOf([{ id: "a", name: "<b>alpha</b>", status: "active" }, { id: "b", name: "Sam" }])), [
    { value: "a", text: "<b>alpha</b> (active) a" },
    { value: "b", text: "Sam b" },
  ]);
});

test("every write sends the page's own cookies, the write header and JSON, and follows no redirect", () => {
  const request = plain(page.requestOf({ token: "x" }));
  assert.equal(request.method, "POST");
  // The session's cookie and IAP's go with the page's requests: "omit" would sign nobody in.
  assert.equal(request.credentials, "same-origin");
  assert.deepEqual(request.headers, { "Content-Type": "application/json", "X-Inferno": "1" });
  assert.equal(request.body, '{"token":"x"}');
  assert.equal(request.cache, "no-store");
  // IAP's way to Google's sign-in is a redirect: the page says the service did not answer.
  assert.equal(request.redirect, "error");
});

test("the enrolment's token is read from the fragment, and nothing else is", () => {
  const token = "A".repeat(42) + "w";
  assert.equal(page.enrolmentToken("#enrol=" + token), token);
  for (const hash of ["", "#", "#enrol=", "#enrol=" + token + "x", "#enrol=" + token.slice(1), "#token=" + token, "#enrol=" + "+".repeat(43)]) {
    assert.equal(page.enrolmentToken(hash), null, hash);
  }
});

test("base64url goes both ways", () => {
  const bytes = Uint8Array.from([0, 1, 250, 251, 252, 253, 254, 255]);
  assert.equal(page.toBase64Url(bytes.buffer), "AAH6-_z9_v8");
  assert.deepEqual([...page.fromBase64Url("AAH6-_z9_v8")], [...bytes]);
});

test("the options in JSON become what the browser takes, where it cannot read them itself", () => {
  const created = page.creationOptions({ challenge: "AAE", user: { id: "Ag", name: "n", displayName: "n" }, excludeCredentials: [{ type: "public-key", id: "Aw" }] });
  assert.deepEqual([...created.challenge], [0, 1]);
  assert.deepEqual([...created.user.id], [2]);
  assert.deepEqual([...created.excludeCredentials[0].id], [3]);
  const asked = page.requestOptions({ challenge: "AAE", allowCredentials: [{ type: "public-key", id: "BA" }] });
  assert.deepEqual([...asked.challenge], [0, 1]);
  assert.deepEqual([...asked.allowCredentials[0].id], [4]);
  assert.deepEqual([...page.requestOptions({ challenge: "AAE" }).allowCredentials], []);
});

test("a credential is written as toJSON() writes it, or from its members", () => {
  assert.deepEqual(page.credentialJson({ toJSON: () => ({ id: "made" }) }), { id: "made" });
  const bytes = (n) => Uint8Array.from([n]).buffer;
  const registered = plain(
    page.credentialJson({
      id: "AQ",
      rawId: bytes(1),
      type: "public-key",
      authenticatorAttachment: "cross-platform",
      getClientExtensionResults: () => ({}),
      response: { clientDataJSON: bytes(2), attestationObject: bytes(3), getTransports: () => ["usb"] },
    }),
  );
  assert.deepEqual(registered.response, { clientDataJSON: "Ag", attestationObject: "Aw", transports: ["usb"] });
  const asserted = plain(
    page.credentialJson({
      id: "AQ",
      rawId: bytes(1),
      type: "public-key",
      response: { clientDataJSON: bytes(2), authenticatorData: bytes(4), signature: bytes(5), userHandle: bytes(6) },
    }),
  );
  assert.deepEqual(asserted.response, { clientDataJSON: "Ag", authenticatorData: "BA", signature: "BQ", userHandle: "Bg" });
});

const key = (place) => ({ place, createdAt: "2026-12-17T01:02:03Z", lastUsedAt: null });

test("with one key the home page asks for the second before anything else, and shows no team", () => {
  const view = plain(page.homeView({ name: "Operator", keys: [key(1)], secondKeyNeeded: true, teams: [{ name: "alpha", status: "active" }] }));
  assert.equal(view.notice, "Enrol your second security key before anything else. Keep the two apart.");
  assert.equal(view.teams, null);
  assert.equal(view.canAddKey, true);
  assert.match(view.keys[0], /^Key 1: enrolled .+, last used never$/);
});

test("with two keys the home page shows the teams, as text, and four keys are the most", () => {
  const view = plain(page.homeView({ name: "Operator", keys: [key(1), key(2)], secondKeyNeeded: false, teams: [{ name: "<b>alpha</b>", status: "active" }] }));
  assert.equal(view.notice, null);
  assert.deepEqual(view.teams, ["<b>alpha</b> (active)"]);
  assert.equal(page.homeView({ name: "O", keys: [key(1), key(2), key(3), key(4)], secondKeyNeeded: false, teams: [] }).canAddKey, false);
});

test("the page says what the tool asks", () => {
  const texts = vm.runInContext("texts", page);
  assert.equal(texts.touch, "Inferno Racing: operator. Touch your security key.");
  assert.equal(texts.secondKey, "Enrol your second security key before anything else. Keep the two apart.");
});

test("an action's line says what it was for, who asked, how it stands and how it ended, as text", () => {
  const action = { what: "Make the team <i>New</i>", operator: "Ada Operator", askedAt: "2026-12-17T01:02:03Z", stands: "running", outcome: null };
  assert.match(page.actionLine(action), /^Make the team <i>New<\/i>: asked by Ada Operator, .+; running$/);
  assert.match(page.actionLine({ ...action, stands: "ended", outcome: "make-team: made team 1." }), /; ended\. make-team: made team 1\.$/);
});

test("a form sends its fields by name, as typed", () => {
  assert.deepEqual(plain(page.fieldsOf([["name", "New Team"], ["email", "Owner@Example.com"]])), { name: "New Team", email: "Owner@Example.com" });
});

// Nothing is kept in the browser, no text is put in as markup, and the one request is post()'s.
test("the script names no storage, no markup and no other request", () => {
  for (const word of ["localStorage", "sessionStorage", "indexedDB", "document.cookie", "innerHTML", "outerHTML", "insertAdjacentHTML", "XMLHttpRequest", "sendBeacon", "WebSocket", "EventSource", 'credentials: "omit"']) {
    assert.ok(!source.includes(word), "master.js names " + word);
  }
  assert.equal(source.split("fetch(").length - 1, 1);
});
