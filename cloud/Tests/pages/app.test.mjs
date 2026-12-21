// The web app's pages (cloud/web: session.js with app.js, signed-in.js or invited.js) outside a
// browser, as the tabs of one browser: each page's scripts run in a context of their own, against
// the elements its HTML file has, with one localStorage and one cookie jar that every tab shares, a
// sessionStorage of the tab's own, and a stand-in for the web server that answers as WebApi does.
// A change to localStorage is told to every other tab that is awake, as a "storage" event; a tab
// that is asleep (frozen, in the back-forward cache) is told nothing. Everything a page awaits is
// answered on the event loop that settle() turns, never on node's thread pool, so that no step
// depends on the machine's speed. Run by `just cloud-pages-test` and by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../web/${name}`, import.meta.url), "utf8");

// The page's crypto: node's random values, and a SHA-256 that answers at once, in a resolved
// promise. Node's own crypto.subtle.digest runs on its thread pool, which settle() does not wait
// for, so a slow or busy machine would leave "Sign in" unfinished when the test goes on.
const crypto = {
  getRandomValues: (array) => globalThis.crypto.getRandomValues(array),
  subtle: {
    digest(algorithm, data) {
      if (algorithm !== "SHA-256") {
        return Promise.reject(new Error(`the page's stand-in digests SHA-256 alone, not ${algorithm}`));
      }
      const digest = createHash("sha256").update(ArrayBuffer.isView(data) ? data : new Uint8Array(data)).digest();
      return Promise.resolve(digest.buffer.slice(digest.byteOffset, digest.byteOffset + digest.byteLength));
    },
  },
};

const signInHost = "https://auth.staging.inferno.racing";

// A node of a page's HTML file: text is only ever text.
function node(tag, attributes = "") {
  const listeners = {};
  return {
    tag,
    hidden: /\shidden\b/.test(attributes),
    disabled: false,
    textContent: "",
    className: /\bclass="([^"]+)"/.exec(attributes)?.[1] ?? "",
    href: /\bhref="([^"]+)"/.exec(attributes)?.[1] ?? "",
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

// Letters a mark, a token or a code may hold, padded to the 43 characters of 32 bytes in base64url.
const padded = (text) => text.padEnd(43, "x");

// The web server, as WebApi answers the pages, over the browser's one cookie: a sign-in for each
// token, with its mark, its team and whether it is live. A request whose cookie and mark do not
// answer to each other is refused (401) and the cookie kept; one whose session has ended is
// refused and the cookie cleared. The codes are the sign-in host's, each for a team and a
// challenge.
class Server {
  sessions = new Map();
  codes = new Map();
  made = 0;

  // The role a session's read answers.
  role = "owner";

  code(team, challenge) {
    const code = padded(`code${++this.made}`);
    this.codes.set(code, { team, challenge });
    return code;
  }

  // The live session the stored mark is the mark of, by team; null when there is none.
  teamOf(mark) {
    const session = [...this.sessions.values()].find((each) => each.mark === mark);
    return session?.live ? session.team : null;
  }

  // What /api/sign-in-host answers: the sign-in host's origin, unless a test says otherwise (404
  // where the service has no API, as production's until its switch).
  signInHostAnswer = [200, { signInHost }];

  answer(browser, path, body, mark) {
    if (path === "/api/sign-in-host") {
      return this.signInHostAnswer;
    }
    if (path === "/api/session/create") {
      const given = this.codes.get(body.code);
      this.codes.delete(body.code);
      if (given === undefined || createHash("sha256").update(body.verifier).digest("base64url") !== given.challenge) {
        return [400];
      }
      const made = ++this.made;
      const session = { token: padded(`token${made}`), mark: padded(`mark${made}`), team: given.team, live: true };
      this.sessions.set(session.token, session);
      browser.cookie = session.token;
      return [200, { mark: session.mark }];
    }
    const session = this.sessions.get(browser.cookie);
    if (session === undefined || mark !== session.mark) {
      return [401];
    }
    if (!session.live) {
      browser.cookie = null;
      return [401];
    }
    if (path === "/api/session/read") {
      return [200, { team: { id: "t", name: session.team }, person: { id: "p", name: "Ada Owner" }, role: this.role }];
    }
    session.live = false;
    browser.cookie = null;
    return [200, {}];
  }
}

// A browser's storage for one origin. Every change is told to the browser, from the page that made it.
class Storage {
  items = new Map();

  constructor(changed = () => {}) {
    this.changed = changed;
  }

  get length() {
    return this.items.size;
  }

  getItem(key) {
    return this.items.has(key) ? this.items.get(key) : null;
  }

  setItem(key, value) {
    const old = this.getItem(key);
    this.items.set(key, String(value));
    this.changed(key, old, String(value));
  }

  removeItem(key) {
    const old = this.getItem(key);
    if (this.items.delete(key)) {
      this.changed(key, old, null);
    }
  }

  clear() {
    this.items.clear();
    this.changed(null, null, null);
  }
}

// Storage the browser refuses the site: every use throws, as a browser that blocks a site's data does.
const refused = new Proxy(
  {},
  {
    get() {
      throw new DOMException("The operation is insecure.", "SecurityError");
    },
  },
);

// What a page's own localStorage is: the browser's one, whose changes are told to the other tabs.
function localFor(browser, page) {
  const shared = browser.local;
  return {
    get length() {
      return shared.items.size;
    },
    getItem: (key) => shared.getItem(key),
    setItem(key, value) {
      shared.changed = (...change) => browser.changed(page, ...change);
      shared.setItem(key, value);
    },
    removeItem(key) {
      shared.changed = (...change) => browser.changed(page, ...change);
      shared.removeItem(key);
    },
    clear() {
      shared.changed = (...change) => browser.changed(page, ...change);
      shared.clear();
    },
  };
}

class Browser {
  // The web app's origin the tabs are on, and the sign-in host a page of it is to send them to.
  origin = "https://staging.inferno.racing";
  signInHost = signInHost;
  server = new Server();
  local = new Storage();
  cookie = null;
  tabs = [];
  // Whether the web server answers at all; a fetch fails where it does not.
  reachable = true;
  // Whether the browser lets the site keep anything (a refusal throws at every use), and whether
  // it has crypto.subtle (a secure context).
  storing = true;
  subtle = true;
  // Whether crypto.subtle's digest fails where it exists.
  digestFails = false;

  tab() {
    const tab = new Tab(this);
    this.tabs.push(tab);
    return tab;
  }

  get mark() {
    return this.local.getItem("inferno.session.mark");
  }

  // A change to localStorage, told to the page each other tab shows if that tab is awake.
  changed(from, key, oldValue, newValue) {
    for (const tab of this.tabs) {
      const page = tab.page;
      if (page === null || page === from || !tab.awake) {
        continue;
      }
      setImmediate(() => {
        if (tab.page === page && tab.awake) {
          page.fireWindow("storage", { key, oldValue, newValue });
        }
      });
    }
  }
}

class Tab {
  page = null;
  pages = [];
  awake = true;
  session = new Storage();
  atSignInHost = null;
  holdNext = false;
  held = [];

  constructor(browser) {
    this.browser = browser;
  }

  // The tab goes to one of the web app's pages.
  go(name, hash = "") {
    this.page = load(this, name, hash);
    this.pages.push(this.page);
    return this.page;
  }

  // The tab goes to the sign-in host, with the challenge and the state in the fragment: to its
  // sign-in page, its invitation page, or its Account and Team views.
  leave(address) {
    const url = new URL(address);
    assert.equal(url.origin, this.browser.signInHost);
    assert.ok(["/", "/account", "/invitation", "/team", "/recover"].includes(url.pathname), url.pathname);
    const given = new URLSearchParams(url.hash.slice(1));
    this.atSignInHost = {
      page: url.pathname,
      invitation: given.get("invitation"),
      challenge: given.get("challenge"),
      state: given.get("state"),
      fragment: url.hash.slice(1),
    };
    this.page = null;
  }

  // At the sign-in host's invitation page: the passkey saved, and back to /signed-in with a code.
  enrolIn(team) {
    const { page, invitation, challenge, state } = this.atSignInHost;
    assert.equal(page, "/invitation");
    assert.ok(invitation && challenge && state);
    return this.signInAs(team);
  }

  // At the sign-in host: the passkey and the team, and back to /signed-in with the code.
  signInAs(team) {
    const { challenge, state } = this.atSignInHost;
    this.atSignInHost = null;
    const code = this.browser.server.code(team, challenge);
    return this.go("signed-in", `#code=${code}&state=${state}`);
  }

  sleep() {
    this.awake = false;
  }

  // Awake again: shown again ("visibilitychange"), back from the back-forward cache ("pageshow"),
  // or with nothing said to the page ("unannounced").
  wake(how) {
    this.awake = true;
    if (how === "visibilitychange") {
      this.page.document.visibilityState = "visible";
      this.page.fireDocument("visibilitychange", {});
    } else if (how === "pageshow") {
      this.page.fireWindow("pageshow", { persisted: true });
    }
  }

  // Answers the requests whose answers were held, in the order they were sent.
  release() {
    for (const answer of this.held.splice(0)) {
      answer();
    }
  }

  // The team the tab's page shows; null where it shows none.
  get shows() {
    const page = this.page;
    return page !== null && page.shown("signed-in") ? page.text("team") : null;
  }
}

// A page of the web app loaded in a tab: session.js, then the page's own script.
function load(tab, name, hash) {
  const browser = tab.browser;
  const found = elements(read(`${name}.html`));
  const windowListeners = {};
  const documentListeners = {};
  const page = {
    name,
    found,
    loadedWith: browser.mark,
    sent: [],
    bodies: [],
    replaced: [],
    reloads: 0,
    document: null,
    shown: (id) => !found.get(id).hidden,
    text: (id) => found.get(id).textContent,
    click: (id) => found.get(id).fire("click"),
    fireWindow(type, event) {
      for (const listener of windowListeners[type] ?? []) {
        listener(event);
      }
    },
    fireDocument(type, event) {
      for (const listener of documentListeners[type] ?? []) {
        listener(event);
      }
    },
  };
  const navigate = (then) =>
    setImmediate(() => {
      if (tab.page === page) {
        then();
      }
    });
  page.document = {
    visibilityState: "visible",
    getElementById(id) {
      const element = found.get(id);
      if (element === undefined) {
        throw new Error(`${name}.html has no element ${id}`);
      }
      return element;
    },
    addEventListener(type, listener) {
      (documentListeners[type] ??= []).push(listener);
    },
  };
  const context = {
    atob,
    btoa,
    URL,
    URLSearchParams,
    TextEncoder,
    // The page's crypto (above): without subtle where the browser has none, and with a digest
    // that fails where a test says so.
    crypto: !browser.subtle
      ? { getRandomValues: crypto.getRandomValues }
      : browser.digestFails
        ? { getRandomValues: crypto.getRandomValues, subtle: { digest: () => Promise.reject(new DOMException("The operation failed.", "OperationError")) } }
        : crypto,
    console,
    localStorage: browser.storing ? localFor(browser, page) : refused,
    sessionStorage: browser.storing ? tab.session : refused,
    document: page.document,
    location: {
      origin: browser.origin,
      hash,
      pathname: name === "index" ? "/" : `/${name}`,
      assign: (address) => navigate(() => tab.leave(address)),
      replace: (address) => navigate(() => {
        if (!address.startsWith("/")) {
          tab.leave(address);
          return;
        }
        const url = new URL(address, browser.origin);
        tab.go(url.pathname.slice(1) || "index", url.hash);
      }),
      reload() {
        page.reloads++;
        navigate(() => tab.go(name));
      },
    },
    history: { replaceState: (state, title, address) => page.replaced.push(address) },
    addEventListener(type, listener) {
      (windowListeners[type] ??= []).push(listener);
    },
    async fetch(path, init) {
      const mark = init.headers["X-Inferno-Session"] ?? null;
      page.sent.push({ path, mark });
      page.bodies.push(init.body);
      if (!browser.reachable) {
        throw new TypeError("Failed to fetch");
      }
      const [status, body = null] = browser.server.answer(browser, path, JSON.parse(init.body), mark);
      const response = { status, ok: status === 200, json: async () => body };
      if (!tab.holdNext) {
        return response;
      }
      tab.holdNext = false;
      return new Promise((resolve) => tab.held.push(() => resolve(response)));
    },
  };
  context.window = context;
  vm.createContext(context);
  vm.runInContext(read("session.js"), context, { filename: "session.js" });
  vm.runInContext(read(name === "index" ? "app.js" : `${name}.js`), context, { filename: `${name}.js` });
  return page;
}

// Lets every awaited step, event and navigation run.
const settle = async () => {
  for (let i = 0; i < 50; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

// The whole way in, from a tab showing "Sign in": the sign-in host, then /signed-in, then home.
async function signIn(tab, team) {
  assert.equal(tab.page.shown("signed-out"), true);
  tab.page.click("sign-in");
  await settle();
  tab.signInAs(team);
  await settle();
  assert.equal(tab.page.name, "index");
}

// Every request each page of the tab sent that carried a mark carried the one the page loaded with.
function sentOnlyItsOwnMark(tab) {
  for (const page of tab.pages) {
    for (const request of page.sent.filter((each) => each.mark !== null)) {
      assert.equal(request.mark, page.loadedWith, `${request.path} was sent with a mark the page did not load with`);
    }
  }
}

// A browser with two tabs on the app, signed in to Alpha Racing in the first.
async function twoTabsOnAlpha() {
  const browser = new Browser();
  const a = browser.tab();
  a.go("index");
  await settle();
  await signIn(a, "Alpha Racing");
  const b = browser.tab();
  b.go("index");
  await settle();
  assert.equal(a.shows, "Alpha Racing");
  assert.equal(b.shows, "Alpha Racing");
  return { browser, a, b, alpha: browser.mark };
}

test("a tab open on one team reloads when another tab signs out, and again when it signs in to a second team", async () => {
  const { browser, a, b, alpha } = await twoTabsOnAlpha();
  const first = a.page;

  b.page.click("sign-out");
  await settle();
  assert.equal(browser.mark, null);
  assert.equal(first.reloads, 1);
  assert.equal(a.shows, null);
  assert.equal(a.page.shown("signed-out"), true);

  await signIn(b, "Bravo Racing");
  assert.notEqual(browser.mark, alpha);
  assert.equal(b.shows, "Bravo Racing");
  assert.equal(a.shows, "Bravo Racing");
  const after = a.pages.slice(a.pages.indexOf(first));
  assert.deepEqual(after.map((page) => page.reloads), [1, 1, 0]);
  sentOnlyItsOwnMark(a);
  assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
});

for (const how of ["visibilitychange", "pageshow"]) {
  test(`a tab asleep while another signed out and in reloads when it wakes (${how}), having sent nothing`, async () => {
    const { browser, a, b } = await twoTabsOnAlpha();
    const first = a.page;
    a.sleep();

    b.page.click("sign-out");
    await settle();
    await signIn(b, "Bravo Racing");
    assert.equal(a.page, first);
    assert.equal(a.shows, "Alpha Racing");

    a.wake(how);
    await settle();
    assert.equal(first.reloads, 1);
    assert.equal(a.shows, "Bravo Racing");
    assert.deepEqual(first.sent.map((request) => request.path), ["/api/session/read"]);
    sentOnlyItsOwnMark(a);
    assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
  });
}

test("a tab that wakes unannounced and is pressed \"Sign out\" sends nothing, reloads, and the second team's session lives", async () => {
  const { browser, a, b } = await twoTabsOnAlpha();
  const first = a.page;
  a.sleep();
  b.page.click("sign-out");
  await settle();
  await signIn(b, "Bravo Racing");
  a.wake("unannounced");

  first.click("sign-out");
  await settle();

  sentOnlyItsOwnMark(a);
  assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
  assert.deepEqual(first.sent.map((request) => request.path), ["/api/session/read"]);
  assert.equal(first.reloads, 1);
  assert.equal(a.shows, "Bravo Racing");
  assert.equal(b.shows, "Bravo Racing");
});

for (const awake of [true, false]) {
  test(`a sign-in finishing in one tab while another is open on the first team (${awake ? "awake" : "asleep"}): the open tab never sends the new mark`, async () => {
    const browser = new Browser();
    const a = browser.tab();
    const c = browser.tab();
    a.go("index");
    c.go("index");
    await settle();
    c.page.click("sign-in");
    await settle();
    await signIn(a, "Alpha Racing");
    const first = a.page;
    assert.equal(a.shows, "Alpha Racing");
    if (!awake) {
      a.sleep();
    }

    c.signInAs("Bravo Racing");
    await settle();
    assert.equal(c.shows, "Bravo Racing");
    if (!awake) {
      a.wake("unannounced");
      first.click("sign-out");
      await settle();
    }

    sentOnlyItsOwnMark(a);
    assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
    assert.equal(first.reloads, 1);
    assert.equal(a.shows, "Bravo Racing");
  });
}

test("a refusal that arrives after another tab kept a new mark leaves that mark, and the tab reloads", async () => {
  const browser = new Browser();
  const a = browser.tab();
  const c = browser.tab();
  a.go("index");
  c.go("index");
  await settle();
  c.page.click("sign-in");
  await settle();
  await signIn(a, "Alpha Racing");
  const first = a.page;

  // The new session's cookie is in the jar and its mark not yet kept, as "Sign out" is pressed.
  c.holdNext = true;
  c.signInAs("Bravo Racing");
  await settle();
  a.holdNext = true;
  first.click("sign-out");
  await settle();
  assert.deepEqual(first.sent.at(-1), { path: "/api/session/end", mark: first.loadedWith });
  c.release();
  await settle();
  a.release();
  await settle();

  assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
  assert.equal(c.shows, "Bravo Racing");
  assert.equal(a.shows, "Bravo Racing");
  assert.ok(first.reloads >= 1);
  sentOnlyItsOwnMark(a);
});

test("a session that has ended is signed out and its mark forgotten, and the other tab follows", async () => {
  const { browser, a, b, alpha } = await twoTabsOnAlpha();
  for (const session of browser.server.sessions.values()) {
    session.live = false;
  }

  a.go("index");
  await settle();

  assert.equal(browser.mark, null);
  assert.equal(browser.cookie, null);
  assert.equal(a.page.shown("signed-out"), true);
  assert.equal(b.shows, null);
  assert.equal(b.page.shown("signed-out"), true);
  assert.notEqual(alpha, null);
});

test("/signed-in does not reload when the kept mark changes while it finishes", async () => {
  const browser = new Browser();
  const a = browser.tab();
  const c = browser.tab();
  a.go("index");
  c.go("index");
  await settle();
  c.page.click("sign-in");
  await settle();
  await signIn(a, "Alpha Racing");
  c.holdNext = true;
  const finishing = c.signInAs("Bravo Racing");
  await settle();

  a.page.click("sign-out");
  await settle();
  c.release();
  await settle();

  assert.equal(finishing.reloads, 0);
  assert.equal(c.page.name, "index");
  assert.equal(c.shows, "Bravo Racing");
  assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
});

for (const [what, set, said] of [
  ["no crypto.subtle", (browser) => (browser.subtle = false), /Open the app over HTTPS/],
  ["the site's storage refused", (browser) => (browser.storing = false), /Allow this site to store data/],
]) {
  test(`home signed out where the browser cannot sign in (${what}) says why and offers no "Sign in"`, async () => {
    const browser = new Browser();
    set(browser);
    const tab = browser.tab();
    const page = tab.go("index");
    await settle();

    assert.deepEqual(page.sent.map((request) => request.path), ["/api/sign-in-host"]);
    assert.equal(page.shown("signed-out"), false);
    assert.match(page.text("problem"), said);
  });
}

// --- The page an invitation's link opens (/invited) ----------------------------------------------

const invitedTeam = "0193b6a0-0000-7000-8000-000000000001";
const invitedToken = "T".repeat(42) + "w";
const invitation = `${invitedTeam}.${invitedToken}`;

// Everything the browser holds for the site, and every body the pages of a tab sent its server:
// where the invitation's token must never be.
function heldAnywhere(browser, tab) {
  return [
    ...browser.local.items.values(),
    ...tab.session.items.values(),
    String(browser.cookie),
    ...tab.pages.flatMap((page) => page.bodies),
  ].join("\n");
}

test("an invitation's link: the fragment goes at once, a sign-in is started in the tab, and enrolling ends signed in to the team", async () => {
  const browser = new Browser();
  const tab = browser.tab();
  // Whatever the web server would name, the page asks it nothing.
  browser.server.signInHostAnswer = [200, { signInHost: "https://elsewhere.example" }];
  const page = tab.go("invited", `#${invitation}`);
  assert.deepEqual(page.replaced, ["/invited"]);
  await settle();

  assert.deepEqual(page.sent, []);
  const at = tab.atSignInHost;
  assert.equal(at.page, "/invitation");
  assert.equal(at.invitation, invitation);
  assert.deepEqual([...new URLSearchParams(at.fragment).keys()], ["invitation", "challenge", "state"]);
  const kept = JSON.parse(tab.session.getItem("inferno.sign-in"));
  assert.equal(at.state, kept.state);
  assert.equal(at.challenge, createHash("sha256").update(kept.verifier).digest("base64url"));
  assert.ok(!heldAnywhere(browser, tab).includes(invitedToken));

  tab.enrolIn("Alpha Racing");
  await settle();

  assert.equal(tab.page.name, "index");
  assert.equal(tab.shows, "Alpha Racing");
  assert.equal(tab.session.getItem("inferno.sign-in"), null);
  assert.ok(!heldAnywhere(browser, tab).includes(invitedToken));
});

test("a code that comes back with a state this tab did not make is not redeemed, though an invitation started one", async () => {
  const browser = new Browser();
  const tab = browser.tab();
  tab.go("invited", `#${invitation}`);
  await settle();
  const { challenge } = tab.atSignInHost;

  // Another's code and state, handed to this browser: what a link to the sign-in host made elsewhere would bring.
  const code = browser.server.code("Mallory Racing", challenge);
  const page = tab.go("signed-in", `#code=${code}&state=${"S".repeat(22)}`);
  await settle();

  assert.deepEqual(page.sent, []);
  assert.match(page.text("problem"), /Return to the tab where you started/);
  assert.equal(browser.cookie, null);
  assert.equal(browser.mark, null);
});

test("a browser signed in to another team: enrolling replaces that session, as \"Sign in\" would, and an open tab follows", async () => {
  const { browser, a, alpha } = await twoTabsOnAlpha();
  const c = browser.tab();
  c.go("invited", `#${invitation}`);
  await settle();
  c.enrolIn("Bravo Racing");
  await settle();

  assert.equal(c.shows, "Bravo Racing");
  assert.notEqual(browser.mark, alpha);
  assert.equal(browser.server.teamOf(browser.mark), "Bravo Racing");
  // The first session is not ended: no cookie holds it any more, as when a second sign-in finishes.
  assert.equal([...browser.server.sessions.values()].find((session) => session.mark === alpha).live, true);
  assert.equal(a.shows, "Bravo Racing");
  sentOnlyItsOwnMark(a);
});

for (const [what, set] of [
  ["no crypto.subtle", (browser) => (browser.subtle = false)],
  ["the site's storage refused", (browser) => (browser.storing = false)],
  ["a digest that fails", (browser) => (browser.digestFails = true)],
]) {
  test(`an invitation's link where the browser cannot start a sign-in (${what}): asks to reopen the original email link`, async () => {
    const browser = new Browser();
    set(browser);
    const tab = browser.tab();
    const page = tab.go("invited", `#${invitation}`);
    await settle();

    assert.deepEqual(page.replaced, ["/invited"]);
    assert.deepEqual(page.sent, []);
    assert.equal(tab.atSignInHost, null);
    assert.match(page.text("problem"), /reopen the link from your invitation email/);
    assert.equal(page.shown("back-to-app"), true);
    assert.equal(tab.session.getItem("inferno.sign-in"), null);
    assert.ok(!heldAnywhere(browser, tab).includes(invitedToken));
  });
}

test("an invitation's link on production, where the web server has no API: the page sends the browser on to production's sign-in host all the same", async () => {
  const browser = new Browser();
  browser.origin = "https://inferno.racing";
  browser.signInHost = "https://auth.inferno.racing";
  browser.server.signInHostAnswer = [404];
  const tab = browser.tab();
  const page = tab.go("invited", `#${invitation}`);
  await settle();

  assert.deepEqual(page.sent, []);
  assert.equal(tab.atSignInHost.page, "/invitation");
  assert.equal(tab.atSignInHost.invitation, invitation);
  assert.equal(tab.atSignInHost.state, JSON.parse(tab.session.getItem("inferno.sign-in")).state);
});

test("an invitation's link opened on an origin the page's table does not hold: it says so, and the invitation goes nowhere", async () => {
  for (const origin of [
    "https://inferno-racing.web.app",
    "https://www.inferno.racing",
    "http://staging.inferno.racing",
    "https://staging.inferno.racing:8443",
    "https://auth.staging.inferno.racing",
    "http://127.0.0.1:8080",
  ]) {
    const browser = new Browser();
    browser.origin = origin;
    const tab = browser.tab();
    const page = tab.go("invited", `#${invitation}`);
    await settle();

    assert.deepEqual(page.replaced, ["/invited"], origin);
    assert.equal(tab.page, page, origin);
    assert.equal(tab.atSignInHost, null, origin);
    assert.deepEqual(page.sent, [], origin);
    assert.match(page.text("problem"), /This site can't accept invitations/, origin);
    assert.equal(page.shown("opening"), false, origin);
    assert.equal(tab.session.getItem("inferno.sign-in"), null, origin);
    assert.ok(!heldAnywhere(browser, tab).includes(invitedToken), origin);
  }
});

test("the page opened without an invitation asks for the link and sends nothing", async () => {
  for (const hash of ["", "#", "#x", `#${invitedTeam}`, `#${invitedTeam}.`, `#${invitation}x`, `#${invitation.slice(1)}`, `#invitation=${invitation}`]) {
    const browser = new Browser();
    const tab = browser.tab();
    const page = tab.go("invited", hash);
    await settle();

    assert.deepEqual(page.sent, [], hash);
    assert.equal(tab.atSignInHost, null, hash);
    assert.match(page.text("problem"), /Open the link from your invitation email/, hash);
    assert.equal(page.shown("back-to-app"), true, hash);
    assert.equal(page.document.getElementById("back-to-app").href, "/", hash);
    assert.equal(tab.session.getItem("inferno.sign-in"), null, hash);
  }
});

test("home shows the public brand when identity is off and offers sign-in when identity is on", async () => {
  const browser = new Browser();
  browser.server.signInHostAnswer = [404];
  const tab = browser.tab();
  const closed = tab.go("index");
  await settle();
  assert.equal(closed.document.getElementById("home").className, "public-home");
  assert.equal(closed.shown("signed-out"), false);
  assert.equal(closed.shown("signed-in"), false);
  assert.deepEqual(closed.sent, [{ path: "/api/sign-in-host", mark: null }]);

  browser.server.signInHostAnswer = [200, { signInHost }];
  const home = tab.go("index");
  await settle();
  assert.equal(home.document.getElementById("home").className, "");
  assert.equal(home.shown("signed-out"), true);
  await signIn(tab, "Alpha Racing");
  assert.equal(tab.shows, "Alpha Racing");
});

const bindingFragment = (mark) => `binding=${createHash("sha256").update(`inferno-view-browser-v1\n${mark}`).digest("base64url")}`;

test("an expired Account view can sign in again through Home and return to Account", async () => {
  const browser = new Browser();
  const tab = browser.tab();
  const home = tab.go("index", "#sign-in=account");
  await settle();
  assert.deepEqual(home.replaced, ["/"]);
  assert.equal(home.shown("signed-out"), true);
  assert.equal(home.found.get("recover").href, "https://auth.staging.inferno.racing/recover");
  home.click("sign-in");
  await settle();
  assert.equal(tab.atSignInHost.page, "/");
  assert.doesNotMatch(tab.atSignInHost.fragment, /account/);
  tab.signInAs("Alpha Racing");
  await settle();
  assert.equal(tab.atSignInHost.page, "/account");
  assert.equal(tab.atSignInHost.fragment, bindingFragment(browser.mark));
});

test("a direct Account visit without a live web session returns to standalone Account", async () => {
  const browser = new Browser();
  const tab = browser.tab();
  const home = tab.go("index", "#open=account");
  await settle();
  assert.deepEqual(home.replaced, ["/"]);
  assert.equal(home.shown("signed-out"), false);
  assert.deepEqual(tab.atSignInHost, { page: "/account", invitation: null, challenge: null, state: null, fragment: "standalone" });
});

test("Your account opens the sign-in host for every signed-in role with only the view binding", async () => {
  for (const role of ["owner", "admin", "engineer", "driver", "viewer"]) {
    const browser = new Browser();
    browser.server.role = role;
    const tab = browser.tab();
    tab.go("index");
    await settle();
    await signIn(tab, "Alpha Racing");
    const page = tab.page;
    assert.equal(page.shown("account"), true, role);

    page.click("account");
    await settle();

    assert.deepEqual(page.sent.at(-1), { path: "/api/sign-in-host", mark: null }, role);
    assert.equal(tab.atSignInHost.page, "/account", role);
    assert.equal(tab.atSignInHost.fragment, bindingFragment(page.loadedWith), role);
  }
});

test("Team is offered to an owner, an admin and an engineer, and opens Team with only the view binding", async () => {
  assert.match(read("index.html"), /<button id="members"[^>]*>Team<\/button>/);
  for (const role of ["owner", "admin", "engineer"]) {
    const browser = new Browser();
    browser.server.role = role;
    const tab = browser.tab();
    tab.go("index");
    await settle();
    await signIn(tab, "Alpha Racing");
    const page = tab.page;
    assert.equal(page.shown("members"), true, role);
    const before = page.sent.length;

    page.click("members");
    await settle();

    assert.deepEqual(page.sent.slice(before), [{ path: "/api/sign-in-host", mark: null }], role);
    assert.equal(tab.page, null, role);
    assert.equal(tab.atSignInHost.page, "/team", role);
    assert.equal(tab.atSignInHost.fragment, bindingFragment(page.loadedWith), role);
  }
});

test("Team is not offered to a driver or a viewer, and goes away when the page is signed out", async () => {
  for (const role of ["driver", "viewer"]) {
    const browser = new Browser();
    browser.server.role = role;
    const tab = browser.tab();
    tab.go("index");
    await settle();
    await signIn(tab, "Alpha Racing");
    assert.equal(tab.page.shown("members"), false, role);
  }

  const browser = new Browser();
  const tab = browser.tab();
  tab.go("index");
  await settle();
  await signIn(tab, "Alpha Racing");
  assert.equal(tab.page.shown("members"), true);
  tab.page.click("sign-out");
  await settle();
  assert.equal(tab.page.shown("signed-out"), true);
  assert.equal(tab.page.shown("members"), false);
});
