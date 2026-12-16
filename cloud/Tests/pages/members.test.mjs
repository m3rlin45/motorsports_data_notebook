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
    },
    {
      invitation: "i-2",
      address: "kim@example.com",
      role: "viewer",
      scoped: true,
      person: null,
      invitedBy: null,
      expiresAt: "2026-12-20T12:00:00+00:00",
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
