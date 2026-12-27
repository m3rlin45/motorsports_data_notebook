import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";
import { identityPopup } from "./identity-popup.mjs";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

let focused = null;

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
    parent: null,
    append(...added) {
      for (const each of added) {
        if (typeof each === "object") {
          each.parent = this;
        }
      }
      this.children.push(...added);
    },
    replaceChildren(...added) {
      this.children = [];
      this.append(...added);
    },
    remove() {
      if (this.parent !== null) {
        this.parent.children = this.parent.children.filter((each) => each !== this);
        this.parent = null;
      }
    },
    focus() {
      focused = this;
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
  for (const [, tag, attributes] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], node(tag, attributes));
  }
  return found;
}

const textOf = (shown) =>
  typeof shown === "string" ? shown : [shown.textContent, ...shown.children.map(textOf)].join("");

const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

// A page loaded: its elements, the requests it sent, and what it gave the passkey dialog.
function load({ answers = {}, get = async () => credential, nativeGet = get, now = () => 0, initialView = view, binding = true, initialHash = "", storage = new Map() } = {}) {
  const found = elements(read("team.html"));
  const sent = [];
  const replaced = [];
  const asked = [];
  let current = initialView;
  let invalidate;
  let refresh;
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
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`team.html has no element ${id}`);
        }
        return element;
      },
      createElement: (tag) => node(tag),
    },
    location: { hash: initialHash, pathname: "/team", replace: (url) => replaced.push(url) },
    history: {
      replaceState(_state, _title, url) {
        context.location.hash = new URL(url, "https://auth.staging.inferno.racing").hash;
      },
    },
    sessionStorage: {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, value),
      removeItem: (key) => storage.delete(key),
    },
    navigator: {
      credentials: {
        get(options) {
          asked.push(options);
          return get();
        },
      },
    },
    CredentialsContainer: class {
      get(options) {
        asked.push(options);
        return nativeGet();
      }
    },
    PublicKeyCredential: { parseRequestOptionsFromJSON: (json) => ({ parsed: json }) },
    async fetch(path, init) {
      sent.push({ path, init, body: JSON.parse(init.body) });
      const next = answers[path] ?? defaultAnswers()[path];
      const given = typeof next === "function" ? next(JSON.parse(init.body)) : next;
      if (given === undefined) {
        throw new TypeError("no answer");
      }
      const response = await given;
      if (path === "/api/view/team" && response.ok) {
        const body = await response.json();
        return answer(response.status, { account, team: { id: alpha, name: "Alpha Racing", role: body.role }, ...body });
      }
      return response;
    },
  };
  context.window = context;
  context.AbortController = AbortController;
  const check = identityPopup(context.document);
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  // The shared session handoff is tested with the app and Account. Stand in for its
  // view helpers here so these tests exercise the Team page's use of that context.
  Object.assign(context, {
    currentView: () => current,
    sameView: (held) => current?.view === held.view && current?.binding === held.binding,
    watchView: (_held, onInvalid, onVisible) => {
      invalidate = onInvalid;
      refresh = onVisible;
    },
    hasViewBinding: () => binding,
    openViewFromApp: async (page, signIn) => {
      replaced.push("https://staging.inferno.racing/#" + (signIn ? "sign-in" : "open") + "=" + page);
      return true;
    },
  });
  vm.runInContext(read("members.js"), context, { filename: "members.js" });
  return {
    context,
    check,
    found,
    sent,
    replaced,
    asked,
    setView(next) { current = next; },
    invalidate() { invalidate(); },
    resume() { refresh(); },
    shown: (id) => !found.get(id).hidden,
    text: (id) => textOf(found.get(id)),
    paths: () => sent.map((request) => request.path),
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
const teamPass = "T".repeat(42) + "w";

const alpha = "0193a1b2-0000-7000-8000-00000000000a";
const bravo = "0193a1b2-0000-7000-8000-00000000000b";
const account = "0193a1b2-0000-7000-8000-00000000000c";
const otherAccount = "0193a1b2-0000-7000-8000-00000000000d";
const view = { view: "V".repeat(42) + "w", binding: "B".repeat(42) + "w" };

const markup = "<img src=x onerror=alert(1)>";

const whole = {
  role: "owner",
  members: [
    {
      membership: "m-1",
      name: "Ada Owner",
      role: "owner",
      scoped: false,
      address: "ada@example.com",
      supportReason: null,
      endsAt: null,
      lastActive: "2026-12-12T12:00:00+00:00",
      lastRecovered: null,
    },
    {
      membership: "m-2",
      name: markup,
      role: "driver",
      scoped: true,
      address: null,
      supportReason: null,
      endsAt: null,
      lastActive: null,
      lastRecovered: "2026-12-10T09:00:00+00:00",
    },
    {
      membership: "m-3",
      name: "Inferno Racing support (Sam)",
      role: "viewer",
      scoped: false,
      address: "sam@example.com",
      supportReason: "<b>Looking</b> into a report",
      endsAt: "2026-12-13T12:00:00+00:00",
      lastActive: null,
      lastRecovered: null,
      byOperator: false,
      supportName: "Sam",
    },
  ],
  invitations: [
    {
      invitation: "i-1",
      address: "pat@example.com",
      role: "engineer",
      scoped: false,
      guardianConsent: false,
      person: markup,
      invitedBy: "Ada Owner",
      expiresAt: "2026-12-19T12:00:00+00:00",
      mayRevoke: true,
    },
    {
      invitation: "i-2",
      address: "kim@example.com",
      role: "viewer",
      scoped: true,
      guardianConsent: true,
      person: null,
      invitedBy: null,
      expiresAt: "2026-12-20T12:00:00+00:00",
      mayRevoke: false,
    },
  ],
};

const own = { role: "engineer", invitations: [whole.invitations[1]] };

const defaultAnswers = () => ({
  "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
  "/api/view/team": answer(200, whole),
  "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
  "/api/sign-in/finish": answer(200, { pass, account }),
  "/api/sign-in/team": answer(200, { pass: teamPass }),
});

async function opened(answers = {}, now = () => 0) {
  const page = load({ answers, now });
  await settle();
  return page;
}

test("Team reads the active team on entry without a passkey or team chooser", async () => {
  const page = await opened();
  assert.deepEqual(page.paths(), ["/api/web-app", "/api/view/team"]);
  assert.deepEqual(page.sent[1].body, view);
  assert.equal(page.asked.length, 0);
  assert.equal(page.found.get("account-link").href, "/account#binding=" + view.binding);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("team-name"), "Alpha Racing");
  assert.equal(page.text("role"), "the owner");
  assert.equal(page.shown("members-part"), true);
  assert.equal(page.text("invitations-title"), "Pending");
  assert.equal(page.shown("no-invitations"), false);

  const members = page.found.get("members").children;
  assert.equal(members.length, 3);
  assert.match(textOf(members[0]), /^Ada Owner, the owner/);
  assert.match(textOf(members[0]), /ada@example\.com/);
  assert.match(textOf(members[0]), /Last active /);
  assert.equal(members[1].children[0].tag, "strong");
  assert.equal(members[1].children[0].textContent, markup);
  assert.match(textOf(members[1]), /, limited access/);
  assert.match(textOf(members[1]), /Not active in the last 30 days/);
  assert.match(textOf(members[1]), /Account recovered by email /);
  assert.equal(members[2].children[0].textContent, "Inferno Racing support: Sam.");
  assert.match(textOf(members[2]), /^Inferno Racing support: Sam\. Reason: <b>Looking<\/b> into a report\. Ends .+\.sam@example\.com/);
  assert.doesNotMatch(textOf(members[2]), /Inferno Racing support \(Sam\)/);
  assert.match(textOf(members[2]), /Not active in the last 30 days/);

  const invitations = page.found.get("invitations").children;
  assert.equal(invitations.length, 2);
  assert.match(textOf(invitations[0]), /^pat@example\.com as an engineer/);
  assert.match(textOf(invitations[0]), /For <img src=x onerror=alert\(1\)>/);
  assert.match(textOf(invitations[0]), /Invited by Ada Owner/);
  assert.doesNotMatch(textOf(invitations[0]), /limited access|under 16/);
  assert.match(textOf(invitations[1]), /^kim@example\.com as a viewer, limited access, under 16 with parent or guardian consent/);
  assert.doesNotMatch(textOf(invitations[1]), /For |Invited by /);
  const expires = invitations[1].children.at(-1).children.find((each) => each.tag === "time");
  assert.equal(expires.dateTime, "2026-12-20T12:00:00+00:00");
});

test("an engineer's page has no members part, and the invitations are called theirs", async () => {
  const page = await opened({ "/api/view/team": answer(200, own) });

  assert.equal(page.shown("team"), true);
  assert.equal(page.text("role"), "an engineer");
  assert.equal(page.found.get("back-to-app").href, "https://staging.inferno.racing/#team");
  assert.equal(page.shown("members-part"), false);
  assert.equal(page.found.get("members").children.length, 0);
  assert.equal(page.text("invitations-title"), "Your pending invitations");
  assert.equal(page.found.get("invitations").children.length, 1);
});

test("a role without Team access is turned away without asking for a passkey", async () => {
  const page = await opened({ "/api/view/team": answer(403) });
  assert.equal(page.shown("no-team"), true);
  assert.equal(page.shown("team"), false);
  assert.deepEqual(page.paths(), ["/api/web-app", "/api/view/team"]);
  assert.equal(page.asked.length, 0);
});

test("Restore files links to the app only for unscoped upload-capable owners, admins and engineers", async () => {
  for (const role of ["owner", "admin", "engineer", "driver", "viewer"]) {
    for (const scoped of [false, true]) {
      for (const devicesEnabled of [true, false]) {
        const page = await opened({
          "/api/view/team": answer(200, { ...own, role, scoped, devicesEnabled }),
          "/api/view/devices": answer(200, { devices: [] }),
        });
        const allowed = ["owner", "admin", "engineer"].includes(role) && !scoped && devicesEnabled;
        assert.equal(page.shown("restore-files-link"), allowed);
        assert.equal(page.found.get("restore-files-link").href, allowed ? "https://staging.inferno.racing/#team/restore-files" : "");
        assert.equal(page.paths().filter((path) => path === "/api/web-app").length, 1);
      }
    }
  }
  for (const role of ["owner", "admin"]) {
    const page = await opened({
      "/api/view/team": answer(200, { ...whole, role, devicesEnabled: true }),
      "/api/view/devices": answer(200, { devices: [] }),
    });
    assert.equal(page.shown("restore-files-link"), true);
  }
  const page = await opened();
  assert.equal(page.shown("restore-files-link"), false);
});

test("Restore files waits for a validated app origin and clears the link when authority or the switch changes", async () => {
  const invalidOrigin = await opened({
    "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing/unexpected" }),
    "/api/view/team": answer(200, { ...own, scoped: false, devicesEnabled: true }),
    "/api/view/devices": answer(200, { devices: [] }),
  });
  assert.equal(invalidOrigin.shown("restore-files-link"), false);
  assert.equal(invalidOrigin.found.get("restore-files-link").href, "");

  let devicesEnabled = true;
  const page = await opened({
    "/api/view/team": () => answer(200, { ...own, scoped: false, devicesEnabled }),
    "/api/view/devices": answer(200, { devices: [] }),
  });
  assert.equal(page.shown("restore-files-link"), true);
  devicesEnabled = false;
  page.resume();
  await settle();
  assert.equal(page.shown("restore-files-link"), false);
  assert.equal(page.found.get("restore-files-link").href, "");
  devicesEnabled = true;
  page.resume();
  await settle();
  assert.equal(page.shown("restore-files-link"), true);

  page.setView(null);
  page.invalidate();
  await settle();
  assert.equal(page.shown("restore-files-link"), false);
  assert.equal(page.found.get("restore-files-link").href, "");
});

test("a direct visit uses the app's session and an expired view offers ordinary sign-in", async () => {
  const direct = load({ initialView: null, binding: false });
  await settle();
  assert.deepEqual(direct.paths(), ["/api/web-app"]);
  assert.deepEqual(direct.replaced, ["https://staging.inferno.racing/#open=team"]);
  assert.equal(direct.found.get("back-to-app").href, "https://staging.inferno.racing");

  for (const page of [await opened({ "/api/view/team": answer(400) }), load({ initialView: null })]) {
    await settle();
    assert.equal(page.shown("team"), false);
    assert.equal(page.shown("session-expired"), true);
    assert.equal(page.asked.length, 0);
    page.found.get("sign-in-again").fire("click");
    await settle();
    assert.deepEqual(page.replaced, ["https://staging.inferno.racing/#sign-in=team"]);
  }
});

test("a team read error can be retried without calling WebAuthn", async () => {
  const page = await opened({ "/api/view/team": answer(503) });
  assert.equal(page.shown("team"), false);
  assert.match(page.text("problem"), /The service is temporarily unavailable/);
  page.found.get("retry").fire("click");
  await settle();
  assert.deepEqual(page.paths(), ["/api/web-app", "/api/view/team", "/api/view/team"]);
  assert.equal(page.asked.length, 0);
});

test("a stale view discards a late team read and returns to the app", async () => {
  let complete;
  const page = load({ answers: { "/api/view/team": new Promise((resolve) => { complete = resolve; }) } });
  page.setView({ ...view, binding: "different" });
  page.invalidate();
  complete(answer(200, whole));
  await settle();
  assert.equal(page.shown("team"), false);
  assert.deepEqual(page.replaced, ["https://staging.inferno.racing"]);
});


const saying = ["do it", "Doing it…"];
const question = (entry) => entry.children.find((each) => each.className === "question");

test("ask puts the words, as text, and two buttons into the entry, the focus on the one that leaves it", async () => {
  const page = await opened();
  const entry = page.found.get("members").children[1];
  const before = entry.children.length;

  page.context.ask(entry, "Remove " + markup + "?", "Remove", saying, async () => {});

  const asked = question(entry);
  assert.equal(entry.children.length, before + 1);
  const [words, yes, no] = asked.children;
  assert.equal(words.tag, "p");
  assert.equal(words.textContent, "Remove " + markup + "?");
  assert.equal(words.children.length, 0);
  assert.deepEqual([yes.tag, yes.textContent, yes.className], ["button", "Remove", ""]);
  assert.deepEqual([no.tag, no.textContent, no.className], ["button", "Cancel", "second"]);
  assert.equal(focused, no);
});

test("one question is open at a time, and leaving it takes it away and sends nothing", async () => {
  const page = await opened();
  const [first, second] = page.found.get("members").children;
  const sent = page.sent.length;

  page.context.ask(first, "First?", "Do it", saying, async () => {});
  page.context.ask(second, "Second?", "Do it", saying, async () => {});
  assert.equal(question(first), undefined);
  assert.notEqual(question(second), undefined);

  question(second).children[2].fire("click");
  assert.equal(question(second), undefined);
  assert.equal(page.sent.slice(sent).every(({ path }) => path === "/api/sign-in/begin"), true);
  assert.equal(page.asked.length, 0);
});

test("replacing a question discards its pending challenge and ignores a late refusal", async () => {
  let complete;
  let begins = 0;
  const page = await opened({
    "/api/sign-in/begin": () => ++begins === 1
      ? new Promise((resolve) => { complete = resolve; })
      : answer(200, { ceremony: "current", options }),
  });
  const [first, second] = page.found.get("members").children;
  page.context.ask(first, "First?", "Confirm", saying, async () => {});
  const oldButton = question(first).children[1];
  page.context.ask(second, "Second?", "Confirm", saying, async () => {});
  const currentButton = question(second).children[1];
  await settle();

  complete(answer(503));
  await settle();
  assert.equal(page.shown("problem"), false);
  assert.equal(oldButton.disabled, true);
  assert.equal(currentButton.disabled, false);
  oldButton.fire("click");
  assert.equal(page.asked.length, 0);
  currentButton.fire("click");
  assert.equal(page.asked.length, 1);
  await settle();
  assert.equal(page.sent.find(({ path }) => path === "/api/sign-in/finish").body.ceremony, "current");
});

test("a busy service lets confirmation prepare another challenge before the next prompt", async () => {
  let begins = 0;
  const page = await opened({
    "/api/sign-in/begin": () => ++begins === 1 ? answer(503) : answer(200, { ceremony: "current", options }),
  });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, async () => {});
  await settle();

  const yes = question(entry).children[1];
  assert.equal(page.text("problem"), "Too many sign-in attempts. Try again in a minute.");
  assert.equal(yes.disabled, false);
  yes.fire("click");
  await settle();
  assert.equal(begins, 2);
  assert.equal(page.asked.length, 0);
  yes.fire("click");
  assert.equal(page.asked.length, 1);
  await settle();
  assert.equal(page.sent.find(({ path }) => path === "/api/sign-in/finish").body.ceremony, "current");
});

test("a confirmed step uses its fresh team pass and rereads the team with the web view", async () => {
  let release;
  const after = { ...whole, members: [whole.members[0]] };
  let reads = 0;
  const page = await opened({
    "/api/view/team": () => answer(200, reads++ < 2 ? whole : after),
    "/api/members/step": () => new Promise((resolve) => (release = () => resolve(answer(200, { done: true })))),
  });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, (fresh) => page.context.change(fresh, "/api/members/step", { membership: "m-2" }, "Removed."));
  await settle();
  const [, yes, no] = question(entry).children;

  yes.fire("click");
  await settle();

  assert.ok(yes.disabled && no.disabled);
  assert.equal(page.check.state, "accepted");
  assert.equal(page.check.line, "Doing it…");
  page.check.escape();
  assert.equal(page.check.state, "accepted", "A change already sent cannot be canceled");
  assert.deepEqual(page.sent.at(-1).body, { membership: "m-2", pass: teamPass });
  release();
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/step", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-1).body, view);
  assert.equal(page.found.get("members").children.length, 1);
  assert.equal(page.text("done"), "Removed.");
  assert.equal(page.shown("done"), true);
  assert.equal(page.shown("problem"), false);
});

test("a different account's passkey cannot authorize any team selection or write", async () => {
  const page = await opened({ "/api/sign-in/finish": answer(200, { pass, account: otherAccount, teams: [{ id: alpha }] }) });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, (fresh) => page.context.change(fresh, "/api/members/step", {}, "Removed."));
  await settle();
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.asked.length, 1);
  assert.equal(page.shown("team"), true);
  assert.match(page.text("problem"), /Use a passkey for the account signed in to the app/);
  assert.equal(page.check.open, false);
  assert.ok(!page.paths().includes("/api/sign-in/team"));
  assert.ok(!page.paths().includes("/api/members/step"));
});

test("a session change during verification prevents the team pass from being used", async () => {
  let complete;
  const page = await opened({ "/api/sign-in/team": new Promise((resolve) => { complete = resolve; }) });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, (fresh) => page.context.change(fresh, "/api/members/step", {}, "Removed."));
  await settle();
  question(entry).children[1].fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-1).body, { pass, team: alpha });
  page.setView(null);
  complete(answer(200, { pass: teamPass }));
  await settle();

  assert.ok(!page.paths().includes("/api/members/step"));
  assert.equal(page.shown("team"), false);
  assert.deepEqual(page.replaced, ["https://staging.inferno.racing"]);
});

test("a server-ended web session cannot make a change after verifying the passkey", async () => {
  let status = 200;
  const page = await opened({
    "/api/view/team": () => answer(status, status === 200 ? whole : null),
    "/api/sign-in/finish": () => {
      status = 400;
      return answer(200, { pass, account });
    },
  });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, (fresh) => page.context.change(fresh, "/api/members/step", {}, "Removed."));
  await settle();
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.asked.length, 1);
  assert.equal(page.shown("session-expired"), true);
  assert.deepEqual(page.paths().slice(-2), ["/api/sign-in/finish", "/api/view/team"]);
  assert.ok(!page.paths().includes("/api/sign-in/team"));
  assert.ok(!page.paths().includes("/api/members/step"));
});

test("a step done whose reading again is refused takes the team off the page and asks to sign in again", async () => {
  let reads = 0;
  const page = await opened({
    "/api/view/team": () => (reads++ === 0 ? answer(200, whole) : answer(400)),
    "/api/members/step": answer(200, { done: true }),
  });

  await page.context.change(teamPass, "/api/members/step", {}, "Removed.");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.shown("session-expired"), true);
});

test("a step the service could not answer says so, and the team is read again", async () => {
  const page = await opened({ "/api/members/step": answer(503, { error: "unavailable" }) });

  await page.context.change(teamPass, "/api/members/step", {}, "Removed.");
  await settle();

  assert.match(page.text("problem"), /The service is temporarily unavailable/);
  assert.equal(page.paths().at(-1), "/api/view/team");
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("done"), false);
});


const actionsOf = (entry) => entry.children.find((each) => each.className === "actions");

test("an invitation the reader may revoke has a Revoke button in its entry, and one they may not has none", async () => {
  const page = await opened();

  const [first, second] = page.found.get("invitations").children;
  assert.deepEqual(actionsOf(first).children.map((each) => [each.tag, each.textContent]), [["button", "Revoke"]]);
  assert.equal(actionsOf(second), undefined);
});

test("Revoke asks in the entry, naming the address, the role and the person, and sends nothing until the second press", async () => {
  const page = await opened({ "/api/members/invitation/revoke": answer(200, { revoked: true }) });
  const entry = page.found.get("invitations").children[0];

  actionsOf(entry).children[0].fire("click");
  await settle();

  assert.deepEqual(page.paths().filter((path) => path.includes("revoke")), []);
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Revoke the invitation for pat@example.com to join as an engineer, for " + markup + "? " +
      "The invitation link will stop working."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Revoke invitation", "Cancel"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/invitation/revoke", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { invitation: "i-1", pass: teamPass });
  assert.equal(page.text("done"), "Invitation revoked for pat@example.com.");
});


const removeOf = (entry) => actionsOf(entry)?.children[0];

test("the owner may remove every member but the owner; an admin an engineer, a driver or a viewer alone", async () => {
  const owner = await opened();
  assert.deepEqual(
    owner.found.get("members").children.map((entry) => removeOf(entry)?.textContent ?? null),
    [null, "Remove", "End access"]
  );

  const plain = { supportReason: null, endsAt: null, supportName: null };
  const admin = { ...whole.members[2], ...plain, membership: "m-4", name: "Bea Admin", role: "admin", address: "bea@example.com" };
  const engineer = { ...whole.members[2], ...plain, membership: "m-5", name: "Eli Engineer", role: "engineer", address: "eli@example.com" };
  const asAdmin = await opened({
    "/api/view/team": answer(200, { ...whole, role: "admin", members: [...whole.members, admin, engineer] }),
  });
  assert.deepEqual(
    asAdmin.found.get("members").children.map((entry) => removeOf(entry) !== undefined),
    [false, true, true, false, true]
  );
});

test("Remove asks in the entry, naming the person, the address and the team, and sends nothing until the second press", async () => {
  const viewer = { ...whole.members[2], name: "Sam Support", supportReason: null, endsAt: null, supportName: null };
  const page = await opened({
    "/api/members/remove": answer(200, { removed: true }),
    "/api/view/team": answer(200, { ...whole, members: [whole.members[0], whole.members[1], viewer] }),
  });
  const entry = page.found.get("members").children[2];

  removeOf(entry).fire("click");
  await settle();

  assert.deepEqual(page.paths().filter((path) => path.includes("remove")), []);
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Remove Sam Support (sam@example.com) from Alpha Racing? This signs them out of the team immediately and revokes any pending invitations " +
      "they sent or received for this team. You can invite them again later."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Remove Sam Support", "Cancel"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-3", pass: teamPass });
  assert.equal(page.text("done"), "Sam Support was removed from Alpha Racing.");
});

test("a member with no address is named alone, put in as text", async () => {
  const page = await opened();
  const entry = page.found.get("members").children[1];

  removeOf(entry).fire("click");

  const [words, yes] = question(entry).children;
  assert.ok(words.textContent.startsWith("Remove " + markup + " from Alpha Racing? "));
  assert.equal(words.children.length, 0);
  assert.equal(yes.textContent, "Remove " + markup);
});


const roleMember = (membership, name, role, more = {}) => ({
  membership,
  name,
  role,
  scoped: false,
  address: name.toLowerCase().replace(/[^a-z]+/g, ".") + "@example.com",
  supportReason: null,
  endsAt: null,
  lastActive: null,
  lastRecovered: null,
  ...more,
});

const roleCrew = (role) => ({
  role,
  members: [
    roleMember("m-o", "Ada Owner", "owner"),
    roleMember("m-a", "Abe Admin", "admin"),
    roleMember("m-e", "Eve Engineer", "engineer", { scoped: true }),
    roleMember("m-d", markup, "driver", { address: "dan@example.com" }),
    roleMember("m-v", "Val Viewer", "viewer"),
    roleMember("m-s", "Sam Support", "viewer", { supportReason: "Looking into a report", endsAt: "2026-12-13T12:00:00+00:00" }),
    roleMember("m-g", "Gil Gone", "driver", { address: null }),
  ],
  invitations: [],
});

const openedAsRole = (role, answers = {}) =>
  opened({
    "/api/view/team": answer(200, roleCrew(role)),
    ...answers,
  });

const roleEntry = (page, name) =>
  page.found
    .get("members")
    .children.find((item) => [name, "Inferno Racing support: " + name + "."].includes(item.children[0].textContent));

const roleActionsOf = (entry) => entry.children.find((each) => each.className === "actions change-role");

const pressIn = async (part, text) => {
  const found = part.children.find((child) => child.tag === "button" && child.textContent === text);
  assert.ok(found, "no button " + text);
  found.fire("click");
  await settle();
};

test("the owner is offered a change of role on every member but the owner, a support membership and one whose account is gone; an admin on engineers, drivers and viewers alone", async () => {
  const offered = async (role) => {
    const page = await openedAsRole(role);
    return roleCrew(role)
      .members.filter((each) => roleActionsOf(roleEntry(page, each.name)) !== undefined)
      .map((each) => each.name);
  };

  assert.deepEqual(await offered("owner"), ["Abe Admin", "Eve Engineer", markup, "Val Viewer"]);
  assert.deepEqual(await offered("admin"), ["Eve Engineer", markup, "Val Viewer"]);
});

// The role picker a "Change role" press opens: its label, the select, and the buttons beside it.
const pickerOf = (actions) => {
  const label = actions.children.find((each) => each.tag === "label");
  assert.ok(label, "no role picker");
  return { label, select: label.children.find((each) => each.tag === "select") };
};

// Choose a role in the picker as a person does (the value, then change), without reviewing it.
const pickRole = (actions, role) => {
  const { select } = pickerOf(actions);
  select.value = role;
  select.fire("change");
};

const reviewRole = async (actions, role) => {
  pickRole(actions, role);
  await pressIn(actions, "Review change");
};

test("Change role opens one labelled picker of the other roles; choosing a role sends and asks nothing, and Review change asks in the entry, naming the person, the address and what will happen, until the second press", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members[3] = { ...after.members[3], role: "viewer" };
  const page = await openedAsRole("owner", {
    "/api/view/team": () => answer(200, reads++ < 2 ? roleCrew("owner") : after),
    "/api/members/role": answer(200, { changed: true }),
  });
  const entry = roleEntry(page, markup);
  const actions = roleActionsOf(entry);

  await pressIn(actions, "Change role");
  const { label, select } = pickerOf(actions);
  assert.equal(actions.children.filter((each) => each.textContent.startsWith("Make them")).length, 0);
  assert.equal(label.children[0], "New role for " + markup);
  assert.equal(label.children[1], select);
  assert.equal(focused, select);
  assert.deepEqual(
    select.children.map((each) => [each.value, each.textContent]),
    [["", "Choose a role"], ["admin", "an admin"], ["engineer", "an engineer"], ["viewer", "a viewer"]]
  );
  assert.equal(select.value, "");
  const review = actions.children.find((each) => each.textContent === "Review change");
  assert.equal(review.disabled, true);
  assert.deepEqual(
    actions.children.filter((each) => each.tag === "button").map((each) => [each.textContent, each.className]),
    [["Review change", ""], ["Cancel", "second"]]
  );

  pickRole(actions, "viewer");
  assert.equal(review.disabled, false);
  assert.equal(question(entry), undefined);
  assert.equal(select.value, "viewer");
  assert.equal(focused, select);
  assert.equal(page.paths().filter((path) => path === "/api/members/role" || path.startsWith("/api/sign-in")).length, 0);
  assert.equal(page.asked.length, 0);
  pickRole(actions, "");
  assert.equal(review.disabled, true);
  pickRole(actions, "viewer");

  await pressIn(actions, "Review change");
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Change " + markup + " (dan@example.com) from a driver to a viewer? " +
      "They will stay signed in. The new role applies to their next action."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Change role", "Cancel"]);
  assert.deepEqual(
    actions.children.map((each) => each.textContent),
    ["Change role"]
  );
  assert.equal(page.paths().filter((path) => path === "/api/members/role").length, 0);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/role", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-d", role: "viewer", pass: teamPass });
  assert.match(textOf(roleEntry(page, markup)), /, a viewer/);
  assert.equal(page.text("done"), markup + " is now a viewer.");
});

test("an admin who would make someone an admin is told first that they cannot take it back; Cancel offers Change role again and sends nothing", async () => {
  const page = await openedAsRole("admin");
  const entry = roleEntry(page, "Eve Engineer");
  const actions = roleActionsOf(entry);

  await pressIn(actions, "Change role");
  await reviewRole(actions, "admin");
  assert.match(question(entry).children[0].textContent, / Only the team owner can change an admin's role\.$/);

  await pressIn(actions, "Change role");
  await reviewRole(actions, "driver");
  assert.doesNotMatch(question(entry).children[0].textContent, /cannot take this back/);
  question(entry).children[2].fire("click");
  assert.equal(question(entry), undefined);
  await pressIn(actions, "Change role");
  pickRole(actions, "driver");
  await pressIn(actions, "Cancel");
  assert.deepEqual(
    actions.children.map((each) => each.textContent),
    ["Change role"]
  );
  assert.equal(focused, actions.children[0]);
  assert.equal(page.paths().filter((path) => path === "/api/members/role").length, 0);
});

for (const status of [400, 403]) {
  test(`a change of role refused with ${status} is told as every refused step is, with the way to sign in again`, async () => {
    const page = await openedAsRole("owner", { "/api/members/role": answer(status) });
    const entry = roleEntry(page, "Val Viewer");
    await pressIn(roleActionsOf(entry), "Change role");
    await reviewRole(roleActionsOf(entry), "driver");
    question(entry).children[1].fire("click");
    await settle();

    assert.equal(page.shown("team"), true);
    assert.equal(page.text("problem"), "We couldn't make that change. Check the latest team information and try again.");
    assert.equal(page.paths().at(-1), "/api/view/team");
  });
}

test("the question says what else a change takes away: the limit of a scoped member made an admin, and the invitations a lowered role could not have made", async () => {
  const page = await openedAsRole("owner");
  const asked = async (name, role) => {
    const entry = roleEntry(page, name);
    await pressIn(roleActionsOf(entry), "Change role");
    await reviewRole(roleActionsOf(entry), role);
    const words = question(entry).children[0].textContent;
    const applies = "The new role applies to their next action.";
    return words.slice(words.indexOf(applies) + applies.length);
  };
  const unscoped = " Their access restrictions will be removed and they will be able to see all team data.";

  assert.equal(await asked("Eve Engineer", "admin"), unscoped);
  assert.equal(await asked("Eve Engineer", "driver"), " Any pending invitations they sent will be revoked because drivers can't invite anyone.");
  assert.equal(
    await asked("Abe Admin", "engineer"),
    " Any pending invitations they sent to be an admin or an engineer will be revoked because engineers can invite only drivers and viewers."
  );
  assert.equal(await asked("Abe Admin", "viewer"), " Any pending invitations they sent will be revoked because viewers can't invite anyone.");
  assert.equal(await asked(markup, "admin"), "");
  assert.equal(await asked(markup, "viewer"), "");
  assert.equal(await asked("Val Viewer", "engineer"), "");
});


// A node of the tree under `root` that `holds`, depth first; undefined where none does.
const reviewButton = (entry) => question(entry).children.find((each) => each.tag === "button");

const findIn = (root, holds) => {
  if (typeof root !== "object") {
    return undefined;
  }
  if (holds(root)) {
    return root;
  }
  for (const child of root.children) {
    const found = findIn(child, holds);
    if (found !== undefined) {
      return found;
    }
  }
  return undefined;
};

const byId = (page, id) => findIn(page.found.get("invite-entry"), (each) => each.id === id);

const people = [
  { person: "p-f", name: "Fay Former" },
  { person: "p-x", name: markup },
];

const openedToInvite = (role, answers = {}) =>
  openedAsRole(role, {
    "/api/view/team": answer(200, role === "engineer" ? { role, invitations: [] } : { ...roleCrew(role), people }),
    ...answers,
  });

const inviteGoOn = async (page, { address = "", role = null, person = null, name = "", scoped = false, consent = false }) => {
  const entry = page.found.get("invite-entry");
  if (findIn(entry, (each) => each.id === "invite-address") === undefined) {
    await pressIn(entry.children[0], "Invite someone");
  }
  byId(page, "invite-address").value = address;
  if (role !== null) {
    byId(page, "invite-role").value = role;
  }
  if (person !== null) {
    byId(page, "invite-person").value = person;
    byId(page, "invite-person").fire("change");
  }
  byId(page, "invite-name").value = name;
  byId(page, "invite-scoped").checked = scoped;
  byId(page, "invite-consent").checked = consent;
  await pressIn(entry.children[1], "Continue");
  return entry;
};

test("the invite block is offered as each role invites: the roles it may give, and to an owner or an admin the team's people too; a driver or a viewer is offered none", async () => {
  const offered = async (role) => {
    const page = await openedToInvite(role);
    if (!page.shown("invite-part")) {
      return null;
    }
    const entry = page.found.get("invite-entry");
    assert.deepEqual(entry.children.map((each) => [each.className, textOf(each)]), [["actions", "Invite someone"]]);
    await pressIn(entry.children[0], "Invite someone");
    assert.equal(focused, byId(page, "invite-address"));
    const person = byId(page, "invite-person");
    return {
      roles: byId(page, "invite-role").children.map((each) => [each.value, each.textContent]),
      role: byId(page, "invite-role").value,
      people: person === undefined ? null : person.children.map((each) => [each.value, each.textContent]),
    };
  };
  const all = [["admin", "an admin"], ["engineer", "an engineer"], ["driver", "a driver"], ["viewer", "a viewer"]];
  const theirs = [["", "Someone new"], ["p-f", "Fay Former"], ["p-x", markup]];

  assert.deepEqual(await offered("owner"), { roles: all, role: "driver", people: theirs });
  assert.deepEqual(await offered("admin"), { roles: all, role: "driver", people: theirs });
  assert.deepEqual(await offered("engineer"), { roles: all.slice(2), role: "driver", people: null });
  const page = await openedAsRole("driver");
  assert.equal(page.shown("invite-part"), false);
});

test("returning to an authorized Team preserves a draft and losing access removes it", async () => {
  let status = 200;
  const page = await openedToInvite("owner", {
    "/api/view/team": () => status === 200 ? answer(200, roleCrew("owner")) : answer(status),
  });
  const entry = page.found.get("invite-entry");
  await pressIn(entry.children[0], "Invite someone");
  byId(page, "invite-address").value = "alex@example.com";

  page.resume();
  await settle();
  assert.equal(byId(page, "invite-address").value, "alex@example.com");
  assert.equal(page.shown("team"), true);

  status = 403;
  page.resume();
  await settle();
  assert.equal(page.shown("team"), false);
  assert.equal(page.shown("no-team"), true);
  assert.equal(page.asked.length, 0);
});

test("returning to Team after a role change shows the authorized view without a passkey", async () => {
  let state = roleCrew("owner");
  const page = await opened({ "/api/view/team": () => answer(200, state) });
  assert.equal(page.shown("members-part"), true);

  state = own;
  page.resume();
  await settle();
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("members-part"), false);
  assert.equal(page.shown("audit-part"), false);
  assert.equal(page.asked.length, 0);
});

test("a role change during the passkey prompt invalidates the open confirmation", async () => {
  let state = roleCrew("owner");
  let complete;
  const page = load({
    answers: { "/api/view/team": () => answer(200, state) },
    get: () => new Promise((resolve) => { complete = resolve; }),
  });
  await settle();
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Transfer ownership");
  reviewButton(entry).fire("click");

  state = own;
  page.resume();
  await settle();
  complete(credential);
  await settle();

  assert.equal(page.text("role"), "an engineer");
  assert.ok(!page.paths().includes("/api/sign-in/finish"));
  assert.ok(!page.paths().includes("/api/members/hand-over"));
});

test("a late write response leaves the current role's confirmation alone", async () => {
  let state = roleCrew("owner");
  let complete;
  const page = await opened({
    "/api/view/team": () => answer(200, state),
    "/api/members/hand-over": new Promise((resolve) => { complete = resolve; }),
  });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Transfer ownership");
  reviewButton(entry).fire("click");
  await settle();
  assert.equal(page.paths().at(-1), "/api/members/hand-over");

  state = own;
  page.resume();
  await settle();
  const invitation = await inviteGoOn(page, { address: "dee@example.com", role: "driver", name: "Dee New" });
  assert.equal(reviewButton(invitation).disabled, false);
  const sent = page.paths();
  complete(answer(400));
  await settle();

  assert.deepEqual(page.paths(), sent);
  assert.equal(page.text("role"), "an engineer");
  assert.equal(reviewButton(invitation).disabled, false);
  assert.equal(page.shown("problem"), false);
});

test("Team does not replace a previously displayed team when the browser resumes", async () => {
  let response = whole;
  const page = await opened({ "/api/view/team": () => answer(200, response) });

  response = { ...whole, team: { id: bravo, name: "Bravo Racing", role: "owner" } };
  page.resume();
  await settle();
  assert.equal(page.shown("team"), false);
  assert.deepEqual(page.replaced, ["https://staging.inferno.racing"]);
});

test("invitation review replaces the form and Edit restores the draft unchanged", async () => {
  const page = await openedToInvite("owner");
  const entry = await inviteGoOn(page, { address: "dee@example.com", role: "driver", name: "Dee New" });
  const [fields, controls, review] = entry.children;

  assert.ok(fields.hidden && controls.hidden);
  assert.deepEqual(review.children.map((each) => each.tag), ["p", "button", "button"]);
  assert.equal(review.children[2].textContent, "Edit");
  review.children[2].fire("click");
  assert.equal(question(entry), undefined);
  assert.ok(!fields.hidden && !controls.hidden);
  assert.equal(byId(page, "invite-address").value, "dee@example.com");
  assert.equal(byId(page, "invite-role").value, "driver");
  assert.equal(byId(page, "invite-name").value, "Dee New");
  assert.equal(page.asked.length, 0);
});

test("invitation review confirms the person, team and role before passkey verification and sending", async () => {
  let sent = false;
  const before = { ...roleCrew("owner"), people };
  const pending = { ...whole.invitations[0], invitation: "i-3", address: "dee@example.com", role: "driver" };
  const page = await openedToInvite("owner", {
    "/api/view/team": () => answer(200, sent ? { ...before, invitations: [...before.invitations, pending] } : before),
    "/api/members/invite": () => {
      sent = true;
      return answer(200, { invited: true });
    },
  });
  const status = page.found.get("invitation-status");
  assert.match(read("team.html"), /<p id="invitation-status" class="visually-hidden" role="status"><\/p>/);
  assert.equal(status.hidden, false);
  assert.equal(status.textContent, "");

  const entry = await inviteGoOn(page, { address: " dee@example.com ", role: "driver", name: markup });

  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Invite " + markup + " (dee@example.com) to Alpha Racing as a driver? They'll receive a one-time link by email that expires in 7 days."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Send invitation", "Edit"]);
  assert.equal(focused, no);
  assert.equal(page.paths().includes("/api/members/invite"), false);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/invite", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { address: "dee@example.com", role: "driver", person: null, name: markup, scoped: false, guardianConsent: false, pass: teamPass });
  assert.equal(page.shown("done"), false);
  assert.equal(status.hidden, false);
  assert.equal(status.textContent, "Invitation sent to dee@example.com.");
  assert.match(page.text("invitations"), /dee@example\.com/);
  assert.deepEqual(page.found.get("invite-entry").children.map((each) => textOf(each)), ["Invite someone"]);
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  assert.equal(page.shown("done"), false);
  assert.equal(status.textContent, "");
});

test("one of the team's people picked hides the name, and is sent by id with no name; Cancel in the form puts the button back and sends nothing", async () => {
  const page = await openedToInvite("admin", { "/api/members/invite": answer(200, { invited: true }) });

  const entry = await inviteGoOn(page, { address: "fay@example.com", role: "viewer", person: "p-f", name: "typed then hidden" });
  assert.equal(findIn(entry, (each) => each.tag === "label" && each.children.includes(byId(page, "invite-name"))).hidden, true);
  assert.match(question(entry).children[0].textContent, /^Invite Fay Former \(fay@example.com\) to Alpha Racing as a viewer\? /);
  reviewButton(entry).fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "fay@example.com", role: "viewer", person: "p-f", name: null, scoped: false, guardianConsent: false, pass: teamPass });

  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  await pressIn(page.found.get("invite-entry").children[1], "Cancel");
  assert.deepEqual(page.found.get("invite-entry").children.map((each) => textOf(each)), ["Invite someone"]);
  assert.equal(page.paths().filter((path) => path === "/api/members/invite").length, 1);
});

test("the two marks: scoped, offered for every role but an admin's, and a guardian's consent; each ticked is named in the question and sent", async () => {
  const page = await openedToInvite("owner", { "/api/members/invite": answer(200, { invited: true }) });
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  const label = (id) => findIn(page.found.get("invite-entry"), (each) => each.tag === "label" && each.children.includes(byId(page, id)));
  assert.deepEqual(
    ["invite-scoped", "invite-consent"].map((id) => [byId(page, id).type, label(id).className, textOf(label(id)), label(id).hidden]),
    [
      ["checkbox", "check", " Limit access (the member cannot view team data while this is enabled)", false],
      ["checkbox", "check", " A parent or guardian has agreed that this person can join before age 16", false],
    ]
  );
  const role = byId(page, "invite-role");
  role.value = "admin";
  role.fire("change");
  assert.deepEqual([label("invite-scoped").hidden, label("invite-consent").hidden], [true, false]);
  role.value = "viewer";
  role.fire("change");
  assert.equal(label("invite-scoped").hidden, false);

  const entry = await inviteGoOn(page, { address: "kit@example.com", role: "driver", name: "Kit Junior", scoped: true, consent: true });
  assert.equal(
    question(entry).children[0].textContent,
    "Invite Kit Junior (kit@example.com) to Alpha Racing as a driver? They'll receive a one-time link by email that expires in 7 days. " +
      "Their access will be limited. They won't be able to view team data. " +
      "You are confirming that they are under 16 and have a parent or guardian's consent."
  );
  reviewButton(entry).fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "kit@example.com", role: "driver", person: null, name: "Kit Junior", scoped: true, guardianConsent: true, pass: teamPass });
});

test("a scoped engineer's every invitation is scoped: the mark is ticked and fixed, with why, and sent so; an engineer who is not is offered it as anyone", async () => {
  const opened = (scoped) =>
    openedAsRole("engineer", {
      "/api/view/team": answer(200, { role: "engineer", scoped, invitations: [] }),
      "/api/members/invite": answer(200, { invited: true }),
    });
  const page = await opened(true);
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  const box = byId(page, "invite-scoped");
  const why = findIn(page.found.get("invite-entry"), (each) => each.className === "why");
  assert.deepEqual([box.checked, box.disabled, why?.textContent], [true, true, "Your access is limited, so everyone you invite will also have limited access."]);
  const entry = await inviteGoOn(page, { address: "kit@example.com", role: "driver", name: "Kit Junior" });
  assert.match(question(entry).children[0].textContent, / Their access will be limited\. /);
  reviewButton(entry).fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "kit@example.com", role: "driver", person: null, name: "Kit Junior", scoped: true, guardianConsent: false, pass: teamPass });

  const free = await opened(false);
  await pressIn(free.found.get("invite-entry").children[0], "Invite someone");
  assert.deepEqual([byId(free, "invite-scoped").checked, byId(free, "invite-scoped").disabled], [undefined, false]);
  assert.equal(findIn(free.found.get("invite-entry"), (each) => each.className === "why"), undefined);
});

test("an admin is never sent scoped, though the mark was ticked before the role was changed", async () => {
  const page = await openedToInvite("owner", { "/api/members/invite": answer(200, { invited: true }) });
  const entry = await inviteGoOn(page, { address: "abe@example.com", role: "admin", name: "Abe", scoped: true });
  assert.doesNotMatch(question(entry).children[0].textContent, /limited access/);
  reviewButton(entry).fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "abe@example.com", role: "admin", person: null, name: "Abe", scoped: false, guardianConsent: false, pass: teamPass });
});

test("Continue with no address or no name asks for them and sends nothing", async () => {
  const page = await openedToInvite("owner");

  const entry = await inviteGoOn(page, { address: "dee@example.com", name: "  " });
  const missing = findIn(entry, (each) => each.className === "problem");
  assert.deepEqual([missing.hidden, missing.textContent], [false, "Enter their email address and name."]);
  assert.equal(question(entry), undefined);

  await inviteGoOn(page, { address: "", name: "Dee" });
  assert.equal(question(entry), undefined);
  await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
  assert.equal(missing.hidden, true);
  assert.notEqual(question(entry), undefined);
  assert.equal(page.paths().includes("/api/members/invite"), false);
});

test("an admin who would invite an admin is told first that they cannot take it back; the owner is not", async () => {
  const told = async (reader, role) => {
    const page = await openedToInvite(reader);
    const entry = await inviteGoOn(page, { address: "abe@example.com", role, name: "Abe" });
    return / Once they join, only the team owner can change their role\.$/.test(question(entry).children[0].textContent);
  };

  assert.equal(await told("admin", "admin"), true);
  assert.equal(await told("admin", "engineer"), false);
  assert.equal(await told("owner", "admin"), false);
});

test("an invitation that cannot be sent now is said so, and the team read again; one refused is told as every refused step is; one the service failed, as unavailable", async () => {
  const sent = async (status) => {
    const page = await openedToInvite("engineer", { "/api/members/invite": answer(status, { error: "x" }) });
    const entry = await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
    reviewButton(entry).fire("click");
    await settle();
    return [page.shown("team"), page.text("problem"), page.paths().at(-1)];
  };

  assert.deepEqual(await sent(429), [true, "We couldn't send the invitation. Check the team's pending invitations and try again later.", "/api/view/team"]);

  const page = await openedToInvite("owner", { "/api/members/invite": answer(429, { error: "not-now" }) });
  const entry = await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
  reviewButton(entry).fire("click");
  await settle();
  assert.equal(page.shown("problem"), true);
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  assert.equal(page.shown("problem"), false);
  assert.deepEqual(await sent(503), [true, "The service is temporarily unavailable. Try again in a minute.", "/api/view/team"]);
  assert.deepEqual(await sent(400), [true, "We couldn't make that change. Check the latest team information and try again.", "/api/view/team"]);
});

test("the page says first what it holds of the address: to an owner or an admin, that it is a member's, and nothing is sent; to every reader, that a pending invitation they may not revoke keeps another from being sent, or that those they may are replaced", async () => {
  const pendingTo = (invitation, address, role, mayRevoke) => ({
    invitation,
    address,
    role,
    scoped: false,
    person: null,
    invitedBy: "Ada Owner",
    expiresAt: "2026-12-19T12:00:00+00:00",
    mayRevoke,
  });
  const pending = [
    pendingTo("i-p", "pat@example.com", "engineer", true),
    pendingTo("i-k", "kim@example.com", "viewer", false),
    pendingTo("i-q", "quinn@example.com", "driver", true),
    pendingTo("i-r", "quinn@example.com", "viewer", true),
  ];
  const told = async (reader, address) => {
    const read = reader === "engineer" ? { role: reader, invitations: pending } : { ...roleCrew(reader), invitations: pending, people };
    const page = await openedToInvite(reader, { "/api/view/team": answer(200, read) });
    const entry = await inviteGoOn(page, { address, name: "Dee" });
    const missing = findIn(entry, (each) => each.className === "problem");
    assert.equal(page.paths().includes("/api/members/invite"), false);
    if (!missing.hidden) {
      assert.equal(question(entry), undefined);
      return "stopped: " + missing.textContent;
    }
    return question(entry).children[0].textContent.replace(/^.* that expires in 7 days\./, "");
  };

  for (const reader of ["owner", "admin"]) {
    assert.equal(await told(reader, "DAN@Example.com"), "stopped: " + markup + " is already on this team with that email address.");
    assert.equal(await told(reader, "Kim@example.com"), "stopped: This address already has a pending invitation that you don't have permission to replace.");
    assert.equal(await told(reader, "pat@example.com"), " This replaces the pending invitation for an engineer.");
    assert.equal(await told(reader, "quinn@example.com"), " This replaces the 2 pending invitations for this address.");
    assert.equal(await told(reader, "dee@example.com"), "");
  }
  assert.equal(await told("engineer", "dan@example.com"), "");
  assert.equal(await told("engineer", "kim@example.com"), "stopped: This address already has a pending invitation that you don't have permission to replace.");
  assert.equal(await told("engineer", "pat@example.com"), " This replaces the pending invitation for an engineer.");

  // Stopped, another address goes on to the question.
  const page = await openedToInvite("owner", { "/api/view/team": answer(200, { ...roleCrew("owner"), invitations: pending, people }) });
  const entry = await inviteGoOn(page, { address: "dan@example.com", name: "Dee" });
  assert.equal(question(entry), undefined);
  await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
  assert.equal(findIn(entry, (each) => each.className === "problem").hidden, true);
  assert.notEqual(question(entry), undefined);
});

test("a name typed for someone new is held to the service's rules before anything is sent, and the page says in plain words what is wrong; J.R., Team 2.0 and Japanese names pass", async () => {
  const told = async (name) => {
    const page = await openedToInvite("owner");
    const entry = await inviteGoOn(page, { address: "dee@example.com", name });
    assert.equal(byId(page, "invite-name").maxLength, 80);
    assert.equal(page.paths().includes("/api/members/invite"), false);
    const missing = findIn(entry, (each) => each.className === "problem");
    return missing.hidden ? null : missing.textContent;
  };
  const link = "Avoid periods followed by two letters, such as in example.com, because email apps turn them into links. Initials like J.R. or J. R. are fine.";
  const at = "Remove @ or :// from the name so email apps don't turn it into a link.";
  const shown = "Remove any unsupported characters from the name.";

  for (const name of ["J.R. Smith", "J. R. Smith", "J.R.", "Team 2.0", "Racing: Blue", "Team A/B", "山田 太郎", "やまだ・たろう", "Inferno レーシング", "10.0.0.1", "Ana\u{200C}Lee", "क्\u{200D}ष", "a".repeat(80)]) {
    assert.equal(await told(name), null, name);
  }
  for (const name of ["see www.example.com/x", "example.com", "Dee example.co", "2.uk", "例え。テスト", "ｗｗｗ．ｅｘａｍｐｌｅ", "a｡bc", "example.\u{200B}com", "example.\u{AD}com", "example\u{2060}.com", "example.\u{1D41C}\u{1D428}\u{1D426}"]) {
    assert.equal(await told(name), link, name);
  }
  for (const name of ["dee@example", "https://x", "x://y"]) {
    assert.equal(await told(name), at, name);
  }
  for (const name of ["Dee" + String.fromCharCode(9) + "Driver", "Dee" + String.fromCharCode(0x2028) + "Driver", "Dee" + String.fromCharCode(0x202e) + "Driver", "Dee" + String.fromCharCode(0xd800)]) {
    assert.equal(await told(name), shown, JSON.stringify(name));
  }
  assert.equal(await told("a".repeat(81)), "Enter a name with up to 80 characters.");
});


const newTeamPass = "N".repeat(42) + "w";

// An ownership transfer uses the fresh team pass returned after confirmation.
async function handOverPage(role, answers = {}, { get, nativeGet, now } = {}) {
  const page = load({
    answers: {
      "/api/sign-in/team": answer(200, { pass: newTeamPass }),
      "/api/view/team": answer(200, roleCrew(role)),
      ...answers,
    },
    get,
    nativeGet,
    now,
  });
  await settle();
  return page;
}

const handOverOf = (entry) => entry.children.find((each) => each.className === "actions hand-over");

test("the owner alone is offered a hand-over, on every member but the owner, a support membership and one whose account is gone", async () => {
  const offered = async (role) => {
    const page = await handOverPage(role);
    return roleCrew(role)
      .members.filter((each) => handOverOf(roleEntry(page, each.name)) !== undefined)
      .map((each) => each.name);
  };

  assert.deepEqual(await offered("owner"), ["Abe Admin", "Eve Engineer", markup, "Val Viewer"]);
  assert.deepEqual(await offered("admin"), []);
});

test("Transfer ownership asks in the entry, naming the person and the address and what will happen; the second press asks for the passkey again, makes the team's pass afresh, hands the team over with it and shows the team as an admin", async () => {
  let reads = 0;
  const after = roleCrew("admin");
  after.members[0] = { ...after.members[0], role: "admin" };
  after.members[3] = { ...after.members[3], role: "owner" };
  const page = await handOverPage("owner", {
    "/api/view/team": () => answer(200, reads++ < 2 ? roleCrew("owner") : after),
    "/api/members/hand-over": answer(200, { handedOver: true, cannotOwnYet: false }),
  });
  const entry = roleEntry(page, markup);
  const begins = page.paths().filter((path) => path === "/api/sign-in/begin").length;

  await pressIn(handOverOf(entry), "Transfer ownership");
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/begin").length, begins + 1);
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    markup + " (dan@example.com) will become the team owner immediately. You will become an admin. " +
      "Only the new owner can transfer ownership back to you."
  );
  assert.deepEqual([yes.textContent, yes.className, no.textContent, no.className], ["Transfer ownership", "", "Cancel", "second"]);
  assert.equal(page.asked.length, 0);
  assert.equal(page.paths().includes("/api/members/hand-over"), false);

  yes.fire("click");
  assert.equal(page.asked.length, 1);
  await settle();

  assert.deepEqual(page.paths().slice(-5), ["/api/sign-in/finish", "/api/view/team", "/api/sign-in/team", "/api/members/hand-over", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-3).body, { pass, team: alpha });
  assert.deepEqual(page.sent.at(-2).body, { pass: newTeamPass, membership: "m-d" });
  assert.deepEqual(page.sent.at(-1).body, view);
  assert.equal(page.text("role"), "an admin");
  assert.equal(page.text("done"), markup + " is now the team owner. You are an admin.");
  assert.equal(handOverOf(roleEntry(page, "Ada Owner")), undefined);
});

test("after a hand-over the team is read as an admin's, and the invite block offers what an admin invites, telling them an admin they invite cannot be taken back", async () => {
  let reads = 0;
  const after = roleCrew("admin");
  after.members[0] = { ...after.members[0], role: "admin" };
  after.members[3] = { ...after.members[3], role: "owner" };
  const page = await handOverPage("owner", {
    "/api/view/team": () => answer(200, reads++ < 2 ? { ...roleCrew("owner"), people } : { ...after, people }),
    "/api/members/hand-over": answer(200, { handedOver: true, cannotOwnYet: false }),
  });
  const asOwner = await inviteGoOn(page, { address: "dee@example.com", role: "admin", name: "Dee New" });
  assert.equal(question(asOwner).children[0].textContent.includes("Once they join, only the team owner can change their role."), false);
  question(asOwner).children[2].fire("click");
  await settle();

  await pressIn(handOverOf(roleEntry(page, markup)), "Transfer ownership");
  question(roleEntry(page, markup)).children[1].fire("click");
  await settle();

  assert.equal(page.text("role"), "an admin");
  assert.equal(page.shown("invite-part"), true);
  const entry = page.found.get("invite-entry");
  assert.deepEqual(entry.children.map((each) => textOf(each)), ["Invite someone"]);
  await pressIn(entry.children[0], "Invite someone");
  assert.deepEqual(
    byId(page, "invite-role").children.map((each) => each.value),
    ["admin", "engineer", "driver", "viewer"]
  );
  assert.deepEqual(
    byId(page, "invite-person").children.map((each) => each.textContent),
    ["Someone new", "Fay Former", markup]
  );
  const asked = await inviteGoOn(page, { address: "dee@example.com", role: "admin", name: "Dee New" });
  assert.equal(
    question(asked).children[0].textContent,
    "Invite Dee New (dee@example.com) to Alpha Racing as an admin? They'll receive a one-time link by email that expires in 7 days. " +
      "Once they join, only the team owner can change their role."
  );
});

test("the question says a scoped member loses the limit on what they see", async () => {
  const page = await handOverPage("owner");
  const entry = roleEntry(page, "Eve Engineer");
  await pressIn(handOverOf(entry), "Transfer ownership");
  assert.equal(
    question(entry).children[0].textContent,
    "Eve Engineer (eve.engineer@example.com) will become the team owner immediately. You will become an admin. " +
      "Only the new owner can transfer ownership back to you. Their access restrictions will be removed and they will be able to see all team data."
  );
});

test("a member who cannot own a team yet is said so, and not why; the reader is still the owner", async () => {
  const page = await handOverPage("owner", { "/api/members/hand-over": answer(200, { handedOver: false, cannotOwnYet: true }) });
  const entry = roleEntry(page, "Val Viewer");
  await pressIn(handOverOf(entry), "Transfer ownership");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.text("problem"), "Val Viewer isn't eligible to own a team yet. You are still the owner.");
  assert.equal(page.shown("problem"), true);
  assert.equal(page.shown("done"), false);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("role"), "the owner");
});

test("a refused ownership transfer refreshes the signed-in team", async () => {
  const page = await handOverPage("owner", { "/api/members/hand-over": answer(400) });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Transfer ownership");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), true);
  assert.equal(page.text("problem"), "We couldn't make that change. Check the latest team information and try again.");
  assert.equal(page.paths().at(-1), "/api/view/team");
});

test("a canceled passkey offers another device for the same confirmed change", async () => {
  const page = await handOverPage("owner", { "/api/members/hand-over": answer(200, { handedOver: true }) }, {
    get: async () => {
      throw Object.assign(new Error("no"), { name: "NotAllowedError" });
    },
    nativeGet: async () => credential,
  });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Transfer ownership");
  const yes = reviewButton(entry);
  const before = page.paths();
  yes.fire("click");
  assert.equal(page.asked.length, 1);
  await settle();

  assert.deepEqual(page.paths(), before);
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.check.state, "failed");
  assert.equal(yes.textContent, "Transfer ownership");
  page.check.press("Use another device");
  assert.equal(page.asked.length, 2);
  assert.deepEqual(Array.from(page.asked[1].publicKey.hints), ["security-key", "hybrid"]);
  await settle();

  assert.equal(page.sent.find(({ path }) => path === "/api/sign-in/finish").body.ceremony, "c-1");
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/begin").length, 1);
  assert.deepEqual(page.sent.find(({ path }) => path === "/api/members/hand-over").body, { membership: "m-a", pass: newTeamPass });
});

test("canceling the check while the passkey is being verified sends no change, and the button works again", async () => {
  const waiting = [];
  const page = await opened({
    "/api/sign-in/team": () => new Promise((resolve) => waiting.push(() => resolve(answer(200, { pass: teamPass })))),
    "/api/members/step": answer(200, { done: true }),
  });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", saying, (fresh) => page.context.change(fresh, "/api/members/step", {}, "Removed."));
  await settle();
  const [, yes, no] = question(entry).children;
  yes.fire("click");
  await settle();
  assert.equal(page.check.state, "waiting");
  assert.equal(no.disabled, true);
  page.check.press("Cancel");
  assert.equal(no.disabled, false);
  assert.equal(page.check.open, false);
  await settle();
  assert.equal(focused, yes);

  waiting[0]();
  await settle();
  assert.equal(page.paths().includes("/api/members/step"), false);
  assert.equal(page.shown("problem"), false);

  yes.fire("click");
  await settle();
  waiting[1]();
  await settle();
  assert.equal(page.paths().filter((path) => path === "/api/members/step").length, 1);
  assert.equal(page.check.open, false);
  assert.equal(page.text("done"), "Removed.");
});

test("a ceremony four minutes old is not used: the dialog is not opened and the person presses again", async () => {
  let clock = 0;
  const page = await handOverPage("owner", {}, { now: () => clock });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Transfer ownership");
  clock = 4 * 60 * 1000;
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.asked.length, 0);
  assert.equal(page.paths().includes("/api/members/hand-over"), false);
  assert.equal(page.text("problem"), "Verification expired. Try again when the button is ready.");
});


const supportPeople = [
  { id: "s-1", name: "Sam" },
  { id: "s-2", name: markup },
];

const bySupportId = (page, id) => findIn(page.found.get("support-entry"), (each) => each.id === id);

const openedForSupport = (role, answers = {}, listed = supportPeople) =>
  openedAsRole(role, {
    "/api/view/team": answer(200, role === "engineer" ? { role, invitations: [] } : { ...roleCrew(role), supportPeople: listed }),
    ...answers,
  });

const supportGoOn = async (page, { who = "s-1", reason = "", hours = "24" }) => {
  const entry = page.found.get("support-entry");
  if (bySupportId(page, "support-who") === undefined) {
    await pressIn(entry.children[0], "Grant support access");
  }
  bySupportId(page, "support-who").value = who;
  bySupportId(page, "support-reason").value = reason;
  bySupportId(page, "support-hours").value = hours;
  await pressIn(entry.children[1], "Continue");
  return entry;
};

test("the support block is offered to an owner and an admin, whose page has the support list, and to nobody else", async () => {
  for (const role of ["owner", "admin"]) {
    const page = await openedForSupport(role);
    assert.equal(page.shown("support-part"), true, role);
    const entry = page.found.get("support-entry");
    assert.deepEqual(entry.children.map((each) => [each.className, textOf(each)]), [["actions", "Grant support access"]]);
    await pressIn(entry.children[0], "Grant support access");
    assert.equal(focused, bySupportId(page, "support-who"));
    assert.deepEqual(
      bySupportId(page, "support-who").children.map((each) => [each.value, each.textContent]),
      [["s-1", "Sam"], ["s-2", markup]]
    );
    assert.equal(bySupportId(page, "support-hours").value, "24");
    assert.equal(bySupportId(page, "support-hours").max, "72");
    assert.equal(bySupportId(page, "support-reason").maxLength, undefined);
  }

  const engineer = await openedForSupport("engineer");
  assert.equal(engineer.shown("support-part"), false);
  const empty = await openedForSupport("owner", {}, []);
  assert.equal(empty.shown("support-part"), true);
  assert.equal(textOf(empty.found.get("support-entry")), "No support staff can be granted access right now.");
});

test("the support form refuses a reason of fewer than 10 or more than 500 characters, and hours that are not 1 to 72, sending nothing", async () => {
  const page = await openedForSupport("owner");
  const said = (entry) => findIn(entry, (each) => each.className === "problem" && !each.hidden)?.textContent ?? null;

  let entry = await supportGoOn(page, { reason: " too short " });
  assert.equal(said(entry), "Describe what support should review in 10 to 500 characters.");
  entry = await supportGoOn(page, { reason: "x".repeat(501) });
  assert.equal(said(entry), "Describe what support should review in 10 to 500 characters.");
  // Characters, not UTF-16 units: five race cars are ten units and five characters.
  const car = String.fromCodePoint(0x1f3ce);
  entry = await supportGoOn(page, { reason: car.repeat(5) });
  assert.equal(said(entry), "Describe what support should review in 10 to 500 characters.");
  for (const unseen of [0x200b, 0x202e, 0x7]) {
    entry = await supportGoOn(page, { reason: "The lap times" + String.fromCodePoint(unseen) + " of Sunday" });
    assert.equal(said(entry), "Remove any hidden characters from the reason.", unseen.toString(16));
  }
  for (const hours of ["0", "73", "2.5", ""]) {
    entry = await supportGoOn(page, { reason: "The lap times of Sunday", hours });
    assert.equal(said(entry), "Enter a whole number of hours from 1 to 72.", hours);
  }
  assert.equal(question(entry), undefined);
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
  entry = await supportGoOn(page, { reason: car.repeat(10) });
  assert.equal(said(entry), null);
  assert.notEqual(question(entry), undefined);
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
});

test("Continue asks who, which team and until when; the second press lets them in with the list's id, the reason and the hours, and the team is read again", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members.push(
    roleMember("m-n", "Inferno Racing support (Sam)", "viewer", {
      supportReason: "The lap times of Sunday.",
      endsAt: "2026-12-14T12:00:00+00:00",
      supportName: "Sam",
      byOperator: false,
    })
  );
  const page = await openedForSupport("owner", {
    "/api/view/team": () => answer(200, { ...(reads++ < 2 ? roleCrew("owner") : after), supportPeople }),
    "/api/members/support/grant": answer(200, { granted: true }),
  });

  const entry = await supportGoOn(page, { who: "s-1", reason: "  The lap times of Sunday  ", hours: "36" });
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
  const [words, yes, no] = question(entry).children;
  assert.equal(words.textContent, "Give Sam read-only access to Alpha Racing until " + new Date(36 * 60 * 60 * 1000).toLocaleString() + "?");
  assert.deepEqual([yes.textContent, no.textContent], ["Grant access", "Cancel"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/support/grant", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { supportPerson: "s-1", reason: "The lap times of Sunday", hours: 36, pass: teamPass });
  assert.equal(page.text("done"), "Sam has access to Alpha Racing until the time shown below. Contact them where you requested support.");
  const line = roleEntry(page, "Sam");
  assert.match(textOf(line), /^Inferno Racing support: Sam\. Reason: The lap times of Sunday\. Ends /);
  assert.deepEqual(actionsOf(line).children.map((each) => each.textContent), ["End access"]);
});

test("a refused support grant leaves the signed-in team open", async () => {
  const page = await openedForSupport("owner", { "/api/members/support/grant": answer(400, { error: "refused" }) });
  const entry = await supportGoOn(page, { reason: "The lap times of Sunday" });
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), true);
  assert.equal(page.text("problem"), "We couldn't make that change. Check the latest team information and try again.");
});

for (const role of ["owner", "admin"]) {
  test(`a break-glass says the operator let support in without the team's consent, and offers the ${role} no End access`, async () => {
    const crew = roleCrew(role);
    crew.members.push(roleMember("m-b", "Inferno Racing support (Bo)", "viewer", { supportReason: "An outage", endsAt: "2026-12-14T12:00:00+00:00", supportName: "Bo", byOperator: true }));
    const page = await openedAsRole(role, { "/api/view/team": answer(200, crew) });
    const entry = page.found.get("members").children.at(-1);

    assert.equal(entry.children[0].textContent, "Inferno Racing support: Bo, granted emergency access without your team's consent.");
    assert.ok(textOf(entry).includes("Only Inferno Racing can end emergency access."));
    assert.ok(!textOf(entry).includes("End access"));
    assert.equal(entry.children.filter((each) => each.className === "actions").length, 0);
    const team = page.found.get("members").children.find((each) => each.children[0].textContent === "Inferno Racing support: Sam Support.");
    assert.ok(team);
    assert.ok(textOf(team).includes("End access"));
  });
}

test("End access asks in the entry and ends support with the removal; a refusal (it had ended, or someone ended it) reads the team again and says nothing done", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members = after.members.filter((each) => each.membership !== "m-s");
  const page = await openedAsRole("owner", {
    "/api/view/team": () => answer(200, reads++ < 2 ? roleCrew("owner") : after),
    "/api/members/remove": answer(400, { error: "refused" }),
  });
  const entry = roleEntry(page, "Sam Support");

  await pressIn(actionsOf(entry), "End access");
  const [words, yes, no] = question(entry).children;
  assert.equal(words.textContent, "End Sam Support's access to Alpha Racing now? This signs them out of the team immediately.");
  assert.deepEqual([yes.textContent, no.textContent], ["End access", "Cancel"]);
  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/view/team"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-s", pass: teamPass });
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("done"), false);
  assert.equal(page.shown("problem"), false);
  assert.equal(roleEntry(page, "Sam Support"), undefined);
});

test("End access that is refused, where the team cannot be read again either, takes the team off the page", async () => {
  let reads = 0;
  const page = await openedAsRole("owner", {
    "/api/view/team": () => (reads++ < 2 ? answer(200, roleCrew("owner")) : answer(400, { error: "refused" })),
    "/api/members/remove": answer(400, { error: "refused" }),
  });
  const entry = roleEntry(page, "Sam Support");
  await pressIn(actionsOf(entry), "End access");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.shown("session-expired"), true);
});

test("End access that is done says the support person can no longer see the team", async () => {
  const page = await openedAsRole("owner", { "/api/members/remove": answer(200, { removed: true }) });
  const entry = roleEntry(page, "Sam Support");
  await pressIn(actionsOf(entry), "End access");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.text("done"), "Sam Support no longer has access to Alpha Racing.");
});


const auditEntry = (id, action, actorKind, more = {}) => ({
  id,
  at: "2026-12-17T09:00:00+00:00",
  actorKind,
  actorName: null,
  action,
  target: null,
  details: [],
  ...more,
});

const part = (kind, more = {}) => ({ kind, text: null, name: null, at: null, ...more });

const auditEntries = [
  auditEntry("a-9", "support reader entered", "support reader", { details: [part("why", { text: markup })] }),
  auditEntry("a-8", "address changed", "user", {
    actorName: "Dan Driver",
    target: "Dan Driver",
    details: [part("text", { text: "from dan@example.com to dan@example.org" })],
  }),
  auditEntry("a-7", "membership made", "operator", {
    target: "Inferno Racing support (Bo)",
    details: [
      part("member", { name: "Inferno Racing support (Bo)" }),
      part("role", { text: "viewer" }),
      part("until", { at: "2026-12-19T14:51:34.432419+00:00" }),
      part("support", { text: "An outage, again" }),
      part("by the operator"),
    ],
  }),
  auditEntry("a-6", "invitation made", "person", {
    actorName: markup,
    target: "Pat Engineer",
    details: [part("role", { text: "engineer" }), part("person", { name: "Pat Engineer" }), part("scoped"), part("guardian's consent")],
  }),
  auditEntry("a-5", "membership removed", "user", { details: [part("member"), part("role", { text: "driver" })] }),
  auditEntry("a-4", "something new", "database role", { details: [part("other", { text: "a thing, an id" })] }),
  auditEntry("a-3", "team made", "a kind not known", { details: [part("owner", { name: "Hana Mori" }), part("by invitation")] }),
  auditEntry("a-2", "membership changed", "person", {
    actorName: "Hana Mori",
    target: "Kid Driver",
    details: [
      part("member", { name: "Kid Driver" }),
      part("role", { text: "driver" }),
      part("guardian's consent", { at: "2026-12-01T10:00:00+00:00" }),
      part("confirmed by"),
      part("a kind the page does not know", { text: "what it says" }),
    ],
  }),
  auditEntry("a-1", "account recovered", "user", { actorName: markup, target: markup, details: [] }),
  auditEntry("a-0", "membership removed", "person", {
    actorName: "Hana Mori",
    target: "Kenji Sato",
    details: [part("member", { name: "Kenji Sato" }), part("role", { text: "driver" })],
  }),
];

const pieces = (shown) =>
  shown.children.map((each) => (typeof each === "string" ? each : each.tag === "time" ? `<${each.dateTime}>` : textOf(each))).join("");

const auditShown = (page) =>
  page.found.get("audit").children.map((item) => [
    textOf(item.children[0]) + item.children.slice(1).filter((each) => typeof each === "string").join(""),
    item.children
      .find((each) => each.className === "detail")
      .children.filter((each) => typeof each === "string")
      .join("")
      .replace(/, $/, ""),
    ((detail) => (detail === undefined ? null : pieces(detail)))(item.children.filter((each) => each.className === "detail")[1]),
  ]);

test("the log is offered to an owner and an admin, closed, and read only when asked for; an engineer's page has none", async () => {
  for (const role of ["owner", "admin"]) {
    const page = await openedAsRole(role);
    assert.equal(page.shown("audit-part"), true);
    assert.deepEqual([page.shown("audit-show"), page.shown("audit-more"), page.shown("audit-none")], [true, false, false]);
    assert.equal(page.found.get("audit").children.length, 0);
    assert.ok(!page.paths().includes("/api/view/audit"));
  }
  const engineer = await opened({ "/api/view/team": answer(200, own) });
  assert.equal(engineer.shown("audit-part"), false);
});

test("Show activity reads the newest page with the team's pass, newest first, every entry put in as text in the page's words; an action or a kind it has no words for is shown as written; support is never named but as Inferno Racing support; what an entry says besides is put part by part in the page's words, a role as the members list says it, a time in the reader's clock, a person the team has no more as a former member, the person the entry names not said twice, and a part it has no words for labelled", async () => {
  const page = await openedAsRole("owner", { "/api/view/audit": answer(200, { entries: auditEntries, more: false }) });
  page.found.get("audit-show").fire("click");
  await settle();

  assert.equal(page.paths().at(-1), "/api/view/audit");
  assert.deepEqual(page.sent.at(-1).body, { ...view, before: null });
  assert.deepEqual(auditShown(page), [
    ["Support accessed team data", "By Inferno Racing support", "Reason: " + markup],
    ["Email address changed: Dan Driver", "By Dan Driver", "From dan@example.com to dan@example.org"],
    [
      "Member added: Inferno Racing support (Bo)",
      "By Inferno Racing support",
      "As a viewer; until <2026-12-19T14:51:34.432419+00:00>; reason: An outage, again; granted access by Inferno Racing",
    ],
    ["Invitation sent: Pat Engineer", "By " + markup, "As an engineer; limited access; with parent or guardian consent"],
    ["Member removed", "By a former member", "Member: a former member; as a driver"],
    ["something new", "By the service", "Also recorded: a thing, an id"],
    ["Team created", "By a kind not known", "Owner: Hana Mori; invited by email"],
    [
      "Membership changed: Kid Driver",
      "By Hana Mori",
      "As a driver; parent or guardian consent confirmed <2026-12-01T10:00:00+00:00>; confirmed by a former member; also recorded: a kind the page does not know what it says",
    ],
    ["Account recovered by email: " + markup, "By " + markup, null],
    ["Member removed: Kenji Sato", "By Hana Mori", "As a driver"],
  ]);
  const time = page.found.get("audit").children[0].children.find((each) => each.className === "detail").children.find((each) => each.tag === "time");
  assert.equal(time.dateTime, "2026-12-17T09:00:00+00:00");
  assert.deepEqual([page.shown("audit-show"), page.shown("audit-more"), page.shown("audit-none")], [false, false, false]);
  assert.equal(page.shown("team"), true);
});

test("Show older activity asks for the page after the last entry shown and adds it below, and is offered only while there are older ones", async () => {
  let reads = 0;
  const page = await openedAsRole("admin", {
    "/api/view/audit": () =>
      reads++ === 0
        ? answer(200, { entries: auditEntries.slice(0, 2), more: true })
        : answer(200, { entries: auditEntries.slice(2, 3), more: false }),
  });
  page.found.get("audit-show").fire("click");
  await settle();
  assert.equal(page.shown("audit-more"), true);

  page.found.get("audit-more").fire("click");
  await settle();

  assert.deepEqual(page.sent.at(-1).body, { ...view, before: "a-8" });
  assert.deepEqual(
    auditShown(page).map((each) => each[0]),
    ["Support accessed team data", "Email address changed: Dan Driver", "Member added: Inferno Racing support (Bo)"],
  );
  assert.equal(page.shown("audit-more"), false);
});

test("a log with no entry says so", async () => {
  const page = await openedAsRole("owner", { "/api/view/audit": answer(200, { entries: [], more: false }) });
  page.found.get("audit-show").fire("click");
  await settle();

  assert.equal(page.shown("audit-none"), true);
  assert.equal(page.found.get("audit").children.length, 0);
});

test("a read of the log refused takes the team off the page and asks to sign in again; one the service could not answer says so and leaves the team shown", async () => {
  const refused = await openedAsRole("owner", { "/api/view/audit": answer(400, { error: "refused" }) });
  refused.found.get("audit-show").fire("click");
  await settle();
  assert.equal(refused.shown("team"), false);
  assert.equal(refused.shown("session-expired"), true);

  const failed = await openedAsRole("owner", { "/api/view/audit": answer(503, { error: "unavailable" }) });
  failed.found.get("audit-show").fire("click");
  await settle();
  assert.equal(failed.shown("team"), true);
  assert.equal(failed.text("problem"), "The service is temporarily unavailable. Try again in a minute.");
  assert.equal(failed.shown("audit-show"), true);
});

test("losing audit access clears its contents and refreshes the team with the current role", async () => {
  let reads = 0;
  let auditReads = 0;
  const page = await opened({
    "/api/view/team": () => answer(200, reads++ === 0 ? whole : own),
    "/api/view/audit": () => auditReads++ === 0 ? answer(200, { entries: [auditEntries[0]], more: true }) : answer(403),
  });
  page.found.get("audit-show").fire("click");
  await settle();
  page.found.get("audit-more").fire("click");
  await settle();

  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("audit-part"), false);
  assert.equal(page.found.get("audit").children.length, 0);
  assert.equal(page.asked.length, 0);
});

test("an open log is read again from its newest entry when the team is shown afresh after a step; a closed one is not read", async () => {
  const page = await openedAsRole("owner", {
    "/api/members/remove": answer(200, { removed: true }),
    "/api/view/audit": answer(200, { entries: auditEntries.slice(0, 1), more: false }),
  });
  const end = async () => {
    const entry = roleEntry(page, "Sam Support");
    await pressIn(actionsOf(entry), "End access");
    question(entry).children[1].fire("click");
    await settle();
  };
  await end();
  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/view/team"]);

  page.found.get("audit-show").fire("click");
  await settle();
  await end();

  assert.deepEqual(page.paths().slice(-3), ["/api/members/remove", "/api/view/team", "/api/view/audit"]);
  assert.deepEqual(page.sent.at(-1).body, { ...view, before: null });
  assert.equal(page.text("done"), "Sam Support no longer has access to Alpha Racing.");
});

test("direct uploader approval carries only its digest across sign-in, clears the fragment and requires a fresh passkey", async () => {
  const code = "U".repeat(42) + "w";
  const storage = new Map();
  const direct = load({ initialView: null, binding: false, initialHash: "#uploader=" + code, storage });
  await settle();
  assert.equal(direct.context.location.hash, "");
  assert.deepEqual(direct.replaced, ["https://staging.inferno.racing/#open=team"]);
  assert.deepEqual(JSON.parse(storage.get("inferno.uploader.approval")), { code, until: 5 * 60 * 1000 });
  assert.equal(direct.sent.some((request) => JSON.stringify(request.body).includes(code)), false);

  const uploader = { id: "u-1", name: "Track laptop", createdAt: "2026-12-21T12:00:00Z", lastSeenAt: "2026-12-21T13:00:00Z" };
  const page = load({
    storage,
    answers: {
      "/api/view/team": answer(200, { ...own, devicesEnabled: true, scoped: false }),
      "/api/view/devices": answer(200, { devices: [uploader] }),
      "/api/members/device/approve": answer(200, { done: true }),
      "/api/members/device/revoke": answer(200, { done: true }),
    },
  });
  await settle();
  assert.equal(storage.size, 0);
  assert.ok(page.shown("devices-part"));
  assert.equal(page.found.get("device-code").value, code);
  assert.match(page.text("devices"), /Track laptop/);
  page.found.get("device-name").value = "New laptop";
  page.found.get("device-form").fire("submit", { preventDefault() {} });
  await settle();
  assert.equal(page.paths().includes("/api/members/device/approve"), false);
  const [words, yes] = question(page.found.get("device-entry")).children;
  assert.match(words.textContent, /New laptop.*Alpha Racing/);
  assert.ok(words.textContent.includes(code));
  assert.match(words.textContent, /Compare this pairing code/);
  yes.fire("click");
  await settle();
  assert.deepEqual(page.sent.find((request) => request.path === "/api/members/device/approve").body,
    { code, name: "New laptop", pass: teamPass });
  assert.equal(page.found.get("device-code").value, "");
  assert.match(page.text("done"), /Uploader approved/);

  const item = page.found.get("devices").children[0];
  await pressIn(item, "Revoke uploader");
  const [, revoke] = question(item).children;
  revoke.fire("click");
  await settle();
  assert.deepEqual(page.sent.find((request) => request.path === "/api/members/device/revoke").body, { id: "u-1", pass: teamPass });
});

test("an expired approval digest is discarded and never shown for an ineligible team", async () => {
  const code = "U".repeat(42) + "w";
  const storage = new Map([["inferno.uploader.approval", JSON.stringify({ code, until: 1000 })]]);
  const expired = load({
    storage,
    now: () => 1001,
    answers: { "/api/view/team": answer(200, { ...own, devicesEnabled: true, scoped: false }),
      "/api/view/devices": answer(200, { devices: [] }) },
  });
  await settle();
  assert.equal(storage.size, 0);
  assert.equal(expired.found.get("device-code").value, "");

  const scoped = load({
    initialHash: "#uploader=" + code,
    answers: { "/api/view/team": answer(200, { ...own, scoped: true }) },
  });
  await settle();
  assert.equal(scoped.context.location.hash, "");
  assert.equal(scoped.shown("devices-part"), false);
  assert.equal(scoped.found.get("device-code").value, "");
  assert.equal(scoped.paths().includes("/api/view/devices"), false);
});

test("Team lists linked programs and ends one with a fresh team pass", async () => {
  const used = { person: "Ada", linkedAt: "2026-12-10T09:00:00+00:00", lastUsedAt: "2026-12-12T09:00:00+00:00" };
  const clients = [{ id: "c-9", kind: "cli", name: "Pit laptop", readOnly: false, ...used }, { id: "u-9", kind: "uploader", name: "Garage PC", readOnly: false, ...used }];
  const page = await opened({ "/api/view/team": answer(200, { ...own, clis: clients }), "/api/cli/end": answer(200, { done: true }) });
  const [item, uploader] = page.found.get("clients").children;
  assert.match(textOf(item), /Command line, full role, acts as Ada\. Linked /);
  assert.match(textOf(uploader), /^Garage PCUploader, acts as Ada\. Linked /);
  item.children.at(-1).fire("click");
  await settle();
  item.children.at(-1).children[1].fire("click"); // the question's "Unlink program"
  await settle();
  assert.deepEqual(page.sent.find((request) => request.path === "/api/cli/end").body, { pass: teamPass, id: "c-9" });
});
