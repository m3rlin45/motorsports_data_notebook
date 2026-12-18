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
  const timers = new Map(); // the timers set and not cleared, by id
  let timerId = 0;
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
    // Timers run only when a test fires them (a ceremony's renewal is minutes away).
    setTimeout: (run) => {
      timers.set(++timerId, run);
      return timerId;
    },
    clearTimeout: (id) => {
      timers.delete(id);
    },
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
    // Runs every timer set and not cleared, as though their time had come.
    fireTimers: () => {
      const due = [...timers.values()];
      timers.clear();
      for (const run of due) {
        run();
      }
    },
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

test("a begin the service turned away as busy says so, and one that failed says it went wrong; each offers the retry", async () => {
  for (const [status, said] of [
    [503, /Too many people are signing in right now/],
    [500, /Something went wrong on our side/],
  ]) {
    const page = load("account", { answers: { "/api/sign-in/begin": answer(status, { error: "busy" }) } });
    await settle();
    assert.deepEqual(page.paths(), ["/api/sign-in/begin"]);
    assert.match(page.text("problem"), said);
    assert.equal(page.shown("retry"), true);
    assert.equal(page.found.get("sign-in").disabled, true);
  }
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


// --- Deleting the account ----------------------------------------------------------------------

// The account page signed in, its deletion's question opened and the word typed.
async function leaving(answers, typed = "delete") {
  const page = await signedIn(answers);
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
  // The question says what goes and what stays, in the page's own HTML.
  const question = read("account.html").split('id="leave-question"')[1].split("</div>")[0].replace(/\s+/g, " ");
  assert.match(question, /This cannot be undone\. What goes, at once: this account, its email address, its passkeys/);
  assert.match(question, /What stays is each team's: your name in its records/);
  assert.match(question, /hand the team over to another member first/);
  assert.match(question, /each team's log keeps the old and the new one for up to 180 days after the change/);
  assert.equal(page.shown("leave-do"), false);
  // A ceremony is opened for the passkey asked again, and nothing else is sent.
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

test("a passkey of another account deletes nothing", async () => {
  let reads = 0;
  const page = await leaving({
    "/api/account/read": () => answer(200, reads++ === 0 ? account : { address: "grace@example.com", events: [] }),
    "/api/account/delete": answer(200, { deleted: true, ownsTeam: false }),
  });

  page.found.get("leave-do").fire("click");
  await settle();

  // Whatever is posted carries the address the page showed, never the one the fresh pass read,
  // so that the service would refuse it too; and nothing is posted.
  const posted = page.sent.filter((request) => request.path === "/api/account/delete");
  assert.deepEqual(
    posted.map((request) => request.body.address),
    posted.map(() => "ada@example.com"),
  );
  assert.deepEqual(posted, []);
  assert.match(page.text("problem"), /Nothing was deleted: that passkey is another account's, or this account's address has changed/);
  assert.equal(page.shown("account"), true);
  assert.equal(page.text("address"), "ada@example.com");
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("an account that owns a team is told to hand it over, and the page goes on", async () => {
  const page = await leaving({ "/api/account/delete": answer(200, { deleted: false, ownsTeam: true }) });

  page.found.get("leave-do").fire("click");
  await settle();

  assert.match(page.text("problem"), /owns a team, so it was not deleted and nothing changed\. Hand the team over/);
  assert.equal(page.shown("account"), true);
  assert.equal(page.shown("deleted"), false);
  assert.equal(page.shown("leave-question"), false);
  assert.equal(page.shown("leave"), true);
});

test("a refused deletion ends the sitting, and one the service could not make can be pressed again", async () => {
  const refused = await leaving({ "/api/account/delete": answer(400) });
  refused.found.get("leave-do").fire("click");
  await settle();
  assert.match(refused.text("problem"), /Your account was not deleted/);
  assert.equal(refused.shown("account"), false);
  assert.equal(refused.shown("ready"), true);
  assert.equal(refused.shown("deleted"), false);

  const failed = await leaving({ "/api/account/delete": answer(503, { error: "unavailable" }) });
  failed.found.get("leave-do").fire("click");
  await settle();
  assert.match(failed.text("problem"), /Something went wrong on our side/);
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

  assert.match(page.text("problem"), /could not sign you in/);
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

  // Opened again, it asks for a ceremony again.
  page.found.get("leave").fire("click");
  await settle();
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});
