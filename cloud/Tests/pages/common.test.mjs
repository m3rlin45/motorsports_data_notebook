import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";
import { identityPopup } from "./identity-popup.mjs";

const page = vm.createContext({ atob, btoa });
vm.runInContext(readFileSync(new URL("../../signin_web/common.js", import.meta.url), "utf8"), page, {
  filename: "common.js",
});

const sent = (credential) => JSON.parse(JSON.stringify(page.credentialJson(credential)));

const bytes = (...values) => Uint8Array.from(values).buffer;
const text = (buffer) => Buffer.from(buffer).toString("base64url");

const rawId = bytes(1, 2, 3, 4);
const clientData = bytes(5, 6, 7);
const attestation = bytes(8, 9, 10);
const authenticatorData = bytes(11, 12, 13);
const signature = bytes(14, 15, 16);
const userHandle = bytes(17, 18, 19);

const registered = {
  id: text(rawId),
  rawId: text(rawId),
  type: "public-key",
  authenticatorAttachment: "platform",
  response: { clientDataJSON: text(clientData), attestationObject: text(attestation), transports: ["hybrid", "internal"] },
  clientExtensionResults: { credProps: { rk: true } },
};
const asserted = {
  id: text(rawId),
  rawId: text(rawId),
  type: "public-key",
  authenticatorAttachment: "platform",
  response: {
    clientDataJSON: text(clientData),
    authenticatorData: text(authenticatorData),
    signature: text(signature),
    userHandle: text(userHandle),
  },
  clientExtensionResults: {},
};

function registration({ toJSON, extensions = true, transports = true } = {}) {
  const response = { clientDataJSON: clientData, attestationObject: attestation };
  if (transports) {
    response.getTransports = () => ["hybrid", "internal"];
  }
  return credential(response, { toJSON, extensions: extensions ? { credProps: { rk: true } } : null });
}

function assertion({ toJSON, handle = userHandle } = {}) {
  return credential({ clientDataJSON: clientData, authenticatorData, signature, userHandle: handle }, { toJSON, extensions: {} });
}

function credential(response, { toJSON, extensions }) {
  const made = { id: text(rawId), rawId, type: "public-key", authenticatorAttachment: "platform", response };
  if (extensions !== null) {
    made.getClientExtensionResults = () => extensions;
  }
  if (toJSON !== undefined) {
    made.toJSON = toJSON;
  }
  return made;
}

const needed = ["id", "type", "clientExtensionResults", "response"];
const neededOfRegistration = ["clientDataJSON", "attestationObject"];
const neededOfAssertion = ["clientDataJSON", "authenticatorData", "signature"];

function assertComplete(json, ofResponse) {
  for (const name of needed) {
    assert.ok(json[name] != null, `${name} is missing`);
  }
  for (const name of ofResponse) {
    assert.ok(json.response[name] != null, `response.${name} is missing`);
  }
}

const without = (json, ...names) => Object.fromEntries(Object.entries(json).filter(([name]) => !names.includes(name)));

test("a credential with no toJSON() is written from its own members", () => {
  assert.deepEqual(sent(registration()), registered);
  assert.deepEqual(sent(assertion()), asserted);
});

test("a complete toJSON() is sent exactly as it was written", () => {
  const browserRegistered = {
    ...registered,
    response: { ...registered.response, authenticatorData: text(authenticatorData), publicKeyAlgorithm: -7 },
  };
  const browserAsserted = without(asserted, "authenticatorAttachment");
  const made = registration({ toJSON: () => browserRegistered, extensions: false, transports: false });
  const got = assertion({ toJSON: () => browserAsserted, handle: bytes(99) });
  got.authenticatorAttachment = null;
  assert.equal(JSON.stringify(page.credentialJson(made)), JSON.stringify(browserRegistered));
  assert.equal(JSON.stringify(page.credentialJson(got)), JSON.stringify(browserAsserted));
});

test("a toJSON() that leaves out clientExtensionResults has them from the credential", () => {
  const json = sent(registration({ toJSON: () => without(registered, "clientExtensionResults") }));
  assert.deepEqual(json.clientExtensionResults, { credProps: { rk: true } });
  assert.deepEqual(json, registered);
  assertComplete(json, neededOfRegistration);

  const signedIn = sent(assertion({ toJSON: () => without(asserted, "clientExtensionResults") }));
  assert.deepEqual(signedIn, asserted);
  assertComplete(signedIn, neededOfAssertion);
});

test("a toJSON() that leaves out type and rawId, or a member of the response, has them from the credential", () => {
  const response = without(registered.response, "attestationObject");
  const json = sent(registration({ toJSON: () => ({ ...without(registered, "type", "rawId"), response }) }));
  assert.deepEqual(json, registered);

  const nulls = { ...asserted, type: null, response: { ...asserted.response, signature: null } };
  assert.deepEqual(sent(assertion({ toJSON: () => nulls })), asserted);
});

test("an assertion with a null user handle sends none, and never an empty one", () => {
  const noHandle = { ...asserted, response: without(asserted.response, "userHandle") };
  assert.deepEqual(sent(assertion({ handle: null })), noHandle);
  assert.deepEqual(sent(assertion({ toJSON: () => noHandle, handle: null })), noHandle);
  const nullHandle = { ...asserted, response: { ...asserted.response, userHandle: null } };
  assert.deepEqual(sent(assertion({ toJSON: () => nullHandle })), nullHandle);
  assertComplete(sent(assertion({ handle: null })), neededOfAssertion);
});

test("a stand-in with no getClientExtensionResults() and no getTransports() does not throw", () => {
  const plain = registration({ extensions: false, transports: false });
  const expected = { ...registered, response: without(registered.response, "transports"), clientExtensionResults: {} };
  assert.deepEqual(sent(plain), expected);

  const partial = registration({ toJSON: () => without(registered, "clientExtensionResults"), extensions: false, transports: false });
  assert.deepEqual(sent(partial), { ...registered, clientExtensionResults: {} });
  assertComplete(sent(partial), neededOfRegistration);
});

test("a stand-in whose members refuse to be read, as the browser's own prototype's do, does not throw", () => {
  const refuse = () => {
    throw new TypeError("'get authenticatorAttachment' called on an object that does not implement interface PublicKeyCredential.");
  };
  const response = { clientDataJSON: clientData, attestationObject: attestation };
  Object.defineProperty(response, "getTransports", { get: refuse });
  const standIn = {
    id: text(rawId),
    rawId,
    type: "public-key",
    response,
    getClientExtensionResults: refuse,
    toJSON: () => without(registered, "clientExtensionResults", "authenticatorAttachment", "response"),
  };
  Object.defineProperty(standIn, "authenticatorAttachment", { get: refuse });
  const json = sent(standIn);
  assert.deepEqual(json, {
    ...without(registered, "authenticatorAttachment"),
    response: { clientDataJSON: text(clientData), attestationObject: text(attestation) },
    clientExtensionResults: {},
  });
  assertComplete(json, neededOfRegistration);
});

test("a stand-in whose only toJSON() is the browser's, which refuses it, is written from its own members", () => {
  const refuse = () => {
    throw new TypeError("'toJSON' called on an object that does not implement interface PublicKeyCredential.");
  };
  const browsers = { toJSON: refuse, getClientExtensionResults: refuse };
  const own = { id: text(rawId), rawId, type: "public-key", authenticatorAttachment: "platform" };
  const made = Object.assign(Object.create(browsers), own, {
    response: Object.assign(Object.create({ getTransports: refuse }), { clientDataJSON: clientData, attestationObject: attestation }),
  });
  const json = sent(made);
  assert.deepEqual(json, { ...registered, response: without(registered.response, "transports"), clientExtensionResults: {} });
  assertComplete(json, neededOfRegistration);

  const got = Object.assign(Object.create(browsers), own, {
    response: { clientDataJSON: clientData, authenticatorData, signature, userHandle },
  });
  assert.deepEqual(sent(got), asserted);
});

const verifyOptions = {
  challenge: "AAAA", rpId: "example.com", userVerification: "required", timeout: 60000,
  allowCredentials: [{ id: "AQID", type: "public-key" }],
};
const settleVerification = () => new Promise((resolve) => setImmediate(resolve));

function verification({ provider, browser, open, beforeAsk, isCurrent, parse, fetch, ask, isAssertion, ready, answer } = {}) {
  const calls = [];
  const messages = [];
  const answers = [];
  const busy = [];
  const timers = new Map();
  let nextTimer = 0;
  let now = 0;
  let began = 0;
  class CredentialsContainer {}
  if (browser !== undefined) {
    CredentialsContainer.prototype.get = function (options) {
      calls.push({ kind: "browser", receiver: this, ...options });
      return browser();
    };
  }
  const credentials = Object.assign(new CredentialsContainer(), {
    get(options) {
      calls.push({ kind: "provider", receiver: this, ...options });
      return provider?.();
    },
  });
  const document = {};
  const check = identityPopup(document);
  const context = vm.createContext({
    atob, btoa, document, AbortController, navigator: { credentials }, window: { CredentialsContainer }, fetch,
    PublicKeyCredential: { parseRequestOptionsFromJSON: parse ?? ((options) => structuredClone(options)) },
    setTimeout: (run) => { timers.set(++nextTimer, run); return nextTimer; },
    clearTimeout: (id) => timers.delete(id),
    Date: class extends Date { static now() { return now; } },
  });
  vm.runInContext(readFileSync(new URL("../../signin_web/common.js", import.meta.url), "utf8"), context);
  const button = { textContent: "Delete my account", disabled: false, focusCount: 0, focus() { this.focusCount++; }, addEventListener() {} };
  const keeper = context.keepCeremony({
    button, beforeAsk, isCurrent, ask, isAssertion, ready, words: ["delete your account", "Deleting your account…"],
    open: () => open?.() ?? { id: `c-${++began}`, options: verifyOptions },
    report: (value) => messages.push(value),
    answer: (used, credential, attempt) => {
      answers.push({ used, credential });
      return answer?.(attempt);
    },
    busy: (value) => busy.push(value),
    messages: { cancelled: "Try again.", noPasskeys: "Try another browser.", pressAgain: "Select the button again." },
  });
  return { context, check, keeper, button, credentials, calls, messages, answers, busy, timers,
    setNow: (time) => { now = time; }, begins: () => began };
}

test("the popup opens before the request in the same click, and success runs the action once and closes it", async () => {
  const written = Promise.withResolvers();
  let stateAtRequest;
  const accepted = [];
  const flow = verification({
    provider: () => { stateAtRequest = flow.check.state; return assertion(); },
    answer: (attempt) => { accepted.push(attempt.accept()); return written.promise; },
  });
  await flow.keeper.renew();
  flow.keeper.press();
  assert.equal(stateAtRequest, "waiting");
  assert.equal(flow.check.title, "Checking your identity for security");
  assert.equal(flow.check.line, "Use your passkey to delete your account.");
  assert.equal(flow.check.announced, false, "Read as the focus enters the popup");
  flow.keeper.press();
  assert.equal(flow.calls.length, 1);

  await settleVerification();
  assert.deepEqual(accepted, [true]);
  assert.equal(flow.check.state, "accepted");
  assert.equal(flow.check.title, "Identity confirmed");
  assert.equal(flow.check.line, "Deleting your account…");
  assert.equal(flow.check.announced, true, "The focus stays, so the change is announced");
  flow.check.escape();
  assert.throws(() => flow.check.press("Cancel"), "The action was sent");
  assert.equal(flow.check.state, "accepted");
  written.resolve();
  await settleVerification();
  assert.equal(flow.check.open, false);
  assert.equal(flow.answers.length, 1);
  assert.deepEqual(flow.busy, [true, false]);
  assert.equal(flow.button.textContent, "Delete my account");
});

test("a canceled or failed check stays open and offers the same provider or another device, with the same options", async () => {
  for (const errorName of [null, "NotAllowedError", "Error", "UnknownError"]) {
    for (const [label, kind] of [["Try again", "provider"], ["Use another device", "browser"]]) {
      const found = assertion();
      const prepared = [];
      let requests = 0;
      const flow = verification({
        beforeAsk: (options, used) => prepared.push({ options, used }),
        provider() {
          if (++requests > 1) {
            return found;
          }
          return errorName === null ? null : Promise.reject(Object.assign(new Error(), { name: errorName }));
        },
        browser: () => found,
      });
      await flow.keeper.renew();
      flow.keeper.press();
      await settleVerification();
      assert.equal(flow.check.state, "failed");
      assert.equal(flow.check.title, "Identity check not finished");
      assert.equal(flow.check.announced, true);
      assert.match(flow.check.line, errorName?.endsWith("Error") && errorName !== "NotAllowedError" ? /didn’t complete/ : /^Try again\.$/);
      assert.equal(flow.button.textContent, "Delete my account");
      assert.deepEqual(flow.busy, [true], "The page stays guarded while the popup is open");
      assert.deepEqual(flow.calls[0].publicKey, verifyOptions);
      assert.equal(flow.answers.length, 0);

      flow.check.press(label);
      assert.equal(flow.check.state, "waiting");
      assert.equal(flow.check.title, "Checking your identity for security");
      assert.equal(flow.check.announced, false, "Read as the focus moves from the button");
      assert.deepEqual(flow.calls.map((call) => call.kind), ["provider", kind]);
      assert.equal(flow.calls[1].receiver, flow.credentials);
      assert.equal(prepared[1].used, prepared[0].used);
      assert.equal(prepared[1].options, flow.calls[1].publicKey);
      assert.deepEqual(structuredClone(flow.calls[1].publicKey),
        kind === "browser" ? { ...verifyOptions, hints: ["security-key", "hybrid"] } : verifyOptions);
      await settleVerification();
      assert.equal(flow.check.open, false);
      assert.deepEqual(flow.answers.map(({ credential }) => credential), [found]);
    }
  }
});

test("Cancel and Escape leave the action undone, abort the request, ignore a late credential and return the focus", async () => {
  for (const close of [(flow) => flow.check.press("Cancel"), (flow) => flow.check.escape()]) {
    const pending = Promise.withResolvers();
    const flow = verification({ provider: () => pending.promise });
    await flow.keeper.renew();
    flow.keeper.press();
    close(flow);
    assert.equal(flow.check.open, false);
    assert.equal(flow.calls[0].signal.aborted, true);
    assert.equal(flow.button.focusCount, 1);
    assert.equal(flow.button.disabled, false);
    assert.deepEqual(flow.busy, [true, false]);
    flow.keeper.press();
    pending.resolve(assertion());
    await settleVerification();
    assert.equal(flow.calls.length, 2, "The button works again at once");
    assert.deepEqual(flow.answers.map(({ used }) => used.id), ["c-1"], "Only the second press is answered");
  }
});

test("the closing popup returns the focus to the element that opened it, unless the page moved it", async () => {
  for (const moved of [false, true]) {
    const opener = { focusCount: 0, focus() { this.focusCount++; } };
    const flow = verification({
      provider: () => assertion(),
      answer: () => { if (moved) { flow.context.document.activeElement = {}; } },
    });
    flow.context.document.activeElement = opener;
    await flow.keeper.renew();
    flow.keeper.press();
    await settleVerification();
    assert.equal(flow.check.open, false);
    assert.equal(opener.focusCount, moved ? 0 : 1);
  }
});

test("canceling while the credential is being checked stops the action", async () => {
  const checking = Promise.withResolvers();
  const accepted = [];
  const flow = verification({
    provider: () => assertion(),
    answer: async (attempt) => { await checking.promise; accepted.push(attempt.accept()); },
  });
  await flow.keeper.renew();
  flow.keeper.press();
  await settleVerification();
  assert.equal(flow.check.state, "waiting");
  flow.check.press("Cancel");
  checking.resolve();
  await settleVerification();
  assert.deepEqual(accepted, [false]);
  assert.equal(flow.check.open, false);
  assert.equal(flow.begins(), 2, "The used ceremony is replaced");
  assert.equal(flow.button.disabled, false);
  assert.equal(flow.button.focusCount, 1);
});

test("a page that renews after a server refusal closes the popup without waiting for the new ceremony", async () => {
  const opening = Promise.withResolvers();
  let requests = 0;
  const flow = verification({
    open: () => ++requests === 1 ? { id: "old", options: verifyOptions } : opening.promise,
    provider: () => assertion(), answer: () => flow.keeper.renew(),
  });
  await flow.keeper.renew();
  flow.keeper.press();
  await settleVerification();
  assert.equal(flow.check.open, false);
  assert.deepEqual(flow.busy, [true, false]);
  opening.resolve({ id: "new", options: verifyOptions });
  await settleVerification();
  assert.equal(flow.button.disabled, false);
  assert.equal(flow.button.focusCount, 1);
});

test("a browser with no chooser for another device says so and still offers the usual provider", async () => {
  const flow = verification({ provider: () => null });
  await flow.keeper.renew();
  flow.keeper.press();
  await settleVerification();
  flow.check.press("Use another device");
  assert.match(flow.check.line, /can’t open a prompt for another device/);
  flow.check.press("Try again");
  assert.deepEqual(flow.calls.map(({ kind }) => kind), ["provider", "provider"]);
  await settleVerification();
});

test("unsupported, security and option parsing failures are said in the popup", async () => {
  for (const name of ["NotSupportedError", "SecurityError", "TypeError"]) {
    const fail = () => { throw Object.assign(new Error(), { name }); };
    const flow = verification(name === "TypeError" ? { parse: fail } : { provider: fail });
    await flow.keeper.renew();
    flow.keeper.press();
    await settleVerification();
    assert.equal(flow.check.state, "failed");
    assert.equal(flow.check.line, name === "NotSupportedError" ? "Try another browser." : "Passkey verification didn’t complete. Try again.");
    flow.check.press("Cancel");
    assert.equal(flow.button.disabled, false);
    assert.equal(flow.answers.length, 0);
  }
});

test("reset closes the popup and ignores an earlier preparation and a late credential", async () => {
  const opening = Promise.withResolvers();
  const pending = Promise.withResolvers();
  let requests = 0;
  const flow = verification({
    open: () => ++requests === 1 ? opening.promise : { id: "new", options: verifyOptions },
    provider: () => pending.promise,
  });
  const first = flow.keeper.renew();
  flow.keeper.reset();
  opening.resolve({ id: "old", options: verifyOptions });
  await first;
  assert.equal(flow.button.disabled, true);
  assert.equal(flow.timers.size, 0);
  flow.keeper.press();
  assert.equal(flow.calls.length, 0);
  assert.equal(requests, 1);

  await flow.keeper.renew();
  flow.keeper.press();
  flow.keeper.reset();
  assert.equal(flow.check.open, false);
  assert.deepEqual(flow.busy, [true, false]);
  assert.equal(flow.timers.size, 0);
  pending.resolve(assertion());
  await settleVerification();
  assert.deepEqual(flow.busy, [true, false]);
  assert.equal(flow.answers.length, 0);
  assert.equal(flow.button.disabled, true);
});

test("a retry whose ceremony expired prepares a new one and requires a separate press", async () => {
  const flow = verification({ provider: () => null, browser: () => assertion() });
  await flow.keeper.renew();
  flow.keeper.press();
  await settleVerification();
  flow.setNow(4 * 60 * 1000);
  flow.check.press("Use another device");
  await settleVerification();
  assert.equal(flow.begins(), 2);
  assert.deepEqual(flow.calls.map(({ kind }) => kind), ["provider"]);
  assert.equal(flow.check.state, "failed");
  flow.check.press("Use another device");
  await settleVerification();
  assert.equal(flow.answers[0].used.id, "c-2");
});
