// Browser uploads keep the file, its hash and any resumable session URI in this page's memory.
// All API requests use the mark the page read the team with. Storage PUTs at a desk go to Testbench.
"use strict";

const maxUploadSize = 256 * 1024 * 1024;
const uploadChunkSize = 8 * 1024 * 1024;
const storageOrigin = "https://storage.googleapis.com";
let uploadSession = null;

class UploadFailure extends Error {
  constructor(message, retry = "manual", status = null) {
    super(message);
    this.retry = retry;
    this.status = status;
  }
}

// Why the parser refused a file (cloud/Parser/src/lib.rs).
function refusal(reason) {
  return {
    unreadable: "It could not be read as an AiM log. It may be damaged or of another kind.",
    no_samples: "The log holds no data.",
    too_large: "The log is too large to import.",
  }[reason] ?? "It could not be read.";
}

function clearUploadSession() {
  if (uploadSession !== null) {
    uploadSession.controller.abort();
    uploadSession = null;
    document.getElementById("upload-files").replaceChildren();
    document.getElementById("upload-input").value = "";
    document.getElementById("upload-team").textContent = "";
  }
  show("uploads", false);
}

function openUploads(mark, team) {
  clearUploadSession();
  if (markMoved(mark)) {
    reload();
  } else if (mark !== null) {
    uploadSession = { mark, controller: new AbortController(), rows: [], running: false };
    document.getElementById("upload-team").textContent = team;
    show("uploads", true);
  }
}

function uploadCurrent(session) {
  if (uploadSession !== session || session.controller.signal.aborted) {
    return false;
  }
  if (markMoved(session.mark)) {
    clearUploadSession();
    reload();
    return false;
  }
  return true;
}

function requireUploadSession(session) {
  if (!uploadCurrent(session)) {
    throw new UploadFailure("Your sign-in changed.", "never");
  }
}

function setUploadStatus(row, message) {
  row.status.textContent = message;
}

function uploadRow(file, session) {
  const item = document.createElement("li");
  const name = document.createElement("strong");
  name.textContent = file.name;
  const status = document.createElement("p");
  status.setAttribute("role", "status");
  const progress = document.createElement("progress");
  progress.setAttribute("aria-label", `Upload progress for ${file.name}`);
  progress.max = file.size || 1;
  progress.value = 0;
  const retry = document.createElement("button");
  retry.type = "button";
  retry.textContent = "Retry";
  retry.setAttribute("aria-label", `Retry ${file.name}`);
  retry.hidden = true;
  item.append(name, status, progress, retry);
  document.getElementById("upload-files").append(item);

  const row = { file, status, progress, retry, pending: false, hash: null, id: null, url: null, transferred: false, reimport: false };
  retry.addEventListener("click", () => {
    if (!uploadCurrent(session)) {
      return;
    }
    row.reimport = retry.textContent === "Re-import";
    retry.textContent = "Retry";
    retry.setAttribute("aria-label", `Retry ${file.name}`);
    queueUpload(row);
    processUploads(session);
  });
  if (!/\.xr[kz]$/i.test(file.name) || file.size === 0) {
    setUploadStatus(row, "Select a nonempty XRK or XRZ file.");
    progress.hidden = true;
    row.file = null;
  } else if (file.size > maxUploadSize) {
    setUploadStatus(row, "This file exceeds the 256 MiB limit.");
    progress.hidden = true;
    row.file = null;
  } else {
    queueUpload(row);
  }
  return row;
}

function queueUpload(row) {
  row.pending = true;
  row.retry.hidden = true;
  setUploadStatus(row, "Queued");
}

function selectUploads(files) {
  const session = uploadSession;
  if (session === null || !uploadCurrent(session)) {
    return;
  }
  for (const file of files) {
    session.rows.push(uploadRow(file, session));
  }
  processUploads(session);
}

// Transfer one file at a time, including hashing. This bounds the memory needed for Web Crypto's
// whole-file digest and lets the member retry a failed file without holding up the rest of a batch.
async function processUploads(session) {
  if (session.running) {
    return;
  }
  session.running = true;
  let processed = false;
  try {
    while (uploadCurrent(session)) {
      const row = session.rows.find((candidate) => candidate.pending);
      if (!row) {
        break;
      }
      row.pending = false;
      processed = true;
      await retryUpload(row, session);
    }
  } finally {
    session.running = false;
    if (processed && uploadCurrent(session)) {
      refreshTeamFiles(session.mark);
    }
  }
}

// A retry starts the same file's operation again, using its known session URI or its commit ID.
// Back off twice for transient requests. Explicit Retry gets a fresh two-delay budget.
async function retryUpload(row, session) {
  for (const delay of [1000, 2000, null]) {
    if (!uploadCurrent(session)) {
      return;
    }
    try {
      await uploadFile(row, session);
      return;
    } catch (error) {
      if (!uploadCurrent(session)) {
        return;
      }
      const known = error instanceof UploadFailure;
      if (known && error.retry === "automatic" && delay !== null) {
        setUploadStatus(row, `Upload interrupted. Retrying in ${delay / 1000} ${delay === 1000 ? "second" : "seconds"}…`);
        await waitForUploadRetry(session, delay);
        continue;
      }
      setUploadStatus(row, known ? error.message : "The upload was interrupted. Retry when your connection is available.");
      row.retry.hidden = known && error.retry === "never";
      return;
    }
  }
}

function waitForUploadRetry(session, delay) {
  const signal = session.controller.signal;
  return new Promise((resolve) => {
    const done = () => {
      clearTimeout(timer);
      signal.removeEventListener("abort", done);
      resolve();
    };
    const timer = setTimeout(done, delay);
    signal.addEventListener("abort", done, { once: true });
  });
}

function retryForStatus(status) {
  return status === 429 || (status >= 500 && status < 600) ? "automatic" : "manual";
}

async function uploadApi(path, body, session) {
  requireUploadSession(session);
  let answer;
  try {
    answer = await post(path, body, session.mark, session.controller.signal);
  } catch {
    throw new UploadFailure("The upload was interrupted. Retry when your connection is available.", "automatic");
  }
  requireUploadSession(session);
  switch (answer.status) {
    case 200: return answer.body;
    case 401: {
      clearUploadSession();
      reload();
      throw new UploadFailure("Your sign-in ended.", "never");
    }
    case 403: throw new UploadFailure("You no longer have permission to upload to this team.", "never");
    case 409: throw new UploadFailure("The upload is pending or in conflict. Retry in a moment.", "manual", 409);
    case 413: throw new UploadFailure("This upload exceeds a storage limit. Free space or contact your team admin before retrying.");
    case 400:
    case 422: throw new UploadFailure("The file was refused. Select a fresh copy or contact your team admin.", "never", answer.status);
    default: throw new UploadFailure("The upload service is unavailable. Retry in a moment.", retryForStatus(answer.status));
  }
}

function validUploadId(id) {
  return typeof id === "string" && /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(id);
}

function checkedUploadUrl(text) {
  try {
    const url = new URL(text);
    if (url.origin === storageOrigin && !url.username && !url.password && !url.hash && url.searchParams.get("upload_id")) {
      return url.href;
    }
  } catch {
    // The response is unusable. Never display it; the URI is a bearer credential.
  }
  throw new UploadFailure("The upload service returned an invalid session. Retry in a moment.");
}

async function uploadFile(row, session) {
  const file = row.file;
  if (row.hash === null) {
    setUploadStatus(row, "Hashing…");
    try {
      const digest = await crypto.subtle.digest("SHA-256", await file.arrayBuffer());
      row.hash = Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, "0")).join("");
    } catch {
      throw new UploadFailure("Couldn't read this file. Select it again or retry.");
    }
  }
  if (row.id === null) {
    setUploadStatus(row, "Starting upload…");
    const body = { name: file.name, size: file.size, sha256: row.hash, modifiedMs: file.lastModified };
    if (row.reimport) {
      body.reimport = true;
      row.reimport = false;
    }
    const answer = await uploadApi("/api/upload/init", body, session);
    if (answer?.status === "purged") {
      row.retry.textContent = "Re-import";
      row.retry.setAttribute("aria-label", `Re-import ${file.name}`);
      throw new UploadFailure("This file was permanently removed. Select Re-import to confirm you want to upload it again.");
    }
    if (answer?.status === "deleted") {
      throw new UploadFailure("This file was deleted. Restore it from the Team page or ask your team admin.", "never");
    }
    if (answer?.status === "refused") {
      throw new UploadFailure(`This file was uploaded before and not imported. ${refusal(answer.reason)}`, "never");
    }
    if (!validUploadId(answer?.id)) {
      throw new UploadFailure("The upload service returned an invalid session. Retry in a moment.");
    }
    if (answer.status === "stored") {
      finishUpload(row, "Already stored");
      return;
    }
    if (answer.status !== "uploading") {
      throw new UploadFailure("The upload service returned an invalid session. Retry in a moment.");
    }
    row.url = checkedUploadUrl(answer.url);
    row.id = answer.id;
  }

  if (!row.transferred) {
    await transferFile(row, session);
    row.transferred = true;
    row.url = null;
  }
  setUploadStatus(row, "Verifying upload…");
  let answer;
  try {
    answer = await uploadApi("/api/upload/commit", { id: row.id }, session);
  } catch (error) {
    if (error instanceof UploadFailure && (error.status === 409 || error.status === 422)) {
      row.id = null;
      row.transferred = false;
      row.progress.value = 0;
      if (error.status === 422) {
        throw new UploadFailure("The uploaded bytes did not match the file. Retry to start again or select a fresh copy.");
      }
      throw new UploadFailure("The upload could not be confirmed. Retry to start again.");
    }
    throw error;
  }
  if (answer?.id !== row.id || answer.status !== "stored") {
    throw new UploadFailure("The upload could not be confirmed. Retry in a moment.");
  }
  finishUpload(row, "Stored");
}

function finishUpload(row, message) {
  row.progress.value = row.progress.max;
  setUploadStatus(row, message);
  row.file = null;
  row.hash = null;
  row.id = null;
  row.url = null;
}

async function transferFile(row, session) {
  const size = row.file.size;
  setUploadStatus(row, "Checking upload progress…");
  // A zero-byte PUT finds the last byte stored, including after a lost final PUT response.
  let offset = await storagePut(row, session, `bytes */${size}`, new Uint8Array(0));
  if (offset === null) return;
  while (offset < size) {
    row.progress.value = offset;
    setUploadStatus(row, `Uploading ${Math.floor(100 * offset / size)}%`);
    const end = Math.min(offset + uploadChunkSize, size);
    const next = await storagePut(row, session, `bytes ${offset}-${end - 1}/${size}`, row.file.slice(offset, end));
    if (next === null) return;
    if (next <= offset || next > end) {
      throw new UploadFailure("Storage could not confirm progress. Retry to resume the upload.");
    }
    offset = next;
  }
  row.progress.value = size;
}

async function storagePut(row, session, range, body) {
  requireUploadSession(session);
  // GCS returns 308 without Location for an incomplete upload. The fetch redirect error mode
  // refuses even those responses, so use normal handling and reject any actual redirect.
  let response;
  try {
    const desk = location.origin === "http://localhost:8080";
    const headers = { "Content-Range": range, "Content-Type": "application/octet-stream" };
    if (desk) headers["X-Inferno-Upload-Session"] = row.url;
    response = await fetch(desk ? "/local-storage" : row.url, {
      method: "PUT",
      headers,
      body,
      credentials: "omit",
      redirect: "follow",
      referrerPolicy: "no-referrer",
      cache: "no-store",
      signal: session.controller.signal,
    });
  } catch {
    throw new UploadFailure("The upload was interrupted. Retry when your connection is available.", "automatic");
  }
  requireUploadSession(session);
  if (response.redirected) {
    throw new UploadFailure("Storage returned an unexpected response. Retry in a moment.");
  }
  switch (response.status) {
    case 200:
    case 201: return row.file.size;
    case 308: {
      const range = response.headers.get("Range");
      if (range === null) {
        return 0;
      }
      const match = /^bytes=0-(\d+)$/.exec(range);
      const offset = match ? Number(match[1]) + 1 : NaN;
      if (!Number.isSafeInteger(offset) || offset >= row.file.size) {
        throw new UploadFailure("Storage returned invalid progress. Retry in a moment.");
      }
      return offset;
    }
    case 404:
    case 410:
    case 499:
      // A lost final reply can leave a dead session. Let commit verify the bytes.
      return null;
    default: throw new UploadFailure("Storage could not complete the upload. Retry to resume.", retryForStatus(response.status));
  }
}

const uploadInput = document.getElementById("upload-input");
uploadInput.addEventListener("change", () => {
  selectUploads(uploadInput.files);
  uploadInput.value = "";
});
const uploadDrop = document.getElementById("upload-drop");
uploadDrop.addEventListener("dragover", (event) => event.preventDefault());
uploadDrop.addEventListener("drop", (event) => {
  event.preventDefault();
  selectUploads(event.dataTransfer.files);
});
