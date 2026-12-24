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
// the way back to the web app's /signed-in follow (backToApp). When those later steps fail, the
// page says the passkey is saved or the team joined and links to the app to finish signing in.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the two requests below; the pass is kept in this page's memory
// alone and sent only to the two steps after.
"use strict";

const messages = {
  noLink:
    "Open the link from your invitation email.",
  noPasskeys:
    "This browser cannot save a passkey. Open the link in another browser or on another device.",
  unusable:
    "This invitation link is no longer valid. Ask your team for a new invitation.",
  teamDeleting: "This team is unavailable.",
  cancelled:
    "Passkey setup was canceled or timed out. Try again.",
  notSaved: "We couldn't save your passkey. Try again.",
  pressAgain: "Select Create passkey and join again.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
};

const withAccount = {
  cancelled:
    "Passkey verification was canceled or timed out. Try again.",
  notJoined:
    "We couldn't accept this invitation. Use a passkey for the invited email address. If your email address changed, ask for a new invitation. You must be at least 13 to join and 18 to own a team. Under 16, you need parent or guardian consent.",
  pressAgain: "Select Join team again.",
};

// Why a new account cannot join by the invitation, in plain words: the page's own check, before
// the passkey is made.
const declaring = {
  noBirthDate: "Enter your date of birth.",
  noCountry: "Choose the country where you live.",
  notOffered: "Inferno Racing is unavailable in your country.",
  underAccount: "You must be at least 13 to have an Inferno Racing account.",
  underOwner: "You must be at least 18 to accept an invitation to own a team.",
  underConsent:
    "Under 16, you need a parent or guardian's consent. Once you have it, ask for a new invitation confirming consent.",
};

const ages = { account: 13, withoutConsent: 16, owner: 18 };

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

function today() {
  return new Date().toISOString().slice(0, 10);
}

function bornBy(day, years) {
  const [year, month, date] = day.split("-").map(Number);
  const then = year - years;
  const leap = (then % 4 === 0 && then % 100 !== 0) || then % 400 === 0;
  const kept = month === 2 && date === 29 && !leap ? 28 : date;
  return [String(then).padStart(4, "0"), String(month).padStart(2, "0"), String(kept).padStart(2, "0")].join("-");
}

function isBirthDate(text, day) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(text) || text < "1900-01-01" || text > day) {
    return false;
  }
  const [year, month, date] = text.split("-").map(Number);
  const read = new Date(Date.UTC(year, month - 1, date));
  return read.getUTCFullYear() === year && read.getUTCMonth() === month - 1 && read.getUTCDate() === date;
}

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

function declaration() {
  return { birthDate: document.getElementById("birth-date").value, country: document.getElementById("country").value };
}

const forNewAccount = { cancelled: messages.cancelled, pressAgain: messages.pressAgain };

function mode(hasAccount) {
  Object.assign(messages, hasAccount ? withAccount : forNewAccount);
  show("declare", !hasAccount);
  if (!hasAccount) {
    fillCountries();
  }
  document.getElementById("save").textContent = hasAccount ? "Join team" : "Create passkey and join";
}

const link = readLink();

function readLink() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const given = new URLSearchParams(fragment);
  const invitation = given.get("invitation") ?? "";
  const request = appRequest(given);
  const parts = /^([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\.([A-Za-z0-9_-]{43})$/i.exec(invitation);
  if (given.size !== 3 || parts === null || request === null) {
    return null;
  }
  // The app generates unpadded base64url for a 32-byte challenge and a 16-byte state.
  if (!/[AEIMQUYcgkosw048]$/.test(request.challenge) || !/^[A-Za-z0-9_-]{21}[AQgw]$/.test(request.state)) {
    return null;
  }
  return { team: parts[1], token: parts[2], request };
}

let teamDeleting = false;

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
  return {
    id: shown.ceremony,
    options: shown.options,
    hasAccount: shown.hasAccount === true,
    role: shown.role,
    guardianConsent: shown.guardianConsent === true,
  };
}

function forget(credential, options) {
  if (typeof PublicKeyCredential.signalUnknownCredential === "function") {
    PublicKeyCredential.signalUnknownCredential({ rpId: options.rp.id, credentialId: credential.id }).catch(() => {});
  }
}

const keeper = keepCeremony({
  button: document.getElementById("save"),
  open,
  ready(ceremony) {
    mode(ceremony.hasAccount);
    show("opening", false);
    show("back-to-app", false);
    show("invited", true);
  },
  refused() {
    show("opening", false);
    show("invited", false);
    problem(teamDeleting ? messages.teamDeleting : messages.unusable);
    showAppLink("back-to-app");
  },
  failed() {
    show("opening", false);
    problem(messages.unavailable);
    show("retry", true);
  },
  check(ceremony) {
    if (ceremony.hasAccount) {
      return null;
    }
    const { birthDate, country } = declaration();
    const refusal = declarationRefusal(birthDate, country, ceremony.role, ceremony.guardianConsent, today());
    return refusal === null ? null : declaring[refusal];
  },
  isAssertion: (ceremony) => ceremony.hasAccount,
  ask(options) {
    return navigator.credentials.create({ publicKey: creationOptions(options) });
  },
  answer: accept,
  messages,
});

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
    show("going", true);
    if ((await backToApp(answered.body.pass, answered.body.team, link.request)) === 200) {
      return undefined;
    }
    show("going", false);
    return saved(used.hasAccount);
  }
  const protection = protectionFailure(answered);
  if (protection !== null) {
    keeper.reset();
    show("invited", false);
    problem(protection);
    if (answered.body.error === "protection-not-applied") {
      if (!used.hasAccount) {
        forget(credential, used.options);
      }
      show("retry", true);
    } else {
      await showAppLink("back-to-app");
    }
    return undefined;
  }
  if (answered.status !== 400) {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (used.hasAccount) {
    problem(withAccount.notJoined);
  } else {
    forget(credential, used.options);
    problem(messages.notSaved);
  }
  return keeper.renew();
}

async function saved(hasAccount) {
  const shown = hasAccount ? "joined" : "saved";
  show(shown, true);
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
    showAppLink("back-to-app");
    return;
  }
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    showAppLink("back-to-app");
    return;
  }
  keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
start();
