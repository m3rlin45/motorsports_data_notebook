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
