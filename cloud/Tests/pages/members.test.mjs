// The sign-in host's members page (cloud/signin_web/members.*) outside a browser: its script
// runs after common.js in a context of its own, against the elements its HTML file has (by id,
// hidden or not as the file says), a stand-in for fetch, a stand-in for the browser's passkey
// dialog, and the few DOM calls the page makes to list members and invitations. Run by
// `just cloud-pages-test` and by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

// The node a page last gave the focus to.
let focused = null;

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
    context,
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
const teamPass = "T".repeat(42) + "w";

const alpha = "0193a1b2-0000-7000-8000-00000000000a";
const bravo = "0193a1b2-0000-7000-8000-00000000000b";
const charlie = "0193a1b2-0000-7000-8000-00000000000c";
const delta = "0193a1b2-0000-7000-8000-00000000000d";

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
      name: "Sam Support",
      role: "viewer",
      scoped: false,
      address: "sam@example.com",
      supportReason: "<b>Looking</b> into a report",
      endsAt: "2026-12-13T12:00:00+00:00",
      lastActive: null,
      lastRecovered: null,
    },
  ],
  invitations: [
    {
      invitation: "i-1",
      address: "pat@example.com",
      role: "engineer",
      scoped: false,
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
      person: null,
      invitedBy: null,
      expiresAt: "2026-12-20T12:00:00+00:00",
      mayRevoke: false,
    },
  ],
};

const own = { role: "engineer", invitations: [whole.invitations[1]] };

// The members page opened, signed in, and the teams answered as given.
async function signedIn(teams, answers = {}, hash = "") {
  const page = load("members", {
    hash,
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams }),
      "/api/sign-in/team": answer(200, { pass: teamPass }),
      "/api/members/read": answer(200, whole),
      ...answers,
    },
    get: async () => credential,
  });
  await settle();
  page.found.get("sign-in").fire("click");
  await settle();
  return page;
}

test("an owner's one team is read with its pass, and every member and invitation is put in as text", async () => {
  const page = await signedIn([
    { id: alpha, name: "Alpha Racing", role: "owner" },
    { id: bravo, name: "Bravo Racing", role: "driver" },
  ]);

  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish", "/api/sign-in/team", "/api/members/read"]);
  assert.deepEqual(page.sent[2].body, { pass, team: alpha });
  assert.deepEqual(page.sent[3].body, { pass: teamPass });
  assert.equal(page.shown("ready"), false);
  assert.equal(page.shown("teams"), false);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("team-name"), "Alpha Racing");
  assert.equal(page.text("role"), "the owner");
  assert.equal(page.shown("members-part"), true);
  assert.equal(page.text("invitations-title"), "Pending invitations");
  assert.equal(page.shown("no-invitations"), false);

  const members = page.found.get("members").children;
  assert.equal(members.length, 3);
  assert.match(textOf(members[0]), /^Ada Owner, the owner/);
  assert.match(textOf(members[0]), /ada@example\.com/);
  assert.match(textOf(members[0]), /Last active /);
  // The team's words are a text node's text, never markup.
  assert.equal(members[1].children[0].tag, "strong");
  assert.equal(members[1].children[0].textContent, markup);
  assert.match(textOf(members[1]), /, scoped/);
  assert.match(textOf(members[1]), /Not yet active in this team/);
  assert.match(textOf(members[1]), /Account recovered by email /);
  assert.match(textOf(members[2]), /Support: <b>Looking<\/b> into a report/);
  assert.match(textOf(members[2]), /Ends /);

  const invitations = page.found.get("invitations").children;
  assert.equal(invitations.length, 2);
  assert.match(textOf(invitations[0]), /^pat@example\.com as an engineer/);
  assert.match(textOf(invitations[0]), /For <img src=x onerror=alert\(1\)>/);
  assert.match(textOf(invitations[0]), /Invited by Ada Owner/);
  assert.match(textOf(invitations[1]), /^kim@example\.com as a viewer, scoped/);
  assert.doesNotMatch(textOf(invitations[1]), /For |Invited by /);
  const expires = invitations[1].children.at(-1).children.find((each) => each.tag === "time");
  assert.equal(expires.dateTime, "2026-12-20T12:00:00+00:00");
});

test("an engineer's page has no members part, and the invitations are called theirs", async () => {
  const page = await signedIn([{ id: alpha, name: "Alpha Racing", role: "engineer" }], { "/api/members/read": answer(200, own) });

  assert.equal(page.shown("team"), true);
  assert.equal(page.text("role"), "an engineer");
  assert.equal(page.shown("members-part"), false);
  assert.equal(page.found.get("members").children.length, 0);
  assert.equal(page.text("invitations-title"), "Your pending invitations");
  assert.equal(page.found.get("invitations").children.length, 1);
});

test("a team's id in the fragment is offered first and picks nothing; the teams it does not open for are not offered", async () => {
  const page = await signedIn(
    [
      { id: alpha, name: "Alpha Racing", role: "owner" },
      { id: bravo, name: "Bravo Racing", role: "admin" },
      { id: charlie, name: markup, role: "engineer" },
      { id: delta, name: "Delta Racing", role: "viewer" },
    ],
    {},
    `#team=${bravo}`
  );

  assert.deepEqual(page.replaced, ["/members"]);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish"]);
  assert.equal(page.shown("teams"), true);
  const buttons = page.found.get("team-list").children.map((item) => item.children[0]);
  assert.deepEqual(
    buttons.map((button) => button.children[0].textContent),
    ["Bravo Racing", "Alpha Racing", markup]
  );

  buttons[1].fire("click");
  await settle();

  assert.ok(buttons.every((button) => button.disabled));
  assert.deepEqual(page.sent[2].body, { pass, team: alpha });
  assert.equal(page.text("team-name"), "Alpha Racing");
});

test("a fragment that is not a team's id is taken away and offers nothing first", async () => {
  for (const hash of [`#team=${bravo}x`, "#team=Bravo", `#${bravo}`]) {
    const page = await signedIn(
      [
        { id: alpha, name: "Alpha Racing", role: "owner" },
        { id: bravo, name: "Bravo Racing", role: "admin" },
      ],
      {},
      hash
    );

    assert.deepEqual(page.replaced, ["/members"], hash);
    const first = page.found.get("team-list").children[0].children[0].children[0].textContent;
    assert.equal(first, "Alpha Racing", hash);
  }
});

test("an account that is no owner, admin or engineer of any team is told so and nothing is read", async () => {
  const page = await signedIn([{ id: alpha, name: "Alpha Racing", role: "driver" }]);

  assert.equal(page.shown("no-team"), true);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish"]);
});

test("a read refused says this team's members cannot be shown and asks for the press again", async () => {
  for (const refused of [{ "/api/members/read": answer(400) }, { "/api/sign-in/team": answer(400) }]) {
    const page = await signedIn([{ id: alpha, name: "Alpha Racing", role: "admin" }], refused);

    assert.equal(page.shown("team"), false);
    assert.equal(page.shown("reading"), false);
    assert.equal(page.text("problem"), "This team's members cannot be shown. Sign in again to go on.");
    assert.equal(page.shown("ready"), true);
    assert.equal(page.paths().at(-1), "/api/sign-in/begin");
  }
});

test("a read the service could not answer says so", async () => {
  const page = await signedIn([{ id: alpha, name: "Alpha Racing", role: "owner" }], { "/api/members/read": answer(503, { error: "unavailable" }) });

  assert.equal(page.shown("team"), false);
  assert.match(page.text("problem"), /Something went wrong on our side/);
});


// The members page signed in to an owner's team, with the clock at what now() gives.
async function opened(answers = {}, now = () => 0) {
  const page = load("members", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams: [{ id: alpha, name: "Alpha Racing", role: "owner" }] }),
      "/api/sign-in/team": answer(200, { pass: teamPass }),
      "/api/members/read": answer(200, whole),
      ...answers,
    },
    get: async () => credential,
    now,
  });
  await settle();
  page.found.get("sign-in").fire("click");
  await settle();
  return page;
}

// --- Steps on the team: the shared block (ask, change, reread, lost), on an entry of the test's own ---

const question = (entry) => entry.children.find((each) => each.className === "question");

test("ask puts the words, as text, and two buttons into the entry, the focus on the one that leaves it", async () => {
  const page = await opened();
  const entry = page.found.get("members").children[1];
  const before = entry.children.length;

  page.context.ask(entry, "Remove " + markup + "?", "Remove", async () => {});

  const asked = question(entry);
  assert.equal(entry.children.length, before + 1);
  const [words, yes, no] = asked.children;
  assert.equal(words.tag, "p");
  assert.equal(words.textContent, "Remove " + markup + "?");
  assert.equal(words.children.length, 0);
  assert.deepEqual([yes.tag, yes.textContent, yes.className], ["button", "Remove", ""]);
  assert.deepEqual([no.tag, no.textContent, no.className], ["button", "Leave it", "second"]);
  assert.equal(focused, no);
});

test("one question is open at a time, and leaving it takes it away and sends nothing", async () => {
  const page = await opened();
  const [first, second] = page.found.get("members").children;
  const sent = page.sent.length;

  page.context.ask(first, "First?", "Do it", async () => {});
  page.context.ask(second, "Second?", "Do it", async () => {});
  assert.equal(question(first), undefined);
  assert.notEqual(question(second), undefined);

  question(second).children[2].fire("click");
  assert.equal(question(second), undefined);
  assert.equal(page.sent.length, sent);
});

test("a step's buttons are off while it runs; done, the team is read again with the same pass and shown afresh", async () => {
  let release;
  const after = { ...whole, members: [whole.members[0]] };
  let reads = 0;
  const page = await opened({
    "/api/members/read": () => answer(200, reads++ === 0 ? whole : after),
    "/api/members/step": () => new Promise((resolve) => (release = () => resolve(answer(200, { done: true })))),
  });
  const entry = page.found.get("members").children[1];
  page.context.ask(entry, "Remove?", "Remove", () => page.context.change("/api/members/step", { membership: "m-2" }, "Removed."));
  const [, yes, no] = question(entry).children;

  yes.fire("click");
  await settle();

  assert.ok(yes.disabled && no.disabled);
  assert.deepEqual(page.sent.at(-1).body, { membership: "m-2", pass: teamPass });
  release();
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/step", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-1).body, { pass: teamPass });
  assert.equal(page.found.get("members").children.length, 1);
  assert.equal(page.text("done"), "Removed.");
  assert.equal(page.shown("done"), true);
  assert.equal(page.shown("problem"), false);
});

test("a step refused and a pass at its end are told alike, with the way to sign in again", async () => {
  const told = [];
  for (const [answers, clock] of [
    [{ "/api/members/step": answer(400) }, 0],
    [{ "/api/members/step": answer(200, { done: true }) }, 5 * 60 * 1000 - 15 * 1000],
  ]) {
    let now = 0;
    const page = await opened(answers, () => now);
    now = clock;
    await page.context.change("/api/members/step", { membership: "m-2" }, "Removed.");
    await settle();

    assert.equal(page.shown("team"), false);
    assert.equal(page.shown("ready"), true);
    assert.equal(page.paths().at(-1), "/api/sign-in/begin");
    assert.equal(page.paths().filter((path) => path === "/api/members/step").length, clock === 0 ? 1 : 0);
    told.push(page.text("problem"));
  }
  assert.equal(told[0], "That was not done. Sign in again to see the team as it is now and go on.");
  assert.equal(told[1], told[0]);
});

test("a step done whose reading again is refused takes the team off the page and asks to sign in again", async () => {
  let reads = 0;
  const page = await opened({
    "/api/members/read": () => (reads++ === 0 ? answer(200, whole) : answer(400)),
    "/api/members/step": answer(200, { done: true }),
  });

  await page.context.change("/api/members/step", {}, "Removed.");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.text("problem"), "This team's members cannot be shown. Sign in again to go on.");
  assert.equal(page.shown("ready"), true);
});

test("a step the service could not answer says so, and the team is read again", async () => {
  const page = await opened({ "/api/members/step": answer(503, { error: "unavailable" }) });

  await page.context.change("/api/members/step", {}, "Removed.");
  await settle();

  assert.match(page.text("problem"), /Something went wrong on our side/);
  assert.equal(page.paths().at(-1), "/api/members/read");
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("done"), false);
});

// --- Revoking an invitation (S9) ---

// The actions part of an invitation's entry, if it has one.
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
    "Revoke the invitation to pat@example.com as an engineer, for " + markup + "? " +
      "The link in its email will no longer open anything, and nobody can join this team with it."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Revoke the invitation", "Leave it"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/invitation/revoke", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { invitation: "i-1", pass: teamPass });
  assert.equal(page.text("done"), "The invitation to pat@example.com is revoked.");
});

// --- Removing a member (S6) ---

const removeOf = (entry) => actionsOf(entry)?.children[0];

test("the owner may remove every member but the owner; an admin an engineer, a driver or a viewer alone", async () => {
  const owner = await opened();
  assert.deepEqual(
    owner.found.get("members").children.map((entry) => removeOf(entry)?.textContent ?? null),
    [null, "Remove", "Remove"]
  );

  const admin = { ...whole.members[2], membership: "m-4", name: "Bea Admin", role: "admin", address: "bea@example.com" };
  const engineer = { ...whole.members[2], membership: "m-5", name: "Eli Engineer", role: "engineer", address: "eli@example.com" };
  const asAdmin = await signedIn([{ id: alpha, name: "Alpha Racing", role: "admin" }], {
    "/api/members/read": answer(200, { ...whole, role: "admin", members: [...whole.members, admin, engineer] }),
  });
  assert.deepEqual(
    asAdmin.found.get("members").children.map((entry) => removeOf(entry) !== undefined),
    [false, true, true, false, true]
  );
});

test("Remove asks in the entry, naming the person, the address and the team, and sends nothing until the second press", async () => {
  const page = await opened({ "/api/members/remove": answer(200, { removed: true }) });
  const entry = page.found.get("members").children[2];

  removeOf(entry).fire("click");
  await settle();

  assert.deepEqual(page.paths().filter((path) => path.includes("remove")), []);
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Remove Sam Support (sam@example.com) from Alpha Racing? Their sign-ins to the team end at once, and the team's pending " +
      "invitations to them, and those they sent to others, are revoked. Their account stays theirs, and they can " +
      "be invited again."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Remove Sam Support", "Leave it"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-3", pass: teamPass });
  assert.equal(page.text("done"), "Sam Support is removed.");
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
