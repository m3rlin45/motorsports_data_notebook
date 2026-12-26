import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";
import { identityPopup } from "./identity-popup.mjs";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

function node(tag, attributes = "") {
  const listeners = {};
  const attrs = new Map([...attributes.matchAll(/([\w-]+)="([^"]*)"/g)].map(([, name, value]) => [name, value]));
  return {
    tag,
    hidden: /\shidden\b/.test(attributes),
    open: false,
    show() {
      this.open = true;
    },
    close() {
      this.open = false;
    },
    disabled: false,
    checked: /\schecked\b/.test(attributes),
    select() {},
    textContent: "",
    value: "",
    className: "",
    dateTime: "",
    href: /\bhref="([^"]*)"/.exec(attributes)?.[1] ?? "",
    children: [],
    listeners,
    focusCount: 0,
    focus() {
      this.focusCount++;
    },
    getAttribute(name) {
      return attrs.get(name) ?? null;
    },
    setAttribute(name, value) {
      attrs.set(name, value);
    },
    append(...added) {
      this.children.push(...added);
    },
    replaceChildren(...added) {
      this.children = [...added];
    },
    addEventListener(type, listener) {
      (listeners[type] ??= []).push(listener);
    },
    fire(type, event = {}) {
      for (const listener of listeners[type] ?? []) {
        listener(event);
      }
    },
  };
}

function elements(html) {
  const found = new Map();
  for (const [, tag, attributes, plainText] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>([^<]*)/g)) {
    const element = node(tag, attributes);
    if (tag === "button") {
      element.textContent = plainText.trim();
    }
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], element);
  }
  return found;
}

const textOf = (shown) =>
  typeof shown === "string" ? shown : [shown.textContent, ...shown.children.map(textOf)].join("");

const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

// A page loaded: its elements, the requests it sent, and what it gave the passkey dialog.
function load(page, { hash = "", answers = {}, get, browserGet, create, browserCreate, parseCreation, now = () => 0, storage = new Map() } = {}) {
  const found = elements(read(`${page}.html`));
  const sent = [];
  const replaced = [];
  const asked = [];
  const browserAsked = [];
  const created = [];
  const browserCreated = [];
  const navigated = [];
  const windowListeners = {};
  const documentListeners = {};
  const timers = new Map(); // the timers set and not cleared, by id
  let timerId = 0;
  class CredentialsContainer {
    get(options) {
      assert.equal(this, credentials);
      browserAsked.push(options);
      return browserGet(options);
    }
    create(options) {
      assert.equal(this, credentials);
      browserCreated.push(options);
      return browserCreate(options);
    }
  }
  const credentials = Object.assign(new CredentialsContainer(), {
    get(options) {
      asked.push({ publicKey: options.publicKey });
      return get();
    },
    create(options) {
      created.push(options);
      return create();
    },
  });
  const context = {
    atob,
    btoa,
    URL,
    URLSearchParams,
    console,
    Date: class extends Date {
      static now() {
        return now();
      }
    },
    localStorage: {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, value),
      removeItem: (key) => storage.delete(key),
    },
    addEventListener: (type, listener) => ((windowListeners[type] ??= []).push(listener)),
    // Timers run only when a test fires them (a ceremony's renewal is minutes away).
    setTimeout: (run) => {
      timers.set(++timerId, run);
      return timerId;
    },
    clearTimeout: (id) => {
      timers.delete(id);
    },
    document: {
      visibilityState: "visible",
      addEventListener: (type, listener) => ((documentListeners[type] ??= []).push(listener)),
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`${page}.html has no element ${id}`);
        }
        return element;
      },
      createElement: (tag) => node(tag),
    },
    location: { hash, pathname: `/${page}`, replace: (address) => navigated.push(address) },
    history: { replaceState: (state, title, address) => replaced.push(address) },
    navigator: { credentials },
    CredentialsContainer: browserCreate === undefined && browserGet === undefined ? undefined : CredentialsContainer,
    PublicKeyCredential: {
      parseRequestOptionsFromJSON: (json) => ({ parsed: json }),
      parseCreationOptionsFromJSON: parseCreation ?? ((json) => ({ made: json })),
    },
    async fetch(path, init) {
      sent.push({ path, init, body: JSON.parse(init.body) });
      const next = answers[path];
      const given = typeof next === "function" ? next(JSON.parse(init.body)) : next;
      if (given === undefined) {
        throw new TypeError("no answer");
      }
      return given;
    },
  };
  context.window = context;
  context.AbortController = AbortController;
  const check = identityPopup(context.document);
  vm.createContext(context);
  for (const [, script] of read(`${page}.html`).matchAll(/<script src="\/([^"]+)"/g)) {
    vm.runInContext(read(script), context, { filename: script });
  }
  return {
    found,
    check,
    sent,
    replaced,
    asked,
    browserAsked,
    created,
    browserCreated,
    navigated,
    fireWindow: (type, event) => windowListeners[type]?.forEach((listener) => listener(event)),
    fireDocument: (type, event) => documentListeners[type]?.forEach((listener) => listener(event)),
    shown: (id) => !found.get(id).hidden,
    text: (id) => textOf(found.get(id)),
    paths: () => sent.map((request) => request.path),
    fireTimers: () => {
      const due = [...timers.values()];
      timers.clear();
      for (const run of due) {
        run();
      }
    },
  };
}

const settle = async () => {
  for (let i = 0; i < 20; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

const options = { rpId: "auth.staging.inferno.racing", challenge: "AAAA" };

const credential = {
  id: "cred",
  toJSON: () => ({
    id: "cred",
    rawId: "cred",
    type: "public-key",
    response: { clientDataJSON: "x", authenticatorData: "y", signature: "z" },
    clientExtensionResults: {},
  }),
};

const pass = "P".repeat(42) + "w";
const token = "A".repeat(42) + "w";

const phone = { id: "p-1", name: "Phone", addedAt: "2026-12-01T09:00:00+00:00", lastUsedAt: "2026-12-12T12:00:00+00:00" };
const key = { id: "p-2", name: null, addedAt: "2026-12-10T09:00:00+00:00", lastUsedAt: null };
const inferno = { id: "00000000-0000-0000-0000-000000000001", name: "Inferno", role: "owner" };
const bravo = { id: "00000000-0000-0000-0000-000000000002", name: "<b>Bravo</b>", role: "engineer" };
const formerTeam = "00000000-0000-0000-0000-000000000003";
const rowId = "00000000-0000-0000-0000-000000000004";
const event = (kind, detail) => ({ kind, detail, at: "2026-12-12T12:00:00+00:00" });
const eventItems = (page) => page.found.get("events").children;
const eventLabels = (page) => eventItems(page).map((item) => item.children[0].textContent);

const account = {
  address: "ada@example.com",
  passkeys: [phone, key],
  events: [
    { ...event("address changed", `by change ${rowId}`), at: "2026-12-12T12:05:00+00:00" },
    event("passkey used", `passkey ${rowId}`),
    event("<b>enrolled</b>", "<img src=x onerror=alert(1)>"),
  ],
};

const view = "V".repeat(42) + "w";
const binding = "B".repeat(42) + "w";
const viewRequest = { view, binding };
const viewAccount = { ...account, account: rowId, teams: [inferno, bravo], deletingTeams: [] };
const viewKey = "inferno.session.view";

async function viewing(answers = {}, overrides = {}) {
  const page = load("account", {
    hash: `#binding=${binding}`,
    storage: new Map([[viewKey, view]]),
    answers: {
      "/api/view/account": answer(200, viewAccount),
      "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      ...answers,
    },
    get: async () => credential,
    ...overrides,
  });
  await settle();
  return page;
}

test("a live web session opens Account without passkey verification and scrubs its binding", async () => {
  const page = await viewing();
  assert.deepEqual(page.replaced, ["/account"]);
  assert.deepEqual(page.paths(), ["/api/view/account", "/api/web-app"]);
  assert.deepEqual(page.sent[0].body, viewRequest);
  assert.deepEqual(page.asked, []);
  assert.equal(page.shown("ready"), false);
  assert.equal(page.shown("account"), true);
  assert.equal(page.text("address"), account.address);
  assert.equal(page.found.get("passkeys").children.length, 2);
  assert.equal(eventLabels(page)[0], "Email address changed");
});

test("a different browser view clears the old Account without opening the new one", async () => {
  const storage = new Map([[viewKey, view]]);
  const page = await viewing({}, { storage });
  storage.set(viewKey, "W".repeat(42) + "w");
  page.fireWindow("storage", { key: viewKey });
  await settle();

  assert.equal(page.shown("account"), false);
  assert.equal(page.text("address"), "");
  assert.equal(page.shown("sign-in-app"), true);
  assert.deepEqual(page.paths(), ["/api/view/account", "/api/web-app"]);
});

test("an expired binding offers app sign-in and does not attempt standalone verification", async () => {
  const page = await viewing({ "/api/view/account": answer(400) });
  assert.equal(page.shown("sign-in-app"), true);
  assert.equal(page.shown("sign-in"), false);
  assert.equal(page.paths().includes("/api/sign-in/begin"), false);
  page.found.get("sign-in-app").fire("click");
  await settle();
  assert.deepEqual(page.navigated, ["https://staging.inferno.racing/#sign-in=account"]);
});

test("Account links without the browser binding return to Home for the binding", async () => {
  const page = await viewing({}, { hash: "" });
  assert.deepEqual(page.navigated, ["https://staging.inferno.racing/#open=account"]);
  assert.equal(page.paths().includes("/api/sign-in/begin"), false);
  assert.equal(page.paths().includes("/api/view/account"), false);
});

test("returning from signed-out Home opens standalone Account even with a stale view in storage", async () => {
  const page = await viewing({
    "/api/sign-in/finish": answer(200, { pass, teams: [] }),
    "/api/account/read": answer(200, account),
    "/api/account/teams-deleting": answer(200, { teams: [] }),
  }, { hash: "#standalone" });
  assert.deepEqual(page.replaced, ["/account"]);
  assert.deepEqual(page.navigated, []);
  assert.equal(page.shown("ready"), true);
  page.found.get("sign-in").fire("click");
  await settle();
  assert.equal(page.asked.length, 1);
  assert.equal(page.shown("account"), true);
  assert.equal(page.paths().includes("/api/view/account"), false);
});

test("verification for a different account cannot send an address request and leaves the input intact", async () => {
  const page = await viewing({ "/api/sign-in/finish": answer(200, { account: formerTeam, pass: freshPass }) });
  await enterAddress(page, "other@example.com");
  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.asked.length, 1);
  assert.equal(page.found.get("new-address").value, "other@example.com");
  assert.match(page.text("problem"), /Use a passkey for this account/);
  assert.equal(page.paths().includes("/api/account/address/ask"), false);
  assert.equal(page.paths().includes("/api/account/read"), false);
});

test("a live Account rename uses one fresh pass and revalidates the view before writing", async () => {
  const page = await viewing({
    "/api/sign-in/finish": answer(200, { account: rowId, pass: freshPass }),
    "/api/account/passkeys/rename": answer(200, { passkeys: [{ ...phone, name: "Renamed" }, key] }),
  });
  page.found.get("passkeys").children[0].children[2].fire("click");
  await settle();
  page.found.get("rename-name").value = "Renamed";
  page.fireDocument("visibilitychange");
  await settle();
  assert.equal(page.found.get("rename-name").value, "Renamed");
  page.found.get("rename-do").fire("click");
  await settle();
  assert.equal(page.asked.length, 1);
  assert.deepEqual(page.paths().slice(-3), ["/api/sign-in/finish", "/api/view/account", "/api/account/passkeys/rename"]);
  assert.deepEqual(page.sent.at(-1).body, { pass: freshPass, passkey: "p-1", name: "Renamed" });
});

test("revocation during the device prompt prevents an old Account tab from saving a new passkey", async () => {
  let finishPrompt;
  const pending = new Promise((resolve) => { finishPrompt = resolve; });
  let revoked = false;
  const page = await viewing({
    "/api/view/account": () => revoked ? answer(400) : answer(200, viewAccount),
    "/api/sign-in/finish": answer(200, { account: rowId, pass: freshPass }),
    "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
  }, { create: () => pending });
  page.found.get("add").fire("click");
  await settle();
  page.found.get("add-verify").fire("click");
  await settle();
  assert.equal(page.created.length, 1);
  revoked = true;
  finishPrompt(made);
  await settle();

  assert.equal(page.asked.length, 1);
  assert.equal(page.shown("account"), false);
  assert.equal(page.shown("sign-in-app"), true);
  assert.equal(page.paths().includes("/api/account/passkeys/finish"), false);
});

// The account page signed in: the ceremony opened, the button pressed, the pass given and the
// account read with it.
async function signedIn(answers, more = {}) {
  const page = load("account", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams: [inferno, bravo] }),
      "/api/account/read": answer(200, account),
      "/api/account/teams-deleting": answer(200, { teams: [] }),
      ...answers,
    },
    get: async () => credential,
    ...more,
  });
  await settle();
  page.found.get("sign-in").fire("click");
  await settle();
  return page;
}

test("the account page signs in, reads the account with the pass, and lists its events as text, newest first", async () => {
  const page = await signedIn({});

  assert.deepEqual(JSON.parse(JSON.stringify(page.asked)), [{ publicKey: { parsed: options } }]);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/web-app", "/api/sign-in/finish", "/api/account/read", "/api/account/teams-deleting"]);
  assert.deepEqual(page.sent[3].body, { pass });
  assert.deepEqual(page.sent[4].body, { pass });
  assert.equal(page.shown("teams-deleting"), false);
  assert.equal(page.shown("ready"), false);
  assert.equal(page.shown("account"), true);
  assert.equal(page.text("address"), "ada@example.com");
  const items = eventItems(page);
  assert.deepEqual(eventLabels(page), ["Email address changed", "Passkey verified", "Account activity"]);
  assert.equal(items[0].children[2].dateTime, "2026-12-12T12:05:00+00:00");
  for (const item of items) assert.equal(item.children.length, 3);
  assert.doesNotMatch(page.text("events"), /00000000-|enrolled|onerror/);
  assert.equal(page.shown("no-events"), false);
});

test("login history uses current team names for stored IDs and keeps names recorded in a join", async () => {
  const events = [
    event("signed out", `sign-in ${rowId} to team ${bravo.id}`),
    event("signed in", `sign-in ${rowId} to team ${inferno.id}`),
    event("enrolled", `by invitation ${rowId} of team ${inferno.id}, passkey ${rowId}`),
    event("joined", `the team Maranello, South, by invitation ${rowId}, passkey ${rowId}`),
    event("signed in", `sign-in ${rowId} to team ${formerTeam}`),
    event("signed out", `sign-in ${rowId} to team ${formerTeam}`),
    event("enrolled", `by invitation ${rowId} of team ${formerTeam}, passkey ${rowId}`),
    event("role changed", "in the team Inferno, from driver to engineer"),
    event("recovered", `by recovery ${rowId}: passkey ${rowId} saved`),
  ];
  const page = await signedIn({ "/api/account/read": answer(200, { ...account, events }) });

  assert.deepEqual(eventLabels(page), [
    "Signed out of <b>Bravo</b>", "Signed in to Inferno", "Joined Inferno", "Joined Maranello, South",
    "Signed in to the app", "Signed out of the app", "Joined by invitation",
    "Team role changed", "Account recovered by email",
  ]);
  assert.equal(eventItems(page)[0].children[0].children.length, 0);
  assert.equal(eventItems(page)[7].children[3].textContent, "in the team Inferno, from driver to engineer");
  assert.doesNotMatch(page.text("events"), /00000000-/);
});

const numbered = (from, to) =>
  Array.from({ length: to - from + 1 }, (_, i) => ({ ...event("role changed", `in the team N${from + i}, from driver to engineer`), id: `e-${from + i}` }));
const eventNumbers = (page) => eventItems(page).map((item) => Number(/N(\d+),/.exec(item.children[3].textContent)[1]));
const upTo = (last) => Array.from({ length: last }, (_, i) => i + 1);

test("Account shows the entries it is given, and See more only when there are more", async () => {
  for (const [events, moreEvents] of [[[], false], [numbered(1, 5), false], [numbered(1, 5), true]]) {
    const page = await viewing({ "/api/view/account": answer(200, { ...viewAccount, events, moreEvents }) });
    assert.equal(eventItems(page).length, events.length);
    assert.equal(page.shown("no-events"), events.length === 0);
    assert.equal(page.shown("events-more"), moreEvents);
  }
});

test("See more and Back to account open the other page the way this one was opened, and never with a pass", async () => {
  const more = { moreEvents: true };
  for (const [page, hash] of [
    [await viewing({ "/api/view/account": answer(200, { ...viewAccount, ...more }) }), `#binding=${binding}`],
    [await signedIn({ "/api/account/read": answer(200, { ...account, ...more }) }), ""],
    [await signedIn({ "/api/account/read": answer(200, { ...account, ...more }) }, { hash: "#standalone" }), "#standalone"],
  ]) {
    assert.equal(page.shown("events-more"), true);
    assert.equal(page.found.get("events-more").href, "/login-history" + hash);
  }
  for (const [page, hash] of [
    [await viewingHistory(), `#binding=${binding}`],
    [await signedInToHistory(), ""],
    [await signedInToHistory({}, { hash: "#standalone", storage: new Map([[viewKey, view]]) }), "#standalone"],
  ]) {
    assert.equal(page.shown("history"), true);
    assert.equal(page.found.get("back-to-account").href, "/account" + hash);
  }
});

test("an action that finishes draws the newest history", async () => {
  let events = numbered(2, 6);
  const page = await viewing({
    "/api/view/account": () => answer(200, { ...viewAccount, events, moreEvents: true }),
    "/api/sign-in/finish": () => ((events = numbered(1, 5)), answer(200, { account: rowId, pass: freshPass })),
    "/api/account/passkeys/rename": answer(200, { passkeys: [phone, key] }),
  });
  page.found.get("passkeys").children[0].children[2].fire("click");
  await settle();
  page.found.get("rename-name").value = "Renamed";
  page.found.get("rename-do").fire("click");
  await settle();
  assert.deepEqual(eventNumbers(page), upTo(5));
});

// Login history of 64 entries, 50 at a time.
const historyPages = ({ before }) => (before === null
  ? answer(200, { entries: numbered(1, 50), more: true })
  : answer(200, { entries: numbered(51, 64), more: false }));
const showOlder = (page) => page.found.get("older").fire("click");

async function viewingHistory(answers = {}, overrides = {}) {
  const page = load("login-history", {
    hash: `#binding=${binding}`,
    storage: new Map([[viewKey, view]]),
    answers: {
      "/api/view/account": answer(200, viewAccount),
      "/api/view/events": historyPages,
      "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
      ...answers,
    },
    ...overrides,
  });
  await settle();
  return page;
}

async function signedInToHistory(answers = {}, overrides = {}) {
  const page = load("login-history", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams: [inferno, bravo] }),
      "/api/account/events": historyPages,
      ...answers,
    },
    get: async () => credential,
    ...overrides,
  });
  await settle();
  page.found.get("sign-in").fire("click");
  await settle();
  return page;
}

test("Login history opens with the app's session, without a passkey, and reads as Account does", async () => {
  const entries = [
    { ...event("signed in", `sign-in ${rowId} to team ${inferno.id}`), id: "e-1" },
    { ...event("role changed", "in the team Inferno, from driver to engineer"), id: "e-2" },
  ];
  const page = await viewingHistory({ "/api/view/events": answer(200, { entries, more: false }) });
  assert.deepEqual(page.replaced, ["/login-history"]);
  assert.deepEqual(page.sent.map((each) => [each.path, each.body]), [
    ["/api/view/account", viewRequest], ["/api/view/events", { ...viewRequest, before: null }],
  ]);
  assert.equal(page.shown("ready"), false);
  assert.equal(page.shown("older"), false);
  const preview = await viewing({ "/api/view/account": answer(200, { ...viewAccount, events: entries, moreEvents: false }) });
  assert.deepEqual(eventLabels(page), ["Signed in to Inferno", "Team role changed"]);
  assert.equal(page.text("events"), preview.text("events"));

  const empty = await viewingHistory({ "/api/view/events": answer(200, { entries: [], more: false }) });
  assert.equal(empty.shown("no-events"), true);
});

test("Show older adds entries below by the last one's ID until there are none, through the view or the pass", async () => {
  for (const [page, path, proof] of [
    [await viewingHistory(), "/api/view/events", viewRequest],
    [await signedInToHistory(), "/api/account/events", { pass }],
  ]) {
    assert.deepEqual(eventNumbers(page), upTo(50));
    assert.equal(page.shown("older"), true);
    showOlder(page);
    showOlder(page);
    await settle();
    assert.deepEqual(eventNumbers(page), upTo(64));
    assert.equal(page.shown("older"), false);
    assert.deepEqual(page.sent.filter((each) => each.path === path).map((each) => each.body), [
      { ...proof, before: null }, { ...proof, before: "e-50" },
    ]);
  }
});

test("a failed read of Login history can be tried again and keeps what is shown", async () => {
  let given;
  const page = await viewingHistory({ "/api/view/events": () => given });
  assert.match(page.text("problem"), /temporarily unavailable/);
  given = historyPages({ before: null });
  page.found.get("retry").fire("click");
  await settle();
  assert.equal(page.shown("problem"), false);
  for (given of [undefined, answer(503, { error: "unavailable" })]) {
    showOlder(page);
    await settle();
    assert.match(page.text("problem"), /temporarily unavailable/);
    assert.deepEqual(eventNumbers(page), upTo(50));
  }
  given = historyPages({ before: "e-50" });
  showOlder(page);
  await settle();
  assert.equal(page.shown("problem"), false);
  assert.deepEqual(eventNumbers(page), upTo(64));
});

test("an ended view closes Login history and signs in through the app; an ended pass is renewed on the page", async () => {
  const closed = (page, fromApp) => {
    assert.equal(page.shown("history"), false);
    assert.equal(eventItems(page).length, 0);
    assert.match(page.text("problem"), /Your session expired/);
    assert.equal(page.shown("sign-in-app"), fromApp);
    assert.equal(page.shown("sign-in"), !fromApp);
  };
  const refusedOlder = ({ before }) => (before === null ? historyPages({ before }) : answer(400));

  const rejected = await viewingHistory({ "/api/view/events": refusedOlder });
  showOlder(rejected);
  await settle();
  closed(rejected, true);
  assert.equal(rejected.paths().includes("/api/sign-in/begin"), false);
  rejected.found.get("sign-in-app").fire("click");
  await settle();
  assert.deepEqual(rejected.navigated, ["https://staging.inferno.racing/#sign-in=login-history"]);

  // Signed out in another tab, with older entries on their way.
  let arrive;
  const storage = new Map([[viewKey, view]]);
  const signedOut = await viewingHistory({
    "/api/view/events": ({ before }) => (before === null ? historyPages({ before }) : new Promise((resolve) => { arrive = resolve; })),
  }, { storage });
  showOlder(signedOut);
  storage.delete(viewKey);
  signedOut.fireWindow("storage", { key: viewKey });
  closed(signedOut, true);
  arrive(historyPages({ before: "e-50" }));
  await settle();
  closed(signedOut, true);

  const expired = await signedInToHistory({ "/api/account/events": refusedOlder });
  showOlder(expired);
  await settle();
  closed(expired, false);
  expired.found.get("sign-in").fire("click");
  await settle();
  assert.deepEqual(eventNumbers(expired), upTo(50));
});

test("Login history without a session checks a passkey in the popup, reads once after it, and does nothing after Cancel", async () => {
  const prompts = [];
  let signedIn = () => answer(200, { pass, teams: [] });
  let read;
  const page = load("login-history", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": () => signedIn(),
      "/api/account/events": () => new Promise((resolve) => { read = resolve; }),
    },
    get: () => new Promise((resolve) => prompts.push(resolve)),
  });
  await settle();
  const reads = () => page.paths().filter((path) => path === "/api/account/events").length;
  const press = () => page.found.get("sign-in").fire("click");

  // Canceled before the browser answers.
  press();
  assert.equal(page.check.state, "waiting");
  assert.equal(page.check.line, "Use your passkey to see your login history.");
  page.check.press("Cancel");
  prompts[0](credential);
  await settle();
  assert.equal(page.paths().includes("/api/sign-in/finish"), false);

  // Canceled before the service answers.
  let finish;
  signedIn = () => new Promise((resolve) => { finish = resolve; });
  press();
  prompts[1](credential);
  await settle();
  page.check.press("Cancel");
  finish(answer(200, { pass, teams: [] }));
  await settle();
  assert.equal(page.check.open, false);
  assert.equal(reads(), 0);
  assert.equal(page.shown("ready"), true);
  assert.equal(page.shown("history"), false);

  signedIn = () => answer(200, { pass, teams: [] });
  press();
  prompts[2](credential);
  await settle();
  assert.equal(page.check.state, "accepted");
  assert.equal(page.check.line, "Loading your login history…");
  read(historyPages({ before: null }));
  await settle();
  assert.equal(page.check.open, false);
  assert.equal(reads(), 1);
  assert.deepEqual(eventNumbers(page), upTo(50));
});

test("Login history opened without a session verifies a passkey first, and with a view alone asks the app for its session", async () => {
  const page = load("login-history", { answers: { "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }) } });
  await settle();
  assert.deepEqual(page.paths(), ["/api/sign-in/begin"]);
  assert.equal(page.shown("ready"), true);
  assert.equal(page.shown("history"), false);

  const storage = new Map();
  const signed = await signedInToHistory({}, { storage });
  assert.equal(signed.asked.length, 1);
  assert.equal(signed.shown("history"), true);
  assert.equal(storage.size, 0);

  const direct = await viewingHistory({}, { hash: "" });
  assert.deepEqual(direct.paths(), ["/api/web-app"]);
  assert.deepEqual(direct.navigated, ["https://staging.inferno.racing/#open=login-history"]);
});

async function enterAddress(page, address) {
  page.found.get("change-email").fire("click");
  const input = page.found.get("new-address");
  input.value = address;
  await settle();
}

test("Change email reveals the form without verifying, and Cancel discards the unsent address", async () => {
  const page = await viewing();
  const change = page.found.get("change-email");
  const input = page.found.get("new-address");
  assert.equal(page.shown("asking"), false);
  assert.equal(change.getAttribute("aria-expanded"), "false");
  assert.equal(change.getAttribute("aria-controls"), "asking");

  await enterAddress(page, "grace@example.com");
  assert.equal(page.shown("asking"), true);
  assert.equal(change.getAttribute("aria-expanded"), "true");
  assert.equal(input.focusCount, 1);
  assert.equal(page.asked.length, 0);
  assert.equal(page.paths().includes("/api/sign-in/finish"), false);
  assert.equal(page.paths().includes("/api/account/address/ask"), false);

  page.found.get("cancel-email").fire("click");
  assert.equal(page.shown("asking"), false);
  assert.equal(change.getAttribute("aria-expanded"), "false");
  assert.equal(input.value, "");
  assert.equal(change.focusCount, 1);
});

test("a pending email verification keeps the form and its address in place", async () => {
  let finishPrompt;
  const pending = new Promise((resolve) => { finishPrompt = resolve; });
  const page = await viewing({}, { get: async () => pending });
  const change = page.found.get("change-email");
  const cancel = page.found.get("cancel-email");
  const input = page.found.get("new-address");
  await enterAddress(page, "grace@example.com");
  page.found.get("ask").fire("click");
  assert.equal(page.asked.length, 1);
  assert.equal(input.disabled, true);
  assert.equal(cancel.disabled, true);
  assert.equal(change.getAttribute("aria-disabled"), "true");

  cancel.fire("click");
  change.fire("click");
  assert.equal(page.shown("asking"), true);
  assert.equal(input.value, "grace@example.com");

  finishPrompt(null);
  await settle();
  assert.equal(input.disabled, true);
  page.check.press("Cancel");
  assert.equal(input.disabled, false);
  assert.equal(cancel.disabled, false);
  assert.equal(change.getAttribute("aria-disabled"), "false");
  assert.equal(input.value, "grace@example.com");
  assert.equal(page.paths().includes("/api/account/address/ask"), false);
});

test("a new address requires fresh verification and the page says one thing whatever became of it", async () => {
  const page = await signedIn({ "/api/sign-in/finish": finishing(), "/api/account/address/ask": answer(200, {}) });
  await enterAddress(page, "  Grace@Example.com ");

  page.found.get("ask").fire("click");
  assert.equal(page.found.get("ask").disabled, true);
  await settle();

  const ask = page.sent.find(({ path }) => path === "/api/account/address/ask");
  assert.deepEqual(ask.body, { pass: freshPass, address: "Grace@Example.com" });
  assert.equal(ask.init.headers["X-Inferno"], "1");
  assert.equal(page.shown("sending"), false);
  assert.equal(page.shown("asking"), false);
  assert.equal(page.shown("asked"), true);
  assert.equal(page.found.get("change-email").focusCount, 1);
  assert.equal(page.found.get("new-address").value, "");
  assert.equal(page.shown("problem"), false);
});

test("a refused ask is an address that cannot be mailed while the pass is still taken, and a sitting that ended when it is not", async () => {
  let live = true;
  const page = await signedIn({
    "/api/account/address/ask": answer(400),
    "/api/account/read": () => (live ? answer(200, account) : answer(400)),
  });
  await enterAddress(page, "grace");

  page.found.get("ask").fire("click");
  await settle();
  assert.match(page.text("problem"), /Check the email address/);
  assert.equal(page.shown("account"), true);

  live = false;
  page.found.get("ask").fire("click");
  await settle();
  assert.match(page.text("problem"), /Your session expired/);
  assert.equal(page.shown("account"), false);
  assert.equal(page.shown("ready"), true);
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a pass the page has held past its time is not sent: the session expired", async () => {
  let time = 0;
  const page = await signedIn({ "/api/account/address/ask": answer(200, {}) }, { now: () => time });
  time = 5 * 60 * 1000;
  await enterAddress(page, "grace@example.com");
  const before = page.sent.length;

  page.found.get("ask").fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);
  assert.match(page.text("problem"), /Your session expired/);
  assert.equal(page.shown("ready"), true);
});

test("an ask the service had no room for says to try again in a moment, and an empty address is not sent", async () => {
  const page = await signedIn({ "/api/account/address/ask": answer(503, { error: "busy" }) });
  await enterAddress(page, "  ");
  const before = page.sent.length;

  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.sent.length, before);
  assert.match(page.text("problem"), /Enter your new email address/);

  page.found.get("new-address").value = "grace@example.com";
  page.found.get("new-address").fire("keydown", { key: "Enter", preventDefault() {} });
  await settle();
  assert.match(page.text("problem"), /Try again in a moment/);
  assert.equal(page.found.get("ask").disabled, false);
  assert.equal(page.shown("asked"), false);
});

test("a pass the service no longer takes when the account is read asks for the press again", async () => {
  const page = await signedIn({ "/api/account/read": answer(400) });

  assert.equal(page.shown("account"), false);
  assert.match(page.text("problem"), /Your session expired/);
  assert.equal(page.shown("ready"), true);
});

test("a begin the service turned away as busy says so, and one that failed says it went wrong; each offers the retry", async () => {
  for (const [status, said] of [
    [503, /Too many sign-in attempts/],
    [500, /The service is temporarily unavailable/],
  ]) {
    const page = load("account", { answers: { "/api/sign-in/begin": answer(status, { error: "busy" }) } });
    await settle();
    assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/web-app"]);
    assert.match(page.text("problem"), said);
    assert.equal(page.shown("retry"), true);
    assert.equal(page.found.get("sign-in").disabled, true);
  }
});

test("account offers recovery before verification and a return to the canonical app", async () => {
  const page = load("account", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
    },
  });
  await settle();
  assert.equal(page.shown("ready"), true);
  assert.equal(page.found.get("recover-account").href, "/recover");
  assert.equal(page.shown("back-to-app"), true);
  assert.equal(page.found.get("back-to-app").href, "https://staging.inferno.racing");
  assert.deepEqual(page.sent.at(-1).body, {});
});

test("an account with no events says so", async () => {
  const page = await signedIn({ "/api/account/read": answer(200, { address: "ada@example.com", events: [] }) });

  assert.equal(page.shown("no-events"), true);
  assert.equal(page.found.get("events").children.length, 0);
});

function opened(answers, hash = `#${token}`) {
  return load("address", {
    hash,
    answers: { "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }), "/api/sign-in/finish": answer(200, { pass, teams: [] }), ...answers },
    get: async () => credential,
  });
}

test("the link's token is taken out of the address bar, opening it sends nothing of it, and one press signs in and confirms", async () => {
  const page = opened({ "/api/account/address/confirm": answer(200, { changed: true }) });
  await settle();

  assert.deepEqual(page.replaced, ["/address"]);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin"]);
  assert.doesNotMatch(JSON.stringify(page.sent), new RegExp(token));
  assert.equal(page.shown("confirming"), true);

  page.found.get("confirm").fire("click");
  await settle();

  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish", "/api/account/address/confirm"]);
  assert.deepEqual(page.sent[2].body, { pass, token });
  assert.equal(page.shown("confirming"), false);
  assert.equal(page.shown("changed"), true);
  assert.equal(page.shown("problem"), false);
});

test("a refused confirmation says what it may have been, offers a new link, and the press again", async () => {
  const page = opened({ "/api/account/address/confirm": answer(400) });
  await settle();

  page.found.get("confirm").fire("click");
  await settle();

  assert.equal(page.shown("changed"), false);
  assert.match(page.text("problem"), /We couldn't change your email address/);
  assert.equal(page.shown("ask-again"), true);
  assert.equal(page.found.get("ask-again").href, "/account");
  assert.equal(page.shown("confirming"), true);
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a confirmation the service could not make says so and can be pressed again", async () => {
  const page = opened({ "/api/account/address/confirm": answer(503, { error: "unavailable" }) });
  await settle();

  page.found.get("confirm").fire("click");
  await settle();

  assert.match(page.text("problem"), /The service is temporarily unavailable/);
  assert.equal(page.shown("ask-again"), false);
  assert.equal(page.shown("changed"), false);
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a passkey that does not sign in confirms nothing", async () => {
  const page = opened({ "/api/sign-in/finish": answer(400) });
  await settle();

  page.found.get("confirm").fire("click");
  await settle();

  assert.match(page.text("problem"), /We couldn't verify that passkey/);
  assert.equal(page.paths().includes("/api/account/address/confirm"), false);
});

test("a page opened without a token asks for the mail's link and sends nothing", async () => {
  for (const hash of ["", "#", "#short", `#${token}x`, `#${token.slice(1)}.`]) {
    const page = opened({}, hash);
    await settle();

    assert.equal(page.sent.length, 0, hash);
    assert.match(page.text("problem"), /Open the link from your verification email/, hash);
    assert.equal(page.shown("ask-again"), true, hash);
  }
});



async function leaving(answers, typed = "delete", more = {}) {
  const page = await signedIn(answers, more);
  page.found.get("leave").fire("click");
  await settle();
  page.found.get("leave-word").value = typed;
  page.found.get("leave-word").fire("input");
  return page;
}

const freshPass = "F".repeat(42) + "w";

test("the deletion is asked in the page, its red button shows only for the word, and nothing is sent until the passkey is asked again", async () => {
  const page = await signedIn({});
  assert.equal(page.shown("leave-question"), false);
  const before = page.sent.length;

  page.found.get("leave").fire("click");
  await settle();
  assert.equal(page.shown("leave"), false);
  assert.equal(page.shown("leave-question"), true);
  const question = read("account.html").split('id="leave-question"')[1].split("</div>")[0].replace(/\s+/g, " ");
  assert.match(question, /Deleting your account permanently removes your email address, passkeys, login history, and team memberships/);
  assert.match(question, /Teams keep their records, including your name and contributions/);
  assert.match(question, /Transfer ownership of every team you own/);
  assert.match(question, /activity logs keep your old and new email addresses for up to 180 days after a change/);
  assert.equal(page.shown("leave-do"), false);
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);

  for (const typed of ["", "delet", "Delete", "DELETE", "delete it"]) {
    page.found.get("leave-word").value = typed;
    page.found.get("leave-word").fire("input");
    assert.equal(page.shown("leave-do"), false, typed);
  }
  page.found.get("leave-word").value = " delete ";
  page.found.get("leave-word").fire("input");
  assert.equal(page.shown("leave-do"), true);

  page.found.get("leave-keep").fire("click");
  assert.equal(page.shown("leave-question"), false);
  assert.equal(page.shown("leave"), true);
  assert.equal(page.found.get("leave-word").value, "");
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);
});

test("the red button asks for the passkey, checks the fresh pass is this account's, and deletes with it and the word", async () => {
  let finished = 0;
  const page = await leaving({
    "/api/sign-in/finish": () => answer(200, { pass: finished++ === 0 ? pass : freshPass, teams: [] }),
    "/api/account/delete": answer(200, { deleted: true, ownsTeam: false }),
  });
  const before = page.sent.length;

  page.found.get("leave-do").fire("click");
  await settle();

  assert.equal(page.asked.length, 2);
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/finish", "/api/account/read", "/api/account/delete"]);
  assert.deepEqual(page.sent.at(-2).body, { pass: freshPass });
  assert.deepEqual(page.sent.at(-1).body, { pass: freshPass, address: "ada@example.com", confirmation: "delete" });
  assert.equal(page.sent.at(-1).init.headers["X-Inferno"], "1");
  assert.equal(page.shown("account"), false);
  assert.equal(page.shown("deleted"), true);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.shown("ready"), false);
});

test("deletion keeps its confirmation on device retry and writes only after verified proof", async () => {
  let attempts = 0;
  let finishPrompt;
  const prompt = new Promise((resolve) => { finishPrompt = resolve; });
  const page = await leaving({
    "/api/account/delete": answer(200, { deleted: true }),
  }, "delete", {
    get: () => ++attempts === 1 ? credential : null,
    browserGet: () => prompt,
  });
  const confirm = page.found.get("leave-do");
  const input = page.found.get("leave-word");
  const cancel = page.found.get("leave-keep");
  const before = page.sent.length;
  assert.equal(confirm.textContent, "Delete my account");

  confirm.fire("click");
  await settle();
  assert.deepEqual(page.paths().slice(before), []);
  assert.equal(input.value, "delete");
  assert.equal(page.check.state, "failed");
  assert.equal(page.check.line, "Passkey verification was canceled or timed out. Try again.");
  assert.equal(page.shown("problem"), false);
  assert.equal(confirm.textContent, "Delete my account");
  assert.equal(page.browserAsked.length, 0);

  page.check.press("Use another device");
  confirm.fire("click");
  cancel.fire("click");
  assert.equal(page.asked.length, 2);
  assert.equal(page.browserAsked.length, 1);
  assert.deepEqual(JSON.parse(JSON.stringify(page.browserAsked[0].publicKey.hints)), ["security-key", "hybrid"]);
  assert.equal(input.disabled, true);
  assert.equal(cancel.disabled, true);
  assert.equal(page.shown("leave-question"), true);
  assert.deepEqual(page.paths().slice(before), []);

  finishPrompt(credential);
  await settle();
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/finish", "/api/account/read", "/api/account/delete"]);
  assert.deepEqual(page.sent.at(-1).body, { pass, address: account.address, confirmation: "delete" });
  assert.equal(page.shown("deleted"), true);
  assert.equal(page.check.open, false);
});

test("canceling the check leaves the account and the typed confirmation, and a late answer deletes nothing", async () => {
  let finishes = 0;
  let answerFinish;
  const page = await leaving({
    "/api/sign-in/finish": () => ++finishes === 1 ? answer(200, { pass, teams: [] })
      : new Promise((resolve) => { answerFinish = resolve; }),
    "/api/account/delete": answer(200, { deleted: true }),
  });
  const confirm = page.found.get("leave-do");
  confirm.fire("click");
  await settle();
  assert.equal(page.check.state, "waiting");
  page.check.press("Cancel");
  assert.equal(page.check.open, false);
  assert.equal(page.found.get("leave-word").disabled, false);
  answerFinish(answer(200, { pass: freshPass, teams: [] }));
  await settle();
  assert.equal(page.paths().includes("/api/account/delete"), false);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.shown("leave-question"), true);
  assert.equal(page.found.get("leave-word").value, "delete");
  assert.equal(confirm.disabled, false, "The used ceremony was replaced");
  assert.equal(confirm.focusCount, 1);
});

test("deletion ignores late verification when the typed word or live account session changes", async () => {
  for (const reason of ["word changed", "session changed"]) {
    let finishSignIn;
    const storage = new Map([[viewKey, view]]);
    const page = await viewing({
      "/api/sign-in/finish": () => new Promise((resolve) => { finishSignIn = resolve; }),
      "/api/account/delete": answer(200, { deleted: true }),
    }, { storage });
    const input = page.found.get("leave-word");
    const confirm = page.found.get("leave-do");
    page.found.get("leave").fire("click");
    await settle();
    confirm.fire("click");
    await settle();
    assert.equal(page.asked.length, 0, "A hidden confirmation cannot start verification");

    input.value = "delete";
    input.fire("input");
    confirm.fire("click");
    await settle();
    assert.equal(typeof finishSignIn, "function");
    assert.equal(page.paths().includes("/api/account/delete"), false);
    if (reason === "word changed") {
      input.value = "";
      input.fire("input");
    } else {
      storage.set(viewKey, "W".repeat(42) + "w");
      page.fireWindow("storage", { key: viewKey });
    }
    finishSignIn(answer(200, { pass: freshPass, account: rowId }));
    await settle();
    assert.equal(page.paths().includes("/api/account/delete"), false, reason);
    assert.equal(page.shown("leave-do"), false, reason);
    assert.equal(page.shown("leave-question"), reason === "word changed");
    assert.equal(input.disabled, false, reason);
  }
});

test("a passkey of another account deletes nothing", async () => {
  let reads = 0;
  const page = await leaving({
    "/api/account/read": () => answer(200, reads++ === 0 ? account : { address: "grace@example.com", events: [] }),
    "/api/account/delete": answer(200, { deleted: true, ownsTeam: false }),
  });

  page.found.get("leave-do").fire("click");
  await settle();

  const posted = page.sent.filter((request) => request.path === "/api/account/delete");
  assert.deepEqual(
    posted.map((request) => request.body.address),
    posted.map(() => "ada@example.com"),
  );
  assert.deepEqual(posted, []);
  assert.match(page.text("problem"), /Use a passkey for this account or sign in again/);
  assert.equal(page.shown("account"), true);
  assert.equal(page.text("address"), "ada@example.com");
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("an account that owns a team is told to hand it over, and the page goes on", async () => {
  const page = await leaving({ "/api/account/delete": answer(200, { deleted: false, ownsTeam: true }) });

  page.found.get("leave-do").fire("click");
  await settle();

  assert.match(page.text("problem"), /Transfer ownership of every team you own before deleting your account/);
  assert.equal(page.shown("account"), true);
  assert.equal(page.shown("deleted"), false);
  assert.equal(page.shown("leave-question"), false);
  assert.equal(page.shown("leave"), true);
});

test("a refused deletion ends the sitting, and one the service could not make can be pressed again", async () => {
  const refused = await leaving({ "/api/account/delete": answer(400) });
  refused.found.get("leave-do").fire("click");
  await settle();
  assert.match(refused.text("problem"), /We couldn't delete your account/);
  assert.equal(refused.shown("account"), false);
  assert.equal(refused.shown("ready"), true);
  assert.equal(refused.shown("deleted"), false);

  const failed = await leaving({ "/api/account/delete": answer(503, { error: "unavailable" }) });
  failed.found.get("leave-do").fire("click");
  await settle();
  assert.match(failed.text("problem"), /The service is temporarily unavailable/);
  assert.equal(failed.shown("account"), true);
  assert.equal(failed.shown("leave-question"), true);
  assert.equal(failed.found.get("leave-keep").disabled, false);
  assert.equal(failed.paths().at(-1), "/api/sign-in/begin");
});

test("a passkey that does not sign in deletes nothing", async () => {
  let finished = 0;
  const page = await leaving({
    "/api/sign-in/finish": () => (finished++ === 0 ? answer(200, { pass, teams: [] }) : answer(400)),
  });

  page.found.get("leave-do").fire("click");
  await settle();

  assert.match(page.text("problem"), /We couldn't verify that passkey/);
  assert.equal(page.paths().includes("/api/account/delete"), false);
  assert.equal(page.shown("account"), true);
});

test("the question's ceremony is renewed while it is open and no more once it is left", async () => {
  const page = await signedIn({});
  page.found.get("leave").fire("click");
  await settle();
  let before = page.sent.length;
  page.fireTimers();
  await settle();
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);

  page.found.get("leave-keep").fire("click");
  await settle();
  before = page.sent.length;
  for (let i = 0; i < 3; i++) {
    page.fireTimers();
    await settle();
  }
  assert.deepEqual(page.paths().slice(before), []);
  assert.equal(page.shown("problem"), false);

  page.found.get("leave").fire("click");
  await settle();
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});



const made = {
  id: "new",
  toJSON: () => ({
    id: "new",
    rawId: "new",
    type: "public-key",
    response: { clientDataJSON: "x", attestationObject: "a", transports: ["hybrid"] },
    clientExtensionResults: {},
  }),
};

const spare = { id: "p-3", name: "Spare key", addedAt: "2026-12-16T09:00:00+00:00", lastUsedAt: null };

// The sign-in's finish as the service answers it: the sitting's pass first, then a fresh pass for
// the passkey asked again.
function finishing(teams = [], refreshedTeams = teams) {
  let answered = 0;
  return () => answer(200, answered++ === 0 ? { pass, teams } : { pass: freshPass, teams: refreshedTeams });
}

test("the passkeys are listed as text, an unnamed one called so, each with when it was added and last used", async () => {
  const marked = { ...key, name: "<b>Key</b>" };
  const page = await signedIn({ "/api/account/read": answer(200, { ...account, passkeys: [phone, marked] }) });

  const items = page.found.get("passkeys").children;
  assert.equal(items.length, 2);
  assert.equal(items[0].children[0].textContent, "Phone");
  assert.equal(textOf(items[0].children[1]).startsWith("Added "), true);
  assert.match(textOf(items[0].children[1]), /, last used /);
  assert.equal(items[0].children[1].children[1].dateTime, "2026-12-01T09:00:00+00:00");
  assert.equal(items[0].children[1].children[3].dateTime, "2026-12-12T12:00:00+00:00");
  assert.equal(items[1].children[0].textContent, "<b>Key</b>");
  assert.match(textOf(items[1].children[1]), /, never used$/);
  assert.deepEqual([items[1].children[2].textContent, items[1].children[3].textContent], ["Rename", "Remove"]);
  assert.equal(page.shown("passkey-count"), false);
  assert.equal(page.shown("adding"), true);

  const unnamed = await signedIn({});
  assert.equal(unnamed.found.get("passkeys").children[1].children[0].textContent, "Unnamed passkey");
});

test("at ten passkeys the page says ten of ten and offers no adding", async () => {
  const ten = Array.from({ length: 10 }, (_, i) => ({ ...key, id: `p-${i}` }));
  const page = await signedIn({ "/api/account/read": answer(200, { ...account, passkeys: ten }) });

  assert.equal(page.shown("passkey-count"), true);
  assert.equal(page.text("passkey-count"), "10 of 10 passkeys. Remove one to add another.");
  assert.equal(page.shown("adding"), false);
});

async function adding(answers, name = "  Spare key ", more = {}) {
  const page = await signedIn(answers, { create: async () => made, ...more });
  page.found.get("add").fire("click");
  await settle();
  page.found.get("add-name").value = name;
  return page;
}

test("Add key opens the shared popup from its own click, and Cancel returns to the draft", async () => {
  let assertions = 0;
  let finishPrompt;
  const pending = new Promise((resolve) => { finishPrompt = resolve; });
  const page = await adding({}, "  <b>Spare key</b>  ", { get: () => ++assertions === 1 ? credential : pending });
  const verify = page.found.get("add-verify");
  assert.equal(page.shown("add-draft"), true);
  assert.equal(page.shown("add-creation"), false);
  assert.equal(page.found.get("add-name").focusCount, 1);

  verify.fire("click");
  assert.equal(page.asked.length, 2);
  assert.equal(page.check.state, "waiting");
  assert.equal(page.check.line, "Use your passkey to add a passkey.");
  assert.equal(page.found.get("add-name").disabled, true);
  page.found.get("add-keep").fire("click");
  assert.equal(page.shown("add-question"), true);

  page.check.escape();
  assert.equal(page.check.open, false);
  assert.equal(verify.focusCount, 1);
  assert.equal(page.found.get("add-name").disabled, false);
  assert.equal(page.found.get("add-name").value, "  <b>Spare key</b>  ");
  finishPrompt(credential);
  await settle();
  assert.equal(page.shown("add-draft"), true);
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/finish").length, 1);
  assert.equal(page.paths().includes("/api/account/passkeys/begin"), false);

  page.found.get("add-keep").fire("click");
  assert.equal(page.shown("add-question"), false);
  assert.equal(page.found.get("add-name").value, "");
  assert.equal(page.found.get("add").focusCount, 1);
});

test("Cancel after a refused prompt discards the verification and requires a fresh proof for the same name", async () => {
  let ceremonies = 0;
  const page = await adding({
    "/api/sign-in/finish": finishing(),
    "/api/account/passkeys/begin": () => answer(200, { ceremony: `n-${++ceremonies}`, options: {} }),
  }, "  Spare key ", { create: async () => null });
  page.found.get("add-verify").fire("click");
  await settle();
  assert.equal(page.shown("add-choices"), true);
  assert.equal(ceremonies, 1);

  page.found.get("add-keep").fire("click");
  assert.equal(page.shown("add-choices"), false);
  assert.equal(page.shown("add-retry"), false);
  page.found.get("add-again").fire("click");
  await settle();
  assert.equal(page.created.length, 1);
  assert.equal(page.found.get("add-name").value, "  Spare key ");
  await settle();
  assert.equal(page.shown("add-creation"), false);
  assert.equal(page.asked.length, 2);

  page.found.get("add-verify").fire("click");
  await settle();
  assert.equal(page.created.length, 2);
  assert.equal(page.asked.length, 3);
  assert.equal(ceremonies, 2);
});

test("a late verification result cannot revive a discarded passkey draft", async () => {
  for (const reason of ["another Account action", "a new app session"]) {
    let finishPrompt;
    const pending = new Promise((resolve) => { finishPrompt = resolve; });
    const storage = new Map([[viewKey, view]]);
    const page = await viewing({}, { get: () => pending, storage });
    page.found.get("add").fire("click");
    await settle();
    page.found.get("add-verify").fire("click");
    assert.equal(page.asked.length, 1);
    if (reason === "another Account action") {
      page.found.get("passkeys").children[0].children[2].fire("click");
    } else {
      storage.set(viewKey, "W".repeat(42) + "w");
      page.fireWindow("storage", { key: viewKey });
    }
    finishPrompt(reason === "a new app session" ? null : credential);
    await settle();
    assert.equal(page.check.open, false, reason);
    assert.equal(page.shown("add-question"), false, reason);
    assert.equal(page.shown("add-retry"), false, reason);
    assert.equal(page.paths().includes("/api/sign-in/finish"), false, reason);
    assert.equal(page.paths().includes("/api/account/passkeys/begin"), false, reason);
  }
});

test("one press on Add key verifies and then opens the creation prompt, which the end of the check leaves alone", async () => {
  let added = false;
  let page;
  let finishCreation;
  const atPrompt = {};
  const creation = new Promise((resolve) => { finishCreation = resolve; });
  const addedEvent = { ...event("passkey added", `passkey ${rowId}`), at: "2026-12-16T09:00:00+00:00" };
  const sessionEvent = event("signed in", `sign-in ${rowId} to team ${inferno.id}`);
  page = await adding({
    "/api/sign-in/finish": finishing([inferno], [{ ...inferno, name: "Inferno Racing" }]),
    "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
    "/api/account/passkeys/finish": () => {
      added = true;
      return answer(200, { passkeys: [phone, key, spare] });
    },
    "/api/account/read": () => answer(200, {
      ...account,
      passkeys: added ? [phone, key, spare] : account.passkeys,
      events: added ? [addedEvent, sessionEvent, ...account.events] : [sessionEvent, ...account.events],
    }),
  }, " Spare key ", {
    create() {
      atPrompt.popup = page.check.open;
      atPrompt.focused = page.found.get("add-status").focusCount;
      return creation;
    },
    browserCreate: () => assert.fail("The regular path uses the instance method"),
  });
  assert.equal(eventLabels(page)[0], "Signed in to Inferno");
  assert.equal(page.shown("add-question"), true);
  assert.equal(page.shown("add-choices"), false);
  const before = page.sent.length;

  page.found.get("add-verify").fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/finish", "/api/account/read", "/api/account/passkeys/begin"]);
  assert.deepEqual(page.sent[before + 1].body, { pass: freshPass });
  assert.deepEqual(page.sent[before + 2].body, { pass: freshPass, address: "ada@example.com", name: "Spare key" });
  assert.deepEqual(JSON.parse(JSON.stringify(page.created)), [{ publicKey: { made: { challenge: "BBBB" } } }]);
  assert.deepEqual(atPrompt, { popup: false, focused: 1 });
  assert.equal(page.check.open, false);
  assert.equal(page.shown("add-draft"), false);
  assert.equal(page.shown("add-status"), true);
  assert.equal(page.shown("add-choices"), false);
  assert.equal(page.found.get("add-keep").disabled, true);
  page.found.get("add-keep").fire("click");
  assert.equal(page.shown("add-creation"), true);

  finishCreation(made);
  await settle();
  assert.equal(page.browserCreated.length, 0);

  assert.deepEqual(page.paths().slice(-3), ["/api/account/passkeys/finish", "/api/account/read", "/api/account/teams-deleting"]);
  assert.deepEqual(page.sent.at(-3).body, {
    pass: freshPass,
    ceremony: "n-1",
    credential: made.toJSON(),
    name: "Spare key",
  });
  assert.deepEqual(page.sent.at(-2).body, { pass: freshPass });
  assert.deepEqual(page.sent.at(-1).body, { pass: freshPass });
  assert.deepEqual(eventLabels(page).slice(0, 2), ["Passkey added", "Signed in to Inferno Racing"]);
  assert.doesNotMatch(page.text("events"), /00000000-/);
  assert.equal(page.found.get("passkeys").children.length, 3);
  assert.equal(page.found.get("passkeys").children[2].children[0].textContent, "Spare key");
  assert.equal(page.shown("add-question"), false);
  assert.equal(page.shown("add"), true);
  assert.match(page.text("passkey-done"), /Passkey added/);
  assert.equal(page.shown("problem"), false);
});

test("a refused prompt offers Try again and Use another device under the same check and ceremony", async () => {
  const serverOptions = {
    rp: { id: "auth.staging.inferno.racing", name: "Inferno Racing" },
    user: { id: "AAA", name: "ada@example.com", displayName: "Ada" },
    challenge: "BBB",
    excludeCredentials: [{ id: "CCC", type: "public-key", transports: ["internal"] }],
    pubKeyCredParams: [{ type: "public-key", alg: -7 }],
    authenticatorSelection: { residentKey: "required", userVerification: "required" },
    attestation: "none",
    timeout: 300000,
  };
  const parsedOptions = {
    ...serverOptions,
    user: { ...serverOptions.user, id: Uint8Array.of(0) },
    challenge: Uint8Array.of(1),
    excludeCredentials: [{ ...serverOptions.excludeCredentials[0], id: Uint8Array.of(2) }],
  };
  let rejectFirst;
  const first = new Promise((_, reject) => {
    rejectFirst = reject;
  });
  let registrationAttempts = 0;
  const page = await adding(
    {
      "/api/sign-in/finish": finishing(),
      "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: serverOptions }),
      "/api/account/passkeys/finish": answer(200, { passkeys: [phone, key, spare] }),
    },
    "Spare key",
    {
      create: async () => { throw Object.assign(new Error("cancelled"), { name: "NotAllowedError" }); },
      parseCreation(options) {
        assert.equal(options, serverOptions);
        return { ...parsedOptions };
      },
      browserCreate: () => (registrationAttempts++ === 0 ? first : Promise.resolve(made)),
    },
  );
  page.found.get("add-verify").fire("click");
  await settle();

  assert.equal(page.asked.length, 2);
  assert.equal(page.browserCreated.length, 0);
  assert.equal(page.created.length, 1);
  assert.equal(page.paths().includes("/api/account/passkeys/finish"), false);
  assert.equal(page.shown("add-status"), false);
  assert.equal(page.shown("add-choices"), true);
  assert.equal(page.text("add-again"), "Try again");
  assert.equal(page.text("add-other"), "Use another device");
  assert.equal(page.found.get("add-again").focusCount, 1);
  assert.match(page.text("add-retry"), /Try again or use another device/);
  assert.equal(page.shown("add-retry"), true);
  assert.equal(page.shown("problem"), false);

  page.found.get("add-again").fire("click");
  assert.equal(page.created.length, 2);
  assert.equal(page.shown("add-choices"), false);
  assert.equal(page.shown("add-retry"), false);
  await settle();
  assert.equal(page.shown("add-choices"), true);
  assert.equal(page.browserCreated.length, 0);

  page.found.get("add-other").fire("click");
  assert.equal(page.shown("add-retry"), false);
  assert.deepEqual(structuredClone(page.browserCreated[0].publicKey), {
    ...parsedOptions,
    hints: ["security-key", "hybrid"],
  });
  for (const id of ["add-again", "add-other", "add-keep"]) {
    assert.equal(page.found.get(id).disabled, true);
  }
  page.found.get("add-again").fire("click");
  page.found.get("add-other").fire("click");
  assert.equal(page.created.length, 2);
  assert.equal(page.browserCreated.length, 1);

  rejectFirst(Object.assign(new Error("cancelled"), { name: "NotAllowedError" }));
  await settle();
  assert.match(page.text("add-retry"), /Try again or use another device/);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.paths().includes("/api/account/passkeys/finish"), false);
  for (const id of ["add-again", "add-other", "add-keep"]) {
    assert.equal(page.found.get(id).disabled, false);
  }
  page.found.get("add-other").fire("click");
  await settle();

  assert.equal(page.browserCreated.length, 2);
  assert.equal(page.shown("add-retry"), false);
  assert.equal(page.created.length, 2);
  assert.equal(page.asked.length, 2);
  assert.equal(page.paths().filter((path) => path === "/api/account/passkeys/begin").length, 1);
  const finishes = page.sent.filter(({ path }) => path === "/api/account/passkeys/finish");
  assert.deepEqual(finishes.map(({ body }) => body), [{ pass: freshPass, ceremony: "n-1", credential: made.toJSON(), name: "Spare key" }]);
});

test("a null result offers another device even when the browser has no native creation method", async () => {
  const page = await adding(
    { "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }) },
    "Spare key",
    { create: async () => null },
  );
  page.found.get("add-verify").fire("click");
  await settle();

  assert.equal(page.shown("add-choices"), true);
  page.found.get("add-other").fire("click");
  assert.equal(page.shown("add-choices"), true);
  assert.match(page.text("add-retry"), /can’t open a prompt for another device/);
  assert.equal(page.shown("problem"), false);
  page.found.get("add-keep").fire("click");
  assert.equal(page.shown("add-retry"), false);
  assert.equal(page.paths().includes("/api/account/passkeys/finish"), false);
  assert.deepEqual(structuredClone(page.created), [{ publicKey: { made: { challenge: "BBBB" } } }]);
});

test("a passkey made after its form closed or its session changed is not sent, and the page says so", async () => {
  for (const reason of ["another Account action", "a new app session"]) {
    let finishCreation;
    const creation = new Promise((resolve) => { finishCreation = resolve; });
    const storage = new Map([[viewKey, view]]);
    const page = await viewing({
      "/api/sign-in/finish": answer(200, { account: rowId, pass: freshPass }),
      "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: {} }),
    }, { create: () => creation, storage });
    page.found.get("add").fire("click");
    await settle();
    page.found.get("add-verify").fire("click");
    await settle();
    assert.equal(page.created.length, 1, reason);
    if (reason === "another Account action") {
      page.found.get("passkeys").children[0].children[2].fire("click");
    } else {
      storage.set(viewKey, "W".repeat(42) + "w");
      page.fireWindow("storage", { key: viewKey });
    }
    finishCreation(made);
    await settle();
    assert.equal(page.shown("add-question"), false, reason);
    assert.match(page.text("problem"), /We couldn't confirm the new passkey/, reason);
    assert.equal(page.paths().includes("/api/account/passkeys/finish"), false, reason);
  }
});

test("a server refusal after creation asks the user to start again instead of creating another credential", async () => {
  const page = await adding({
    "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
    "/api/account/passkeys/finish": answer(400),
  });
  page.found.get("add-verify").fire("click");
  await settle();
  page.found.get("add-again").fire("click");

  assert.equal(page.created.length, 1);
  assert.equal(page.browserCreated.length, 0);
  assert.equal(page.paths().filter((path) => path === "/api/account/passkeys/finish").length, 1);
  assert.equal(page.shown("add-question"), false);
  assert.match(page.text("problem"), /We couldn't confirm the new passkey/);
});

test("a passkey added with no name sends none", async () => {
  const page = await adding(
    {
      "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
      "/api/account/passkeys/finish": answer(200, { passkeys: [phone, key, { ...spare, name: null }] }),
    },
    "   ",
  );

  page.found.get("add-verify").fire("click");
  await settle();

  const begun = page.sent.find((request) => request.path === "/api/account/passkeys/begin");
  assert.equal(begun.body.name, null);
  assert.equal(page.sent.find((request) => request.path === "/api/account/passkeys/finish").body.name, null);
});

const unseen = [0x200b, 0x202e, 0xfeff, 0xe0041];

test("a name that cannot be one is said before the passkey is asked, and nothing is sent", async () => {
  for (const name of ["x".repeat(61), "two\nlines", `next${String.fromCodePoint(0x85)}line`, ...unseen.map((point) => `Desk${String.fromCodePoint(point)}key`)]) {
    const page = await adding({}, name);
    const before = page.sent.length;

    page.found.get("add-verify").fire("click");
    await settle();
    assert.equal(page.shown("add-draft"), true);

    assert.equal(page.asked.length, 1, name);
    assert.equal(page.sent.length, before, name);
    assert.match(page.text("add-retry"), /Use up to 60 characters on one line\. Remove any hidden characters/, name);
  }
  const page = await adding({ "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: {} }) }, "🔑".repeat(60));
  page.found.get("add-verify").fire("click");
  await settle();
  assert.equal(page.paths().includes("/api/account/passkeys/begin"), true);
});

test("another account's passkey adds nothing: no ceremony is begun, and the page says so", async () => {
  const page = await adding({
    "/api/account/read": (body) => answer(200, body.pass === pass ? account : { ...account, address: "eve@example.com" }),
    "/api/sign-in/finish": finishing(),
  });
  page.found.get("add-verify").fire("click");
  await settle();

  assert.equal(page.paths().includes("/api/account/passkeys/begin"), false);
  assert.equal(page.check.open, false);
  assert.match(page.text("add-retry"), /Use a passkey for this account or sign in again/);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.created.length, 0);
});

test("a window the device refuses, as one that holds a passkey of the account, says so and keeps the ceremony for another press", async () => {
  const page = await adding(
    {
      "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
      "/api/account/passkeys/finish": answer(200, { passkeys: [phone, key, spare] }),
    },
    "Spare key",
    {
      create: async () => {
        throw Object.assign(new Error("excluded"), { name: "InvalidStateError" });
      },
      browserCreate: async () => made,
    },
  );
  page.found.get("add-verify").fire("click");
  await settle();

  assert.match(page.text("add-retry"), /already has a passkey for this account/);
  assert.equal(page.paths().includes("/api/account/passkeys/finish"), false);
  assert.equal(page.browserCreated.length, 0);

  page.found.get("add-other").fire("click");
  await settle();
  assert.equal(page.paths().filter((path) => path === "/api/account/passkeys/begin").length, 1);
  assert.deepEqual(page.sent.find((request) => request.path === "/api/account/passkeys/finish").body.ceremony, "n-1");
  assert.match(page.text("passkey-done"), /Passkey added/);
});

test("a new passkey's ceremony held past its time is not used: the page says to start again", async () => {
  let time = 0;
  const page = await adding(
    { "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: {} }) },
    "Spare key",
    { now: () => time, create: async () => null, browserCreate: () => assert.fail("An expired ceremony must not open the chooser") },
  );
  page.found.get("add-verify").fire("click");
  await settle();
  assert.equal(page.shown("add-choices"), true);

  time = 4 * 60 * 1000;
  page.found.get("add-other").fire("click");
  await settle();

  assert.equal(page.created.length, 1);
  assert.equal(page.browserCreated.length, 0);
  assert.match(page.text("problem"), /Passkey setup expired/);
  assert.equal(page.shown("add-question"), false);
});

test("an add the service refuses says no passkey was added, and ten passkeys says the most", async () => {
  const page = await adding({ "/api/account/passkeys/begin": answer(400) });
  page.found.get("add-verify").fire("click");
  await settle();
  assert.match(page.text("problem"), /We couldn't add a passkey/);
  assert.equal(page.shown("add-question"), false);

  const ten = Array.from({ length: 10 }, (_, i) => ({ ...key, id: `p-${i}` }));
  let full = false;
  const later = await adding({
    "/api/account/passkeys/begin": answer(400),
    "/api/account/read": () => answer(200, full ? { ...account, passkeys: ten } : account),
  });
  full = true;
  later.found.get("add-verify").fire("click");
  await settle();
  assert.match(later.text("problem"), /You have 10 passkeys/);
  assert.equal(later.shown("adding"), false);
});

test("a passkey is named after fresh verification, and the list drawn again", async () => {
  const page = await signedIn({ "/api/sign-in/finish": finishing(), "/api/account/passkeys/rename": answer(200, { passkeys: [phone, { ...key, name: "Desk key" }] }) });
  page.found.get("passkeys").children[1].children[2].fire("click");
  await settle();
  assert.equal(page.shown("renaming"), true);
  assert.equal(page.text("rename-what"), "Unnamed passkey");
  assert.equal(page.found.get("rename-name").value, "");

  page.found.get("rename-name").value = "  ";
  page.found.get("rename-do").fire("click");
  await settle();
  assert.match(page.text("problem"), /Enter a name for the passkey/);
  assert.equal(page.paths().includes("/api/account/passkeys/rename"), false);

  page.found.get("rename-name").value = " Desk key ";
  page.found.get("rename-do").fire("click");
  await settle();

  assert.deepEqual(page.sent.at(-1).body, { pass: freshPass, passkey: "p-2", name: "Desk key" });
  assert.equal(page.found.get("passkeys").children[1].children[0].textContent, "Desk key");
  assert.equal(page.shown("renaming"), false);
  assert.match(page.text("passkey-done"), /Passkey renamed/);
});

async function removing(answers, index = 0) {
  const page = await signedIn(answers);
  page.found.get("passkeys").children[index].children[3].fire("click");
  await settle();
  return page;
}

test("a passkey is removed: the question names it, the passkey is asked again, and the passkeys that remain are shown with the session expired", async () => {
  const page = await removing({
    "/api/sign-in/finish": finishing([], [bravo]),
    "/api/account/passkeys/remove": answer(200, {
      removed: true,
      last: false,
      passkeys: [key],
      events: [
        event("passkey removed", `passkey ${rowId}: 2 passes removed, 0 codes and 1 sign-ins ended`),
        event("signed out", `sign-in ${rowId} to team ${bravo.id}`),
      ],
    }),
  });
  assert.equal(page.shown("removing"), true);
  assert.equal(page.text("remove-what"), "Phone");
  const question = read("account.html").split('id="removing"')[1].split("</section>")[0].replace(/\s+/g, " ");
  assert.match(question, /signs you out on all devices/);
  const before = page.sent.length;

  page.found.get("remove-do").fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(before, before + 3), ["/api/sign-in/finish", "/api/account/read", "/api/account/passkeys/remove"]);
  assert.deepEqual(page.sent[before + 2].body, { pass: freshPass, passkey: "p-1" });
  assert.equal(page.found.get("passkeys").children.length, 1);
  // The events come with the answer, since the page's pass went with the removal.
  assert.deepEqual(eventLabels(page), ["Passkey removed", "Signed out of <b>Bravo</b>"]);
  assert.doesNotMatch(page.text("events"), /00000000-|passes removed/);
  assert.equal(page.shown("removing"), false);
  assert.match(page.text("passkey-done"), /signed out on all devices/);
  // The pass went with the removal: the page asks to sign in again, and holds none to send.
  assert.equal(page.shown("ready"), true);
  page.found.get("new-address").value = "grace@example.com";
  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.paths().includes("/api/account/address/ask"), false);
});

test("the last passkey is not offered for removal: the page says to add another first", async () => {
  const page = await removing({ "/api/account/read": answer(200, { ...account, passkeys: [phone] }) });

  assert.equal(page.shown("removing"), false);
  assert.match(page.text("problem"), /Add another passkey before removing this one\./);
  assert.equal(page.paths().includes("/api/account/passkeys/remove"), false);
});

test("a removal the service answers as the last one (another was removed meanwhile) says so and removes nothing", async () => {
  const page = await removing({
    "/api/account/passkeys/remove": answer(200, { removed: false, last: true, passkeys: [key] }),
  });

  page.found.get("remove-do").fire("click");
  await settle();

  assert.match(page.text("problem"), /Add another passkey before removing this one/);
  assert.equal(page.found.get("passkeys").children.length, 1);
  assert.equal(page.shown("passkey-done"), false);
});

test("another account's passkey removes nothing, and Keep closes the question and stops its ceremony", async () => {
  const page = await removing({
    "/api/account/read": (body) => answer(200, body.pass === pass ? account : { ...account, address: "eve@example.com" }),
    "/api/sign-in/finish": finishing(),
  });

  page.found.get("remove-do").fire("click");
  await settle();
  assert.equal(page.paths().includes("/api/account/passkeys/remove"), false);
  assert.match(page.text("problem"), /Use a passkey for this account or sign in again/);

  page.found.get("remove-keep").fire("click");
  await settle();
  assert.equal(page.shown("removing"), false);
  const before = page.sent.length;
  page.fireTimers();
  await settle();
  assert.deepEqual(page.paths().slice(before), []);
});


test("an unconfirmed passkey addition explains how to check and retry", async () => {
  for (const [finish, read, ended] of [
    [answer(400), answer(200, account), false],
    [answer(503, { error: "unavailable" }), answer(200, account), false],
    [answer(400), answer(400), true],
  ]) {
    let reads = 0;
    const page = await adding({
      "/api/account/passkeys/begin": answer(200, { ceremony: "n-1", options: { challenge: "BBBB" } }),
      "/api/account/passkeys/finish": finish,
      "/api/account/read": () => (reads++ < 2 ? answer(200, account) : read),
    });
    page.found.get("add-verify").fire("click");
    await settle();

    assert.equal(page.created.length, 1);
    assert.match(page.text("problem"), /We couldn't confirm the new passkey\. Reload and sign in to check your passkeys\. If it's missing, remove it from where you saved it/);
    assert.equal(/Your session expired/.test(page.text("problem")), ended);
    assert.equal(page.shown("add-question"), false);
    assert.equal(page.shown("passkey-done"), false);
  }
});


const marked = { team: "t-1", name: "Alpha Racing", status: "deleted", deletedAt: "2026-12-10T10:00:00+00:00", purgeAfter: "2026-12-24T10:00:00+00:00" };

async function deleting(answers = {}, more = {}) {
  let finished = 0;
  let moved = false;
  const page = await signedIn({
    "/api/sign-in/finish": () => answer(200, { pass: finished++ === 0 ? pass : freshPass, teams: [], deleting: [] }),
    "/api/account/teams-deleting": () => answer(200, { teams: moved ? [] : [marked] }),
    "/api/account/restore-team": () => ((moved = true), answer(200, { done: true })),
    "/api/account/purge-team-now": () => ((moved = true), answer(200, { done: true })),
    ...answers,
  }, more);
  return page;
}

const teamItem = (page, at = 0) => page.found.get("deleting-list").children[at];

test("the teams the account is deleting are listed with when their 14 days end, as text; one being purged has no button", async () => {
  const page = await signedIn({
    "/api/account/teams-deleting": answer(200, {
      teams: [marked, { team: "t-2", name: "<b>Bravo</b>", status: "purging", deletedAt: marked.deletedAt, purgeAfter: marked.deletedAt }],
    }),
  });

  assert.equal(page.shown("teams-deleting"), true);
  assert.equal(page.found.get("deleting-list").children.length, 2);
  assert.match(
    textOf(teamItem(page)),
    /^Alpha Racing\. Marked for deletion on .+\. You can restore it until .+\. After that, the team and its data will be permanently deleted\.Restore the teamDelete permanently…$/,
  );
  assert.equal(textOf(teamItem(page, 1)), "<b>Bravo</b> is being permanently deleted along with all its data.");
  assert.equal(teamItem(page, 1).children[0].textContent, "<b>Bravo</b>");
  assert.equal(page.shown("team-question"), false);
});

test("restoring asks for the passkey again, checks the fresh pass is this account's, restores with it, and reads the list again", async () => {
  const page = await deleting();
  const before = page.sent.length;

  teamItem(page).children[3].fire("click");
  await settle();
  assert.equal(page.shown("team-question"), true);
  assert.match(page.text("team-question-text"), /^Restore Alpha Racing\? Members will regain access immediately\./);
  assert.equal(page.shown("team-name"), false);
  assert.equal(page.shown("team-do"), true);
  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);

  page.found.get("team-do").fire("click");
  await settle();

  const after = page.paths().slice(before);
  assert.deepEqual(after.slice(0, 4), ["/api/sign-in/begin", "/api/sign-in/finish", "/api/account/read", "/api/account/restore-team"]);
  assert.ok(after.slice(4).includes("/api/account/teams-deleting"));
  const restore = page.sent.find((request) => request.path === "/api/account/restore-team");
  assert.deepEqual(restore.body, { pass: freshPass, team: "t-1" });
  assert.equal(restore.init.headers["X-Inferno"], "1");
  assert.equal(page.shown("team-moved"), true);
  assert.equal(page.text("team-moved"), "Alpha Racing has been restored. Members can access it again.");
  assert.equal(page.shown("teams-deleting"), false);
  assert.equal(page.shown("team-question"), false);
  assert.equal(page.shown("problem"), false);
});

test("purging now shows its button only for the team's name as it is, and sends the name typed", async () => {
  const page = await deleting();

  teamItem(page).children[4].fire("click");
  await settle();
  assert.match(page.text("team-question-text"), /^Permanently delete Alpha Racing\? The team and all its data will be deleted within an hour/);
  assert.equal(page.shown("team-name"), true);
  for (const typed of ["", "alpha racing", "Alpha Racing ", "Alpha"]) {
    page.found.get("team-name").value = typed;
    page.found.get("team-name").fire("input");
    assert.equal(page.shown("team-do"), false, typed);
  }
  page.found.get("team-name").value = "Alpha Racing";
  page.found.get("team-name").fire("input");
  assert.equal(page.shown("team-do"), true);

  page.found.get("team-do").fire("click");
  await settle();

  assert.deepEqual(page.sent.find((request) => request.path === "/api/account/purge-team-now").body, { pass: freshPass, team: "t-1", name: "Alpha Racing" });
  assert.equal(page.paths().includes("/api/account/restore-team"), false);
  assert.equal(page.text("team-moved"), "Alpha Racing will be permanently deleted within an hour.");
});

test("a device retry keeps the reviewed team action and never writes on provider cancellation", async () => {
  for (const [purge, action, purpose] of [
    [false, "restore-team", "restore Alpha Racing"],
    [true, "purge-team-now", "permanently delete Alpha Racing"],
  ]) {
    let prompts = 0;
    const page = await deleting({}, {
      get: () => ++prompts === 1 ? credential : null,
      browserGet: () => credential,
    });
    teamItem(page).children[purge ? 4 : 3].fire("click");
    await settle();
    if (purge) {
      page.found.get("team-name").value = marked.name;
      page.found.get("team-name").fire("input");
    }
    const confirm = page.found.get("team-do");
    const initialLabel = confirm.textContent;
    confirm.fire("click");
    await settle();
    assert.equal(confirm.textContent, initialLabel);
    assert.equal(page.paths().includes("/api/account/" + action), false);

    page.check.press("Use another device");
    assert.equal(page.check.line, `Use your passkey to ${purpose}.`);
    await settle();
    assert.equal(page.check.open, false);
    assert.equal(page.browserAsked.length, 1);
    assert.equal(confirm.textContent, initialLabel);
    const moved = page.sent.filter((request) => request.path === "/api/account/" + action);
    assert.equal(moved.length, 1);
    assert.deepEqual(moved[0].body, {
      pass: freshPass, team: marked.team, ...(purge ? { name: marked.name } : {}),
    });
    assert.equal(page.shown("team-question"), false);
  }
});

test("a refused step says the team can no longer be restored and shows the list as it is; leaving it as it is sends nothing", async () => {
  const page = await deleting({ "/api/account/restore-team": answer(400) });

  teamItem(page).children[3].fire("click");
  await settle();
  page.found.get("team-keep").fire("click");
  await settle();
  assert.equal(page.shown("team-question"), false);
  assert.equal(page.shown("deleting-list"), true);
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/finish").length, 1);

  teamItem(page).children[3].fire("click");
  await settle();
  page.found.get("team-do").fire("click");
  await settle();
  assert.match(page.text("problem"), /We couldn't update the team/);
  assert.equal(page.shown("team-moved"), false);
  assert.equal(page.shown("teams-deleting"), true);
});

test("a passkey of another account restores nothing", async () => {
  let reads = 0;
  const page = await deleting({
    "/api/account/read": () => answer(200, reads++ === 0 ? account : { address: "grace@example.com", events: [] }),
  });

  teamItem(page).children[3].fire("click");
  await settle();
  page.found.get("team-do").fire("click");
  await settle();

  assert.equal(page.paths().includes("/api/account/restore-team"), false);
  assert.match(page.text("problem"), /Use a passkey for this account or sign in again/);
  assert.equal(page.shown("team-question"), true);
});

test("an account that owns a team it is deleting is told to purge it and come back, or restore it and hand it over", async () => {
  const page = await leaving({
    "/api/account/teams-deleting": answer(200, { teams: [marked] }),
    "/api/account/delete": answer(200, { deleted: false, ownsTeam: true }),
  });

  page.found.get("leave-do").fire("click");
  await settle();

  assert.match(
    page.text("problem"),
    /^You own Alpha Racing, which is scheduled for deletion\. Select Delete permanently to remove it sooner, or check back after .+\. You can also restore the team and transfer ownership\.$/,
  );
  assert.equal(page.shown("account"), true);
});

test("a link page keeps its fragment to itself, offers read-only, and shows the text to paste once", async () => {
  const [challenge, finished] = ["C".repeat(43), answer(200, { account: rowId, pass, teams: [inferno] })];
  const answers = { "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }), "/api/sign-in/finish": finished,
    "/api/sign-in/team": answer(200, { pass: token }), "/api/cli/link": answer(400) };
  const page = load("link", { hash: `#challenge=${challenge}&name=Pit%20laptop`, answers, get: async () => credential });
  await settle();
  assert.deepEqual([page.replaced, page.paths()], [["/link"], ["/api/sign-in/begin"]]);
  const approve = async () => {
    page.found.get("approve").fire("click");
    await settle();
  };
  await approve();
  assert.equal(page.text("name"), "Pit laptop");
  await approve();
  assert.match(page.text("problem"), /wasn't linked/);
  answers["/api/cli/link"] = answer(200, { paste: "made-up.text" });
  await approve();
  assert.equal(page.asked.length, 3);
  assert.deepEqual(page.sent.at(-1).body, { pass: token, challenge, name: "Pit laptop", kind: "cli", readOnly: true });
  assert.deepEqual([page.shown("access"), page.shown("uploads")], [true, false]);
  assert.deepEqual([page.found.get("paste").value, page.shown("linking"), page.shown("approve")], ["made-up.text", false, false]);
});

test("a link page opened by an uploader offers no choice, says it only uploads, and links one", async () => {
  const answers = { "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }), "/api/sign-in/finish": answer(200, { account: rowId, pass, teams: [inferno] }),
    "/api/sign-in/team": answer(200, { pass: token }), "/api/cli/link": answer(400) };
  const page = load("link", { hash: `#challenge=${token}&name=Garage%20PC&kind=uploader`, answers, get: async () => credential });
  await settle();
  for (let press = 0; press < 2; press++) {
    page.found.get("approve").fire("click");
    await settle();
  }
  assert.deepEqual([page.shown("linking"), page.shown("access"), page.shown("uploads")], [true, false, true]);
  assert.deepEqual(page.sent.find((request) => request.path === "/api/cli/link").body, { pass: token, challenge: token, name: "Garage PC", kind: "uploader", readOnly: false });
  assert.match(page.text("problem"), /Your role in this team can't upload files/);
});

test("Account lists a linked program and ends it only after the key", async () => {
  const client = { id: "c-9", team: inferno.id, kind: "cli", name: "Pit laptop", readOnly: true, linkedAt: phone.addedAt, lastUsedAt: phone.lastUsedAt };
  const page = await viewing({ "/api/view/account": answer(200, { ...viewAccount, clis: [client] }),
    "/api/sign-in/finish": answer(200, { account: rowId, pass }), "/api/cli/end": answer(200, { done: true }) });
  const [item] = page.found.get("clients").children;
  assert.match(textOf(item), /^Pit laptopCommand line, read-only in Inferno\. Linked .+, last used /);
  item.children.at(-1).fire("click");
  await settle();
  assert.equal(page.paths().includes("/api/cli/end"), false);
  page.found.get("unlink-do").fire("click");
  await settle();
  assert.deepEqual(page.sent.find((request) => request.path === "/api/cli/end").body, { pass, id: "c-9" });
});
