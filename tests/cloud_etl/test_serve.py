import http.client
import http.server
import io
import json
from pathlib import Path
import threading

import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.cloud_etl import serve

SAMPLE = next((Path(__file__).parents[2] / "workspace_template" / "data").glob("*.xrz"))


@pytest.fixture
def ask(monkeypatch):
    """Post a link to a running parser, with a server of our own as the storage."""
    files = {"/log": SAMPLE.read_bytes(), "/junk": b"hello"}

    class Storage(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path == "/moved":
                self.send_response(302)
                self.send_header("Location", "/log")
                self.end_headers()
                return
            self.send_response(200 if self.path in files else 403)
            self.end_headers()
            self.wfile.write(files.get(self.path, b""))

        def log_message(self, *args):
            pass

    servers = [http.server.HTTPServer(("127.0.0.1", 0), h) for h in (Storage, serve.Handler)]
    for server in servers:
        threading.Thread(target=server.serve_forever, daemon=True).start()
    storage, parser = (server.server_address[1] for server in servers)
    monkeypatch.setattr(serve, "STORAGE", f"http://127.0.0.1:{storage}/")

    idle = []

    def post(link: str, get: bool = False, **options) -> tuple[int, bytes]:
        connection = http.client.HTTPConnection("127.0.0.1", parser, timeout=120)
        url = link if "://" in link else serve.STORAGE + link
        if get:
            connection.request("GET", link)
        else:
            connection.request("POST", "/", json.dumps({"url": url, **options}))
        reply = connection.getresponse()
        idle.append(connection)  # a caller that keeps its connection holds up nobody
        return reply.status, reply.read()

    yield post
    for server in servers:
        server.shutdown()
        server.server_close()


def test_a_link_answers_the_result_and_then_the_files(ask):
    status, body = ask("log")
    assert status == 200
    line, files = body.split(b"\n", 1)
    recording = json.loads(line)["recordings"][0]
    first, second = (file["bytes"] for file in recording["files"])
    assert len(files) == first + second
    assert pq.read_table(io.BytesIO(files[:first])).num_rows == 1
    assert pq.read_table(io.BytesIO(files[first:])).num_rows == recording["count"]

    status, body = ask("log", structure=2)
    assert status == 200
    line, files = body.split(b"\n", 1)
    recording = json.loads(line)["recordings"][0]
    first, second, last = (file["bytes"] for file in recording["files"])
    assert len(files) == first + second + last
    assert (
        pq.read_table(io.BytesIO(files[-last:]))["fingerprint"][0].as_py()
        == recording["fingerprint"]
    )

    status, body = ask("junk")
    assert (status, json.loads(body)["reason"]) == (200, "no_samples")
    assert body.endswith(b"}\n")


def test_a_release_asks_which_it_is(ask, monkeypatch):
    monkeypatch.setenv("COMMIT", "abc")
    assert ask("/health", get=True) == (200, b'{"status":"ok","service":"parser"}')
    assert ask("/version", get=True) == (200, b'{"commit":"abc"}')
    assert ask("/else", get=True)[0] == 404


def test_a_failed_attempt_is_no_answer_and_does_not_tell_the_link(ask, monkeypatch, capfd):
    assert ask("gone?secret")[0] == 500
    assert ask("moved")[0] == 500
    assert ask("http://metadata.google.internal/")[0] == 500
    monkeypatch.setattr(serve, "MAX_FILE", 1000)
    assert ask("log")[0] == 500
    monkeypatch.undo()
    assert "secret" not in capfd.readouterr().err
