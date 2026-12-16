// The members page (#434 B4, B9; #433 rulings 89 and 93): the person signs in with a passkey,
// picks one of the teams where they are the owner, an admin or an engineer, and the team's pass
// shows the team's live members and pending invitations to an owner or an admin, and to an
// engineer the pending invitations they made. Which of these the page shows is the service's
// answer, never the page's choice. Loaded after common.js.
//
// The web app links here with a team's id in the fragment: a hint of which team to offer first,
// and nothing more. It is taken out of the address bar at once. Neither pass is kept anywhere but
// in this page, for as long as the service takes it (five minutes; no storage).
"use strict";

const messages = {
  noPasskeys:
    "This browser cannot use a passkey. Sign in on a recent phone or computer, in its usual browser.",
  cancelled:
    "You were not signed in: the passkey was cancelled, or took too long. Press the button to try again.",
  notSignedIn: "That passkey could not sign you in. Press the button to try again.",
  pressAgain: "Press the button again to sign in.",
  notShown: "This team's members cannot be shown. Sign in again to go on.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

// The roles this page opens for; the service holds them too.
const opensFor = ["owner", "admin", "engineer"];

const hint = readHint();

// The team the web app named in the fragment, if it names one as an id; null otherwise.
function readHint() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const team = new URLSearchParams(fragment).get("team");
  return team !== null && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(team) ? team : null;
}

// An assertion's ceremony; begin names no account and is never refused but by the checks every
// route has.
async function open() {
  const answer = await post("/api/sign-in/begin", {});
  if (answer.status !== 200) {
    throw new Error("begin answered " + answer.status);
  }
  return { id: answer.body.ceremony, options: answer.body.options };
}

function failed() {
  show("opening", false);
  show("ready", false);
  problem(messages.unavailable);
  show("retry", true);
}

const keeper = keepCeremony({
  button: document.getElementById("sign-in"),
  open,
  ready() {
    show("opening", false);
    show("ready", true);
  },
  refused: failed,
  failed,
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: finish,
  messages,
});

// The answer to the ceremony: the account's pass and its teams. The page offers those where the
// account's role is one it opens for: straight on where there is one, else a list with the hinted
// team first.
async function finish(used, credential) {
  let answered;
  try {
    answered = await post("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  } catch {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (answered.status !== 200) {
    problem(answered.status === 400 ? messages.notSignedIn : messages.unavailable);
    return keeper.renew();
  }
  const { pass, teams } = answered.body;
  const offered = teams.filter((team) => opensFor.includes(team.role));
  show("ready", false);
  if (offered.length === 0) {
    show("no-team", true);
    return undefined;
  }
  if (offered.length === 1) {
    return read(pass, offered[0]);
  }
  list(pass, [...offered.filter((team) => team.id === hint), ...offered.filter((team) => team.id !== hint)]);
  return undefined;
}

// The teams offered, one button each; a press reads one.
function list(pass, teams) {
  const items = document.getElementById("team-list");
  items.replaceChildren();
  const buttons = [];
  for (const team of teams) {
    const name = document.createElement("strong");
    name.textContent = team.name;
    const role = document.createElement("span");
    role.className = "role";
    role.textContent = "as " + (roles[team.role] ?? team.role);
    const button = document.createElement("button");
    button.type = "button";
    button.append(name, " ", role);
    button.addEventListener("click", () => {
      for (const each of buttons) {
        each.disabled = true;
      }
      read(pass, team);
    });
    buttons.push(button);
    const item = document.createElement("li");
    item.append(button);
    items.append(item);
  }
  show("teams", true);
}

// The team's pass for the account's, then the team as that pass shows it.
async function read(pass, team) {
  show("teams", false);
  show("reading", true);
  problem(null);
  let answered;
  try {
    const picked = await post("/api/sign-in/team", { pass, team: team.id });
    answered = picked.status === 200 ? await post("/api/members/read", { pass: picked.body.pass }) : picked;
  } catch {
    answered = null;
  }
  show("reading", false);
  if (answered !== null && answered.status === 200) {
    showTeam(team.name, answered.body);
    return undefined;
  }
  problem(answered !== null && answered.status === 400 ? messages.notShown : messages.unavailable);
  return keeper.renew();
}

// A time as the person's own clock writes it, in an element that holds it as the service gave it.
function time(at) {
  const element = document.createElement("time");
  element.dateTime = at;
  element.textContent = new Date(at).toLocaleString();
  return element;
}

// A line under an entry, of text and times.
function line(...parts) {
  const element = document.createElement("span");
  element.className = "detail";
  element.append(...parts);
  return element;
}

function memberItem(member) {
  const name = document.createElement("strong");
  name.textContent = member.name;
  const item = document.createElement("li");
  item.append(name, ", ", roles[member.role] ?? member.role);
  if (member.scoped) {
    item.append(", scoped");
  }
  if (member.address !== null) {
    item.append(line(member.address));
  }
  if (member.supportReason !== null) {
    item.append(line("Support: " + member.supportReason));
  }
  if (member.endsAt !== null) {
    item.append(line("Ends ", time(member.endsAt)));
  }
  item.append(member.lastActive === null ? line("Not yet active in this team") : line("Last active ", time(member.lastActive)));
  if (member.lastRecovered !== null) {
    item.append(line("Account recovered by email ", time(member.lastRecovered)));
  }
  return item;
}

function invitationItem(invitation) {
  const address = document.createElement("strong");
  address.textContent = invitation.address;
  const item = document.createElement("li");
  item.append(address, " as " + (roles[invitation.role] ?? invitation.role));
  if (invitation.scoped) {
    item.append(", scoped");
  }
  if (invitation.person !== null) {
    item.append(line("For " + invitation.person));
  }
  if (invitation.invitedBy !== null) {
    item.append(line("Invited by " + invitation.invitedBy));
  }
  item.append(line("Expires ", time(invitation.expiresAt)));
  return item;
}

// The team as the service answered: an owner's or an admin's page has members; an engineer's has
// only the invitations they made.
function showTeam(name, page) {
  document.getElementById("team-name").textContent = name;
  document.getElementById("role").textContent = roles[page.role] ?? page.role;
  const hasMembers = Array.isArray(page.members);
  document.getElementById("members").replaceChildren(...(hasMembers ? page.members.map(memberItem) : []));
  show("members-part", hasMembers);
  document.getElementById("invitations-title").textContent = hasMembers ? "Pending invitations" : "Your pending invitations";
  document.getElementById("invitations").replaceChildren(...page.invitations.map(invitationItem));
  show("no-invitations", page.invitations.length === 0);
  show("team", true);
}

function start() {
  show("retry", false);
  problem(null);
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    return;
  }
  keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
start();
