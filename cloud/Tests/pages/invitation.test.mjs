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
      value: "",
      children: [],
      append(child) {
        this.children.push(child);
      },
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
function load({
  hash = "",
  answers = {},
  create = async () => credential,
  get = async () => assertion,
  signalled = [],
  birthDate = adult.birthDate,
  country = adult.country,
  now = Date.now(),
} = {}) {
  const found = elements(read("invitation.html"));
  // What the person declared, as a new account's fields hold it when the button is pressed.
  found.get("birth-date").value = birthDate;
  found.get("country").value = country;
  // The page's clock: Date as it is, but for what now is.
  class PageDate extends Date {
    constructor(...given) {
      super(...(given.length === 0 ? [now] : given));
    }

    static now() {
      return now;
    }
  }
  const sent = [];
  const replaced = [];
  const went = [];
  const context = {
    atob,
    btoa,
    URL,
    URLSearchParams,
    console,
    Date: PageDate,
    Intl,
    // Timers are not run: a ceremony's renewal is minutes away and not what is tested here.
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      createElement: (tag) => ({ tag, value: "", textContent: "" }),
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
    context,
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
const state = "S".repeat(21) + "w";
const pass = "P".repeat(42) + "A";
const teamPass = "Q".repeat(42) + "A";
const code = "K".repeat(42) + "A";
const returnTo = "https://staging.inferno.racing/signed-in";

// A made-up adult's declaration, living where the service is offered.
const adult = { birthDate: "1985-07-21", country: "JP" };

const options = { rp: { id: "auth.staging.inferno.racing" }, challenge: "AAAA", user: { id: "AAAA", name: "ada@example.com", displayName: "Ada Owner" } };
const opened = { ceremony: "c-1", options, teamName: "Alpha Racing", role: "owner", address: "ada@example.com", personName: "Ada Owner", guardianConsent: false, hasAccount: false };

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
  assert.equal(page.shown("declare"), true);
  assert.equal(page.text("team"), "Alpha Racing");

  page.press();
  await settle();

  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/sign-in/team", "/api/sign-in/code"]);
  // A new account's answer goes with what it declared.
  assert.deepEqual(page.sent[1].body, { team, token, ceremony: "c-1", credential: credential.toJSON(), ...adult });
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

for (const [what, hash] of [
  ["the old direct invitation fragment", `#${invitation}`],
  ["the invitation alone", "#" + new URLSearchParams({ invitation }).toString()],
  ["a challenge that is not 32 bytes", fromTheApp({ challenge: challenge.slice(1) })],
  ["a challenge with a letter base64url has not", fromTheApp({ challenge: challenge.slice(1) + "+" })],
  ["a noncanonical challenge", fromTheApp({ challenge: "C".repeat(43) })],
  ["no state", "#" + new URLSearchParams({ invitation, challenge }).toString()],
  ["an empty state", fromTheApp({ state: "" })],
  ["a state that is not 16 bytes", fromTheApp({ state: state.slice(1) })],
  ["a noncanonical state", fromTheApp({ state: "S".repeat(22) })],
  ["two challenges", `${fromTheApp()}&challenge=${challenge}`],
  ["an unexpected parameter", fromTheApp({ extra: "ignored" })],
  ["an invalid team ID", fromTheApp({ invitation: `wrong-team.${token}` })],
  ["an invalid token", fromTheApp({ invitation: `${team}.short` })],
]) {
  test(`the invitation with ${what} asks for the original link without opening it`, async () => {
    const page = load({ hash, answers: service() });
    await settle();
    page.press();
    await settle();

    assert.deepEqual(page.replaced, ["/invitation"]);
    assert.deepEqual(paths(page), ["/api/web-app"]);
    assert.deepEqual(page.sent[0].body, {});
    assert.deepEqual(page.went, []);
    assert.equal(page.shown("invited"), false);
    assert.equal(page.shown("problem"), true);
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

  assert.match(page.text("problem"), /couldn't save your passkey/);
  assert.equal(page.shown("saved"), false);
  assert.equal(page.shown("going"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/invitation/open"]);
  assert.deepEqual(page.went, []);
});

test("an invitation that cannot be accepted says so, whatever the web app sent beside it", async () => {
  const page = load({ hash: fromTheApp(), answers: service({ "/api/invitation/open": answer(400) }) });
  await settle();

  assert.match(page.text("problem"), /invitation link is no longer valid/);
  assert.equal(page.shown("invited"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/web-app"]);
  assert.equal(page.found.get("back-to-app").href, "https://staging.inferno.racing");
});

test("a fragment with no invitation offers a return to the app and sends no invitation data", async () => {
  for (const hash of ["", "#", "#.", `#${team}.`, `#.${token}`, "#" + new URLSearchParams({ challenge, state }).toString(), fromTheApp({ invitation: "" })]) {
    const page = load({ hash, answers: service() });
    await settle();

    assert.deepEqual(paths(page), ["/api/web-app"], hash);
    assert.deepEqual(page.sent[0].body, {}, hash);
    assert.equal(page.found.get("back-to-app").href, "https://staging.inferno.racing", hash);
    assert.match(page.text("problem"), /Open the link from your invitation email/, hash);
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
  // An account that exists is not asked (#433, ruling 94).
  assert.equal(page.shown("declare"), false);
  assert.equal(page.text("save"), "Join with your passkey");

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

test("joining with an existing account stands if the app sign-in code is refused", async () => {
  const page = load({ hash: fromTheApp(), answers: withAccount({ "/api/sign-in/code": answer(400) }) });
  await settle();
  page.press();
  await settle();

  assert.equal(page.shown("joined"), true);
  assert.equal(page.shown("saved"), false);
  assert.equal(page.found.get("app-joined").href, "https://staging.inferno.racing");
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/sign-in/team", "/api/sign-in/code", "/api/web-app"]);
});

test("an account's passkey the service refuses is not reported to the browser as unknown: the account keeps it", async () => {
  const signalled = [];
  const page = load({ hash: fromTheApp(), answers: withAccount({ "/api/invitation/accept": answer(400) }), signalled });
  await settle();
  page.press();
  await settle();

  assert.match(page.text("problem"), /couldn't accept this invitation/);
  assert.match(page.text("problem"), /If your email address changed, ask for a new invitation\./);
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
  assert.equal(page.text("save"), "Create passkey and join");
  page.press();
  await settle();

  assert.equal(page.shown("to-sign-in"), true);
  assert.equal(page.shown("to-enrol"), false);
  assert.equal(page.shown("declare"), false);
  assert.equal(page.text("save"), "Join with your passkey");
});

// --- A new account's birth date and country (#434 B7; #433, rulings 16, 94 and 95) ------------

// The page's words for each rule, read from its own context.
const declaring = (page) => vm.runInContext("declaring", page.context);

// The service's answers to an invitation of the role, carrying a guardian's consent or not.
const invitedAs = (role, guardianConsent) =>
  service({
    "/api/invitation/open": answer(200, { ...opened, role, guardianConsent }),
  });

// The page pressed with a declaration, at a time: what it said, and whether a passkey was asked.
async function declared({ birthDate, country = "JP", role = "driver", guardianConsent = false, now = Date.UTC(2026, 6, 1, 12) }) {
  let created = 0;
  const page = load({
    hash: fromTheApp(),
    answers: invitedAs(role, guardianConsent),
    birthDate,
    country,
    now,
    create: async () => (created++, credential),
  });
  await settle();
  page.press();
  await settle();
  return { page, created, accepted: paths(page).includes("/api/invitation/accept") };
}

// Refused by the page: no passkey asked, nothing sent, the rule in plain words, and the button
// left to press again once the person has corrected a mistake.
async function refusedFor(rule, given) {
  const { page, created, accepted } = await declared(given);
  assert.equal(created, 0, JSON.stringify(given) + ": a passkey was asked");
  assert.equal(accepted, false);
  assert.equal(page.text("problem"), declaring(page)[rule], JSON.stringify(given));
  assert.equal(page.found.get("save").disabled, false);
}

async function taken(given) {
  const { page, created, accepted } = await declared(given);
  assert.equal(created, 1, JSON.stringify(given) + ": no passkey was asked (" + page.text("problem") + ")");
  assert.equal(accepted, true);
}

test("the country list is every code, named in English and in their order, and the date can be no later than today (UTC)", async () => {
  const page = load({ hash: fromTheApp(), answers: service(), now: Date.UTC(2026, 1, 28, 23, 30) });
  await settle();

  const listed = page.found.get("country").children;
  assert.equal(listed.length, 249);
  assert.equal(new Set(listed.map((option) => option.value)).size, 249);
  assert.equal(listed.find((option) => option.value === "JP").textContent, "Japan");
  const names = listed.map((option) => option.textContent);
  assert.deepEqual(names, [...names].sort((a, b) => a.localeCompare(b, "en")));
  assert.equal(page.found.get("birth-date").max, "2026-02-28");
});

test("a date of birth that is missing, not a day, before 1900 or after today is asked for again", async () => {
  const now = Date.UTC(2026, 6, 1, 12);
  for (const birthDate of ["", "1985-02-30", "1985-13-01", "85-07-21", "1899-12-31", "2026-07-02"]) {
    await refusedFor("noBirthDate", { birthDate, now });
  }
  await taken({ birthDate: "1900-01-01", now });
});

test("a country not chosen, or a code ISO 3166-1 does not assign, is asked for again", async () => {
  for (const country of ["", "jp", "UK", "EU", "XK", "ZZ"]) {
    await refusedFor("noCountry", { birthDate: adult.birthDate, country });
  }
});

test("a country where the service is unavailable is refused and a supported country is taken", async () => {
  await refusedFor("notOffered", { birthDate: adult.birthDate, country: "DE" });
  await taken({ birthDate: adult.birthDate, country: "JP" });
});

// The service's birthday cases from DeclareAgeTests, by the page's clock in UTC.
const onTheDay = [
  // 13, for any invitation (a guardian's consent given, so that 16 does not decide).
  { rule: "underAccount", birthDate: "2013-07-01", guardianConsent: true, before: Date.UTC(2026, 5, 30, 23, 59), on: Date.UTC(2026, 6, 1, 0, 0) },
  // Born on the 29th of February: 13 on the 1st of March of a year without one.
  { rule: "underAccount", birthDate: "2012-02-29", guardianConsent: true, before: Date.UTC(2025, 1, 28, 12), on: Date.UTC(2025, 2, 1, 0, 0) },
  // 16, by an invitation that carries no guardian's consent.
  { rule: "underConsent", birthDate: "2010-07-01", before: Date.UTC(2026, 5, 30, 12), on: Date.UTC(2026, 6, 1, 0, 0) },
  // Born on the 29th of February: 16 on the 29th in a year that has one.
  { rule: "underConsent", birthDate: "2008-02-29", role: "viewer", before: Date.UTC(2024, 1, 28, 12), on: Date.UTC(2024, 1, 29, 0, 0) },
  // 18, by an owner's invitation.
  { rule: "underOwner", birthDate: "2008-07-01", role: "owner", before: Date.UTC(2026, 5, 30, 12), on: Date.UTC(2026, 6, 1, 0, 0) },
  // Born on the 29th of February: 18 on the 1st of March of a year without one.
  { rule: "underOwner", birthDate: "2008-02-29", role: "owner", before: Date.UTC(2026, 1, 28, 23, 59), on: Date.UTC(2026, 2, 1, 0, 0) },
];

for (const { rule, birthDate, role = "driver", guardianConsent = false, before, on } of onTheDay) {
  test(rule + ": born " + birthDate + ", refused the day before and taken on the day", async () => {
    await refusedFor(rule, { birthDate, role, guardianConsent, now: before });
    await taken({ birthDate, role, guardianConsent, now: on });
  });
}

test("under 16, a guardian's consent lets a member join, and never an owner", async () => {
  const now = Date.UTC(2026, 6, 1, 12);
  await taken({ birthDate: "2012-01-01", guardianConsent: true, now });
  await refusedFor("underConsent", { birthDate: "2012-01-01", guardianConsent: false, now });
  await refusedFor("underOwner", { birthDate: "2009-01-01", role: "owner", guardianConsent: false, now });
});

test("corrected after a refusal, the declaration is taken by the next press", async () => {
  const page = load({ hash: fromTheApp(), answers: service(), birthDate: "2020-01-01" });
  await settle();
  page.press();
  await settle();
  assert.equal(page.text("problem"), declaring(page).underAccount);

  page.found.get("birth-date").value = adult.birthDate;
  page.press();
  await settle();

  assert.equal(page.shown("problem"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/invitation/accept", "/api/sign-in/team", "/api/sign-in/code"]);
  assert.deepEqual(page.sent[1].body, { team, token, ceremony: "c-1", credential: credential.toJSON(), ...adult });
});

test("an age's day is the service's (Ages.BornBy): the same day of the month, the 28th of February for the 29th in a year with none", () => {
  const page = load();
  const bornBy = (today, years) => vm.runInContext("bornBy", page.context)(today, years);
  assert.equal(bornBy("2026-07-01", 13), "2013-07-01");
  assert.equal(bornBy("2025-02-28", 13), "2012-02-28");
  assert.equal(bornBy("2028-02-29", 13), "2015-02-28");
  assert.equal(bornBy("2024-02-29", 16), "2008-02-29");
  assert.equal(bornBy("2026-03-01", 18), "2008-03-01");
});

test("an invitation of a team being deleted says the team cannot be joined now, and offers a return to the app", async () => {
  const page = load({ hash: fromTheApp(), answers: service({ "/api/invitation/open": answer(200, { teamDeleting: true }) }) });
  await settle();

  assert.equal(page.text("problem"), "This team is unavailable.");
  assert.equal(page.shown("problem"), true);
  assert.equal(page.shown("invited"), false);
  assert.deepEqual(paths(page), ["/api/invitation/open", "/api/web-app"]);
  assert.equal(page.found.get("back-to-app").href, "https://staging.inferno.racing");
});
