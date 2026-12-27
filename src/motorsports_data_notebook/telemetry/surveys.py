"""Resolve one reviewed M1 survey version for a visible layout."""

from __future__ import annotations

import hashlib
from io import BytesIO
import json
import re
from pathlib import Path

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc

from ..tire_etl.paths import repo_root

INDEX = Path(__file__).resolve().parents[3] / "cloud/Service/M1.json"
FIELDS = {
    "session_id": pa.string(),
    "layout_id": pa.string(),
    "surveyed": pa.bool_(),
    "ver": pa.string(),
    "fingerprint": pa.string(),
    "ds_m": pa.float64(),
    "stations": pa.int64(),
    "length_m": pa.float64(),
    "scale": pa.float64(),
    "provenance": pa.string(),
    "licence": pa.string(),
    "gates": pa.string(),
}


def index():
    if not INDEX.exists():
        return {}
    return {r["layout_id"]: r for r in json.loads(INDEX.read_text(encoding="utf-8"))}


def relation(recordings):
    catalog = index()
    rows = []
    for sid, layout in sorted(
        set(zip(recordings["session_id"].to_pylist(), recordings["layout_id"].to_pylist())),
        key=repr,
    ):
        row = dict(catalog.get(layout, {}))
        if "gates" in row:
            row["gates"] = json.dumps(row["gates"], separators=(",", ":"))
        ready = "fingerprint" in row
        rows.append(
            dict(row, session_id=sid, layout_id=layout, surveyed=ready, ver="M1" if ready else None)
        )
    return pa.Table.from_pylist(rows, schema=pa.schema(FIELDS))


def asset(layout, rows, snapshot):
    if not isinstance(layout, str) or layout not in rows["layout_id"].to_pylist():
        raise ValueError("Layout outside telemetry selection")
    selected = rows.filter(pc.equal(rows["layout_id"], layout)).to_pylist()
    if all(r["surveyed"] is False for r in selected):
        return None
    fingerprint = selected[0]["fingerprint"]
    if not re.fullmatch(r"[a-z0-9_]+", layout) or any(
        r["ver"] != "M1" or not r["surveyed"] or r["fingerprint"] != fingerprint for r in selected
    ):
        raise ValueError("Inconsistent M1 survey")
    if snapshot is not None:
        data = snapshot.geometry[fingerprint]
    else:
        entry = index().get(layout)
        if not entry or any(
            entry.get(key) != selected[0][key] for key in ("fingerprint", "licence", "provenance")
        ):
            raise ValueError("Unapproved M1 survey")
        path = repo_root() / "data" / "lapsim" / "survey" / f"{layout}.npz"
        data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != fingerprint:
        raise ValueError("Survey digest mismatch")
    return data


def handoff(reader, layout, authorize):
    """A trusted live grant verifier approves this exact geometry revision."""
    row = index().get(layout)
    if (
        reader._pin
        or not row
        or "fingerprint" not in row
        or authorize(layout, row["fingerprint"]) is not True
    ):
        raise PermissionError("No operator geometry grant")
    circuit = reader.circuit(layout)
    if circuit is None:
        raise ValueError("Survey unavailable")
    target = BytesIO()
    np.savez_compressed(
        target, surface=circuit.surface, gps=circuit.gps, ds=circuit.ds, scale=circuit.scale
    )
    info = {key: row[key] for key in ("layout_id", "provenance", "licence")}
    data = target.getvalue()
    return (
        dict(
            info,
            source_fingerprint=row["fingerprint"],
            fingerprint=hashlib.sha256(data).hexdigest(),
        ),
        data,
    )
