// What Account and Login history share: how each opens the other, and how a security event reads.
"use strict";

const standalone = window.location.hash === "#standalone";
if (standalone) {
  window.history.replaceState(null, "", window.location.pathname);
}

// The address of the other page, opened the way this one was: with the app's session, or with a
// passkey verified there. A pass never goes into it.
function accountPage(path) {
  if (hasViewBinding()) {
    return path + "#" + new URLSearchParams({ binding: viewBinding });
  }
  return standalone ? path + "#standalone" : path;
}

const kinds = {
  enrolled: "Joined by invitation",
  joined: "Joined a team by invitation",
  "passkey used": "Passkey verified",
  "signed in": "Signed in to the app",
  "signed out": "Signed out of the app",
  recovered: "Account recovered by email",
  "address changed": "Email address changed",
  "cli linked": "Program linked",
  "uploader linked": "Uploader linked",
  "removed from team": "Removed from a team",
  "role changed": "Team role changed",
  "team handed over": "Team ownership transferred",
  "let in as support": "Team support access granted",
  "support ended": "Team support access ended",
  "let in by the operator": "Emergency support access granted",
  "told of a break-glass": "Emergency support access notification",
  "passkey added": "Passkey added",
  "passkey removed": "Passkey removed",
  "team restored": "Team restored",
  "team to be purged": "Team scheduled for permanent deletion within an hour",
};

// These describe the stored formats, including events written before the page named teams.
const uuid = "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}";
const sessionEvent = new RegExp(`^sign-in ${uuid} to team (${uuid})$`, "i");
const joinedTeam = new RegExp(`^the team (.+), by invitation ${uuid}, passkey ${uuid}$`, "i");
const teamEvents = new Map([
  ["enrolled", [new RegExp(`^by invitation ${uuid} of team (${uuid}), passkey ${uuid}$`, "i"), "Joined"]],
  ["signed in", [sessionEvent, "Signed in to"]],
  ["signed out", [sessionEvent, "Signed out of"]],
]);

const teamRole = "(?:owner|admin|engineer|driver|viewer)";
const accessUntil = "until [0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2} UTC";
const readableDetails = new Map([
  ["removed from team", /^from the team .+$/],
  ["role changed", new RegExp(`^in the team .+, from ${teamRole} to ${teamRole}(?:, no longer scoped)?$`)],
  ["team handed over", new RegExp(`^the team .+, from ${teamRole} to ${teamRole}$`)],
  ["let in as support", new RegExp(`^let in to .+ ${accessUntil}$`)],
  ["support ended", /^from the team .+$/],
  ["let in by the operator", new RegExp(`^let in to .+ by Inferno Racing ${accessUntil}$`)],
  ["told of a break-glass", new RegExp(`^Inferno Racing let support in to .+ ${accessUntil}$`)],
]);

function eventLabel(event) {
  if (event.kind === "joined") {
    const name = joinedTeam.exec(event.detail)?.[1];
    if (name !== undefined) {
      return `Joined ${name}`;
    }
  }
  const teamEvent = teamEvents.get(event.kind);
  if (teamEvent !== undefined) {
    const [format, prefix] = teamEvent;
    const id = format.exec(event.detail)?.[1];
    const name = teamsById.get(id?.toLowerCase());
    if (name !== undefined) {
      return `${prefix} ${name}`;
    }
  }
  return Object.hasOwn(kinds, event.kind) ? kinds[event.kind] : "Account activity";
}

let teamsById = new Map();

function rememberTeams(teams) {
  teamsById = new Map(teams.map(({ id, name }) => [id.toLowerCase(), name]));
}

function eventItem(event) {
  const kind = document.createElement("strong");
  kind.textContent = eventLabel(event);
  const at = document.createElement("time");
  at.dateTime = event.at;
  at.textContent = new Date(event.at).toLocaleString();
  const item = document.createElement("li");
  item.append(kind, " ", at);
  if (readableDetails.get(event.kind)?.test(event.detail)) {
    const detail = document.createElement("span");
    detail.className = "detail";
    detail.textContent = event.detail;
    item.append(detail);
  }
  return item;
}
