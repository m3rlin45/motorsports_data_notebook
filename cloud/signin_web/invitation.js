// The invitation page (#434 B2; #433 rulings 88, 97 and 101): the fragment opens a ceremony for the
// invitation, and its answer accepts it. Where no account has the invitation's address, the
// browser saves a passkey and the person is enrolled; where one has (the service says so, and
// nothing else of the account), the person uses that account's passkey and it joins the team.
// A new account first declares its birth date and the country where it lives (#434 B7; #433,
// rulings 16, 94 and 95): the page checks them against the same rules as the service, says in
// plain words which one keeps the person out, and sends them with the passkey's answer, where the
// service checks them again and keeps them with the account. An account that exists is not asked.
// Loaded after common.js.
//
// The web app's page /invited, which the mailed link opens, sends the browser here with the
// invitation, its own PKCE challenge and its state in the fragment
// ("invitation=<team>.<token>&challenge=…&state=…"). Enrolled, the person is then signed in as
// sign-in.js does it: accept's answer holds the account's pass, and the team's pass, the code and
// the way back to the web app's /signed-in follow (backToApp). A link mailed before, opened here
// directly ("<team>.<token>"), and one that came without a usable challenge, accept only, as does
// an acceptance whose later steps fail: the page then says the passkey is saved, or the team
// joined, and links to the app, where the person signs in. Nothing undoes the acceptance.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the two requests below; the pass is kept in this page's memory
// alone and sent only to the two steps after.
"use strict";

const messages = {
  noLink:
    "This page opens from the link in your invitation. Open the link from your invitation again.",
  noPasskeys:
    "This browser cannot save a passkey. Open the link on a recent phone or computer, in its usual browser.",
  unusable:
    "This invitation link has already been used or has expired. Ask your team for a new invitation.",
  teamDeleting: "This team cannot be joined now.",
  cancelled:
    "The passkey was not saved: it was cancelled, or took too long. Press the button to try again.",
  notSaved: "The passkey could not be saved. Press the button to try again.",
  pressAgain: "Press the button again to save your passkey.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

// Where an account has the invitation's address: the same steps, with that account's passkey.
const withAccount = {
  cancelled:
    "The invitation was not accepted: the passkey was cancelled, or took too long. Press the button to try again.",
  notJoined:
    "That passkey could not accept the invitation. Use the passkey of your account at this address, then try again. If your address has changed since you were invited, ask for a new invitation to it. An account must also be old enough for the invitation: 13 for any team, 16 unless a parent or guardian has agreed, 18 to own a team.",
  pressAgain: "Press the button again to use your passkey.",
};

// Why a new account cannot join by the invitation, in plain words: the page's own check, before
// the passkey is made.
const declaring = {
  noBirthDate: "Enter your date of birth.",
  noCountry: "Choose the country where you live.",
  notOffered: "Inferno Racing is not offered where you live, so this invitation cannot be accepted.",
  underAccount: "You must be 13 or older to have an account on Inferno Racing, so this invitation cannot be accepted.",
  underOwner: "You must be 18 or older to own a team, and this invitation is to own one, so it cannot be accepted.",
  underConsent:
    "If you are under 16, you can join only when whoever invited you has said that a parent or guardian agrees, and this invitation does not say so. Ask them for a new invitation once a parent or guardian has agreed.",
};

// The ages that decide who may join (the service's Ages): 13 for an account, 16 to join without a
// guardian's consent, 18 to own a team.
const ages = { account: 13, withoutConsent: 16, owner: 18 };

// Every code of ISO 3166-1 (the service's Countries.Assigned), and those where the service is not
// offered (Countries.NotOffered, which says why for each): the EEA, the United Kingdom and
// Switzerland, each with every territory of its own that has a code of its own.
const countries = [
  "AD", "AE", "AF", "AG", "AI", "AL", "AM", "AO", "AQ", "AR", "AS", "AT", "AU", "AW", "AX", "AZ",
  "BA", "BB", "BD", "BE", "BF", "BG", "BH", "BI", "BJ", "BL", "BM", "BN", "BO", "BQ", "BR", "BS",
  "BT", "BV", "BW", "BY", "BZ", "CA", "CC", "CD", "CF", "CG", "CH", "CI", "CK", "CL", "CM", "CN",
  "CO", "CR", "CU", "CV", "CW", "CX", "CY", "CZ", "DE", "DJ", "DK", "DM", "DO", "DZ", "EC", "EE",
  "EG", "EH", "ER", "ES", "ET", "FI", "FJ", "FK", "FM", "FO", "FR", "GA", "GB", "GD", "GE", "GF",
  "GG", "GH", "GI", "GL", "GM", "GN", "GP", "GQ", "GR", "GS", "GT", "GU", "GW", "GY", "HK", "HM",
  "HN", "HR", "HT", "HU", "ID", "IE", "IL", "IM", "IN", "IO", "IQ", "IR", "IS", "IT", "JE", "JM",
  "JO", "JP", "KE", "KG", "KH", "KI", "KM", "KN", "KP", "KR", "KW", "KY", "KZ", "LA", "LB", "LC",
  "LI", "LK", "LR", "LS", "LT", "LU", "LV", "LY", "MA", "MC", "MD", "ME", "MF", "MG", "MH", "MK",
  "ML", "MM", "MN", "MO", "MP", "MQ", "MR", "MS", "MT", "MU", "MV", "MW", "MX", "MY", "MZ", "NA",
  "NC", "NE", "NF", "NG", "NI", "NL", "NO", "NP", "NR", "NU", "NZ", "OM", "PA", "PE", "PF", "PG",
  "PH", "PK", "PL", "PM", "PN", "PR", "PS", "PT", "PW", "PY", "QA", "RE", "RO", "RS", "RU", "RW",
  "SA", "SB", "SC", "SD", "SE", "SG", "SH", "SI", "SJ", "SK", "SL", "SM", "SN", "SO", "SR", "SS",
  "ST", "SV", "SX", "SY", "SZ", "TC", "TD", "TF", "TG", "TH", "TJ", "TK", "TL", "TM", "TN", "TO",
  "TR", "TT", "TV", "TW", "TZ", "UA", "UG", "UM", "US", "UY", "UZ", "VA", "VC", "VE", "VG", "VI",
  "VN", "VU", "WF", "WS", "YE", "YT", "ZA", "ZM", "ZW",
];
const notOffered = new Set([
  "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU", "IE", "IT", "LV",
  "LT", "LU", "MT", "NL", "PL", "PT", "RO", "SK", "SI", "ES", "SE", "IS", "LI", "NO", "GB", "CH",
  "FO", "GL", "AX", "GF", "GP", "MQ", "RE", "YT", "MF", "BL", "PM", "PF", "NC", "WF", "TF", "AW",
  "CW", "SX", "BQ", "SJ", "BV", "GG", "JE", "IM", "GI", "AI", "BM", "IO", "VG", "KY", "FK", "MS",
  "PN", "SH", "GS", "TC",
]);

// Today's date as the service has it, in UTC, as yyyy-mm-dd.
function today() {
  return new Date().toISOString().slice(0, 10);
}

// The day a person who is the given years old today was born at the latest (the service's
// Ages.BornBy): the same day of the month that many years before, the 28th of February for the
// 29th in a year that has none, so one born on the 29th is a year older on the 1st of March.
function bornBy(day, years) {
  const [year, month, date] = day.split("-").map(Number);
  const then = year - years;
  const leap = (then % 4 === 0 && then % 100 !== 0) || then % 400 === 0;
  const kept = month === 2 && date === 29 && !leap ? 28 : date;
  return [String(then).padStart(4, "0"), String(month).padStart(2, "0"), String(kept).padStart(2, "0")].join("-");
}

// Whether the text is a day of the calendar, as yyyy-mm-dd, from 1900 on and not after today.
function isBirthDate(text, day) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(text) || text < "1900-01-01" || text > day) {
    return false;
  }
  const [year, month, date] = text.split("-").map(Number);
  const read = new Date(Date.UTC(year, month - 1, date));
  return read.getUTCFullYear() === year && read.getUTCMonth() === month - 1 && read.getUTCDate() === date;
}

// Which rule keeps a new account out (a key of declaring), or null where it may join: the
// service's order, the country, then 13, then 18 for an owner's invitation, then 16 where the
// invitation carries no guardian's consent. Dates as yyyy-mm-dd compare as text.
function declarationRefusal(birthDate, country, role, guardianConsent, day) {
  if (!isBirthDate(birthDate, day)) {
    return "noBirthDate";
  }
  if (!countries.includes(country)) {
    return "noCountry";
  }
  if (notOffered.has(country)) {
    return "notOffered";
  }
  const isAtLeast = (years) => birthDate <= bornBy(day, years);
  if (!isAtLeast(ages.account)) {
    return "underAccount";
  }
  if (role === "owner" && !isAtLeast(ages.owner)) {
    return "underOwner";
  }
  if (!guardianConsent && !isAtLeast(ages.withoutConsent)) {
    return "underConsent";
  }
  return null;
}

// The country list, by its English names, once.
function fillCountries() {
  const select = document.getElementById("country");
  if (select.filled) {
    return;
  }
  select.filled = true;
  let names = null;
  try {
    names = new Intl.DisplayNames(["en"], { type: "region" });
  } catch {
    // A browser without it shows the codes.
  }
  const named = countries.map((code) => ({ code, name: names?.of(code) ?? code }));
  named.sort((a, b) => a.name.localeCompare(b.name, "en"));
  for (const { code, name } of named) {
    const option = document.createElement("option");
    option.value = code;
    option.textContent = name;
    select.append(option);
  }
  document.getElementById("birth-date").max = today();
}

// What the person declared, as the fields hold it.
function declaration() {
  return { birthDate: document.getElementById("birth-date").value, country: document.getElementById("country").value };
}

// What the page says while a ceremony of one kind or the other is held: keepCeremony reads the
// messages as it needs them.
const forNewAccount = { cancelled: messages.cancelled, pressAgain: messages.pressAgain };

function mode(hasAccount) {
  Object.assign(messages, hasAccount ? withAccount : forNewAccount);
  show("to-enrol", !hasAccount);
  show("declare", !hasAccount);
  show("to-sign-in", hasAccount);
  if (!hasAccount) {
    fillCountries();
  }
  document.getElementById("save").textContent = hasAccount ? "Use your passkey" : "Save a passkey";
}

const link = readLink();

// The team and the token, and the app's request (appRequest) where the web app sent one; null
// where the fragment holds no invitation. A fragment with parameters is the web app's; one
// without is a link mailed before, the invitation alone.
function readLink() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const given = fragment.includes("=") ? new URLSearchParams(fragment) : null;
  const invitation = given === null ? fragment : (given.get("invitation") ?? "");
  const dot = invitation.indexOf(".");
  if (dot <= 0 || dot === invitation.length - 1) {
    return null;
  }
  return {
    team: invitation.slice(0, dot),
    token: invitation.slice(dot + 1),
    request: given === null ? null : appRequest(given),
  };
}

// Whether the service said the invitation's team is being deleted (#433, ruling 107): it cannot be
// joined now, which the page says in place of its usual refusal.
let teamDeleting = false;

// A ceremony for the invitation, and what the page shows of it; null when it is refused.
async function open() {
  teamDeleting = false;
  const answer = await post("/api/invitation/open", { team: link.team, token: link.token });
  if (answer.status === 400) {
    return null;
  }
  if (answer.status === 200 && answer.body.teamDeleting === true) {
    teamDeleting = true;
    return null;
  }
  if (answer.status !== 200) {
    throw new Error("open answered " + answer.status);
  }
  const shown = answer.body;
  document.getElementById("team").textContent = shown.teamName;
  document.getElementById("role").textContent = roles[shown.role] ?? shown.role;
  document.getElementById("person").textContent = shown.personName;
  document.getElementById("address").textContent = shown.address;
  mode(shown.hasAccount === true);
  return {
    id: shown.ceremony,
    options: shown.options,
    hasAccount: shown.hasAccount === true,
    role: shown.role,
    guardianConsent: shown.guardianConsent === true,
  };
}

// A passkey the browser saved for an answer that was refused is not an account's: the browser is
// told so where it can be, so that it does not offer it at sign-in.
function forget(credential, options) {
  if (typeof PublicKeyCredential.signalUnknownCredential === "function") {
    PublicKeyCredential.signalUnknownCredential({ rpId: options.rp.id, credentialId: credential.id }).catch(() => {});
  }
}

const keeper = keepCeremony({
  button: document.getElementById("save"),
  open,
  ready() {
    show("opening", false);
    show("invited", true);
  },
  refused() {
    show("opening", false);
    show("invited", false);
    problem(teamDeleting ? messages.teamDeleting : messages.unusable);
  },
  failed() {
    show("opening", false);
    problem(messages.unavailable);
    show("retry", true);
  },
  // A new account's declaration, checked before the browser is called: nothing is awaited.
  check(ceremony) {
    if (ceremony.hasAccount) {
      return null;
    }
    const { birthDate, country } = declaration();
    const refusal = declarationRefusal(birthDate, country, ceremony.role, ceremony.guardianConsent, today());
    return refusal === null ? null : declaring[refusal];
  },
  ask(options, ceremony) {
    return ceremony.hasAccount
      ? navigator.credentials.get({ publicKey: requestOptions(options) })
      : navigator.credentials.create({ publicKey: creationOptions(options) });
  },
  answer: accept,
  messages,
});

// The answer to the ceremony: the invitation is accepted, or a fresh ceremony tells whether it is
// gone or the answer was not taken.
async function accept(used, credential) {
  let answered;
  try {
    answered = await post("/api/invitation/accept", {
      team: link.team,
      token: link.token,
      ceremony: used.id,
      credential: credentialJson(credential),
      ...(used.hasAccount ? {} : declaration()),
    });
  } catch {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (answered.status === 200) {
    show("invited", false);
    if (link.request !== null) {
      show("going", true);
      if ((await backToApp(answered.body.pass, answered.body.team, link.request)) === 200) {
        return undefined;
      }
      show("going", false);
    }
    return saved(used.hasAccount);
  }
  if (answered.status !== 400) {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (used.hasAccount) {
    // The account's own passkey, which the browser must keep offering: it is not reported.
    problem(withAccount.notJoined);
  } else {
    forget(credential, used.options);
    problem(messages.notSaved);
  }
  return keeper.renew();
}

// Accepted, and not signed in: the person signs in from the app.
async function saved(hasAccount) {
  const shown = hasAccount ? "joined" : "saved";
  show(shown, true);
  // Sign-in starts at the web app: the link goes there where the service says where it is,
  // and to this host's own sign-in page, which links to it, where it does not.
  const app = await webApp();
  if (app !== null) {
    document.getElementById(shown === "joined" ? "app-joined" : "app").href = app;
  }
}

function start() {
  show("retry", false);
  problem(null);
  if (link === null) {
    show("opening", false);
    problem(messages.noLink);
    return;
  }
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    return;
  }
  keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
start();
