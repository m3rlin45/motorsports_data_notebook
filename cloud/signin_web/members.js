// The members page (#434 B4, B9; #433 rulings 89 and 93): the person signs in with a passkey,
// picks one of the teams where they are the owner, an admin or an engineer, and the team's pass
// shows the team's live members and pending invitations to an owner or an admin, and to an
// engineer the pending invitations they made; and each of them invites someone by mail, as their
// role lets them. An owner or an admin is shown the team's audit log too, when they ask for it.
// Which of these the page shows is the service's answer, never the page's choice.
// Loaded after common.js.
//
// The web app links here with a team's id in the fragment: a hint of which team to offer first,
// and nothing more. It is taken out of the address bar at once. Neither pass is kept anywhere but
// in this page, for as long as the service takes it (five minutes; no storage): the team's pass is
// what a step on the team is sent with, and the team is read again with it after each step.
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
  notDone: "That was not done. Sign in again to see the team as it is now and go on.",
  notNow: "That invitation cannot be sent now, and nothing was sent. The team's invitations for today may be used up: try again tomorrow.",
};

// The roles this page opens for; the service holds them too.
const opensFor = ["owner", "admin", "engineer"];

// A member none of whose sign-ins to the team is left: one never signed in, or one whose last
// ended so long ago that the job runner has deleted it, which it does as long after the end as
// this says (SystemDatabase.SignInKept, which a test holds this to). Both are true of it; the
// page cannot tell the two apart, so it says what is true of either.
const notActive = "Not active in the last 30 days";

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

// An assertion's ceremony (openSignIn, common.js): busy where the instance's limit on begins
// turned it away.
const open = openSignIn;

function failed(error) {
  show("opening", false);
  show("ready", false);
  problem(beginFailure(error, messages.unavailable));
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
  // The teams being deleted come apart, and are none where the answer has no list of them.
  const { pass, teams, deleting = [] } = answered.body;
  const offered = teams.filter((team) => opensFor.includes(team.role));
  show("ready", false);
  if (offered.length === 0 && deleting.length === 0) {
    show("no-team", true);
    return undefined;
  }
  if (offered.length === 1 && deleting.length === 0) {
    return read(pass, offered[0]);
  }
  list(pass, [...offered.filter((team) => team.id === hint), ...offered.filter((team) => team.id !== hint)], deleting);
  return undefined;
}

// The teams offered, one button each; a press reads one. A team being deleted is shown under them
// with what is happening to it, as the sign-in page shows it, and cannot be read: its owner is
// sent to the account page, where it can be restored.
function list(pass, teams, deleting) {
  const items = document.getElementById("team-list");
  items.replaceChildren();
  show("teams-question", teams.length > 0);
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
  for (const team of deleting) {
    const name = document.createElement("strong");
    name.textContent = team.name;
    const item = document.createElement("li");
    item.className = "deleting";
    if (team.own) {
      const link = document.createElement("a");
      link.href = "/account";
      link.textContent = "Restore it on your account page.";
      item.append(name, ": you are deleting it. ", link);
    } else {
      item.append(name, ": being deleted by its owner.");
    }
    items.append(item);
  }
  show("teams", true);
}

// The team's pass for the account's, kept for the steps on the team, then the team as that pass
// shows it.
async function read(pass, team) {
  show("teams", false);
  show("reading", true);
  problem(null);
  let picked;
  try {
    picked = await post("/api/sign-in/team", { pass, team: team.id });
  } catch {
    picked = null;
  }
  if (picked === null || picked.status !== 200) {
    show("reading", false);
    return lost(picked !== null && picked.status === 400 ? messages.notShown : messages.unavailable);
  }
  keep(picked.body.pass, team);
  return reread();
}

// --- Steps on the team: what every step that changes the team shares ---

// How long the service takes a team's pass, and how near its end a step is no longer sent.
const passLasts = 5 * 60 * 1000;
const passMargin = 15 * 1000;

// The team shown and its pass, in this page's memory alone (no storage), for as long as the
// service takes the pass: the pass, when it was given, and the team as the account's teams named
// it. Null until a team is read, and again once it is lost.
let opened = null;

// The question open in an entry, as the function that closes it; null where none is. One at a time.
let closeQuestion = null;

function keep(pass, team) {
  opened = { pass, takenAt: Date.now(), team };
  audit = null;
}

// Whether the team's pass is at its end, or past it: no step is sent with it then.
function timedOut() {
  return opened === null || Date.now() - opened.takenAt >= passLasts - passMargin;
}

// A small button of an entry; `second` for the one that leaves things as they are.
function stepButton(label, pressed, second = false) {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = label;
  if (second) {
    button.className = "second";
  }
  button.addEventListener("click", pressed);
  return button;
}

// Nothing is done on one press: the entry asks once more, in the page and not in a dialog. Into
// the entry go the words (who, and what will happen; put in as text), a button labelled `doIt`
// and one that leaves it, which has the focus. Opening a question closes any other. Pressed, the
// first turns both off and runs `act` (a step, as `change` runs one), after which the team is
// shown afresh or taken off the page.
function ask(entry, words, doIt, act) {
  if (closeQuestion !== null) {
    closeQuestion();
  }
  const question = document.createElement("div");
  question.className = "question";
  const text = document.createElement("p");
  text.textContent = words;
  const close = () => {
    question.remove();
    if (closeQuestion === close) {
      closeQuestion = null;
    }
  };
  const yes = stepButton(doIt, async () => {
    yes.disabled = true;
    no.disabled = true;
    closeQuestion = null;
    await act();
  });
  const no = stepButton("Leave it", close, true);
  question.append(text, yes, no);
  entry.append(question);
  closeQuestion = close;
  no.focus();
}

// A step on the team: `body` sent to `path` with the kept pass, then the team read again with the
// same pass and shown afresh, `done` said above it. Where the service refuses the step, or the
// pass is at its end (the step is not sent then), the team is taken off the page and the person
// asked to sign in again, without saying which: the service does not say why it refuses. An
// answer the step has words of its own for (`said`, by status) is said, and the team read again.
// With `refusedRereads`, a refusal reads the team again instead, saying nothing done: for a step
// whose refusal can mean it was done already (support whose time ran out, or that someone else
// ended), the team as it is now is the answer; a pass at its end is then found by that read.
async function change(path, body, done, said = {}, refusedRereads = false) {
  problem(null);
  note(null);
  if (timedOut()) {
    return lost(messages.notDone);
  }
  let answered;
  try {
    answered = await post(path, { ...body, pass: opened.pass });
  } catch {
    answered = null;
  }
  if (answered !== null && answered.status === 400) {
    if (refusedRereads) {
      await reread();
      return undefined;
    }
    return lost(messages.notDone);
  }
  if (answered === null || answered.status !== 200) {
    problem((answered !== null && said[answered.status]) || messages.unavailable);
    return reread();
  }
  if (await reread()) {
    note(done);
  }
  return undefined;
}

// The team read with the kept pass: when it is first shown, and again after every step. Whether
// it is shown.
async function reread() {
  show("reading", true);
  let answered;
  try {
    answered = await post("/api/members/read", { pass: opened.pass });
  } catch {
    answered = null;
  }
  show("reading", false);
  if (answered !== null && answered.status === 200) {
    closeQuestion = null;
    showTeam(opened.team.name, answered.body);
    return true;
  }
  lost(answered !== null && answered.status === 400 ? messages.notShown : messages.unavailable);
  return false;
}

// The team can no longer be shown: it is taken off the page, its pass forgotten, and the
// person asked to sign in again.
function lost(message) {
  opened = null;
  closeQuestion = null;
  audit = null;
  show("team", false);
  note(null);
  problem(message);
  return keeper.renew();
}

// What a step did, said above the team as it is shown afresh.
function note(text) {
  const element = document.getElementById("done");
  element.textContent = text ?? "";
  element.hidden = text === null;
}

// --- End of what the steps share ---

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

function memberItem(member, role) {
  if (member.supportReason !== null) {
    return supportItem(member, role);
  }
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
  if (member.endsAt !== null) {
    item.append(line("Ends ", time(member.endsAt)));
  }
  item.append(member.lastActive === null ? line(notActive) : line("Last active ", time(member.lastActive)));
  if (member.lastRecovered !== null) {
    item.append(line("Account recovered by email ", time(member.lastRecovered)));
  }
  if (mayRemove(role, member)) {
    item.append(removeButton(item, member));
  }
  if (mayChangeRole(role, member)) {
    item.append(roleButton(item, member, role));
  }
  if (mayHandOver(role, member)) {
    item.append(handOverButton(item, member));
  }
  return item;
}

function invitationItem(invitation) {
  const address = document.createElement("strong");
  address.textContent = invitation.address;
  const item = document.createElement("li");
  item.append(address, " as " + (roles[invitation.role] ?? invitation.role));
  // Its two marks, so that whoever replaces or revokes it sees what it carried.
  if (invitation.scoped) {
    item.append(", scoped");
  }
  if (invitation.guardianConsent === true) {
    item.append(", under 16 with a parent or guardian agreeing");
  }
  if (invitation.person !== null) {
    item.append(line("For " + invitation.person));
  }
  if (invitation.invitedBy !== null) {
    item.append(line("Invited by " + invitation.invitedBy));
  }
  item.append(line("Expires ", time(invitation.expiresAt)));
  if (invitation.mayRevoke === true) {
    item.append(revokeButton(item, invitation));
  }
  return item;
}

// --- Inferno Racing support (#434 B9) ---

// What a grant is held to, as the service holds it (SupportGrants; MembersPageRulesTests holds the
// two equal): a reason of 10 to 500 characters, and 1 to 72 hours, 24 offered first.
const supportRules = { reasonLeast: 10, reasonMost: 500, hoursMost: 72, hoursUsual: 24 };

// A support membership, labelled from the membership itself (its reason, and whether the operator
// opened it), never from its person's name, which the web server can write; and named by the
// support list, or by that person's name only where the list has no row for the account:
// "Inferno Racing support: <name>. Why: <reason>. Ends <time>." The button ends it now, as a
// removal. A break-glass, which the operator opened without the team's consent, says so, and has
// no button: only Inferno Racing ends it, and the service refuses its removal.
function supportItem(member, role) {
  const who = member.supportName ?? member.name;
  const label = document.createElement("strong");
  label.textContent = member.byOperator
    ? "Inferno Racing support: " + who + ", let in by Inferno Racing without your team's consent."
    : "Inferno Racing support: " + who + ".";
  const item = document.createElement("li");
  item.className = "support";
  // The reason as the team wrote it, with a full stop unless it ends in one of its own.
  item.append(label, " Why: " + member.supportReason + (/[.!?]$/.test(member.supportReason) ? "" : "."));
  if (member.endsAt !== null) {
    item.append(" Ends ", time(member.endsAt), ".");
  }
  if (member.address !== null) {
    item.append(line(member.address));
  }
  item.append(member.lastActive === null ? line(notActive) : line("Last active ", time(member.lastActive)));
  if (member.byOperator) {
    item.append(line("Only Inferno Racing can end it."));
  } else if (mayRemove(role, member)) {
    item.append(endSupportButton(item, member, who));
  }
  return item;
}

// The button that ends support now, in its own entry: the removal, asked once more. Support that
// has ended already, or that someone else ended, is no error for whoever pressed it: the team is
// read again and shown as it is.
function endSupportButton(item, member, who) {
  const team = opened?.team.name ?? "the team";
  const words = "End " + who + "'s access to " + team + " now? Their sign-ins to the team end at once.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("End now", () =>
      ask(item, words, "End it now", () =>
        change("/api/members/remove", { membership: member.membership }, who + " can no longer see " + team + ".", {}, true)
      )
    )
  );
  return actions;
}

// Letting Inferno Racing support in, for an owner or an admin, whose page has the support list: a
// person picked from it, what they are to look at, and for how long; then a question that names
// them, the team and the end, before anything is sent.
function showSupport(page) {
  const entry = document.getElementById("support-entry");
  const listed = Array.isArray(page.supportPeople) ? page.supportPeople : null;
  show("support-part", listed !== null);
  if (listed === null) {
    entry.replaceChildren();
    return;
  }
  const begin = () => {
    if (listed.length === 0) {
      const none = document.createElement("p");
      none.textContent = "Nobody from Inferno Racing can be let in now.";
      entry.replaceChildren(none);
      return;
    }
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(stepButton("Let Inferno Racing support in", form));
    entry.replaceChildren(actions);
  };
  const field = (label, control) => {
    const element = document.createElement("label");
    element.append(label, control);
    return element;
  };
  const form = () => {
    problem(null);
    note(null);
    const who = document.createElement("select");
    who.id = "support-who";
    who.append(
      ...listed.map((each) => {
        const option = document.createElement("option");
        option.textContent = each.name;
        option.value = each.id;
        return option;
      })
    );
    const reason = document.createElement("textarea");
    reason.id = "support-reason";
    reason.rows = 3;
    const hours = document.createElement("input");
    hours.type = "number";
    hours.id = "support-hours";
    hours.min = "1";
    hours.max = String(supportRules.hoursMost);
    hours.step = "1";
    hours.value = String(supportRules.hoursUsual);
    const missing = document.createElement("p");
    missing.className = "problem";
    missing.hidden = true;
    const asking = document.createElement("div");
    asking.className = "asking";
    asking.append(
      field("Who", who),
      field("What they are to look at", reason),
      field("For how long (hours)", hours),
      missing
    );
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(
      stepButton("Go on", () => {
        const said = reason.value.trim();
        const given = Number(hours.value);
        // Counted in characters, as the service and the table count them (a UTF-16 length counts
        // some characters twice); and none a reader cannot see, which the service refuses.
        const length = [...said].length;
        if (length < supportRules.reasonLeast || length > supportRules.reasonMost) {
          missing.textContent =
            "Say what they are to look at, in " + supportRules.reasonLeast + " to " + supportRules.reasonMost + " characters.";
          missing.hidden = false;
          return;
        }
        if (/[\p{Cc}\p{Cf}]/u.test(said)) {
          missing.textContent = "Write it in plain words: it holds a character that cannot be seen.";
          missing.hidden = false;
          return;
        }
        if (!Number.isInteger(given) || given < 1 || given > supportRules.hoursMost) {
          missing.textContent = "Give a whole number of hours, from 1 to " + supportRules.hoursMost + ".";
          missing.hidden = false;
          return;
        }
        missing.hidden = true;
        const person = listed.find((each) => each.id === who.value);
        const team = opened?.team.name ?? "the team";
        const until = new Date(Date.now() + given * 60 * 60 * 1000).toLocaleString();
        ask(entry, "Let " + person.name + " see " + team + " until " + until + "?", "Let them in", () =>
          change(
            "/api/members/support/grant",
            { supportPerson: person.id, reason: said, hours: given },
            person.name + " can see " + team + " until the time shown below. Nobody was mailed: tell them yourself."
          )
        );
      }),
      stepButton("Leave it", begin, true)
    );
    entry.replaceChildren(asking, actions);
    who.focus();
  };
  begin();
}

// --- Revoking an invitation ---

// The button that begins a revocation, in the invitation's own entry, where the service said the
// reader may (it decides; the page only spares a useless button). Its press asks once more.
function revokeButton(item, invitation) {
  const role = roles[invitation.role] ?? invitation.role;
  const person = invitation.person === null ? "" : ", for " + invitation.person;
  const words =
    "Revoke the invitation to " + invitation.address + " as " + role + person + "? " +
    "The link in its email will no longer open anything, and nobody can join this team with it.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("Revoke", () =>
      ask(item, words, "Revoke the invitation", () =>
        change(
          "/api/members/invitation/revoke",
          { invitation: invitation.invitation },
          "The invitation to " + invitation.address + " is revoked."
        )
      )
    )
  );
  return actions;
}

// --- Removing a member ---

// Whom the reader's role may remove (ruling 91): the owner anyone but the owner, an admin an
// engineer, a driver or a viewer. The service decides; the page only spares a useless button.
function mayRemove(role, member) {
  if (member.role === "owner") {
    return false;
  }
  return role === "owner" || (role === "admin" && ["engineer", "driver", "viewer"].includes(member.role));
}

// The button that begins a removal, in the member's own entry. Its press asks once more, naming
// the person, their address and the team, and what happens to them.
function removeButton(item, member) {
  const whom = member.address === null ? member.name : member.name + " (" + member.address + ")";
  const team = opened?.team.name ?? "the team";
  const words =
    "Remove " + whom + " from " + team + "? Their sign-ins to the team end at once, and the team's pending " +
    "invitations to them, and those they sent to others, are revoked. Their account stays theirs, and they can " +
    "be invited again.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("Remove", () =>
      ask(item, words, "Remove " + member.name, () =>
        change("/api/members/remove", { membership: member.membership }, member.name + " is removed.")
      )
    )
  );
  return actions;
}

// --- Changing a member's role ---

// The roles a member may be given here: a new owner comes by the hand-over alone.
const rolesToGive = ["admin", "engineer", "driver", "viewer"];

// The roles a member of each role may invite someone to be, as the service holds it (#433, ruling
// 104; MembersPageRulesTests holds the two equal), and in words: a member whose role is lowered loses the pending invitations they made that
// the new role could not have made.
const rolesInvitedBy = { owner: rolesToGive, admin: rolesToGive, engineer: ["driver", "viewer"] };
const invitesInWords = {
  engineer: "an engineer invites drivers and viewers alone",
  driver: "a driver invites nobody",
  viewer: "a viewer invites nobody",
};
const invitedBy = (role) => rolesInvitedBy[role] ?? [];

// Whether the reader may change the member's role, as the service holds it (#433, ruling 91): the
// owner, every member's but the owner's own and a support membership's; an admin, an engineer's, a
// driver's or a viewer's. The service decides; the page only spares a useless button. A member
// whose account is gone has no address to name, and is not offered.
function mayChangeRole(reader, member) {
  if (member.role === "owner" || member.supportReason !== null || member.address === null) {
    return false;
  }
  return reader === "owner" || (reader === "admin" && ["engineer", "driver", "viewer"].includes(member.role));
}

// The button that begins a change of role, in the member's own entry. Its press offers the roles
// the member may be given; a role pressed puts the button back and asks once more, naming the
// person, the address and what will happen: a scoped member made an admin loses the limit on what
// they see (#433, ruling 103), and a member whose role is lowered the invitations the new role
// could not have made, which the page cannot see and names by their roles (ruling 104). An admin
// who would make someone an admin is told they cannot take it back.
function roleButton(item, member, reader) {
  const actions = document.createElement("span");
  actions.className = "actions change-role";
  const was = roles[member.role] ?? member.role;
  const offer = () => actions.replaceChildren(stepButton("Change role", choose));
  const choose = () =>
    actions.replaceChildren(
      ...rolesToGive
        .filter((role) => role !== member.role)
        .map((role) =>
          stepButton("Make them " + roles[role], () => {
            offer();
            ask(item, words(role), "Yes, make them " + roles[role], () =>
              change("/api/members/role", { membership: member.membership, role }, member.name + " is " + roles[role] + " now.")
            );
          })
        ),
      stepButton("Leave it", offer, true)
    );
  const unscoped = (role) =>
    member.scoped && role === "admin" ? " They will see all of the team's data: the limit on what they see is taken away." : "";
  const uninvited = (role) => {
    const lost = invitedBy(member.role).filter((each) => !invitedBy(role).includes(each));
    if (lost.length === 0) {
      return "";
    }
    const which = invitedBy(role).length === 0 ? "" : " to be " + lost.map((each) => roles[each]).join(" or ");
    return " Any pending invitations they made" + which + " are revoked: " + invitesInWords[role] + ".";
  };
  const words = (role) =>
    member.name + " (" + member.address + ") will be " + roles[role] + " of this team instead of " + was + ". " +
    "They stay signed in, and their next step in the app is taken as " + roles[role] + "." +
    unscoped(role) +
    uninvited(role) +
    (reader === "admin" && role === "admin" ? " You cannot take this back: only the owner can change an admin's role." : "");
  offer();
  return actions;
}

// --- Inviting someone by mail ---

// The invitation's block, under the invitations, where the reader's role invites anyone (#433,
// rulings 93, 95, 96, 102 and 103): a button that opens the form; the form, their address, the
// role (those the reader's role invites) and who they are, someone new by name or, for an owner or
// an admin, one of the team's people who may be invited again; whether they are scoped, for any
// role but an admin's and always where the reader is scoped, and whether they are under 16 and a
// parent or guardian agrees; and a
// button that asks once more, naming the address, the person, the team, the role and the marks,
// before the invitation is mailed.
function showInvite(page) {
  const offered = invitedBy(page.role);
  const entry = document.getElementById("invite-entry");
  show("invite-part", offered.length > 0);
  if (offered.length === 0) {
    entry.replaceChildren();
    return;
  }
  const people = Array.isArray(page.people) ? page.people : [];
  const option = (label, value) => {
    const element = document.createElement("option");
    element.textContent = label;
    element.value = value;
    return element;
  };
  const field = (label, control) => {
    const element = document.createElement("label");
    element.append(label, control);
    return element;
  };
  const check = (control, label) => {
    const element = document.createElement("label");
    element.className = "check";
    element.append(control, " ", label);
    return element;
  };
  const begin = () => {
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(stepButton("Invite someone", form));
    entry.replaceChildren(actions);
  };
  const form = () => {
    // What an earlier step said is not this invitation's answer.
    problem(null);
    note(null);
    const address = document.createElement("input");
    address.type = "email";
    address.id = "invite-address";
    address.autocomplete = "off";
    address.spellcheck = false;
    const role = document.createElement("select");
    role.id = "invite-role";
    role.append(...offered.map((each) => option(roles[each] ?? each, each)));
    // A driver where the reader may invite one: never an admin unless chosen.
    role.value = offered.includes("driver") ? "driver" : offered[0];
    const name = document.createElement("input");
    name.type = "text";
    name.id = "invite-name";
    name.autocomplete = "off";
    name.maxLength = nameLength;
    const nameField = field("Their name, as the team will see it", name);
    const parts = [field("Their email address", address), field("Their role", role)];
    let person = null;
    if (people.length > 0) {
      person = document.createElement("select");
      person.id = "invite-person";
      person.append(option("Someone new", ""), ...people.map((each) => option(each.name, each.person)));
      person.value = "";
      person.addEventListener("change", () => {
        nameField.hidden = person.value !== "";
      });
      parts.push(field("Who", person));
    }
    parts.push(nameField);
    const scoped = document.createElement("input");
    scoped.type = "checkbox";
    scoped.id = "invite-scoped";
    const scopedField = check(scoped, "Scoped: they see nothing of the team's data until someone gives them something to see, which cannot be done yet");
    // An admin is never scoped (ruling 103): the mark is not offered for one, nor sent.
    const scopable = () => role.value !== "admin";
    scopedField.hidden = !scopable();
    role.addEventListener("change", () => {
      scopedField.hidden = !scopable();
    });
    parts.push(scopedField);
    // A scoped reader invites scoped members alone (the service holds it): the mark is ticked and
    // fixed, with why. An engineer, the one reader who can be scoped, invites no admin.
    const readerScoped = page.scoped === true;
    if (readerScoped) {
      scoped.checked = true;
      scoped.disabled = true;
      const why = document.createElement("p");
      why.className = "why";
      why.textContent = "You are scoped yourself, so everyone you invite is scoped too.";
      parts.push(why);
    }
    const consent = document.createElement("input");
    consent.type = "checkbox";
    consent.id = "invite-consent";
    parts.push(check(consent, "They are under 16 and a parent or guardian agrees that they join"));
    const missing = document.createElement("p");
    missing.className = "problem";
    missing.hidden = true;
    const asking = document.createElement("div");
    asking.className = "asking";
    asking.append(...parts, missing);
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(
      stepButton("Go on", () => {
        const given = {
          address: address.value.trim(),
          role: role.value,
          person: person !== null && person.value !== "" ? person.value : null,
          name: person !== null && person.value !== "" ? null : name.value.trim(),
          scoped: scopable() && (readerScoped || scoped.checked === true),
          guardianConsent: consent.checked === true,
        };
        const who = given.person === null ? given.name : people.find((each) => each.person === given.person).name;
        if (given.address === "" || who === "") {
          missing.textContent = "Give their email address and their name.";
          missing.hidden = false;
          return;
        }
        const known = knownOf(page, given.address);
        const stop = (given.name === null ? null : nameProblem(given.name)) ?? known.stop;
        if (stop !== null) {
          missing.textContent = stop;
          missing.hidden = false;
          return;
        }
        missing.hidden = true;
        ask(entry, inviteWords(page.role, who, given) + known.more, "Send the invitation", () =>
          change("/api/members/invite", given, "An invitation is on its way to " + given.address + ".", { 429: messages.notNow })
        );
      }),
      stepButton("Leave it", begin, true)
    );
    entry.replaceChildren(asking, actions);
    address.focus();
  };
  begin();
}

// The longest name typed for someone new (the service's Invitations.NameLength).
const nameLength = 80;

// What is wrong with a name typed for someone new, in plain words, or null: the service's rules
// (MakeTeamCommand.NameRefusal and MailText), said before anything is sent. The service refuses
// such a name too, with the one answer every refused step has.
function nameProblem(name) {
  if (name.length > nameLength) {
    return "Their name can be at most " + nameLength + " characters long.";
  }
  if (/[\p{Cc}\p{Cs}\u{2028}\u{2029}\u{202A}-\u{202E}\u{2066}-\u{2069}]/u.test(name)) {
    return "Their name holds a character that an email cannot show as it is written.";
  }
  // Read as the service reads it: format characters (a soft hyphen, a zero width space or joiner)
  // left out, and letters by code point.
  const plain = Array.from(name)
    .filter((each) => !/\p{Cf}/u.test(each))
    .join("");
  if (plain.includes("@") || plain.includes("://")) {
    return "Their name cannot hold @ or ://: an email program would make it an address or a link.";
  }
  if (/[\p{L}\p{Nd}][.\u{3002}\u{FF0E}\u{FF61}]\p{L}{2}/u.test(plain)) {
    return "Their name cannot have a full stop followed straight away by two letters, as in example.com: an email program would make it a link. J.R. or J. R. is fine.";
  }
  return null;
}

// What the page already holds of the address, compared as the service keeps addresses,
// lower-cased. An owner's or an admin's page holds the members: a member's address is not sent to
// (the page says so and sends nothing). Every page holds pending invitations, an engineer's only
// those they made: one the reader may not revoke keeps any other from being sent; those they may
// are replaced by this one, as the question says. The service decides all of it again.
function knownOf(page, address) {
  const kept = address.toLowerCase();
  const member = (Array.isArray(page.members) ? page.members : []).find((each) => typeof each.address === "string" && each.address.toLowerCase() === kept);
  if (member !== undefined) {
    return { stop: member.name + " has that address and is a member of this team already: no invitation is sent to it.", more: "" };
  }
  const pending = page.invitations.filter((each) => each.address.toLowerCase() === kept);
  if (pending.some((each) => each.mayRevoke !== true)) {
    return { stop: "An invitation to that address is pending that you may not revoke, so no other can be sent to it now.", more: "" };
  }
  if (pending.length === 1) {
    return { stop: null, more: " The invitation to that address pending as " + (roles[pending[0].role] ?? pending[0].role) + " is revoked when this one is sent." };
  }
  if (pending.length > 1) {
    return { stop: null, more: " The " + pending.length + " invitations to that address pending are revoked when this one is sent." };
  }
  return { stop: null, more: "" };
}

// The question before an invitation is mailed: whom, at what address, to which team, as what, with
// which marks, and what the mail does. An admin who would invite an admin is told they cannot take
// it back (#433, ruling 102).
function inviteWords(reader, who, given) {
  const team = opened?.team.name ?? "the team";
  const role = roles[given.role] ?? given.role;
  return (
    "Invite " + who + " (" + given.address + ") to " + team + " as " + role + "? " +
    "An email with a link goes to that address now. The link works once, within 7 days: they open it, then use a passkey to join the team." +
    (given.scoped ? " They will be scoped: they see nothing of the team's data until someone gives them something to see, which cannot be done yet." : "") +
    (given.guardianConsent ? " You say that they are under 16 and that a parent or guardian agrees that they join." : "") +
    (reader === "admin" && given.role === "admin" ? " You cannot take this back once they join: only the owner can change an admin's role." : "")
  );
}

// --- Handing the team over ---

const handOverSays = {
  cancelled: "The team was not handed over: the passkey was cancelled, or took too long. Nothing changed.",
  cannotOwnYet: (name) => name + " cannot own a team yet. Nothing changed: you are still the owner.",
  done: (name) => name + " owns the team now, and you are an admin.",
};

// Whether the reader may hand the team to the member, as the service holds it (#433, ruling 92):
// the owner, to any live member but a support membership. The service decides, and also refuses a
// member who cannot own a team yet (ruling 94), which the page cannot know. A member whose account
// is gone has no address to name, and is not offered.
function mayHandOver(reader, member) {
  return reader === "owner" && member.role !== "owner" && member.supportReason === null && member.address !== null;
}

// The button that begins a hand-over, in the member's own entry. Its press gets a passkey's
// ceremony ready, then asks once more, naming the person and the address and what will happen:
// they own the team at once, the reader becomes an admin, and only the new owner can give it back.
// The second press asks for the passkey again (the service hands the team over only with a pass the
// passkey made in the last two minutes), with nothing awaited before the browser's dialog; then
// the team's pass is made afresh from it, the hand-over sent with that pass, and the team read
// again, where the reader is now an admin. A member who cannot own a team yet is said so, and not
// why: the service does not say.
function handOverButton(item, member) {
  const actions = document.createElement("span");
  actions.className = "actions hand-over";
  const begin = stepButton("Hand over the team", async () => {
    begin.disabled = true;
    problem(null);
    let ceremony;
    try {
      ceremony = await open();
    } catch (error) {
      begin.disabled = false;
      problem(beginFailure(error, messages.unavailable));
      return;
    }
    begin.disabled = false;
    const openedAt = Date.now();
    const words =
      member.name + " (" + member.address + ") will be the owner of this team at once, and you will be an admin. " +
      "Only they can give it back to you." +
      (member.scoped ? " They will see all of the team's data: the limit on what they see is taken away." : "") +
      " Your passkey is asked for again.";
    ask(item, words, "Hand over the team", () => {
      // Four minutes, as the page holds a sign-in's ceremony: past them it is not used.
      if (Date.now() - openedAt >= 4 * 60 * 1000) {
        problem(messages.pressAgain);
        return reread();
      }
      let asking;
      try {
        asking = navigator.credentials.get({ publicKey: requestOptions(ceremony.options) });
      } catch (error) {
        asking = Promise.reject(error);
      }
      return handOver(member, ceremony, asking);
    });
  });
  actions.append(begin);
  return actions;
}

// The passkey's answer: the account's pass, the team's from it, then the hand-over with that pass.
async function handOver(member, ceremony, asking) {
  let credential = null;
  try {
    credential = await asking;
  } catch {
    credential = null;
  }
  if (credential === null) {
    note(null);
    await reread();
    problem(handOverSays.cancelled);
    return undefined;
  }
  note(null);
  const unanswered = async () => {
    await reread();
    problem(messages.unavailable);
  };
  const sent = async (path, body) => {
    try {
      return await post(path, body);
    } catch {
      return null;
    }
  };
  const signed = await sent("/api/sign-in/finish", { ceremony: ceremony.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return signed?.status === 400 ? lost(messages.notDone) : unanswered();
  }
  const picked = await sent("/api/sign-in/team", { pass: signed.body.pass, team: opened.team.id });
  if (picked === null || picked.status !== 200) {
    return picked?.status === 400 ? lost(messages.notDone) : unanswered();
  }
  keep(picked.body.pass, opened.team);
  const handed = await sent("/api/members/hand-over", { pass: opened.pass, membership: member.membership });
  if (handed !== null && handed.status === 400) {
    return lost(messages.notDone);
  }
  if (handed === null || handed.status !== 200) {
    return unanswered();
  }
  if (await reread()) {
    // A refusal for age is said as a problem, and a hand-over made as done.
    if (handed.body.handedOver === true) {
      note(handOverSays.done(member.name));
    } else {
      problem(handOverSays.cannotOwnYet(member.name));
    }
  }
  return undefined;
}

// --- The team's audit log (#434 B9): shown to an owner and an admin alone, whose page has the
// members; who may see it was built without a ruling. Closed until asked for; once open, read
// again from its newest entry whenever the team is shown afresh. ---

// What each action the log is written with is called here. An action not in the table is shown
// as it was written, never left out.
const auditWords = {
  "team made": "The team was made",
  "membership made": "Member added",
  "membership changed": "Membership changed",
  "membership removed": "Member removed",
  "invitation made": "Invitation sent",
  "invitation revoked": "Invitation revoked",
  "account recovered": "Account recovered by email",
  "address changed": "Email address changed",
  "support reader entered": "Support read the team's data",
  "team deleted": "Team deleted",
  "team marked for deletion": "Team marked for deletion",
  "team restored": "Team restored",
  "team to be purged now": "Team to be deleted for good now",
  "team mark changed": "Team's deletion changed",
};

// Who acted, in words: a person of the team by their name; the operator and the support reader
// as Inferno Racing support, never which person; the database's own roles (a job, a change made
// outside the services) as the service. A kind not known is shown as it was written.
function auditWho(entry) {
  if (entry.actorKind === "person" || entry.actorKind === "user") {
    return entry.actorName ?? "someone no longer in the team";
  }
  if (entry.actorKind === "operator" || entry.actorKind === "support reader") {
    return "Inferno Racing support";
  }
  if (entry.actorKind === "database role") {
    return "the service";
  }
  return entry.actorKind;
}

// A part of what an entry says besides, in the page's words, as pieces of a line; null for one that
// would only say again whom the entry names. The service answers the parts with every id put as the
// name of the team's person it is: one the team has no more is a former member. A role is said as
// the members list says it, a time in the reader's own clock, a reason or a free text as it was
// written (an address of a change of address included: an owner and an admin see members'
// addresses already). A part the page has no words for is shown labelled, never left out.
function auditPart(part, entry) {
  const who = part.name ?? "a former member";
  switch (part.kind) {
    case "member":
      return part.name !== null && part.name === entry.target ? null : ["member: ", who];
    case "person":
      return part.name !== null && part.name === entry.target ? null : ["for ", who];
    case "owner":
      return ["owner: ", who];
    case "by invitation":
      return ["invited by email"];
    case "role":
      return ["as ", roles[part.text] ?? part.text];
    case "scoped":
      return ["scoped"];
    case "until":
      return ["until ", time(part.at)];
    case "support":
      return ["why: ", part.text];
    case "by the operator":
      return ["let in by Inferno Racing"];
    case "guardian's consent":
      return part.at === null ? ["with a guardian's consent"] : ["a guardian's consent confirmed ", time(part.at)];
    case "confirmed by":
      return ["confirmed by ", who];
    case "text":
      return [part.text];
    case "why":
      return ["why: ", part.text];
    case "other":
      return ["also recorded: ", part.text];
    default:
      return ["also recorded: ", [part.kind, part.text ?? part.name].filter((each) => each !== null && each !== undefined).join(" ")];
  }
}

// An entry's parts as one line, "; " between them, its first letter a capital.
function auditDetails(entry) {
  const pieces = [];
  for (const part of entry.details.map((each) => auditPart(each, entry))) {
    if (part === null) {
      continue;
    }
    if (pieces.length > 0) {
      pieces.push("; ");
    }
    pieces.push(...part);
  }
  if (typeof pieces[0] === "string") {
    pieces[0] = pieces[0].charAt(0).toUpperCase() + pieces[0].slice(1);
  }
  return pieces;
}

// An entry, put in as text: what was done and to whom, then by whom and when, then what it says
// besides, in the page's words.
function auditItem(entry) {
  const what = document.createElement("strong");
  what.textContent = auditWords[entry.action] ?? entry.action;
  const item = document.createElement("li");
  item.append(what);
  if (entry.target !== null) {
    item.append(": ", entry.target);
  }
  item.append(line("By ", auditWho(entry), ", ", time(entry.at)));
  const details = auditDetails(entry);
  if (details.length > 0) {
    item.append(line(...details));
  }
  return item;
}

// The log while it is open: the id of the last entry shown, which the older page is asked for
// with. Null while it is closed.
let audit = null;

function closeAudit() {
  audit = null;
  document.getElementById("audit").replaceChildren();
  show("audit-show", true);
  show("audit-none", false);
  show("audit-more", false);
}

// A page of the log read with the kept pass: the newest, which replaces what is shown, or, with
// `older`, the one after the last entry shown, added below it. A refusal takes the team off the
// page as a refused read of the team does; an answer the service could not give says so and leaves
// the log as it was.
async function readAudit(older) {
  if (timedOut()) {
    return lost(messages.notShown);
  }
  const buttons = [document.getElementById("audit-show"), document.getElementById("audit-more")];
  for (const button of buttons) {
    button.disabled = true;
  }
  let answered;
  try {
    answered = await post("/api/members/audit", { pass: opened.pass, before: older && audit !== null ? audit.last : null });
  } catch {
    answered = null;
  }
  for (const button of buttons) {
    button.disabled = false;
  }
  if (opened === null) {
    return undefined;
  }
  if (answered !== null && answered.status === 400) {
    return lost(messages.notShown);
  }
  if (answered === null || answered.status !== 200) {
    problem(messages.unavailable);
    return undefined;
  }
  const entries = answered.body.entries;
  const list = document.getElementById("audit");
  if (older) {
    list.append(...entries.map(auditItem));
  } else {
    list.replaceChildren(...entries.map(auditItem));
  }
  audit = { last: entries.length > 0 ? entries.at(-1).id : (audit?.last ?? null) };
  show("audit-show", false);
  show("audit-none", !older && entries.length === 0);
  show("audit-more", answered.body.more);
  return undefined;
}

document.getElementById("audit-show").addEventListener("click", () => {
  problem(null);
  readAudit(false);
});
document.getElementById("audit-more").addEventListener("click", () => {
  problem(null);
  readAudit(true);
});

// --- Deleting the team ---

const deleteSays = {
  cancelled: "The team was not deleted: the passkey was cancelled, or took too long. Nothing changed.",
  question: (name) =>
    "Delete " + name + "? Everyone in it loses it at once, you included: nobody can open it, its invitations cannot be taken up, " +
    "and its data cannot be reached. Nobody is told by mail. You can restore it on your account page for 14 days; " +
    "after that it is purged with everything in it. Your passkey is asked for again.",
  typeName: "Type the team's name to delete it.",
  doIt: (name) => "Delete " + name,
  done: (name) => name + " is being deleted. Nobody can open it now.",
};

// The owner's part of the page (#433, ruling 107): the owner alone deletes the team, as the
// service holds it.
function showDelete(page) {
  const entry = document.getElementById("delete-entry");
  entry.replaceChildren();
  if (page.role !== "owner") {
    show("delete-part", false);
    return;
  }
  entry.append(deleteButton(entry));
  show("delete-part", true);
}

// The button that begins a team's deletion. Its press gets a passkey's ceremony ready, then asks
// once more in the entry, saying what happens and what can be undone, with a box for the team's
// name: the red button shows once the name is typed as it is. Its press asks for the passkey again
// (the service marks the team only with a pass the passkey made in the last two minutes, and the
// name typed), with nothing awaited before the browser's dialog; then the team's pass is made
// afresh from it and the deletion sent with that pass and the name.
function deleteButton(entry) {
  const begin = stepButton(
    "Delete this team…",
    async () => {
      begin.disabled = true;
      problem(null);
      let ceremony;
      try {
        ceremony = await open();
      } catch {
        begin.disabled = false;
        problem(messages.unavailable);
        return;
      }
      begin.disabled = false;
      askDelete(entry, ceremony, Date.now());
    },
    true,
  );
  return begin;
}

function askDelete(entry, ceremony, openedAt) {
  if (closeQuestion !== null) {
    closeQuestion();
  }
  const name = opened.team.name;
  const question = document.createElement("div");
  question.className = "question";
  const text = document.createElement("p");
  text.textContent = deleteSays.question(name);
  const label = document.createElement("label");
  label.htmlFor = "delete-name";
  label.textContent = deleteSays.typeName;
  const typed = document.createElement("input");
  typed.id = "delete-name";
  typed.type = "text";
  typed.autocomplete = "off";
  typed.autocapitalize = "none";
  typed.spellcheck = false;
  typed.maxLength = 200;
  const close = () => {
    question.remove();
    if (closeQuestion === close) {
      closeQuestion = null;
    }
  };
  const yes = stepButton(deleteSays.doIt(name), () => {
    yes.disabled = true;
    no.disabled = true;
    typed.disabled = true;
    closeQuestion = null;
    // Four minutes, as the page holds a sign-in's ceremony: past them it is not used.
    if (Date.now() - openedAt >= 4 * 60 * 1000) {
      problem(messages.pressAgain);
      return reread();
    }
    let asking;
    try {
      asking = navigator.credentials.get({ publicKey: requestOptions(ceremony.options) });
    } catch (error) {
      asking = Promise.reject(error);
    }
    return deleteTeam(name, typed.value, ceremony, asking);
  });
  yes.hidden = true;
  const no = stepButton("Leave it", close, true);
  typed.addEventListener("input", () => {
    yes.hidden = typed.value !== name;
  });
  question.append(text, label, typed, yes, no);
  entry.append(question);
  closeQuestion = close;
  typed.focus();
}

// The passkey's answer: the account's pass, the team's from it, then the deletion with that pass
// and the name typed. Done, the team is taken off the page, its pass forgotten (the service takes
// it for nothing now), and the page says where it can be restored.
async function deleteTeam(name, typed, ceremony, asking) {
  let credential = null;
  try {
    credential = await asking;
  } catch {
    credential = null;
  }
  if (credential === null) {
    note(null);
    await reread();
    problem(deleteSays.cancelled);
    return undefined;
  }
  note(null);
  const unanswered = async () => {
    await reread();
    problem(messages.unavailable);
  };
  const sent = async (path, body) => {
    try {
      return await post(path, body);
    } catch {
      return null;
    }
  };
  const signed = await sent("/api/sign-in/finish", { ceremony: ceremony.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return signed?.status === 400 ? lost(messages.notDone) : unanswered();
  }
  const picked = await sent("/api/sign-in/team", { pass: signed.body.pass, team: opened.team.id });
  if (picked === null || picked.status !== 200) {
    return picked?.status === 400 ? lost(messages.notDone) : unanswered();
  }
  keep(picked.body.pass, opened.team);
  const deleted = await sent("/api/members/delete-team", { pass: opened.pass, name: typed });
  if (deleted !== null && deleted.status === 400) {
    return lost(messages.notDone);
  }
  if (deleted === null || deleted.status !== 200) {
    return unanswered();
  }
  opened = null;
  closeQuestion = null;
  show("team", false);
  note(null);
  problem(null);
  document.getElementById("team-deleted-text").textContent = deleteSays.done(name);
  show("team-deleted", true);
  return undefined;
}

// The team as the service answered: an owner's or an admin's page has members; an engineer's has
// only the invitations they made.
function showTeam(name, page) {
  document.getElementById("team-name").textContent = name;
  document.getElementById("role").textContent = roles[page.role] ?? page.role;
  const hasMembers = Array.isArray(page.members);
  document.getElementById("members").replaceChildren(...(hasMembers ? page.members.map((member) => memberItem(member, page.role)) : []));
  show("members-part", hasMembers);
  document.getElementById("invitations-title").textContent = hasMembers ? "Pending invitations" : "Your pending invitations";
  document.getElementById("invitations").replaceChildren(...page.invitations.map(invitationItem));
  show("no-invitations", page.invitations.length === 0);
  showInvite(page);
  showSupport(page);
  show("audit-part", hasMembers);
  if (hasMembers && audit !== null) {
    readAudit(false);
  } else {
    closeAudit();
  }
  showDelete(page);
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
