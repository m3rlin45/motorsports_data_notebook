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

function node(tag, attributes = "") {
  const listeners = {};
  return {
    tag,
    hidden: /\shidden\b/.test(attributes),
    disabled: false,
    textContent: "",
    children: [],
    attributes: {},
    append(...children) {
      this.children.push(...children);
    },
    replaceChildren(...children) {
      this.children = children;
    },
    setAttribute(name, value) {
      this.attributes[name] = value;
    },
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

function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], node(tag, attributes));
  }
  return found;
}

const padded = (text) => text.padEnd(43, "x");

class Server {
  sessions = new Map();
  codes = new Map();
  made = 0;

  role = "owner";
  uploadsEnabled = undefined;
  upload = null;
  filesEnabled = undefined;
  fileList = null;
  fileAction = null;

  code(team, challenge) {
    const code = padded(`code${++this.made}`);
    this.codes.set(code, { team, challenge });
    return code;
  }

  teamOf(mark) {
    const session = [...this.sessions.values()].find((each) => each.mark === mark);
    return session?.live ? session.team : null;
  }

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
      return [200, { team: { id: "t", name: session.team }, person: { id: "p", name: "Ada Owner" }, role: this.role, uploadsEnabled: this.uploadsEnabled, filesEnabled: this.filesEnabled }];
    }
    if (path.startsWith("/api/upload/")) {
      return this.upload(path, body);
    }
    if (path === "/api/files/list") {
      return this.fileList(body, session);
    }
    if (path.startsWith("/api/files/")) {
      return this.fileAction(path, body, session);
    }
    session.live = false;
    browser.cookie = null;
    return [200, {}];
  }
}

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

const refused = new Proxy(
  {},
  {
    get() {
      throw new DOMException("The operation is insecure.", "SecurityError");
    },
  },
);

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
  origin = "https://staging.inferno.racing";
  signInHost = signInHost;
  server = new Server();
  local = new Storage();
  cookie = null;
  tabs = [];
  reachable = true;
  storing = true;
  subtle = true;
  digestFails = false;
  storagePut = null;
  holdRetryTimers = false;
  confirm = () => false;

  tab() {
    const tab = new Tab(this);
    this.tabs.push(tab);
    return tab;
  }

  get mark() {
    return this.local.getItem("inferno.session.mark");
  }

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

  go(name, hash = "") {
    this.page = load(this, name, hash);
    this.pages.push(this.page);
    return this.page;
  }

  leave(address) {
    const url = new URL(address);
    assert.equal(url.origin, this.browser.signInHost);
    assert.ok(["/", "/account", "/login-history", "/invitation", "/team", "/recover"].includes(url.pathname), url.pathname);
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

  enrolIn(team) {
    const { page, invitation, challenge, state } = this.atSignInHost;
    assert.equal(page, "/invitation");
    assert.ok(invitation && challenge && state);
    return this.signInAs(team);
  }

  signInAs(team) {
    const { challenge, state } = this.atSignInHost;
    this.atSignInHost = null;
    const code = this.browser.server.code(team, challenge);
    return this.go("signed-in", `#code=${code}&state=${state}`);
  }

  sleep() {
    this.awake = false;
  }

  wake(how) {
    this.awake = true;
    if (how === "visibilitychange") {
      this.page.document.visibilityState = "visible";
      this.page.fireDocument("visibilitychange", {});
    } else if (how === "pageshow") {
      this.page.fireWindow("pageshow", { persisted: true });
    }
  }

  release() {
    for (const answer of this.held.splice(0)) {
      answer();
    }
  }

  get shows() {
    const page = this.page;
    return page !== null && page.shown("signed-in") ? page.text("team") : null;
  }
}

function load(tab, name, hash) {
  const browser = tab.browser;
  const found = elements(read(`${name}.html`));
  const windowListeners = {};
  const documentListeners = {};
  const timers = new Map();
  const page = {
    name,
    found,
    loadedWith: browser.mark,
    sent: [],
    bodies: [],
    signals: [],
    storageSent: [],
    retryDelays: [],
    timers,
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
    navigateHash(hash) {
      context.location.hash = hash;
      page.fireWindow("hashchange", {});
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
    createElement: (tag) => node(tag),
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
    AbortController,
    setTimeout(callback, delay) {
      const timer = {};
      page.retryDelays.push(delay);
      timers.set(timer, callback);
      if (!browser.holdRetryTimers) {
        setImmediate(() => {
          const fire = timers.get(timer);
          timers.delete(timer);
          fire?.();
        });
      }
      return timer;
    },
    clearTimeout(timer) {
      timers.delete(timer);
    },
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
        navigate(() => tab.go(name, context.location.hash));
      },
    },
    history: { replaceState: (state, title, address) => {
      page.replaced.push(address);
      context.location.hash = new URL(address, browser.origin).hash;
    } },
    addEventListener(type, listener) {
      (windowListeners[type] ??= []).push(listener);
    },
    async fetch(path, init) {
      if (/^https:\/\//.test(path)) {
        page.storageSent.push({ path, init });
        return browser.storagePut(path, init);
      }
      const mark = init.headers["X-Inferno-Session"] ?? null;
      page.sent.push({ path, mark });
      page.bodies.push(init.body);
      page.signals.push(init.signal);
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
  context.confirm = (message) => tab.browser.confirm(message);
  context.window = context;
  vm.createContext(context);
  vm.runInContext(read("session.js"), context, { filename: "session.js" });
  if (name === "index") {
    vm.runInContext(read("upload.js"), context, { filename: "upload.js" });
  }
  vm.runInContext(read(name === "index" ? "app.js" : `${name}.js`), context, { filename: `${name}.js` });
  return page;
}

const settle = async () => {
  for (let i = 0; i < 50; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

async function signIn(tab, team) {
  assert.equal(tab.page.shown("signed-out"), true);
  tab.page.click("sign-in");
  await settle();
  tab.signInAs(team);
  await settle();
  assert.equal(tab.page.name, "index");
}

function sentOnlyItsOwnMark(tab) {
  for (const page of tab.pages) {
    for (const request of page.sent.filter((each) => each.mark !== null)) {
      assert.equal(request.mark, page.loadedWith, `${request.path} was sent with a mark the page did not load with`);
    }
  }
}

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


const invitedTeam = "0193b6a0-0000-7000-8000-000000000001";
const invitedToken = "T".repeat(42) + "w";
const invitation = `${invitedTeam}.${invitedToken}`;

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

test("an expired Account or Login history view can sign in again through Home and return there", async () => {
  for (const page of ["account", "login-history"]) {
    const browser = new Browser();
    const tab = browser.tab();
    const home = tab.go("index", `#sign-in=${page}`);
    await settle();
    assert.deepEqual(home.replaced, ["/"]);
    assert.equal(home.shown("signed-out"), true);
    assert.equal(home.found.get("recover").href, "https://auth.staging.inferno.racing/recover");
    home.click("sign-in");
    await settle();
    assert.equal(tab.atSignInHost.page, "/");
    assert.ok(!tab.atSignInHost.fragment.includes(page));
    tab.signInAs("Alpha Racing");
    await settle();
    assert.equal(tab.atSignInHost.page, "/" + page);
    assert.equal(tab.atSignInHost.fragment, bindingFragment(browser.mark));
  }
});

test("a direct Account or Login history visit without a live web session returns to the standalone page", async () => {
  for (const page of ["account", "login-history"]) {
    const browser = new Browser();
    const tab = browser.tab();
    const home = tab.go("index", `#open=${page}`);
    await settle();
    assert.deepEqual(home.replaced, ["/"]);
    assert.equal(home.shown("signed-out"), false);
    assert.deepEqual(tab.atSignInHost, { page: "/" + page, invitation: null, challenge: null, state: null, fragment: "standalone" });
  }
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

const uploadId = "00000000-0000-0000-0000-000000000001";
const uploadUrl = "https://storage.googleapis.com/fixture-bucket/object?upload_id=test";
const uploading = { id: uploadId, status: "uploading", url: uploadUrl };
const stored = { id: uploadId, status: "stored" };

function storageResponse(status, range = null) {
  return { status, headers: new Headers(range === null ? {} : { Range: range }) };
}

async function signedInForUploads(browser) {
  const tab = browser.tab();
  tab.go("index");
  await settle();
  assert.equal(tab.page.shown("uploads"), false);
  await signIn(tab, "Alpha Racing");
  return tab;
}

function chooseFiles(page, files) {
  const input = page.found.get("upload-input");
  input.files = files;
  input.fire("change");
  assert.equal(input.value, "");
}

function uploadRows(page) {
  return page.found.get("upload-files").children.map(({ children: [name, status, progress, retry] }) => ({ name, status, progress, retry }));
}

function uploadRequests(page) {
  return page.sent.flatMap((request, i) => request.path.startsWith("/api/upload/") ? [{ ...request, body: JSON.parse(page.bodies[i]) }] : []);
}

const file1 = {
  id: "01942000-0000-7000-8000-000000000001", name: "<b>race.xrk", size: 2 * 1024 * 1024,
  status: "stored", uploader: "<img src=example>", createdAt: "2026-12-21T08:00:00Z", storedAt: "2026-12-21T08:02:00Z",
};
const file2 = {
  ...file1, id: "01941000-0000-7000-8000-000000000002", name: "qualifying.xrz", size: 1024,
  status: "uploading", uploader: "Ada Owner", createdAt: "2026-12-20T08:00:00Z", storedAt: null,
};

function fileRequests(page) {
  return page.sent.flatMap((request, i) => request.path === "/api/files/list" ? [{ ...request, before: JSON.parse(page.bodies[i]).before, deleted: JSON.parse(page.bodies[i]).deleted, signal: page.signals[i] }] : []);
}

function fileRows(page) {
  return page.found.get("file-list").children.map(({ children: [title, details, created, stored] }) => ({
    name: title.children[0].textContent, status: title.children[1].textContent, details: details.textContent,
    created: created.children[0], stored: stored?.children[0],
  }));
}

test("a stored file says how its import went", async () => {
  const says = { parsing: "Importing", parsed: "Importing", loaded: "Imported", rejected: "Not a readable log", failed: "Import failed" };
  const browser = new Browser();
  browser.server.filesEnabled = true;
  const files = Object.keys(says).map((state, i) => ({ ...file1, id: `01942000-0000-7000-8000-00000000001${i}`, import: state }));
  browser.server.fileList = () => [200, { files, next: null }];
  const { page } = await signedInForUploads(browser);
  assert.deepEqual(fileRows(page).map((row) => row.status), Object.values(says));
  const classes = page.found.get("file-list").children.map((row) => row.children[0].children[1].className);
  assert.deepEqual(classes.map((name) => name.includes("stored")), [true, true, true, false, false]);
});

test("a file says why it was not imported, or what the log is, and a failed one can be imported again", async () => {
  const tried = [];
  const says = async (more) => {
    const browser = new Browser();
    browser.server.filesEnabled = true;
    browser.server.fileAction = (path, body) => { tried.push([path, body.id]); return [200, {}]; };
    browser.server.fileList = () => [200, { files: [{ ...file1, ...more }], next: null }];
    const { page } = await signedInForUploads(browser);
    const lines = page.found.get("file-list").children[0].children.map((line) => line.textContent).join("\n");
    return { page, lines, actions: fileActions(page).map((button) => button.textContent) };
  };
  assert.match((await says({ import: "rejected", reason: "no_samples" })).lines, /holds no data\. The file itself is removed a day after/);
  const unknown = await says({ import: "rejected", reason: "<b>new</b>" });
  assert.match(unknown.lines, /could not be read\./);
  assert.doesNotMatch(unknown.lines, /new/);
  assert.deepEqual(unknown.actions, ["Delete"]);
  const loaded = await says({ import: "loaded", durationMs: 1500000, recordedAt: "2026-05-01T02:03:04Z", venue: "Suzuka", vehicle: "86" });
  assert.match(loaded.lines, /25 min · Suzuka · 86/);
  assert.match(loaded.lines, /Recorded/);
  assert.match((await says({ import: "loaded", durationMs: 1000 })).lines, /^1 min$/m);
  const failed = await says({ import: "failed", reason: "stopped" });
  assert.deepEqual(failed.actions, ["Import again", "Delete"]);
  fileActions(failed.page)[0].fire("click");
  await settle();
  assert.deepEqual(tried, [["/api/files/retry", file1.id]]);
  assert.match(failed.page.text("file-action-status"), /being imported again/);
});

test("an owner or admin counts, confirms and then deletes what one uploader sent since a time", async () => {
  for (const role of ["owner", "admin", "engineer", "driver"]) {
    const browser = new Browser();
    browser.server.filesEnabled = true;
    browser.server.role = role;
    browser.server.fileList = () => [200, { files: [file1], next: null }];
    const asked = [];
    browser.server.fileAction = (path, body) => {
      asked.push([path, body]);
      return path.endsWith("/uploaders")
        ? [200, { uploaders: [{ id: file1.id, name: "Laptop", person: "Ada", files: 3, first: file1.createdAt, last: file1.createdAt }] }]
        : [200, { files: 2 }];
    };
    const { page } = await signedInForUploads(browser);
    assert.equal(page.shown("sent-files"), role === "owner" || role === "admin");
    if (!page.shown("sent-files")) continue;
    page.found.get("sent-files").fire("toggle", { target: { open: true } });
    await settle();
    const [option] = page.found.get("sent-uploader").children;
    assert.match(option.textContent, /^Laptop \(Ada\)/);
    page.click("sent-delete");
    await settle();
    assert.match(page.text("file-action-status"), /Choose an uploader and a time/);
    page.found.get("sent-uploader").value = option.value;
    page.found.get("sent-since").value = "2026-12-20T10:00:00Z";
    page.click("sent-delete");
    await settle();
    const count = { uploader: file1.id, since: "2026-12-20T10:00:00.000Z" };
    assert.deepEqual(asked.slice(1), [["/api/files/sent", count]]);
    assert.match(page.text("file-action-status"), /2 files found\. Nothing was deleted/);
    browser.confirm = (message) => {
      assert.match(message, /^Delete 2 files sent since .* restored for 14 days\.$/);
      return true;
    };
    page.click("sent-delete");
    await settle();
    assert.deepEqual(asked.slice(2), [["/api/files/sent", count], ["/api/files/sent", { ...count, delete: true }]]);
    assert.match(page.text("file-action-status"), /2 files deleted/);
  }
});

test("a file refused before says so and is not sent", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = () => [200, { status: "refused", reason: "unreadable" }];
  const { page } = await signedInForUploads(browser);
  chooseFiles(page, [new File(["note"], "note.xrk")]);
  await settle();
  const row = uploadRows(page)[0];
  assert.match(row.status.textContent, /uploaded before and not imported\. It could not be read as an AiM log/);
  assert.equal(row.retry.hidden, true);
  assert.equal(page.storageSent.length, 0);
});

test("file history depends on read permission even for a viewer without upload permission", async () => {
  for (const enabled of [undefined, false, "true", true]) {
    const browser = new Browser();
    browser.server.role = "viewer";
    browser.server.uploadsEnabled = false;
    browser.server.filesEnabled = enabled;
    browser.server.fileList = () => [200, { files: [file1], next: null }];
    const tab = await signedInForUploads(browser);
    const page = tab.page;
    assert.equal(page.shown("uploads"), false);
    assert.equal(page.shown("team-files"), enabled === true);
    assert.equal(fileRequests(page).length, enabled === true ? 1 : 0);
    if (enabled === true) {
      const [row] = fileRows(page);
      assert.equal(row.name, file1.name);
      assert.equal(row.status, "Stored");
      assert.equal(row.details, `2 MiB · Uploader: ${file1.uploader}`);
      assert.equal(row.created.attributes.datetime, file1.createdAt);
      assert.equal(row.stored.attributes.datetime, file1.storedAt);
      assert.notEqual(row.created.textContent, "");
      assert.notEqual(row.stored.textContent, "");
    }
    page.click("sign-out");
    await settle();
    assert.equal(page.shown("team-files"), false);
    assert.deepEqual(fileRows(page), []);
    sentOnlyItsOwnMark(tab);
  }
});

test("failed first and subsequent pages can be retried with the same cursor", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  const results = [[503], [200, { files: [file1], next: file1.id }], [500], [200, { files: [file2], next: null }]];
  browser.server.fileList = () => results.shift();
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  assert.equal(page.shown("file-list-retry"), true);
  assert.equal(page.shown("file-list-more"), false);
  assert.match(page.text("file-list-status"), /Couldn't load team files/);
  page.click("file-list-retry");
  await settle();
  assert.equal(page.shown("file-list-retry"), false);
  assert.equal(page.shown("file-list-more"), true);
  assert.deepEqual(fileRows(page).map(({ name }) => name), [file1.name]);
  page.click("file-list-more");
  await settle();
  assert.equal(page.shown("file-list-retry"), true);
  assert.match(page.text("file-list-status"), /Couldn't load more files/);
  assert.deepEqual(fileRows(page).map(({ name }) => name), [file1.name]);
  page.click("file-list-retry");
  await settle();
  assert.equal(page.shown("file-list-more"), false);
  assert.equal(page.shown("file-list-retry"), false);
  assert.equal(page.shown("file-list-status"), false);
  assert.deepEqual(fileRows(page).map(({ name }) => name), [file1.name, file2.name]);
  const row = fileRows(page)[1];
  assert.equal(row.status, "Uploading");
  assert.equal(row.details, "1 KiB · Uploader: Ada Owner");
  assert.equal(row.created.attributes.datetime, file2.createdAt);
  assert.equal(row.stored, undefined);
  assert.deepEqual(fileRequests(page).map(({ before }) => before), [null, null, file1.id, file1.id]);
  sentOnlyItsOwnMark(tab);
});

test("the list refreshes after an upload batch and on returning to home", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  browser.server.uploadsEnabled = true;
  let files = [];
  browser.server.fileList = () => [200, { files, next: null }];
  browser.server.upload = () => {
    files = [file1];
    return [200, stored];
  };
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  assert.equal(page.text("file-list-status"), "No files have been uploaded yet.");
  chooseFiles(page, [new File(["file"], "race.xrk"), new File(["other"], "qualifying.xrk")]);
  await settle();
  assert.deepEqual(fileRows(page).map(({ name }) => name), [file1.name]);
  assert.equal(fileRequests(page).length, 2);

  for (const how of ["visibilitychange", "pageshow"]) {
    tab.sleep();
    files = how === "visibilitychange" ? [file2] : [file1, file2];
    tab.wake(how);
    await settle();
    assert.deepEqual(fileRows(page).map(({ name }) => name), files.map(({ name }) => name));
  }
  assert.deepEqual(fileRequests(page).map(({ before }) => before), [null, null, null, null]);
  const reopened = tab.go("index");
  await settle();
  assert.deepEqual(fileRows(reopened).map(({ name }) => name), [file1.name, file2.name]);
});

test("refresh supersedes an older page in flight without mixing their results", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  let files = [file1];
  browser.server.fileList = ({ before }) => [200, before === file1.id ? { files: [file2], next: null } : { files, next: file1.id }];
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  tab.holdNext = true;
  page.click("file-list-more");
  await settle();
  const pending = fileRequests(page).at(-1);
  assert.equal(pending.before, file1.id);
  files = [{ ...file1, name: "new list.xrk" }];
  tab.wake("visibilitychange");
  await settle();
  assert.equal(pending.signal.aborted, true);
  tab.release();
  await settle();
  assert.deepEqual(fileRows(page).map(({ name }) => name), ["new list.xrk"]);
  assert.equal(page.shown("file-list-more"), true);
});

for (const awake of [true, false]) {
  test(`stale history cannot render or send more requests after another tab switches team (${awake ? "awake" : "asleep"})`, async () => {
    const browser = new Browser();
    browser.server.filesEnabled = true;
    browser.server.fileList = ({ before }, { team }) => [200, team === "Alpha Racing"
      ? before === null ? { files: [file1], next: file1.id } : { files: [file2], next: null }
      : { files: [{ ...file1, name: "Bravo team's file.xrk" }], next: null }];
    const first = await signedInForUploads(browser);
    const page = first.page;
    first.holdNext = true;
    page.click("file-list-more");
    await settle();
    const pending = fileRequests(page).at(-1);
    if (!awake) first.sleep();
    const other = browser.tab();
    other.go("index");
    await settle();
    other.page.click("sign-out");
    await settle();
    await signIn(other, "Bravo Racing");
    if (!awake) first.wake("unannounced");
    first.release();
    await settle();
    page.click("file-list-more");
    page.click("file-list-retry");
    await settle();
    assert.equal(pending.signal.aborted, true);
    assert.equal(page.shown("team-files"), false);
    assert.deepEqual(fileRows(page), []);
    assert.deepEqual(fileRequests(page).map(({ before }) => before), [null, file1.id]);
    assert.deepEqual(fileRows(first.page).map(({ name }) => name), ["Bravo team's file.xrk"]);
    sentOnlyItsOwnMark(first);
  });
}

test("a file list permission refusal removes previous results and retries the initial page", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  browser.server.fileList = ({ before }) => before === null ? [200, { files: [file1], next: file1.id }] : [403];
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  page.click("file-list-more");
  await settle();
  assert.deepEqual(fileRows(page), []);
  assert.match(page.text("file-list-status"), /no longer have permission/);
  assert.equal(page.shown("file-list-retry"), true);
  page.click("file-list-retry");
  await settle();
  assert.deepEqual(fileRequests(page).map(({ before }) => before), [null, file1.id, null]);
});

test("the upload controls appear only for a team session explicitly enabled by the service", async () => {
  for (const enabled of [undefined, false, "true", true]) {
    const browser = new Browser();
    browser.server.uploadsEnabled = enabled;
    const tab = await signedInForUploads(browser);
    const page = tab.page;
    assert.equal(page.shown("uploads"), enabled === true);
    assert.equal(page.text("upload-team"), enabled === true ? "Alpha Racing" : "");
    if (enabled !== true) {
      chooseFiles(page, [new File(["file"], "upload.XRK")]);
      await settle();
      assert.deepEqual(uploadRequests(page), []);
    }
    page.click("sign-out");
    await settle();
    assert.equal(page.shown("uploads"), false);
    assert.equal(page.text("upload-team"), "");
  }
});

test("file choice and drop hash valid files, report duplicates and reject invalid selections locally", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = (path, body) => path.endsWith("/commit") || body.name === "duplicate.XRZ" ? [200, stored] : [200, uploading];
  browser.storagePut = (url, request) => {
    assert.equal(url, uploadUrl);
    assert.equal(request.method, "PUT");
    assert.equal(request.credentials, "omit");
    assert.equal(request.referrerPolicy, "no-referrer");
    assert.equal(request.headers["Content-Type"], "application/octet-stream");
    assert.deepEqual(Object.keys(request.headers), ["Content-Range", "Content-Type"]);
    return storageResponse(request.headers["Content-Range"].startsWith("bytes *") ? 308 : 200);
  };
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  const file = new File(["file bytes"], "<b>race.xrk", { lastModified: 1234 });
  chooseFiles(page, [file, new File(["duplicate"], "duplicate.XRZ"), new File([], "empty.xrk"), new File(["other"], "photo.png"), { name: "too-large.xrk", size: 256 * 1024 * 1024 + 1 }]);
  await settle();
  let prevented = false;
  page.found.get("upload-drop").fire("drop", {
    preventDefault() { prevented = true; },
    dataTransfer: { files: [new File(["run"], "drop.XRK")] },
  });
  await settle();
  assert.equal(prevented, true);
  const rows = uploadRows(page);
  assert.deepEqual(rows.map((row) => row.status.textContent), ["Stored", "Already stored", "Select a nonempty XRK or XRZ file.", "Select a nonempty XRK or XRZ file.", "This file exceeds the 256 MiB limit.", "Stored"]);
  assert.equal(rows[0].name.textContent, file.name);
  assert.equal(rows[0].progress.value, file.size);
  assert.equal(rows[1].retry.hidden, true);
  assert.deepEqual(uploadRequests(page).map((request) => request.path), ["/api/upload/init", "/api/upload/commit", "/api/upload/init", "/api/upload/init", "/api/upload/commit"]);
  assert.deepEqual(uploadRequests(page)[0].body, { name: file.name, size: file.size, sha256: createHash("sha256").update("file bytes").digest("hex"), modifiedMs: 1234 });
  assert.deepEqual(uploadRequests(page)[1].body, { id: uploadId });
  assert.equal(page.storageSent.length, 4);
  sentOnlyItsOwnMark(tab);
});

test("automatic retry probes the confirmed storage offset, then repeats only commit if its response was lost", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  let commits = 0;
  browser.server.upload = (path) => {
    if (path.endsWith("/init")) return [200, uploading];
    if (++commits === 1) throw new TypeError("lost commit");
    return [200, stored];
  };
  const file = new File([new Uint8Array(8 * 1024 * 1024 + 1)], "race.xrk");
  let calls = 0;
  const received = 256 * 1024;
  browser.storagePut = (url, { headers, body }) => {
    switch (++calls) {
      case 1:
        assert.equal(headers["Content-Range"], `bytes */${file.size}`);
        return storageResponse(308);
      case 2:
        assert.equal(headers["Content-Range"], `bytes 0-${8 * 1024 * 1024 - 1}/${file.size}`);
        throw new TypeError("connection lost");
      case 3:
        assert.equal(headers["Content-Range"], `bytes */${file.size}`);
        return storageResponse(308, `bytes=0-${received - 1}`);
      case 4:
        assert.equal(headers["Content-Range"], `bytes ${received}-${file.size - 1}/${file.size}`);
        assert.equal(body.size, file.size - received);
        return storageResponse(200);
      default: assert.fail("An unexpected transfer was attempted");
    }
  };
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  chooseFiles(page, [file]);
  await settle();
  const row = uploadRows(page)[0];
  assert.deepEqual(page.retryDelays, [1000, 2000]);
  assert.equal(row.progress.value, file.size);
  assert.equal(commits, 2);
  assert.equal(row.status.textContent, "Stored");
  assert.equal(row.retry.hidden, true);
  assert.equal(calls, 4);
  assert.deepEqual(uploadRequests(page).map((request) => request.path), ["/api/upload/init", "/api/upload/commit", "/api/upload/commit"]);
  sentOnlyItsOwnMark(tab);
});

test("a lost final data response resumes by finding the completed object and committing it", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = (path) => path.endsWith("/init") ? [200, uploading] : [200, stored];
  let calls = 0;
  browser.storagePut = () => {
    if (++calls === 1) return storageResponse(308);
    if (calls === 2) throw new TypeError("lost data response");
    assert.equal(calls, 3);
    return storageResponse(200);
  };
  const tab = await signedInForUploads(browser);
  chooseFiles(tab.page, [new File(["race"], "race.xrk")]);
  await settle();
  const row = uploadRows(tab.page)[0];
  assert.deepEqual(tab.page.retryDelays, [1000]);
  assert.equal(row.status.textContent, "Stored");
  assert.equal(calls, 3);
  assert.deepEqual(uploadRequests(tab.page).map((request) => request.path), ["/api/upload/init", "/api/upload/commit"]);
});

for (const failure of [404, 410, 499, 422]) {
  test(`retry restarts after a ${failure === 422 ? "checksum mismatch" : "dead session (" + failure + ")"}`, async () => {
    const browser = new Browser();
    browser.server.uploadsEnabled = true;
    const fresh = {
      id: "00000000-0000-0000-0000-000000000002",
      status: "uploading",
      url: uploadUrl + "-fresh",
    };
    let attempts = 0;
    browser.server.upload = (path, body) => {
      if (path.endsWith("/init")) return [200, ++attempts === 1 ? uploading : fresh];
      if (body.id === uploadId) return [failure === 422 ? 422 : 409];
      assert.equal(body.id, fresh.id);
      return [200, { id: fresh.id, status: "stored" }];
    };
    browser.storagePut = (url, { headers }) => {
      const probe = headers["Content-Range"].startsWith("bytes *");
      if (url === uploadUrl) {
        if (failure === 404 || failure === 499 || failure === 410 && !probe) return storageResponse(failure);
      } else {
        assert.equal(url, fresh.url);
      }
      return storageResponse(probe ? 308 : 200);
    };
    const tab = await signedInForUploads(browser);
    const page = tab.page;
    chooseFiles(page, [new File(["race"], "race.xrk")]);
    await settle();
    const row = uploadRows(page)[0];
    assert.equal(row.retry.hidden, false);
    assert.match(row.status.textContent, /Retry to start again/);
    assert.equal(row.progress.value, 0);
    assert.equal(attempts, 1);
    assert.deepEqual(uploadRequests(page).map(({ path }) => path), ["/api/upload/init", "/api/upload/commit"]);
    row.retry.fire("click");
    await settle();
    assert.equal(attempts, 2);
    assert.equal(row.status.textContent, "Stored");
    assert.equal(row.retry.hidden, true);
    assert.deepEqual(uploadRequests(page).map(({ path }) => path), ["/api/upload/init", "/api/upload/commit", "/api/upload/init", "/api/upload/commit"]);
  });
}

for (const status of [404, 410, 499]) {
  test(`a dead storage URL (HTTP ${status}) can still refer to completed bytes`, async () => {
    const browser = new Browser();
    browser.server.uploadsEnabled = true;
    browser.server.upload = (path) => path.endsWith("/init") ? [200, uploading] : [200, stored];
    browser.storagePut = () => storageResponse(status);
    const tab = await signedInForUploads(browser);
    chooseFiles(tab.page, [new File(["race"], "race.xrk")]);
    await settle();
    assert.equal(uploadRows(tab.page)[0].status.textContent, "Stored");
    assert.deepEqual(uploadRequests(tab.page).map(({ path }) => path), ["/api/upload/init", "/api/upload/commit"]);
  });
}

test("an invalid upload URI and a quota refusal are shown without revealing their response bodies", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = (path, body) => body.name === "invalid.xrk"
    ? [200, { ...uploading, url: "https://storage.googleapis.com.example.test/?upload_id=private" }]
    : [413, { error: "private response" }];
  const tab = await signedInForUploads(browser);
  chooseFiles(tab.page, [new File(["race"], "invalid.xrk"), new File(["race"], "quota.xrk")]);
  await settle();
  const [invalid, quota] = uploadRows(tab.page);
  assert.match(invalid.status.textContent, /invalid session/);
  assert.match(quota.status.textContent, /storage limit/);
  assert.equal(invalid.retry.hidden, false);
  assert.equal(quota.retry.hidden, false);
  assert.equal(tab.page.storageSent.length, 0);
  assert.deepEqual(tab.page.retryDelays, []);
});

test("changing team in another tab aborts outstanding storage requests and prevents commit or stale retries", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = () => [200, uploading];
  let release;
  browser.storagePut = () => new Promise((resolve) => { release = resolve; });
  const first = await signedInForUploads(browser);
  const page = first.page;
  chooseFiles(page, [new File(["file"], "race.xrk")]);
  await settle();
  assert.equal(page.storageSent.length, 1);
  const row = uploadRows(page)[0];
  const signal = page.storageSent[0].init.signal;
  const other = browser.tab();
  other.go("index");
  await settle();
  other.page.click("sign-out");
  await settle();
  await signIn(other, "Bravo Racing");
  assert.equal(signal.aborted, true);
  release(storageResponse(200));
  row.retry.fire("click");
  chooseFiles(page, [new File(["file"], "stale.xrk")]);
  await settle();
  assert.deepEqual(uploadRequests(page).map((request) => request.path), ["/api/upload/init"]);
  assert.equal(page.storageSent.length, 1);
  assert.equal(page.shown("uploads"), false);
  assert.equal(first.page.text("upload-team"), "Bravo Racing");
  assert.deepEqual(uploadRows(first.page), []);
});

test("only the main home document allows connections to the Cloud Storage endpoint", () => {
  const { hosting } = JSON.parse(readFileSync(new URL("../../firebase.json", import.meta.url), "utf8"));
  for (const site of hosting) {
    for (const rule of site.headers) {
      const policy = rule.headers.find(({ key }) => key === "Content-Security-Policy").value;
      const connect = policy.split("; ").find((directive) => directive.startsWith("connect-src "));
      if (site.target === "server" && rule.source === "/") {
        assert.equal(connect, "connect-src 'self' https://storage.googleapis.com");
      } else if (connect !== undefined) {
        assert.equal(connect, "connect-src 'self'");
      }
      assert.match(policy, /worker-src 'none'/);
      assert.equal(rule.headers.find(({ key }) => key === "Service-Worker-Allowed").value, "/no-service-worker/");
    }
  }
});

test("completed chunks advance progress only as storage acknowledges bytes", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = (path) => path.endsWith("/init") ? [200, uploading] : [200, stored];
  const chunk = 8 * 1024 * 1024;
  const file = new File([new Uint8Array(chunk + 1)], "race.xrk");
  let release;
  const ranges = [];
  browser.storagePut = (url, { headers }) => {
    ranges.push(headers["Content-Range"]);
    if (ranges.length === 1) return storageResponse(308);
    if (ranges.length === 2) return storageResponse(308, `bytes=0-${chunk - 1}`);
    return new Promise((resolve) => { release = resolve; });
  };
  const tab = await signedInForUploads(browser);
  chooseFiles(tab.page, [file]);
  await settle();
  const row = uploadRows(tab.page)[0];
  assert.equal(row.progress.value, chunk);
  assert.equal(row.status.textContent, "Uploading 99%");
  assert.deepEqual(ranges, [`bytes */${file.size}`, `bytes 0-${chunk - 1}/${file.size}`, `bytes ${chunk}-${chunk}/${file.size}`]);
  release(storageResponse(200));
  await settle();
  assert.equal(row.progress.value, file.size);
  assert.equal(row.status.textContent, "Stored");
});

for (const phase of ["init", "storage", "commit"]) {
  test(`transient ${phase} refusals back off twice, then allow a manual retry`, async () => {
    const browser = new Browser();
    browser.server.uploadsEnabled = true;
    // Three transient refusals exhaust automatic retry. An explicit retry starts another budget.
    const failures = [429, 503, 500, 429];
    let attempts = 0;
    browser.server.upload = (path) => {
      if (path.endsWith(`/${phase}`) && attempts < failures.length) {
        return [failures[attempts++]];
      }
      return [200, path.endsWith("/init") ? uploading : stored];
    };
    browser.storagePut = (url, { headers }) => {
      if (phase === "storage" && attempts < failures.length) {
        return storageResponse(failures[attempts++]);
      }
      return storageResponse(headers["Content-Range"].startsWith("bytes *") ? 308 : 200);
    };
    const tab = await signedInForUploads(browser);
    const page = tab.page;
    chooseFiles(page, [new File(["race"], "race.xrk")]);
    await settle();
    const row = uploadRows(page)[0];
    assert.deepEqual(page.retryDelays, [1000, 2000]);
    assert.equal(attempts, 3);
    assert.equal(row.retry.hidden, false);
    assert.match(row.status.textContent, /Retry/);
    row.retry.fire("click");
    await settle();
    assert.deepEqual(page.retryDelays, [1000, 2000, 1000]);
    assert.equal(attempts, 4);
    assert.equal(row.status.textContent, "Stored");
    assert.equal(row.retry.hidden, true);
    const paths = uploadRequests(page).map(({ path }) => path);
    assert.equal(paths.filter((path) => path.endsWith("/init")).length, phase === "init" ? 5 : 1);
    assert.equal(paths.filter((path) => path.endsWith("/commit")).length, phase === "commit" ? 5 : 1);
    assert.equal(page.storageSent.length, phase === "storage" ? 6 : 2);
  });
}

test("sign-out cancels a scheduled upload retry before it can run", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.holdRetryTimers = true;
  browser.server.upload = () => [503];
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  chooseFiles(page, [new File(["race"], "race.xrk")]);
  await settle();
  const row = uploadRows(page)[0];
  assert.deepEqual(page.retryDelays, [1000]);
  assert.equal(page.timers.size, 1);
  assert.equal(row.retry.hidden, true);
  assert.match(row.status.textContent, /Retrying in 1 second/);
  page.click("sign-out");
  await settle();
  assert.equal(page.shown("uploads"), false);
  assert.equal(page.timers.size, 0);
  assert.deepEqual(uploadRequests(page).map(({ path }) => path), ["/api/upload/init"]);
});

const restoreHash = "#team/restore-files";

function fileActions(page) {
  const children = page.found.get("file-list").children[0].children;
  return children.at(-1).className === "file-actions" ? children.at(-1).children : [];
}

test("restoring and purging deleted files takes place on the Team administration page", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  browser.server.uploadsEnabled = true;
  let current = file1;
  browser.server.fileList = ({ deleted }) => [200, {
    files: current && (deleted === true) === (current.status === "deleted") ? [current] : [], next: null,
  }];
  browser.server.fileAction = (path, body) => {
    assert.equal(body.id, file1.id);
    if (path.endsWith("/delete")) current = { ...file1, status: "deleted", deletedAt: "2026-12-21T12:00:00Z" };
    if (path.endsWith("/restore")) current = file1;
    if (path.endsWith("/purge")) current = null;
    return [200, {}];
  };
  const tab = await signedInForUploads(browser);
  const home = tab.page;
  assert.equal(home.shown("uploads"), true);
  assert.equal(home.found.has("file-list-toggle"), false);
  assert.deepEqual(fileActions(home).map(button => button.textContent), ["Delete"]);
  fileActions(home)[0].fire("click");
  await settle();
  assert.deepEqual(fileRows(home), []);
  assert.match(home.text("file-action-status"), /Team page/);

  const restorePage = tab.go("index", restoreHash);
  await settle();
  assert.equal(restorePage.shown("uploads"), false);
  assert.equal(restorePage.text("team-files-heading"), "Restore files");
  assert.equal(restorePage.text("members"), "Back to Team");
  assert.deepEqual(fileActions(restorePage).map(button => button.textContent), ["Restore", "Purge"]);
  fileActions(restorePage)[0].fire("click");
  await settle();
  assert.deepEqual(fileRows(restorePage), []);
  assert.deepEqual(fileRequests(restorePage).map(({ deleted }) => deleted), [true, true]);
  restorePage.click("members");
  await settle();
  assert.equal(tab.atSignInHost.page, "/team");

  const reopenedHome = tab.go("index");
  await settle();
  assert.equal(fileRows(reopenedHome).length, 1);
  fileActions(reopenedHome)[0].fire("click");
  await settle();
  assert.deepEqual(fileRows(reopenedHome), []);
  const reopenedRestore = tab.go("index", restoreHash);
  await settle();
  fileActions(reopenedRestore)[1].fire("click");
  await settle();
  assert.equal(fileRows(reopenedRestore).length, 1);
  browser.confirm = (message) => {
    assert.match(message, /Permanently remove/);
    return true;
  };
  fileActions(reopenedRestore)[1].fire("click");
  await settle();
  assert.deepEqual(fileRows(reopenedRestore), []);
  assert.match(reopenedRestore.text("file-action-status"), /quota released/);
  assert.deepEqual(reopenedRestore.sent.filter(request => request.path === "/api/files/purge").length, 1);
  assert.ok(fileRequests(reopenedRestore).every(({ deleted }) => deleted === true));
  sentOnlyItsOwnMark(tab);
});

test("file controls and the restoration route reflect current member permissions", async () => {
  for (const role of ["owner", "admin", "engineer", "driver", "viewer"]) {
    const browser = new Browser();
    browser.server.role = role;
    browser.server.filesEnabled = true;
    browser.server.fileList = ({ deleted }) => [200, { files: [deleted ? { ...file1, status: "deleted", deletedAt: file1.storedAt } : file1], next: null }];
    const tab = await signedInForUploads(browser);
    const allowed = ["owner", "admin", "engineer"].includes(role);
    assert.deepEqual(fileActions(tab.page).map(node => node.textContent), allowed ? ["Delete"] : []);
    const restore = tab.go("index", restoreHash);
    await settle();
    assert.equal(restore.shown("uploads"), false);
    assert.equal(restore.shown("team-files"), allowed);
    if (!allowed) {
      assert.equal(fileRequests(restore).length, 0);
      assert.match(restore.text("problem"), /do not have permission/);
    } else {
      assert.deepEqual(fileActions(restore).map(node => node.textContent), role === "engineer" ? ["Restore"] : ["Restore", "Purge"]);
      assert.deepEqual(fileRequests(restore).map(({ deleted }) => deleted), [true]);
    }
  }

  const browser = new Browser();
  browser.server.role = "engineer";
  browser.server.filesEnabled = false;
  const tab = await signedInForUploads(browser);
  const restore = tab.go("index", restoreHash);
  await settle();
  assert.equal(restore.shown("team-files"), false);
  assert.equal(fileRequests(restore).length, 0);
});

test("the restoration address survives sign-in, reload and history navigation", async () => {
  const browser = new Browser();
  browser.server.filesEnabled = true;
  browser.server.uploadsEnabled = true;
  browser.server.fileList = () => [200, { files: [], next: null }];
  const tab = browser.tab();
  tab.go("index", restoreHash);
  await settle();
  await signIn(tab, "Alpha Racing");
  const restore = tab.page;
  assert.equal(restore.text("team-files-heading"), "Restore files");
  assert.equal(restore.shown("uploads"), false);
  assert.deepEqual(fileRequests(restore).map(({ deleted }) => deleted), [true]);

  restore.navigateHash("");
  await settle();
  const home = tab.page;
  assert.equal(home.shown("uploads"), true);
  assert.equal(home.text("team-files-heading"), "Team files");
  assert.deepEqual(fileRequests(home).map(({ deleted }) => deleted), [undefined]);
  home.navigateHash(restoreHash);
  await settle();
  const returned = tab.page;
  assert.equal(returned.text("team-files-heading"), "Restore files");
  assert.equal(returned.shown("uploads"), false);
  assert.deepEqual(fileRequests(returned).map(({ deleted }) => deleted), [true]);

  const other = browser.tab();
  other.go("index");
  await settle();
  other.page.click("sign-out");
  await settle();
  await signIn(other, "Bravo Racing");
  assert.equal(tab.page.text("team"), "Bravo Racing");
  assert.equal(tab.page.text("team-files-heading"), "Restore files");
  assert.deepEqual(fileRequests(tab.page).map(({ deleted }) => deleted), [true]);
  sentOnlyItsOwnMark(tab);
});

test("a purged file waits for a member to confirm re-import", async () => {
  const browser = new Browser();
  browser.server.uploadsEnabled = true;
  browser.server.upload = (path, body) => path.endsWith("/commit") ? [200, stored]
    : body.reimport ? [200, uploading] : [200, { status: "purged" }];
  browser.storagePut = () => storageResponse(200);
  const tab = await signedInForUploads(browser);
  const page = tab.page;
  chooseFiles(page, [new File(["race"], "race.xrk")]);
  await settle();
  const row = uploadRows(page)[0];
  assert.equal(row.retry.textContent, "Re-import");
  assert.equal(row.retry.hidden, false);
  assert.equal(page.storageSent.length, 0);
  assert.equal(uploadRequests(page).length, 1);
  assert.equal(uploadRequests(page)[0].body.reimport, undefined);
  row.retry.fire("click");
  await settle();
  assert.equal(uploadRequests(page)[1].body.reimport, true);
  assert.equal(row.status.textContent, "Stored");
  sentOnlyItsOwnMark(tab);
});
