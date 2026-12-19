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

test("a begin the service turned away as busy says so, and one that failed says it went wrong; each offers the retry", async () => {
  for (const [status, said] of [
    [503, /Too many people are signing in right now/],
    [500, /Something went wrong on our side/],
  ]) {
    const page = load("members", { answers: { "/api/sign-in/begin": answer(status, { error: "busy" }) } });
    await settle();
    assert.deepEqual(page.paths(), ["/api/sign-in/begin"]);
    assert.match(page.text("problem"), said);
    assert.equal(page.shown("retry"), true);
  }
});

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
  assert.match(textOf(members[1]), /Not active in the last 30 days/);
  assert.match(textOf(members[1]), /Account recovered by email /);
  // A support membership is labelled from the membership and named by the support list.
  assert.equal(members[2].children[0].textContent, "Inferno Racing support: Sam.");
  assert.match(textOf(members[2]), /^Inferno Racing support: Sam\. Why: <b>Looking<\/b> into a report\. Ends .+\.sam@example\.com/);
  assert.doesNotMatch(textOf(members[2]), /Inferno Racing support \(Sam\)/);
  assert.match(textOf(members[2]), /Not active in the last 30 days/);

  const invitations = page.found.get("invitations").children;
  assert.equal(invitations.length, 2);
  assert.match(textOf(invitations[0]), /^pat@example\.com as an engineer/);
  assert.match(textOf(invitations[0]), /For <img src=x onerror=alert\(1\)>/);
  assert.match(textOf(invitations[0]), /Invited by Ada Owner/);
  assert.doesNotMatch(textOf(invitations[0]), /scoped|under 16/);
  assert.match(textOf(invitations[1]), /^kim@example\.com as a viewer, scoped, under 16 with a parent or guardian agreeing/);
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

// --- Revoking an invitation ---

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

// --- Removing a member ---

const removeOf = (entry) => actionsOf(entry)?.children[0];

test("the owner may remove every member but the owner; an admin an engineer, a driver or a viewer alone", async () => {
  const owner = await opened();
  assert.deepEqual(
    owner.found.get("members").children.map((entry) => removeOf(entry)?.textContent ?? null),
    [null, "Remove", "End now"]
  );

  const plain = { supportReason: null, endsAt: null, supportName: null };
  const admin = { ...whole.members[2], ...plain, membership: "m-4", name: "Bea Admin", role: "admin", address: "bea@example.com" };
  const engineer = { ...whole.members[2], ...plain, membership: "m-5", name: "Eli Engineer", role: "engineer", address: "eli@example.com" };
  const asAdmin = await signedIn([{ id: alpha, name: "Alpha Racing", role: "admin" }], {
    "/api/members/read": answer(200, { ...whole, role: "admin", members: [...whole.members, admin, engineer] }),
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
    "/api/members/read": answer(200, { ...whole, members: [whole.members[0], whole.members[1], viewer] }),
  });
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

// --- Changing a member's role ---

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

// The members page signed in to a team where the account has the role, and its crew read.
const openedAsRole = (role, answers = {}) =>
  opened({
    "/api/sign-in/finish": answer(200, { pass, teams: [{ id: alpha, name: "Alpha Racing", role }] }),
    "/api/members/read": answer(200, roleCrew(role)),
    ...answers,
  });

// A member's entry, by the person's name, or a support membership's by the name it is shown by.
const roleEntry = (page, name) =>
  page.found
    .get("members")
    .children.find((item) => [name, "Inferno Racing support: " + name + "."].includes(item.children[0].textContent));

// The actions part of a member's entry, if it has one.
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

test("Change role offers the other roles; a role pressed asks in the entry, naming the person, the address and what will happen, and sends nothing until the second press", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members[3] = { ...after.members[3], role: "viewer" };
  const page = await openedAsRole("owner", {
    "/api/members/read": () => answer(200, reads++ === 0 ? roleCrew("owner") : after),
    "/api/members/role": answer(200, { changed: true }),
  });
  const entry = roleEntry(page, markup);
  const actions = roleActionsOf(entry);

  await pressIn(actions, "Change role");
  assert.deepEqual(
    actions.children.map((each) => [each.textContent, each.className]),
    [
      ["Make them an admin", ""],
      ["Make them an engineer", ""],
      ["Make them a viewer", ""],
      ["Leave it", "second"],
    ]
  );
  await pressIn(actions, "Make them a viewer");
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    markup + " (dan@example.com) will be a viewer of this team instead of a driver. " +
      "They stay signed in, and their next step in the app is taken as a viewer."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Yes, make them a viewer", "Leave it"]);
  assert.deepEqual(
    actions.children.map((each) => each.textContent),
    ["Change role"]
  );
  assert.equal(page.paths().filter((path) => path === "/api/members/role").length, 0);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/role", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-d", role: "viewer", pass: teamPass });
  assert.match(textOf(roleEntry(page, markup)), /, a viewer/);
  assert.equal(page.text("done"), markup + " is a viewer now.");
});

test("an admin who would make someone an admin is told first that they cannot take it back; Leave it offers Change role again and sends nothing", async () => {
  const page = await openedAsRole("admin");
  const entry = roleEntry(page, "Eve Engineer");
  const actions = roleActionsOf(entry);

  await pressIn(actions, "Change role");
  await pressIn(actions, "Make them an admin");
  assert.match(question(entry).children[0].textContent, / You cannot take this back: only the owner can change an admin's role\.$/);

  await pressIn(actions, "Change role");
  await pressIn(actions, "Make them a driver");
  assert.doesNotMatch(question(entry).children[0].textContent, /cannot take this back/);
  question(entry).children[2].fire("click");
  assert.equal(question(entry), undefined);
  await pressIn(actions, "Change role");
  await pressIn(actions, "Leave it");
  assert.deepEqual(
    actions.children.map((each) => each.textContent),
    ["Change role"]
  );
  assert.equal(page.paths().filter((path) => path === "/api/members/role").length, 0);
});

test("a change of role refused is told as every refused step is, with the way to sign in again", async () => {
  const page = await openedAsRole("owner", { "/api/members/role": answer(400) });
  const entry = roleEntry(page, "Val Viewer");
  await pressIn(roleActionsOf(entry), "Change role");
  await pressIn(roleActionsOf(entry), "Make them a driver");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.text("problem"), "That was not done. Sign in again to see the team as it is now and go on.");
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("the question says what else a change takes away: the limit of a scoped member made an admin, and the invitations a lowered role could not have made", async () => {
  const page = await openedAsRole("owner");
  const asked = async (name, role) => {
    const entry = roleEntry(page, name);
    await pressIn(roleActionsOf(entry), "Change role");
    await pressIn(roleActionsOf(entry), "Make them " + role);
    const words = question(entry).children[0].textContent;
    return words.slice(words.indexOf(" taken as ") + " taken as ".length + role.length + 1);
  };
  const unscoped = " They will see all of the team's data: the limit on what they see is taken away.";

  assert.equal(await asked("Eve Engineer", "an admin"), unscoped);
  assert.equal(await asked("Eve Engineer", "a driver"), " Any pending invitations they made are revoked: a driver invites nobody.");
  assert.equal(
    await asked("Abe Admin", "an engineer"),
    " Any pending invitations they made to be an admin or an engineer are revoked: an engineer invites drivers and viewers alone."
  );
  assert.equal(await asked("Abe Admin", "a viewer"), " Any pending invitations they made are revoked: a viewer invites nobody.");
  assert.equal(await asked(markup, "an admin"), "");
  assert.equal(await asked(markup, "a viewer"), "");
  assert.equal(await asked("Val Viewer", "an engineer"), "");
});

// --- Inviting someone by mail ---

// A node of the tree under `root` that `holds`, depth first; undefined where none does.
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

// The members page signed in to a team where the account has the role, its crew read with the
// people who may be invited again (an owner's and an admin's page has them; an engineer's not).
const openedToInvite = (role, answers = {}) =>
  openedAsRole(role, {
    "/api/members/read": answer(200, role === "engineer" ? { role, invitations: [] } : { ...roleCrew(role), people }),
    ...answers,
  });

// The invite block's form opened, its fields filled, and Go on pressed.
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
  await pressIn(entry.children[1], "Go on");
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

test("Go on asks in the block, naming the person, the address, the team and the role, and sends nothing until Send the invitation; then the invitation is sent with the kept pass and the team read again", async () => {
  const page = await openedToInvite("owner", { "/api/members/invite": answer(200, { invited: true }) });

  const entry = await inviteGoOn(page, { address: " dee@example.com ", role: "driver", name: markup });

  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Invite " + markup + " (dee@example.com) to Alpha Racing as a driver? An email with a link goes to that address now. " +
      "The link works once, within 7 days: they open it, then use a passkey to join the team."
  );
  assert.deepEqual([yes.textContent, no.textContent], ["Send the invitation", "Leave it"]);
  assert.equal(focused, no);
  assert.equal(page.paths().includes("/api/members/invite"), false);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/invite", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { address: "dee@example.com", role: "driver", person: null, name: markup, scoped: false, guardianConsent: false, pass: teamPass });
  assert.equal(page.text("done"), "An invitation is on its way to dee@example.com.");
  assert.deepEqual(page.found.get("invite-entry").children.map((each) => textOf(each)), ["Invite someone"]);
  // What it said goes when the form is opened again.
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  assert.equal(page.shown("done"), false);
});

test("one of the team's people picked hides the name, and is sent by id with no name; Leave it in the form puts the button back and sends nothing", async () => {
  const page = await openedToInvite("admin", { "/api/members/invite": answer(200, { invited: true }) });

  const entry = await inviteGoOn(page, { address: "fay@example.com", role: "viewer", person: "p-f", name: "typed then hidden" });
  assert.equal(findIn(entry, (each) => each.tag === "label" && each.children.includes(byId(page, "invite-name"))).hidden, true);
  assert.match(question(entry).children[0].textContent, /^Invite Fay Former \(fay@example.com\) to Alpha Racing as a viewer\? /);
  question(entry).children[1].fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "fay@example.com", role: "viewer", person: "p-f", name: null, scoped: false, guardianConsent: false, pass: teamPass });

  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  await pressIn(page.found.get("invite-entry").children[1], "Leave it");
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
      ["checkbox", "check", " Scoped: they see nothing of the team's data until someone gives them something to see, which cannot be done yet", false],
      ["checkbox", "check", " They are under 16 and a parent or guardian agrees that they join", false],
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
    "Invite Kit Junior (kit@example.com) to Alpha Racing as a driver? An email with a link goes to that address now. " +
      "The link works once, within 7 days: they open it, then use a passkey to join the team. " +
      "They will be scoped: they see nothing of the team's data until someone gives them something to see, which cannot be done yet. " +
      "You say that they are under 16 and that a parent or guardian agrees that they join."
  );
  question(entry).children[1].fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "kit@example.com", role: "driver", person: null, name: "Kit Junior", scoped: true, guardianConsent: true, pass: teamPass });
});

test("a scoped engineer's every invitation is scoped: the mark is ticked and fixed, with why, and sent so; an engineer who is not is offered it as anyone", async () => {
  const opened = (scoped) =>
    openedAsRole("engineer", {
      "/api/members/read": answer(200, { role: "engineer", scoped, invitations: [] }),
      "/api/members/invite": answer(200, { invited: true }),
    });
  const page = await opened(true);
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  const box = byId(page, "invite-scoped");
  const why = findIn(page.found.get("invite-entry"), (each) => each.className === "why");
  assert.deepEqual([box.checked, box.disabled, why?.textContent], [true, true, "You are scoped yourself, so everyone you invite is scoped too."]);
  const entry = await inviteGoOn(page, { address: "kit@example.com", role: "driver", name: "Kit Junior" });
  assert.match(question(entry).children[0].textContent, / They will be scoped: /);
  question(entry).children[1].fire("click");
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
  assert.doesNotMatch(question(entry).children[0].textContent, /scoped/);
  question(entry).children[1].fire("click");
  await settle();
  assert.deepEqual(page.sent.at(-2).body, { address: "abe@example.com", role: "admin", person: null, name: "Abe", scoped: false, guardianConsent: false, pass: teamPass });
});

test("Go on with no address or no name asks for them and sends nothing", async () => {
  const page = await openedToInvite("owner");

  const entry = await inviteGoOn(page, { address: "dee@example.com", name: "  " });
  const missing = findIn(entry, (each) => each.className === "problem");
  assert.deepEqual([missing.hidden, missing.textContent], [false, "Give their email address and their name."]);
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
    return / You cannot take this back once they join: only the owner can change an admin's role\.$/.test(question(entry).children[0].textContent);
  };

  assert.equal(await told("admin", "admin"), true);
  assert.equal(await told("admin", "engineer"), false);
  assert.equal(await told("owner", "admin"), false);
});

test("an invitation that cannot be sent now is said so, and the team read again; one refused is told as every refused step is; one the service failed, as unavailable", async () => {
  const sent = async (status) => {
    const page = await openedToInvite("engineer", { "/api/members/invite": answer(status, { error: "x" }) });
    const entry = await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
    question(entry).children[1].fire("click");
    await settle();
    return [page.shown("team"), page.text("problem"), page.paths().at(-1)];
  };

  assert.deepEqual(await sent(429), [true, "That invitation cannot be sent now, and nothing was sent. The team's invitations for today may be used up: try again tomorrow.", "/api/members/read"]);

  // What it said is not the answer to the next invitation, and goes when its form is opened.
  const page = await openedToInvite("owner", { "/api/members/invite": answer(429, { error: "not-now" }) });
  const entry = await inviteGoOn(page, { address: "dee@example.com", name: "Dee" });
  question(entry).children[1].fire("click");
  await settle();
  assert.equal(page.shown("problem"), true);
  await pressIn(page.found.get("invite-entry").children[0], "Invite someone");
  assert.equal(page.shown("problem"), false);
  assert.deepEqual(await sent(503), [true, "Something went wrong on our side. Wait a minute, then try again.", "/api/members/read"]);
  assert.deepEqual(await sent(400), [false, "That was not done. Sign in again to see the team as it is now and go on.", "/api/sign-in/begin"]);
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
  // What the reader is told after Go on: the words added to the question, or what stopped it.
  const told = async (reader, address) => {
    const read = reader === "engineer" ? { role: reader, invitations: pending } : { ...roleCrew(reader), invitations: pending, people };
    const page = await openedToInvite(reader, { "/api/members/read": answer(200, read) });
    const entry = await inviteGoOn(page, { address, name: "Dee" });
    const missing = findIn(entry, (each) => each.className === "problem");
    assert.equal(page.paths().includes("/api/members/invite"), false);
    if (!missing.hidden) {
      assert.equal(question(entry), undefined);
      return "stopped: " + missing.textContent;
    }
    return question(entry).children[0].textContent.replace(/^.* to join the team\./, "");
  };

  for (const reader of ["owner", "admin"]) {
    assert.equal(await told(reader, "DAN@Example.com"), "stopped: " + markup + " has that address and is a member of this team already: no invitation is sent to it.");
    assert.equal(await told(reader, "Kim@example.com"), "stopped: An invitation to that address is pending that you may not revoke, so no other can be sent to it now.");
    assert.equal(await told(reader, "pat@example.com"), " The invitation to that address pending as an engineer is revoked when this one is sent.");
    assert.equal(await told(reader, "quinn@example.com"), " The 2 invitations to that address pending are revoked when this one is sent.");
    assert.equal(await told(reader, "dee@example.com"), "");
  }
  // An engineer's page holds no members, and only the invitations they made.
  assert.equal(await told("engineer", "dan@example.com"), "");
  assert.equal(await told("engineer", "kim@example.com"), "stopped: An invitation to that address is pending that you may not revoke, so no other can be sent to it now.");
  assert.equal(await told("engineer", "pat@example.com"), " The invitation to that address pending as an engineer is revoked when this one is sent.");

  // Stopped, another address goes on to the question.
  const page = await openedToInvite("owner", { "/api/members/read": answer(200, { ...roleCrew("owner"), invitations: pending, people }) });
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
  const link = "Their name cannot have a full stop followed straight away by two letters, as in example.com: an email program would make it a link. J.R. or J. R. is fine.";
  const at = "Their name cannot hold @ or ://: an email program would make it an address or a link.";
  const shown = "Their name holds a character that an email cannot show as it is written.";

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
  assert.equal(await told("a".repeat(81)), "Their name can be at most 80 characters long.");
});

// --- Handing the team over ---

const newTeamPass = "N".repeat(42) + "w";

// The members page signed in to Alpha Racing as the role, its crew read; the passkey's dialog
// answers as `get` says on each call after the first (the sign-in's), and the team's pass made
// after a hand-over's passkey is a new one.
async function handOverPage(role, answers = {}, { get = async () => credential, now = () => 0 } = {}) {
  let gets = 0;
  let picks = 0;
  const page = load("members", {
    answers: {
      "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
      "/api/sign-in/finish": answer(200, { pass, teams: [{ id: alpha, name: "Alpha Racing", role }] }),
      "/api/sign-in/team": () => answer(200, { pass: picks++ === 0 ? teamPass : newTeamPass }),
      "/api/members/read": answer(200, roleCrew(role)),
      ...answers,
    },
    get: () => (gets++ === 0 ? Promise.resolve(credential) : get()),
    now,
  });
  await settle();
  page.found.get("sign-in").fire("click");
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

test("Hand over the team asks in the entry, naming the person and the address and what will happen; the second press asks for the passkey again, makes the team's pass afresh, hands the team over with it and shows the team as an admin", async () => {
  let reads = 0;
  const after = roleCrew("admin");
  after.members[0] = { ...after.members[0], role: "admin" };
  after.members[3] = { ...after.members[3], role: "owner" };
  const page = await handOverPage("owner", {
    "/api/members/read": () => answer(200, reads++ === 0 ? roleCrew("owner") : after),
    "/api/members/hand-over": answer(200, { handedOver: true, cannotOwnYet: false }),
  });
  const entry = roleEntry(page, markup);
  const begins = page.paths().filter((path) => path === "/api/sign-in/begin").length;

  await pressIn(handOverOf(entry), "Hand over the team");
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/begin").length, begins + 1);
  const [words, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    markup + " (dan@example.com) will be the owner of this team at once, and you will be an admin. " +
      "Only they can give it back to you. Your passkey is asked for again."
  );
  assert.deepEqual([yes.textContent, yes.className, no.textContent, no.className], ["Hand over the team", "", "Leave it", "second"]);
  assert.equal(page.asked.length, 1);
  assert.equal(page.paths().includes("/api/members/hand-over"), false);

  yes.fire("click");
  assert.equal(page.asked.length, 2);
  await settle();

  assert.deepEqual(page.paths().slice(-4), ["/api/sign-in/finish", "/api/sign-in/team", "/api/members/hand-over", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-3).body, { pass, team: alpha });
  assert.deepEqual(page.sent.at(-2).body, { pass: newTeamPass, membership: "m-d" });
  assert.deepEqual(page.sent.at(-1).body, { pass: newTeamPass });
  assert.equal(page.text("role"), "an admin");
  assert.equal(page.text("done"), markup + " owns the team now, and you are an admin.");
  assert.equal(handOverOf(roleEntry(page, "Ada Owner")), undefined);
});

test("after a hand-over the team is read as an admin's, and the invite block offers what an admin invites, telling them an admin they invite cannot be taken back", async () => {
  let reads = 0;
  const after = roleCrew("admin");
  after.members[0] = { ...after.members[0], role: "admin" };
  after.members[3] = { ...after.members[3], role: "owner" };
  const page = await handOverPage("owner", {
    "/api/members/read": () => answer(200, reads++ === 0 ? { ...roleCrew("owner"), people } : { ...after, people }),
    "/api/members/hand-over": answer(200, { handedOver: true, cannotOwnYet: false }),
  });
  const asOwner = await inviteGoOn(page, { address: "dee@example.com", role: "admin", name: "Dee New" });
  assert.equal(question(asOwner).children[0].textContent.includes("You cannot take this back"), false);
  question(asOwner).children[2].fire("click");
  await settle();

  await pressIn(handOverOf(roleEntry(page, markup)), "Hand over the team");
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
    "Invite Dee New (dee@example.com) to Alpha Racing as an admin? An email with a link goes to that address now. " +
      "The link works once, within 7 days: they open it, then use a passkey to join the team. " +
      "You cannot take this back once they join: only the owner can change an admin's role."
  );
});

test("the question says a scoped member loses the limit on what they see", async () => {
  const page = await handOverPage("owner");
  const entry = roleEntry(page, "Eve Engineer");
  await pressIn(handOverOf(entry), "Hand over the team");
  assert.equal(
    question(entry).children[0].textContent,
    "Eve Engineer (eve.engineer@example.com) will be the owner of this team at once, and you will be an admin. " +
      "Only they can give it back to you. They will see all of the team's data: the limit on what they see is taken away. " +
      "Your passkey is asked for again."
  );
});

test("a member who cannot own a team yet is said so, and not why; the reader is still the owner", async () => {
  const page = await handOverPage("owner", { "/api/members/hand-over": answer(200, { handedOver: false, cannotOwnYet: true }) });
  const entry = roleEntry(page, "Val Viewer");
  await pressIn(handOverOf(entry), "Hand over the team");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.text("problem"), "Val Viewer cannot own a team yet. Nothing changed: you are still the owner.");
  assert.equal(page.shown("problem"), true);
  assert.equal(page.shown("done"), false);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("role"), "the owner");
});

test("a hand-over refused is told as every refused step is, with the way to sign in again", async () => {
  const page = await handOverPage("owner", { "/api/members/hand-over": answer(400) });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Hand over the team");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.text("problem"), "That was not done. Sign in again to see the team as it is now and go on.");
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a passkey cancelled sends nothing and leaves the team shown, saying nothing changed", async () => {
  const page = await handOverPage("owner", {}, { get: () => Promise.reject(Object.assign(new Error("no"), { name: "NotAllowedError" })) });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Hand over the team");
  const finishes = page.paths().filter((path) => path === "/api/sign-in/finish").length;
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.paths().filter((path) => path === "/api/sign-in/finish").length, finishes);
  assert.equal(page.paths().includes("/api/members/hand-over"), false);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("problem"), "The team was not handed over: the passkey was cancelled, or took too long. Nothing changed.");
});

test("a ceremony four minutes old is not used: the dialog is not opened and the person presses again", async () => {
  let clock = 0;
  const page = await handOverPage("owner", {}, { now: () => clock });
  const entry = roleEntry(page, "Abe Admin");
  await pressIn(handOverOf(entry), "Hand over the team");
  clock = 4 * 60 * 1000;
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.asked.length, 1);
  assert.equal(page.paths().includes("/api/members/hand-over"), false);
  assert.equal(page.text("problem"), "Press the button again to sign in.");
});

// --- Deleting the team (#433, ruling 107) ---

const deleteEntry = (page) => page.found.get("delete-entry");

test("the owner alone is offered the team's deletion; an admin and an engineer are not", async () => {
  const owner = await handOverPage("owner");
  assert.equal(owner.shown("delete-part"), true);
  assert.deepEqual(deleteEntry(owner).children.map((each) => [each.textContent, each.className]), [["Delete this team…", "second"]]);
  for (const role of ["admin", "engineer"]) {
    const page = await handOverPage(role, role === "engineer" ? { "/api/members/read": answer(200, own) } : {});
    assert.equal(page.shown("delete-part"), false, role);
    assert.deepEqual(deleteEntry(page).children, [], role);
  }
});

test("Delete this team asks in the part, saying what happens and what can be undone; its button shows once the name is typed as it is; the press asks for the passkey again, makes the team's pass afresh, sends the deletion with it and the name, and takes the team off the page", async () => {
  const page = await handOverPage("owner", { "/api/members/delete-team": answer(200, { deleted: true }) });
  const entry = deleteEntry(page);
  const begins = page.paths().filter((path) => path === "/api/sign-in/begin").length;

  await pressIn(entry, "Delete this team…");
  assert.equal(page.paths().filter((path) => path === "/api/sign-in/begin").length, begins + 1);
  const [words, label, typed, yes, no] = question(entry).children;
  assert.equal(
    words.textContent,
    "Delete Alpha Racing? Everyone in it loses it at once, you included: nobody can open it, its invitations cannot be taken up, " +
      "and its data cannot be reached. Nobody is told by mail. You can restore it on your account page for 14 days; " +
      "after that it is purged with everything in it. Your passkey is asked for again."
  );
  assert.deepEqual([label.textContent, label.htmlFor, typed.id], ["Type the team's name to delete it.", "delete-name", "delete-name"]);
  assert.equal(focused, typed);
  assert.deepEqual([yes.textContent, yes.hidden, no.textContent, no.className], ["Delete Alpha Racing", true, "Leave it", "second"]);

  for (const almost of ["alpha racing", "Alpha Racing ", "Alpha", ""]) {
    typed.value = almost;
    typed.fire("input");
    assert.equal(yes.hidden, true, almost);
  }
  typed.value = "Alpha Racing";
  typed.fire("input");
  assert.equal(yes.hidden, false);
  assert.equal(page.asked.length, 1);
  assert.equal(page.paths().includes("/api/members/delete-team"), false);

  yes.fire("click");
  assert.equal(page.asked.length, 2);
  await settle();

  assert.deepEqual(page.paths().slice(-3), ["/api/sign-in/finish", "/api/sign-in/team", "/api/members/delete-team"]);
  assert.deepEqual(page.sent.at(-2).body, { pass, team: alpha });
  assert.deepEqual(page.sent.at(-1).body, { pass: newTeamPass, name: "Alpha Racing" });
  assert.equal(page.shown("team"), false);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.shown("team-deleted"), true);
  assert.equal(page.text("team-deleted-text"), "Alpha Racing is being deleted. Nobody can open it now.");
});

test("Leave it takes the question away and sends nothing", async () => {
  const page = await handOverPage("owner");
  const entry = deleteEntry(page);
  await pressIn(entry, "Delete this team…");
  question(entry).children[4].fire("click");
  await settle();

  assert.equal(question(entry), undefined);
  assert.equal(page.paths().includes("/api/members/delete-team"), false);
  assert.equal(page.shown("team"), true);
});

test("a deletion refused is told as every refused step is, with the way to sign in again", async () => {
  const page = await handOverPage("owner", { "/api/members/delete-team": answer(400) });
  const entry = deleteEntry(page);
  await pressIn(entry, "Delete this team…");
  const [, , typed, yes] = question(entry).children;
  typed.value = "Alpha Racing";
  typed.fire("input");
  yes.fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.shown("team-deleted"), false);
  assert.equal(page.text("problem"), "That was not done. Sign in again to see the team as it is now and go on.");
  assert.equal(page.paths().at(-1), "/api/sign-in/begin");
});

test("a deletion the service could not answer says so, and the team is read again", async () => {
  const page = await handOverPage("owner", { "/api/members/delete-team": answer(503) });
  const entry = deleteEntry(page);
  await pressIn(entry, "Delete this team…");
  const [, , typed, yes] = question(entry).children;
  typed.value = "Alpha Racing";
  typed.fire("input");
  yes.fire("click");
  await settle();

  assert.equal(page.paths().at(-1), "/api/members/read");
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("team-deleted"), false);
  assert.equal(page.text("problem"), "Something went wrong on our side. Wait a minute, then try again.");
});

test("a passkey cancelled before the deletion sends nothing and leaves the team shown, saying nothing changed", async () => {
  const page = await handOverPage("owner", {}, { get: () => Promise.reject(Object.assign(new Error("no"), { name: "NotAllowedError" })) });
  const entry = deleteEntry(page);
  await pressIn(entry, "Delete this team…");
  const finishes = page.paths().filter((path) => path === "/api/sign-in/finish").length;
  const [, , typed, yes] = question(entry).children;
  typed.value = "Alpha Racing";
  typed.fire("input");
  yes.fire("click");
  await settle();

  assert.equal(page.paths().filter((path) => path === "/api/sign-in/finish").length, finishes);
  assert.equal(page.paths().includes("/api/members/delete-team"), false);
  assert.equal(page.shown("team"), true);
  assert.equal(page.text("problem"), "The team was not deleted: the passkey was cancelled, or took too long. Nothing changed.");
});

test("a deletion's ceremony four minutes old is not used: the dialog is not opened and the person presses again", async () => {
  let clock = 0;
  const page = await handOverPage("owner", {}, { now: () => clock });
  const entry = deleteEntry(page);
  await pressIn(entry, "Delete this team…");
  const [, , typed, yes] = question(entry).children;
  typed.value = "Alpha Racing";
  typed.fire("input");
  clock = 4 * 60 * 1000;
  yes.fire("click");
  await settle();

  assert.equal(page.asked.length, 1);
  assert.equal(page.paths().includes("/api/members/delete-team"), false);
  assert.equal(page.text("problem"), "Press the button again to sign in.");
});

test("the teams being deleted are listed under those the page opens, as text, and cannot be read: their owner is sent to the account page", async () => {
  const page = await signedIn([{ id: alpha, name: "Alpha Racing", role: "owner" }], {
    "/api/sign-in/finish": answer(200, {
      pass,
      teams: [{ id: alpha, name: "Alpha Racing", role: "owner" }],
      deleting: [
        { name: markup, own: true },
        { name: "Bravo Racing", own: false },
      ],
    }),
  });

  assert.equal(page.shown("teams"), true);
  assert.equal(page.shown("teams-question"), true);
  const items = page.found.get("team-list").children;
  assert.equal(items.length, 3);
  assert.deepEqual(items.slice(1).map((item) => [item.className, textOf(item)]), [
    ["deleting", markup + ": you are deleting it. Restore it on your account page."],
    ["deleting", "Bravo Racing: being deleted by its owner."],
  ]);
  assert.equal(items[1].children[0].textContent, markup);
  assert.equal(items[1].children[2].href, "/account");
  assert.equal(page.paths().includes("/api/sign-in/team"), false);
});

test("an account whose only teams are being deleted is shown them, with no question, and nothing is read", async () => {
  const page = await signedIn([], {
    "/api/sign-in/finish": answer(200, { pass, teams: [{ id: bravo, name: "Bravo Racing", role: "driver" }], deleting: [{ name: "Alpha Racing", own: true }] }),
  });

  assert.equal(page.shown("no-team"), false);
  assert.equal(page.shown("teams"), true);
  assert.equal(page.shown("teams-question"), false);
  assert.equal(page.text("team-list"), "Alpha Racing: you are deleting it. Restore it on your account page.");
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/sign-in/finish"]);
});

// --- Inferno Racing support (#434 B9) ---

const supportPeople = [
  { id: "s-1", name: "Sam" },
  { id: "s-2", name: markup },
];

const bySupportId = (page, id) => findIn(page.found.get("support-entry"), (each) => each.id === id);

// The members page signed in to Alpha Racing as the role, its crew read with the support list
// where the role's page has one (an owner's and an admin's).
const openedForSupport = (role, answers = {}, listed = supportPeople) =>
  openedAsRole(role, {
    "/api/members/read": answer(200, role === "engineer" ? { role, invitations: [] } : { ...roleCrew(role), supportPeople: listed }),
    ...answers,
  });

// The support form opened, its fields filled, and Go on pressed.
const supportGoOn = async (page, { who = "s-1", reason = "", hours = "24" }) => {
  const entry = page.found.get("support-entry");
  if (bySupportId(page, "support-who") === undefined) {
    await pressIn(entry.children[0], "Let Inferno Racing support in");
  }
  bySupportId(page, "support-who").value = who;
  bySupportId(page, "support-reason").value = reason;
  bySupportId(page, "support-hours").value = hours;
  await pressIn(entry.children[1], "Go on");
  return entry;
};

test("the support block is offered to an owner and an admin, whose page has the support list, and to nobody else", async () => {
  for (const role of ["owner", "admin"]) {
    const page = await openedForSupport(role);
    assert.equal(page.shown("support-part"), true, role);
    const entry = page.found.get("support-entry");
    assert.deepEqual(entry.children.map((each) => [each.className, textOf(each)]), [["actions", "Let Inferno Racing support in"]]);
    await pressIn(entry.children[0], "Let Inferno Racing support in");
    assert.equal(focused, bySupportId(page, "support-who"));
    // The list's names are put in as text.
    assert.deepEqual(
      bySupportId(page, "support-who").children.map((each) => [each.value, each.textContent]),
      [["s-1", "Sam"], ["s-2", markup]]
    );
    assert.equal(bySupportId(page, "support-hours").value, "24");
    assert.equal(bySupportId(page, "support-hours").max, "72");
    // No limit in UTF-16 units on the field, which would cut a reason of 500 characters short: the
    // form counts characters itself.
    assert.equal(bySupportId(page, "support-reason").maxLength, undefined);
  }

  const engineer = await openedForSupport("engineer");
  assert.equal(engineer.shown("support-part"), false);
  const empty = await openedForSupport("owner", {}, []);
  assert.equal(empty.shown("support-part"), true);
  assert.equal(textOf(empty.found.get("support-entry")), "Nobody from Inferno Racing can be let in now.");
});

test("the support form refuses a reason of fewer than 10 or more than 500 characters, and hours that are not 1 to 72, sending nothing", async () => {
  const page = await openedForSupport("owner");
  const said = (entry) => findIn(entry, (each) => each.className === "problem" && !each.hidden)?.textContent ?? null;

  let entry = await supportGoOn(page, { reason: " too short " });
  assert.equal(said(entry), "Say what they are to look at, in 10 to 500 characters.");
  entry = await supportGoOn(page, { reason: "x".repeat(501) });
  assert.equal(said(entry), "Say what they are to look at, in 10 to 500 characters.");
  // Characters, not UTF-16 units: five race cars are ten units and five characters.
  const car = String.fromCodePoint(0x1f3ce);
  entry = await supportGoOn(page, { reason: car.repeat(5) });
  assert.equal(said(entry), "Say what they are to look at, in 10 to 500 characters.");
  for (const unseen of [0x200b, 0x202e, 0x7]) {
    entry = await supportGoOn(page, { reason: "The lap times" + String.fromCodePoint(unseen) + " of Sunday" });
    assert.equal(said(entry), "Write it in plain words: it holds a character that cannot be seen.", unseen.toString(16));
  }
  for (const hours of ["0", "73", "2.5", ""]) {
    entry = await supportGoOn(page, { reason: "The lap times of Sunday", hours });
    assert.equal(said(entry), "Give a whole number of hours, from 1 to 72.", hours);
  }
  assert.equal(question(entry), undefined);
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
  // Ten race cars are ten characters: asked, and nothing sent yet.
  entry = await supportGoOn(page, { reason: car.repeat(10) });
  assert.equal(said(entry), null);
  assert.notEqual(question(entry), undefined);
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
});

test("Go on asks who, which team and until when; the second press lets them in with the list's id, the reason and the hours, and the team is read again", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members.push(
    roleMember("m-n", "Inferno Racing support (Sam)", "viewer", {
      // Ending in a full stop of its own, which the line does not double.
      supportReason: "The lap times of Sunday.",
      endsAt: "2026-12-14T12:00:00+00:00",
      supportName: "Sam",
      byOperator: false,
    })
  );
  const page = await openedForSupport("owner", {
    "/api/members/read": () => answer(200, { ...(reads++ === 0 ? roleCrew("owner") : after), supportPeople }),
    "/api/members/support/grant": answer(200, { granted: true }),
  });

  const entry = await supportGoOn(page, { who: "s-1", reason: "  The lap times of Sunday  ", hours: "36" });
  assert.deepEqual(page.paths().filter((path) => path.includes("support")), []);
  const [words, yes, no] = question(entry).children;
  assert.equal(words.textContent, "Let Sam see Alpha Racing until " + new Date(36 * 60 * 60 * 1000).toLocaleString() + "?");
  assert.deepEqual([yes.textContent, no.textContent], ["Let them in", "Leave it"]);

  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/support/grant", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { supportPerson: "s-1", reason: "The lap times of Sunday", hours: 36, pass: teamPass });
  assert.equal(page.text("done"), "Sam can see Alpha Racing until the time shown below. Nobody was mailed: tell them yourself.");
  const line = roleEntry(page, "Sam");
  assert.match(textOf(line), /^Inferno Racing support: Sam\. Why: The lap times of Sunday\. Ends /);
  assert.deepEqual(actionsOf(line).children.map((each) => each.textContent), ["End now"]);
});

test("a grant the service refuses takes the team off the page, as any step's refusal does", async () => {
  const page = await openedForSupport("owner", { "/api/members/support/grant": answer(400, { error: "refused" }) });
  const entry = await supportGoOn(page, { reason: "The lap times of Sunday" });
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.text("problem"), "That was not done. Sign in again to see the team as it is now and go on.");
});

for (const role of ["owner", "admin"]) {
  test(`a break-glass says the operator let support in without the team's consent, and offers the ${role} no End now`, async () => {
    const crew = roleCrew(role);
    crew.members.push(roleMember("m-b", "Inferno Racing support (Bo)", "viewer", { supportReason: "An outage", endsAt: "2026-12-14T12:00:00+00:00", supportName: "Bo", byOperator: true }));
    const page = await openedAsRole(role, { "/api/members/read": answer(200, crew) });
    const entry = page.found.get("members").children.at(-1);

    assert.equal(entry.children[0].textContent, "Inferno Racing support: Bo, let in by Inferno Racing without your team's consent.");
    assert.ok(textOf(entry).includes("Only Inferno Racing can end it."));
    assert.ok(!textOf(entry).includes("End now"));
    assert.equal(entry.children.filter((each) => each.className === "actions").length, 0);
    const team = page.found.get("members").children.find((each) => each.children[0].textContent === "Inferno Racing support: Sam Support.");
    assert.ok(team);
    assert.ok(textOf(team).includes("End now"));
  });
}

test("End now asks in the entry and ends support with the removal; a refusal (it had ended, or someone ended it) reads the team again and says nothing done", async () => {
  let reads = 0;
  const after = roleCrew("owner");
  after.members = after.members.filter((each) => each.membership !== "m-s");
  const page = await openedAsRole("owner", {
    "/api/members/read": () => answer(200, reads++ === 0 ? roleCrew("owner") : after),
    "/api/members/remove": answer(400, { error: "refused" }),
  });
  const entry = roleEntry(page, "Sam Support");

  await pressIn(actionsOf(entry), "End now");
  const [words, yes, no] = question(entry).children;
  assert.equal(words.textContent, "End Sam Support's access to Alpha Racing now? Their sign-ins to the team end at once.");
  assert.deepEqual([yes.textContent, no.textContent], ["End it now", "Leave it"]);
  yes.fire("click");
  await settle();

  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/members/read"]);
  assert.deepEqual(page.sent.at(-2).body, { membership: "m-s", pass: teamPass });
  assert.equal(page.shown("team"), true);
  assert.equal(page.shown("done"), false);
  assert.equal(page.shown("problem"), false);
  assert.equal(roleEntry(page, "Sam Support"), undefined);
});

test("End now that is refused, where the team cannot be read again either, takes the team off the page", async () => {
  let reads = 0;
  const page = await openedAsRole("owner", {
    "/api/members/read": () => (reads++ === 0 ? answer(200, roleCrew("owner")) : answer(400, { error: "refused" })),
    "/api/members/remove": answer(400, { error: "refused" }),
  });
  const entry = roleEntry(page, "Sam Support");
  await pressIn(actionsOf(entry), "End now");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.shown("team"), false);
  assert.equal(page.text("problem"), "This team's members cannot be shown. Sign in again to go on.");
});

test("End now that is done says the support person can no longer see the team", async () => {
  const page = await openedAsRole("owner", { "/api/members/remove": answer(200, { removed: true }) });
  const entry = roleEntry(page, "Sam Support");
  await pressIn(actionsOf(entry), "End now");
  question(entry).children[1].fire("click");
  await settle();

  assert.equal(page.text("done"), "Sam Support can no longer see Alpha Racing.");
});

// --- The team's audit log ---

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

// A line's pieces as text, a time as the instant it holds.
const pieces = (shown) =>
  shown.children.map((each) => (typeof each === "string" ? each : each.tag === "time" ? `<${each.dateTime}>` : textOf(each))).join("");

// The log's entries as the page shows them: what was done, by whom (without the time), and what it says besides.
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
    assert.ok(!page.paths().includes("/api/members/audit"));
  }
  const engineer = await signedIn([{ id: alpha, name: "Alpha Racing", role: "engineer" }], { "/api/members/read": answer(200, own) });
  assert.equal(engineer.shown("audit-part"), false);
});

test("Show what was done reads the newest page with the team's pass, newest first, every entry put in as text in the page's words; an action or a kind it has no words for is shown as written; support is never named but as Inferno Racing support; what an entry says besides is put part by part in the page's words, a role as the members list says it, a time in the reader's clock, a person the team has no more as a former member, the person the entry names not said twice, and a part it has no words for labelled", async () => {
  const page = await openedAsRole("owner", { "/api/members/audit": answer(200, { entries: auditEntries, more: false }) });
  page.found.get("audit-show").fire("click");
  await settle();

  assert.equal(page.paths().at(-1), "/api/members/audit");
  assert.deepEqual(page.sent.at(-1).body, { pass: teamPass, before: null });
  assert.deepEqual(auditShown(page), [
    ["Support read the team's data", "By Inferno Racing support", "Why: " + markup],
    ["Email address changed: Dan Driver", "By Dan Driver", "From dan@example.com to dan@example.org"],
    [
      "Member added: Inferno Racing support (Bo)",
      "By Inferno Racing support",
      "As a viewer; until <2026-12-19T14:51:34.432419+00:00>; why: An outage, again; let in by Inferno Racing",
    ],
    ["Invitation sent: Pat Engineer", "By " + markup, "As an engineer; scoped; with a guardian's consent"],
    ["Member removed", "By someone no longer in the team", "Member: a former member; as a driver"],
    ["something new", "By the service", "Also recorded: a thing, an id"],
    ["The team was made", "By a kind not known", "Owner: Hana Mori; invited by email"],
    [
      "Membership changed: Kid Driver",
      "By Hana Mori",
      "As a driver; a guardian's consent confirmed <2026-12-01T10:00:00+00:00>; confirmed by a former member; also recorded: a kind the page does not know what it says",
    ],
    ["Account recovered by email: " + markup, "By " + markup, null],
    ["Member removed: Kenji Sato", "By Hana Mori", "As a driver"],
  ]);
  const time = page.found.get("audit").children[0].children.find((each) => each.className === "detail").children.find((each) => each.tag === "time");
  assert.equal(time.dateTime, "2026-12-17T09:00:00+00:00");
  assert.deepEqual([page.shown("audit-show"), page.shown("audit-more"), page.shown("audit-none")], [false, false, false]);
  assert.equal(page.shown("team"), true);
});

test("Show older asks for the page after the last entry shown and adds it below, and is offered only while there are older ones", async () => {
  let reads = 0;
  const page = await openedAsRole("admin", {
    "/api/members/audit": () =>
      reads++ === 0
        ? answer(200, { entries: auditEntries.slice(0, 2), more: true })
        : answer(200, { entries: auditEntries.slice(2, 3), more: false }),
  });
  page.found.get("audit-show").fire("click");
  await settle();
  assert.equal(page.shown("audit-more"), true);

  page.found.get("audit-more").fire("click");
  await settle();

  assert.deepEqual(page.sent.at(-1).body, { pass: teamPass, before: "a-8" });
  assert.deepEqual(
    auditShown(page).map((each) => each[0]),
    ["Support read the team's data", "Email address changed: Dan Driver", "Member added: Inferno Racing support (Bo)"],
  );
  assert.equal(page.shown("audit-more"), false);
});

test("a log with no entry says so", async () => {
  const page = await openedAsRole("owner", { "/api/members/audit": answer(200, { entries: [], more: false }) });
  page.found.get("audit-show").fire("click");
  await settle();

  assert.equal(page.shown("audit-none"), true);
  assert.equal(page.found.get("audit").children.length, 0);
});

test("a read of the log refused takes the team off the page and asks to sign in again; one the service could not answer says so and leaves the team shown", async () => {
  const refused = await openedAsRole("owner", { "/api/members/audit": answer(400, { error: "refused" }) });
  refused.found.get("audit-show").fire("click");
  await settle();
  assert.equal(refused.shown("team"), false);
  assert.equal(refused.text("problem"), "This team's members cannot be shown. Sign in again to go on.");

  const failed = await openedAsRole("owner", { "/api/members/audit": answer(503, { error: "unavailable" }) });
  failed.found.get("audit-show").fire("click");
  await settle();
  assert.equal(failed.shown("team"), true);
  assert.equal(failed.text("problem"), "Something went wrong on our side. Wait a minute, then try again.");
  assert.equal(failed.shown("audit-show"), true);
});

test("a pass at its end is not sent for the log: the team is taken off the page", async () => {
  let clock = 0;
  const page = await opened({ "/api/members/audit": answer(200, { entries: [], more: false }) }, () => clock);
  clock = 5 * 60 * 1000;
  page.found.get("audit-show").fire("click");
  await settle();

  assert.ok(!page.paths().includes("/api/members/audit"));
  assert.equal(page.shown("team"), false);
});

test("an open log is read again from its newest entry when the team is shown afresh after a step; a closed one is not read", async () => {
  const page = await openedAsRole("owner", {
    "/api/members/remove": answer(200, { removed: true }),
    "/api/members/audit": answer(200, { entries: auditEntries.slice(0, 1), more: false }),
  });
  const end = async () => {
    const entry = roleEntry(page, "Sam Support");
    await pressIn(actionsOf(entry), "End now");
    question(entry).children[1].fire("click");
    await settle();
  };
  await end();
  assert.deepEqual(page.paths().slice(-2), ["/api/members/remove", "/api/members/read"]);

  page.found.get("audit-show").fire("click");
  await settle();
  await end();

  assert.deepEqual(page.paths().slice(-3), ["/api/members/remove", "/api/members/read", "/api/members/audit"]);
  assert.deepEqual(page.sent.at(-1).body, { pass: teamPass, before: null });
  assert.equal(page.text("done"), "Sam Support can no longer see Alpha Racing.");
});
