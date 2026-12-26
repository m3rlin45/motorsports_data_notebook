"""The parser as a private service: a link to one file in, its recording out.

    POST / {"url": "https://storage.googleapis.com/..."}

GET /health and GET /version answer the release that deploys it, as the other services do.

The reply is the result document on one line, then the requested Parquet files where there is a recording.
It is streamed, and nothing is kept. Any status but 200 is a failed attempt.

One container sees many teams' files, and the decoders read bytes nobody vouches for. Each file is
decoded by a process of its own, as a user that can touch neither this one nor what it leaves, and
every process of that user is ended before the next file.
"""

from __future__ import annotations

import json
import os
import shutil
import signal
import subprocess
import sys
import tempfile
import urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from typing import Any

STORAGE = "https://storage.googleapis.com/"
MAX_FILE = 256 * 1024 * 1024  # the server's limit on an upload
TIMEOUT = 280  # seconds; the service's own limit is 300
DECODER_UID = 65534  # nobody


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def _fetch(url: str, path: Path) -> None:
    with urllib.request.build_opener(_NoRedirect).open(url, timeout=30) as reply:
        with path.open("wb") as file:
            while block := reply.read(1 << 20):
                if file.tell() + len(block) > MAX_FILE:
                    raise ValueError("the file is over the limit on an upload")
                file.write(block)


def _decode(source: Path, output: Path) -> None:
    """Run the parser on one file. Raises unless it finished."""
    command = [sys.executable, "-I", "-m", f"{__package__}.parse", str(source), str(output)]
    if os.geteuid() != 0:  # a test, or a desk
        subprocess.run(command, check=True, timeout=TIMEOUT, env={})
        return
    os.chown(output, DECODER_UID, DECODER_UID)
    source.chmod(0o444)
    as_nobody: dict[str, Any] = {
        "user": DECODER_UID,
        "group": DECODER_UID,
        "extra_groups": [],
        "env": {},
    }
    try:
        subprocess.run(command, check=True, timeout=TIMEOUT, **as_nobody)
    finally:
        # None left is the usual case, and an error to kill.
        end = f"import os, contextlib as c\nwith c.suppress(ProcessLookupError): os.kill(-1, {int(signal.SIGKILL)})"
        subprocess.run([sys.executable, "-I", "-c", end], **as_nobody)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def _chunk(self, data: bytes) -> None:
        self.wfile.write(b"%x\r\n%s\r\n" % (len(data), data))

    def do_GET(self) -> None:
        answers = {
            "/health": {"status": "ok", "service": "parser"},
            "/version": {"commit": os.environ.get("COMMIT", "dev")},
        }
        if self.path not in answers:
            self.send_error(404)
            return
        body = json.dumps(answers[self.path], separators=(",", ":")).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self) -> None:
        work = Path(tempfile.mkdtemp())
        try:
            work.chmod(0o755)
            length = int(self.headers.get("Content-Length") or 0)
            request = json.loads(self.rfile.read(min(length, 16384)))
            url = request["url"]
            if not url.startswith(STORAGE):
                raise ValueError("the link is not to Cloud Storage")
            output = work / "out"
            output.mkdir()
            _fetch(url, work / "in")
            _decode(work / "in", output)
            # A link would be followed as this user, to what the decoder's could not read.
            if any(file.is_symlink() for file in output.iterdir()):
                raise ValueError("the parser left a link")
            result = json.loads((output / "result.json").read_text())
            # A worker still draining its queue during rollout expects the original two files.
            revision = request.get("structure")
            if revision is None:
                for row in result["recordings"]:
                    row["files"] = row["files"][:2]
            elif revision != 2:
                raise ValueError("unknown structure revision")
            kinds = ("recording.parquet", "parquet") + (("structure.parquet",) if revision else ())
            files = [
                output / f"{n}.{kind}" for n in range(len(result["recordings"])) for kind in kinds
            ]
            if not all(file.is_file() for file in files):
                raise ValueError("the parser left a file out")
        except Exception as exc:
            # Never the message: it can hold the link, which opens the file.
            print(f"failed: {type(exc).__name__}", file=sys.stderr, flush=True)
            self.send_error(500)
        else:
            # Chunked, because Cloud Run holds any other reply to 32 MB.
            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Transfer-Encoding", "chunked")
            self.send_header("Connection", "close")  # one file at a time: wait on no idle caller
            self.end_headers()
            self._chunk(json.dumps(result, ensure_ascii=False).encode() + b"\n")
            for path in files:
                with path.open("rb") as file:
                    while block := file.read(1 << 20):
                        self._chunk(block)
            self._chunk(b"")
        finally:
            shutil.rmtree(work, ignore_errors=True)

    def log_message(self, format: str, *args) -> None:
        pass  # Cloud Run logs each request itself


if __name__ == "__main__":
    HTTPServer(("", int(os.environ.get("PORT", "8080"))), Handler).serve_forever()
