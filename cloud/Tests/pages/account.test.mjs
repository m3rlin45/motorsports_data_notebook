// The sign-in host's account page and the page a change of address's link opens
// (cloud/signin_web/account.* and address.*) outside a browser: each page's script runs after
// common.js in a context of its own, against the elements its HTML file has (by id, hidden or not
// as the file says), a stand-in for fetch, a stand-in for the browser's passkey dialog, and the
// few DOM calls the account page makes to list events. Run by `just cloud-pages-test` and by
// build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

// A node the page makes, or one of its HTML file's: text is only ever text.
function node(tag, attributes = "") {
  const listeners = {};
  return {
    tag,
    hidden: /\shidden\b/.test(attributes),
    disabled: false,
    textContent: "",
    value: "",
    className: "",
    dateTime: "",
    href: /\bhref="([^"]*)"/.exec(attributes)?.[1] ?? "",
    children: [],
    listeners,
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

// The elements a page's HTML has, by id: an element the script asks for that the page lacks fails.
function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], node(tag, attributes));
  }
  return found;
}

// What a node shows, as text: its own and its children's, in order.
const textOf = (shown) =>
  typeof shown === "string" ? shown : [shown.textContent, ...shown.children.map(textOf)].join("");

// A response as fetch gives one.
const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

// A page loaded: its elements, the requests it sent, and what it gave the passkey dialog.
function load(page, { hash = "", answers = {}, get, now = () => 0 } = {}) {
  const found = elements(read(`${page}.html`));
  const sent = [];
  const replaced = [];
  const asked = [];
  const context = {
    atob,
    btoa,
    URLSearchParams,
    console,
    Date: class extends Date {
      static now() {
        return now();
      }
    },
    // Timers are not run: a ceremony's renewal is minutes away and not what is tested here.
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`${page}.html has no element ${id}`);
        }
        return element;
      },
      createElement: (tag) => node(tag),
    },
    location: { hash, pathname: `/${page}` },
    history: { replaceState: (state, title, address) => replaced.push(address) },
    navigator: {
      credentials: {
        get(options) {
          asked.push(options);
          return get();
        },
      },
    },
    PublicKeyCredential: { parseRequestOptionsFromJSON: (json) => ({ parsed: json }) },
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
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  vm.runInContext(read(`${page}.js`), context, { filename: `${page}.js` });
  return {
    found,
    sent,
    replaced,
    asked,
    shown: (id) => !found.get(id).hidden,
    text: (id) => textOf(found.get(id)),
    paths: () => sent.map((request) => request.path),
  };
}

// Lets every awaited step of the page run.
const settle = async () => {
  for (let i = 0; i < 20; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

const options = { rpId: "auth.staging.inferno.racing", challenge: "AAAA" };

// A credential as the browser's dialog hands one back.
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

const account = {
  address: "ada@example.com",
  events: [
    { kind: "address changed", at: "2026-12-12T12:05:00+00:00", detail: "by change 0193" },
    { kind: "passkey used", at: "2026-12-12T12:00:00+00:00", detail: "passkey 0192" },
    { kind: "a kind of tomorrow's", at: "2026-12-12T11:00:00+00:00", detail: null },
    { kind: "<b>enrolled</b>", at: "2026-12-11T09:00:00+00:00", detail: "<img src=x onerror=alert(1)>" },
  ],
};

// The account page signed in: the ceremony opened, the button pressed, the pass given and the
// account read with it.
async function signedIn(answers, more = {}) {
  const page = load("account", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams: [{ id: "t", name: "Alpha Racing", role: "owner" }] }),
      "/api/account/read": answer(200, account),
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
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish", "/api/account/read"]);
  assert.deepEqual(page.sent[2].body, { pass });
  assert.equal(page.shown("ready"), false);
  assert.equal(page.shown("account"), true);
  assert.equal(page.text("address"), "ada@example.com");
  const items = page.found.get("events").children;
  assert.equal(items.length, 4);
  assert.equal(items[0].children[0].textContent, "Email address changed");
  assert.equal(items[0].children[2].dateTime, "2026-12-12T12:05:00+00:00");
  assert.equal(items[0].children[3].textContent, "by change 0193");
  assert.equal(items[2].children[0].textContent, "a kind of tomorrow's");
  assert.equal(items[2].children.length, 3);
  // Whatever an event holds is text, never markup.
  assert.equal(items[3].children[0].textContent, "<b>enrolled</b>");
  assert.equal(items[3].children[3].textContent, "<img src=x onerror=alert(1)>");
  assert.equal(page.shown("no-events"), false);
  // No team is picked or named.
  assert.doesNotMatch(page.text("account"), /Alpha Racing/);
});

test("a new address is asked for with the pass, and the page says one thing whatever became of it", async () => {
  const page = await signedIn({ "/api/account/address/ask": answer(200, {}) });
  page.found.get("new-address").value = "  Grace@Example.com ";

  page.found.get("ask").fire("click");
  assert.equal(page.shown("sending"), true);
  assert.equal(page.found.get("ask").disabled, true);
  await settle();

  assert.deepEqual(page.sent[3].path, "/api/account/address/ask");
  assert.deepEqual(page.sent[3].body, { pass, address: "Grace@Example.com" });
  assert.equal(page.sent[3].init.headers["X-Inferno"], "1");
  assert.equal(page.shown("sending"), false);
  assert.equal(page.shown("asked"), true);
  assert.equal(page.found.get("new-address").value, "");
  assert.equal(page.shown("problem"), false);
});

test("a refused ask is an address that cannot be mailed while the pass is still taken, and a sitting that ended when it is not", async () => {
  let live = true;
  const page = await signedIn({
    "/api/account/address/ask": answer(400),
    "/api/account/read": () => (live ? answer(200, account) : answer(400)),
  });
  page.found.get("new-address").value = "grace";

  page.found.get("ask").fire("click");
  await settle();
  assert.match(page.text("problem"), /not an email address a link can be mailed to/);
  assert.equal(page.shown("account"), true);

  live = false;
  page.found.get("ask").fire("click");
  await settle();
  assert.match(page.text("problem"), /Your sitting ended/);
  assert.equal(page.shown("account"), false);
  assert.equal(page.shown("ready"), true);
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a pass the page has held past its time is not sent: the sitting ended", async () => {
  let time = 0;
  const page = await signedIn({ "/api/account/address/ask": answer(200, {}) }, { now: () => time });
  const before = page.sent.length;
  time = 5 * 60 * 1000;
  page.found.get("new-address").value = "grace@example.com";

  page.found.get("ask").fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(before), ["/api/sign-in/begin"]);
  assert.match(page.text("problem"), /Your sitting ended/);
  assert.equal(page.shown("ready"), true);
});

test("an ask the service had no room for says to try again in a moment, and an empty address is not sent", async () => {
  const page = await signedIn({ "/api/account/address/ask": answer(503, { error: "busy" }) });
  const before = page.sent.length;

  page.found.get("new-address").value = "  ";
  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.sent.length, before);
  assert.match(page.text("problem"), /Give the new email address/);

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
  assert.match(page.text("problem"), /Your sitting ended/);
  assert.equal(page.shown("ready"), true);
});

test("an account with no events says so", async () => {
  const page = await signedIn({ "/api/account/read": answer(200, { address: "ada@example.com", events: [] }) });

  assert.equal(page.shown("no-events"), true);
  assert.equal(page.found.get("events").children.length, 0);
});

// The page a change's link opens.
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
  assert.match(page.text("problem"), /The address was not changed/);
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

  assert.match(page.text("problem"), /Something went wrong on our side/);
  assert.equal(page.shown("ask-again"), false);
  assert.equal(page.shown("changed"), false);
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a passkey that does not sign in confirms nothing", async () => {
  const page = opened({ "/api/sign-in/finish": answer(400) });
  await settle();

  page.found.get("confirm").fire("click");
  await settle();

  assert.match(page.text("problem"), /could not sign you in/);
  assert.equal(page.paths().includes("/api/account/address/confirm"), false);
});

test("a page opened without a token asks for the mail's link and sends nothing", async () => {
  for (const hash of ["", "#", "#short", `#${token}x`, `#${token.slice(1)}.`]) {
    const page = opened({}, hash);
    await settle();

    assert.equal(page.sent.length, 0, hash);
    assert.match(page.text("problem"), /opens from the link in a mail/, hash);
    assert.equal(page.shown("ask-again"), true, hash);
  }
});
