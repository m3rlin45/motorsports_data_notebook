import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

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

function verification({ provider, browser, open, beforeAsk, isCurrent, retryLabel, parse, fetch, ask, isAssertion, ready } = {}) {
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
  const context = vm.createContext({
    atob, btoa, navigator: { credentials }, window: { CredentialsContainer }, fetch,
    PublicKeyCredential: { parseRequestOptionsFromJSON: parse ?? ((options) => structuredClone(options)) },
    setTimeout: (run) => { timers.set(++nextTimer, run); return nextTimer; },
    clearTimeout: (id) => timers.delete(id),
    Date: class extends Date { static now() { return now; } },
  });
  vm.runInContext(readFileSync(new URL("../../signin_web/common.js", import.meta.url), "utf8"), context);
  const button = { textContent: "Delete my account", disabled: false, addEventListener() {} };
  const keeper = context.keepCeremony({
    button, beforeAsk, isCurrent, retryLabel, ask, isAssertion, ready,
    open: () => open?.() ?? { id: `c-${++began}`, options: verifyOptions },
    report: (value) => messages.push(value),
    answer: (used, credential) => answers.push({ used, credential }),
    busy: (value) => busy.push(value),
    messages: { cancelled: "Try again.", noPasskeys: "Try another browser.", pressAgain: "Select the button again." },
  });
  return { context, keeper, button, credentials, calls, messages, answers, busy, timers,
    setNow: (time) => { now = time; }, begins: () => began };
}

test("provider cancellation and provider errors offer an explicit native verification with the same options", async () => {
  for (const errorName of [null, "NotAllowedError", "Error", "UnknownError"]) {
    const found = assertion();
    const prepared = [];
    const flow = verification({
      retryLabel: "Try another device to delete account",
      beforeAsk: (options, used) => prepared.push({ options, used }),
      provider() {
        if (errorName !== null) {
          return Promise.reject(Object.assign(new Error(), { name: errorName }));
        }
        return null;
      },
      browser: () => found,
    });
    await flow.keeper.renew();
    flow.keeper.press();
    assert.deepEqual(flow.calls.map(({ kind }) => kind), ["provider"]);
    await settleVerification();
    assert.equal(flow.button.textContent, "Try another device to delete account");
    assert.deepEqual(flow.calls[0].publicKey, verifyOptions);
    assert.equal(flow.answers.length, 0);

    flow.keeper.press();
    assert.deepEqual(flow.calls.map(({ kind }) => kind), ["provider", "browser"]);
    assert.equal(flow.calls[1].receiver, flow.credentials);
    assert.equal(prepared[1].used, prepared[0].used);
    assert.equal(prepared[1].options, flow.calls[1].publicKey);
    assert.deepEqual(structuredClone(flow.calls[1].publicKey), { ...verifyOptions, hints: ["security-key", "hybrid"] });
    await settleVerification();
    assert.equal(flow.button.textContent, "Delete my account");
    assert.deepEqual(flow.answers.map(({ credential }) => credential), [found]);
  }
});

test("an unavailable or canceled native prompt leaves the original provider available", async () => {
  for (const browser of [undefined, () => null]) {
    const flow = verification({ provider: () => null, browser });
    await flow.keeper.renew();
    flow.keeper.press();
    await settleVerification();
    flow.keeper.press();
    await settleVerification();
    assert.equal(flow.button.textContent, "Delete my account");
    assert.equal(flow.answers.length, 0);
    flow.keeper.press();
    assert.deepEqual(flow.calls.map(({ kind }) => kind), browser ? ["provider", "browser", "provider"] : ["provider", "provider"]);
    await settleVerification();
  }
});

test("unsupported, security and option parsing failures preserve the normal action", async () => {
  for (const name of ["NotSupportedError", "SecurityError", "TypeError"]) {
    const fail = () => { throw Object.assign(new Error(), { name }); };
    const flow = verification(name === "TypeError" ? { parse: fail } : { provider: fail });
    await flow.keeper.renew();
    flow.keeper.press();
    await settleVerification();
    assert.equal(flow.button.textContent, "Delete my account");
    assert.equal(flow.button.disabled, false);
    assert.equal(flow.answers.length, 0);
    assert.equal(flow.messages.at(-1), name === "NotSupportedError" ? "Try another browser." : "Couldn't start passkey verification. Try again.");
  }
});

test("reset ignores an earlier preparation and a late credential while restoring the original action", async () => {
  const opening = Promise.withResolvers();
  const pending = Promise.withResolvers();
  let requests = 0;
  const flow = verification({
    open: () => ++requests === 1 ? opening.promise : { id: "new", options: verifyOptions },
    provider: () => null, browser: () => pending.promise,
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
  await settleVerification();
  flow.keeper.press();
  flow.keeper.reset();
  assert.equal(flow.button.textContent, "Delete my account");
  assert.deepEqual(flow.busy, [true, false, true, false]);
  assert.equal(flow.timers.size, 0);
  pending.resolve(assertion());
  await settleVerification();
  assert.deepEqual(flow.busy, [true, false, true, false]);
  assert.equal(flow.answers.length, 0);
  assert.equal(flow.button.disabled, true);
});

test("an expired retry prepares a new ceremony and requires a separate press", async () => {
  const flow = verification({ provider: () => null, browser: () => assertion() });
  await flow.keeper.renew();
  flow.keeper.press();
  await settleVerification();
  flow.setNow(4 * 60 * 1000);
  flow.keeper.press();
  await settleVerification();
  assert.equal(flow.begins(), 2);
  assert.deepEqual(flow.calls.map(({ kind }) => kind), ["provider"]);
  assert.equal(flow.button.textContent, "Try another device");
  flow.keeper.press();
  await settleVerification();
  assert.equal(flow.answers[0].used.id, "c-2");
});

test("a 503 preserves only the known recovery protection outcomes", async () => {
  for (const [error, expected] of [
    ["protection-not-applied", /Previous access may remain in effect. Try again later/],
    ["protection-incomplete", /Your change was made.*Do not repeat the change/],
    ["protection-unknown", /uncertain.*before trying again/],
  ]) {
    page.fetch = async () => ({ status: 503, ok: false, json: async () => ({ error, message: "server details" }) });
    const answered = await page.post("/api/change", {});
    assert.deepEqual(JSON.parse(JSON.stringify(answered)), { status: 503, body: { error } });
    assert.match(page.protectionFailure(answered), expected);
  }

  for (const json of [
    async () => ({ error: "busy" }),
    async () => ({ error: "__proto__" }),
    async () => null,
    async () => { throw new SyntaxError("not JSON"); },
  ]) {
    page.fetch = async () => ({ status: 503, ok: false, json });
    const answered = await page.post("/api/change", {});
    assert.equal(answered.body, null);
    assert.equal(page.protectionFailure(answered), null);
  }
  page.fetch = async () => ({ status: 400, ok: false, json: async () => ({ error: "protection-incomplete" }) });
  const refused = await page.post("/api/change", {});
  assert.equal(refused.body, null);
  assert.equal(page.protectionFailure(refused), null);
});
