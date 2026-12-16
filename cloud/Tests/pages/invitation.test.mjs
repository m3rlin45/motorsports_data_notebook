// The sign-in host's invitation page (cloud/signin_web/invitation.*) outside a browser: its script
// runs after common.js in a context of its own, against the elements its HTML file has (by id,
// hidden or not as the file says), a stand-in for fetch, for the browser's passkey dialog, for its
// address and for its storage, which the page must never touch. Run by `just cloud-pages-test` and
// by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

// The elements a page's HTML has, by id: an element the script asks for that the page lacks fails.
function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    const id = /\bid="([^"]+)"/.exec(attributes)[1];
    const listeners = {};
    found.set(id, {
      tag,
      hidden: /\shidden\b/.test(attributes),
      disabled: false,
      textContent: "",
      href: /\bhref="([^"]*)"/.exec(attributes)?.[1] ?? "",
      addEventListener(type, listener) {
        (listeners[type] ??= []).push(listener);
      },
      fire(type, event = {}) {
        for (const listener of listeners[type] ?? []) {
          listener(event);
        }
      },
    });
  }
  return found;
}

// A response as fetch gives one.
const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

// Storage that fails the test on any use: the sign-in host's pages keep nothing.
function untouchable(name) {
  return new Proxy(
    {},
    {
      get(_, member) {
        throw new Error(`the page used ${name}.${String(member)}`);
      },
    },
  );
}

// The page loaded: its elements, the requests it sent, the addresses it went to, and what the
// address bar was left with.
function load({ hash = "", answers = {}, create = async () => credential, get = async () => assertion, signalled = [] } = {}) {
  const found = elements(read("invitation.html"));
  const sent = [];
  const replaced = [];
  const went = [];
  const context = {
    atob,
    btoa,
    URLSearchParams,
    console,
    Date,
    // Timers are not run: a ceremony's renewal is minutes away and not what is tested here.
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`invitation.html has no element ${id}`);
        }
        return element;
      },
      get cookie() {
        throw new Error("the page read a cookie");
      },
    },
    location: {
      hash,
      pathname: "/invitation",
      replace: (address) => went.push(address),
      assign: (address) => went.push(address),
    },
    history: { replaceState: (state, title, address) => replaced.push(address) },
    navigator: {
      credentials: {
        create: (asked) => create(asked),
        get: (asked) => get(asked),
      },
    },
    PublicKeyCredential: {
      parseCreationOptionsFromJSON: (json) => ({ parsed: json }),
      parseRequestOptionsFromJSON: (json) => ({ parsedRequest: json }),
      signalUnknownCredential: async (signal) => {
        signalled.push(signal);
      },
    },
    sessionStorage: untouchable("sessionStorage"),
    localStorage: untouchable("localStorage"),
    indexedDB: untouchable("indexedDB"),
    async fetch(path, init) {
      sent.push({ path, init, body: JSON.parse(init.body) });
      const next = answers[path];
      const given = typeof next === "function" ? next() : next;
      if (given === undefined) {
        throw new TypeError("no answer");
      }
      return given;
    },
  };
  context.window = context;
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  vm.runInContext(read("invitation.js"), context, { filename: "invitation.js" });
  return {
    found,
    sent,
    replaced,
    went,
    shown: (id) => !found.get(id).hidden,
    text: (id) => found.get(id).textContent,
    press: () => found.get("save").fire("click"),
  };
}

// Lets every awaited step of the page run.
const settle = async () => {
  for (let i = 0; i < 20; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

const team = "0193b6a0-0000-7000-8000-000000000001";
const token = "T".repeat(42) + "w";
const invitation = `${team}.${token}`;
const challenge = "C".repeat(42) + "A";
const state = "the-apps-state";
const pass = "P".repeat(42) + "A";
const teamPass = "Q".repeat(42) + "A";
const code = "K".repeat(42) + "A";
const returnTo = "https://staging.inferno.racing/signed-in";

const options = { rp: { id: "auth.staging.inferno.racing" }, challenge: "AAAA", user: { id: "AAAA", name: "ada@example.com", displayName: "Ada Owner" } };
const opened = { ceremony: "c-1", options, teamName: "Alpha Racing", role: "owner", address: "ada@example.com", personName: "Ada Owner" };

// A credential as the browser's dialog hands one back.
const credential = { id: "cred", toJSON: () => ({ id: "cred", rawId: "cred", type: "public-key", response: { clientDataJSON: "x", attestationObject: "y" }, clientExtensionResults: {} }) };

// An assertion as the browser's dialog hands one back: the account's own passkey.
const assertion = { id: "own", toJSON: () => ({ id: "own", rawId: "own", type: "public-key", response: { clientDataJSON: "x", authenticatorData: "y", signature: "z", userHandle: "u" }, clientExtensionResults: {} }) };

// The service, every step taken.
function service(more = {}) {
  let ceremonies = 0;
  return {
    "/api/invitation/open": () => answer(200, { ...opened, ceremony: `c-${++ceremonies}` }),
    "/api/invitation/accept": answer(200, { pass, team }),
    "/api/sign-in/team": answer(200, { pass: teamPass }),
    "/api/sign-in/code": answer(200, { code, returnTo }),
    "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
    ...more,
  };
}

// The fragment the web app's page /invited sends the browser here with.
const fromTheApp = (more = {}) => "#" + new URLSearchParams({ invitation, challenge, state, ...more }).toString();

// The requests a page sent, by path, and every body that held `text`.
const paths = (page) => page.sent.map((request) => request.path);
const holding = (page, text) => page.sent.filter((request) => JSON.stringify(request.body).includes(text)).map((request) => request.path);

test("from the web app: enrolled, then signed in by the team's pass and the code, back to the app with its state", async () => {
  const page = load({ hash: fromTheApp(), answers: service() });
  await settle();

  assert.deepEqual(page.replaced, ["/invitation"]);
  assert.deepEqual(page.sent[0].body, { team, token });
  assert.equal(page.shown("invited"), true);
  assert.equal(page.text("team"), "Alpha Racing");

  page.press();
  await settle();

  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/sign-in/team", "/api/sign-in/code"]);
  assert.deepEqual(page.sent[2].body, { pass, team });
  assert.deepEqual(page.sent[3].body, { pass: teamPass, challenge });
  assert.deepEqual(page.went, [`${returnTo}#code=${code}&state=${state}`]);
  // The token went only to enrolling, the passes only to the steps after, the state to no server.
  assert.deepEqual(holding(page, token), ["/api/invitation/open", "/api/invitation/accept"]);
  assert.deepEqual(holding(page, pass), ["/api/sign-in/team"]);
  assert.deepEqual(holding(page, teamPass), ["/api/sign-in/code"]);
  assert.deepEqual(holding(page, state), []);
  assert.equal(page.shown("going"), true);
  assert.equal(page.shown("saved"), false);
  assert.equal(page.shown("problem"), false);
  for (const request of page.sent) {
    assert.equal(request.init.credentials, "omit");
  }
});

// What the person sees when enrolling did not sign them in: the passkey saved, and the link to the app.
async function savedAndNotSignedIn(page) {
  await settle();
  page.press();
  await settle();
  assert.equal(page.shown("invited"), false);
  assert.equal(page.shown("going"), false);
  assert.equal(page.shown("saved"), true);
  assert.equal(page.found.get("app").href, "https://staging.inferno.racing");
  assert.equal(page.shown("problem"), false);
  assert.equal(page.shown("retry"), false);
  assert.deepEqual(page.went, []);
  // The enrolment is not asked for again: no fresh ceremony is opened.
  assert.equal(paths(page).filter((path) => path === "/api/invitation/open").length, 1);
}

test("a link mailed before, opened here: enrolled, and told to sign in from the app", async () => {
  const page = load({ hash: `#${invitation}`, answers: service() });
  await savedAndNotSignedIn(page);

  assert.deepEqual(page.replaced, ["/invitation"]);
  assert.deepEqual(page.sent[0].body, { team, token });
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/web-app"]);
});

for (const [what, hash] of [
  ["the invitation alone, as the web app sends it where it cannot start a sign-in", "#" + new URLSearchParams({ invitation }).toString()],
  ["a challenge that is not 32 bytes", fromTheApp({ challenge: challenge.slice(1) })],
  ["a challenge with a letter base64url has not", fromTheApp({ challenge: challenge.slice(1) + "+" })],
  ["no state", "#" + new URLSearchParams({ invitation, challenge }).toString()],
  ["an empty state", fromTheApp({ state: "" })],
]) {
  test(`from the web app with ${what}: enrolled, and told to sign in from the app`, async () => {
    const page = load({ hash, answers: service() });
    await savedAndNotSignedIn(page);

    assert.deepEqual(page.sent[0].body, { team, token });
    assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/web-app"]);
  });
}

for (const [what, more] of [
  ["the team's step refused", { "/api/sign-in/team": answer(400) }],
  ["the team's step not answered", { "/api/sign-in/team": answer(503) }],
  ["the team's step unreachable", { "/api/sign-in/team": undefined }],
  ["the code refused", { "/api/sign-in/code": answer(400) }],
  ["the code unreachable", { "/api/sign-in/code": undefined }],
]) {
  test(`enrolled with ${what}: the enrolment stands, and the person is told to sign in from the app`, async () => {
    const page = load({ hash: fromTheApp(), answers: service(more) });
    await savedAndNotSignedIn(page);

    assert.equal(paths(page).at(-1), "/api/web-app");
  });
}

test("the web app's link not reached either: saved, with this host's own page to sign in from", async () => {
  const page = load({ hash: fromTheApp(), answers: service({ "/api/sign-in/team": answer(400), "/api/web-app": undefined }) });
  await settle();
  page.press();
  await settle();

  assert.equal(page.shown("saved"), true);
  assert.equal(page.found.get("app").href, "/");
});

test("an answer the service refuses saves nothing and signs nobody in: a fresh ceremony, and no step after", async () => {
  const page = load({ hash: fromTheApp(), answers: service({ "/api/invitation/accept": answer(400) }) });
  await settle();
  page.press();
  await settle();

  assert.match(page.text("problem"), /could not be saved/);
  assert.equal(page.shown("saved"), false);
  assert.equal(page.shown("going"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/invitation/open"]);
  assert.deepEqual(page.went, []);
});

test("an invitation that cannot be accepted says so, whatever the web app sent beside it", async () => {
  const page = load({ hash: fromTheApp(), answers: service({ "/api/invitation/open": answer(400) }) });
  await settle();

  assert.match(page.text("problem"), /already been used or has expired/);
  assert.equal(page.shown("invited"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open"]);
});

test("a fragment with no invitation asks for the link and sends nothing", async () => {
  for (const hash of ["", "#", "#.", `#${team}.`, `#.${token}`, "#" + new URLSearchParams({ challenge, state }).toString(), fromTheApp({ invitation: "" })]) {
    const page = load({ hash, answers: service() });
    await settle();

    assert.equal(page.sent.length, 0, hash);
    assert.match(page.text("problem"), /opens from the link in your invitation/, hash);
  }
});

// Where an account has the invitation's address (#433, ruling 97): the same page asks for that
// account's passkey instead of saving one, and is told nothing else of the account.
const assertionOptions = { rpId: "auth.staging.inferno.racing", challenge: "AAAA", userVerification: "required" };
const withAccount = (more = {}) => {
  let ceremonies = 0;
  return service({
    "/api/invitation/open": () => answer(200, { ...opened, options: assertionOptions, hasAccount: true, ceremony: `c-${++ceremonies}` }),
    ...more,
  });
};

test("an address that has an account: its passkey is asked for, and the person is signed in to the team as after enrolling", async () => {
  const asked = [];
  const page = load({ hash: fromTheApp(), answers: withAccount(), create: async () => assert.fail("a passkey was saved"), get: async (options) => (asked.push(options), assertion) });
  await settle();

  assert.equal(page.shown("invited"), true);
  assert.equal(page.shown("to-sign-in"), true);
  assert.equal(page.shown("to-enrol"), false);
  assert.equal(page.text("save"), "Use your passkey");

  page.press();
  await settle();

  // Made in the page's own context: compared by what they hold.
  assert.deepEqual(JSON.parse(JSON.stringify(asked)), [{ publicKey: { parsedRequest: assertionOptions } }]);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/sign-in/team", "/api/sign-in/code"]);
  assert.deepEqual(page.sent[1].body, { team, token, ceremony: "c-1", credential: assertion.toJSON() });
  assert.deepEqual(page.went, [`${returnTo}#code=${code}&state=${state}`]);
  assert.deepEqual(holding(page, token), ["/api/invitation/open", "/api/invitation/accept"]);
  assert.equal(page.shown("joined"), false);
  assert.equal(page.shown("saved"), false);
});

test("an address that has an account, from a link mailed before: the team joined, and the person told to sign in from the app", async () => {
  const page = load({ hash: `#${invitation}`, answers: withAccount() });
  await settle();
  page.press();
  await settle();

  assert.equal(page.shown("joined"), true);
  assert.equal(page.shown("saved"), false);
  assert.equal(page.found.get("app-joined").href, "https://staging.inferno.racing");
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/web-app"]);
});

test("an account's passkey the service refuses is not reported to the browser as unknown: the account keeps it", async () => {
  const signalled = [];
  const page = load({ hash: fromTheApp(), answers: withAccount({ "/api/invitation/accept": answer(400) }), signalled });
  await settle();
  page.press();
  await settle();

  assert.match(page.text("problem"), /could not accept the invitation/);
  assert.match(page.text("problem"), /If your address has changed since you were invited, ask for a new invitation to it\./);
  assert.deepEqual(signalled, []);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/invitation/open"]);
  assert.deepEqual(page.went, []);
});

test("a passkey saved for an answer the service refused is reported as unknown, so that the browser does not offer it", async () => {
  const signalled = [];
  const page = load({ hash: fromTheApp(), answers: service({ "/api/invitation/accept": answer(400) }), signalled });
  await settle();
  page.press();
  await settle();

  assert.deepEqual(JSON.parse(JSON.stringify(signalled)), [{ rpId: "auth.staging.inferno.racing", credentialId: "cred" }]);
});

test("the address taken by an account between two openings: the next ceremony asks for that account's passkey", async () => {
  let opens = 0;
  const page = load({
    hash: fromTheApp(),
    answers: service({
      "/api/invitation/open": () => (++opens === 1 ? answer(200, { ...opened, ceremony: "c-1" }) : answer(200, { ...opened, options: assertionOptions, hasAccount: true, ceremony: "c-2" })),
      "/api/invitation/accept": answer(400),
    }),
  });
  await settle();
  assert.equal(page.text("save"), "Save a passkey");
  page.press();
  await settle();

  assert.equal(page.shown("to-sign-in"), true);
  assert.equal(page.shown("to-enrol"), false);
  assert.equal(page.text("save"), "Use your passkey");
});
