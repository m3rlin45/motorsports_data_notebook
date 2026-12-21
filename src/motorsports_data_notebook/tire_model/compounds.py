"""Per-session tire-compound labels for model training and prediction."""

from __future__ import annotations

import logging
import re
from pathlib import Path

import pandas as pd
import pyarrow.parquet as pq

logger = logging.getLogger(__name__)

COMPOUNDS_FILE = "tire_compounds.yaml"

_CANONICAL = ("A052", "RE-71RS", "A050", "NS-2R", "AD09", "CR-S", "ZIII", "DRY", "WET")


def normalize_compound(raw: object) -> str | None:
    """Map a free-text compound mention to its canonical name, or None."""
    if raw is None or not isinstance(raw, str) or not raw.strip():
        return None
    s = re.sub(r"[\s\-_]", "", raw.upper())
    if s.startswith("SET:"):
        return "SET:" + s[4:].lower()
    if "A052" in s or s == "052":
        return "A052"
    if "71RS" in s or "RE71" in s:
        return "RE-71RS"
    if "NS2R" in s:
        return "NS-2R"
    if "A050" in s or s == "050":
        return "A050"
    if "AD09" in s:
        return "AD09"
    if "CRS" in s:
        return "CR-S"
    if "ZIII" in s or s == "Z3":
        return "ZIII"
    # Generic slick / rain tires: exact tokens only, so a condition word in a
    # free-text mention ("wet track") can never become a tire label.
    if s in ("DRY", "SLICK", "SLICKS", "SLICKTIRES", "SLICKTYRES", "DRYTIRES", "DRYTYRES"):
        return "DRY"
    if s in ("WET", "WETS", "WETTIRES", "WETTYRES", "RAIN", "RAINTIRES", "RAINTYRES"):
        return "WET"
    return None


def load_condition_seeds(dataset_root: Path) -> dict[str, dict[str, str]]:
    """The sidecar's declarative ``condition_seeds`` block."""
    import yaml

    sidecar_path = dataset_root / COMPOUNDS_FILE
    if not sidecar_path.exists():
        return {}
    doc = yaml.safe_load(sidecar_path.read_text(encoding="utf-8")) or {}
    out: dict[str, dict[str, str]] = {}
    for car, mapping in (doc.get("condition_seeds") or {}).items():
        if isinstance(mapping, dict):
            out[str(car)] = {str(k): str(v) for k, v in mapping.items() if v}
    return out


def load_compound_labels(dataset_root: Path) -> pd.DataFrame:
    """Return per-session compound labels: columns ``session_id, compound, source``."""
    import yaml  # local import to keep top-of-module deps minimal

    from ..tire_etl.telemetry import TelemetryReader

    labels = TelemetryReader(dataset_root).compound_labels()
    if labels is not None:
        return labels

    frames: list[pd.DataFrame] = []
    wheel_sets: dict[str, str] = {}

    sidecar_path = dataset_root / COMPOUNDS_FILE
    if sidecar_path.exists():
        doc = yaml.safe_load(sidecar_path.read_text(encoding="utf-8")) or {}
        for name, compound in (doc.get("wheel_sets") or {}).items():
            canon = normalize_compound(compound)
            if canon and not canon.startswith("SET:"):
                wheel_sets[str(name).lower()] = canon
        rows = []
        for entry in doc.get("sessions") or []:
            compound = normalize_compound(
                entry.get("compound") or entry.get("front") or entry.get("rear")
            )
            if compound is None:
                continue
            rows.append(
                {
                    "session_id": entry["session_id"],
                    "compound": compound,
                    "source": "sidecar",
                }
            )
        if rows:
            frames.append(pd.DataFrame(rows))

    matches_path = dataset_root / "notes_matches.parquet"
    if matches_path.exists():
        m = pq.read_table(
            matches_path,
            columns=[
                "session_id",
                "tire_compound_fl",
                "tire_compound_rl",
                "match_confidence",
            ],
        ).to_pandas()

        def _resolve(raw: object) -> str | None:
            canon = normalize_compound(raw)
            if canon is None:
                return None
            if canon.startswith("SET:"):
                return wheel_sets.get(canon[4:])
            return canon

        m["compound"] = m["tire_compound_fl"].map(_resolve)
        rear = m["tire_compound_rl"].map(_resolve)
        m["compound"] = m["compound"].fillna(rear)
        m = m[m["compound"].notna()]
        if len(m) > 0:
            m = (
                m.sort_values("match_confidence", ascending=False)
                .drop_duplicates("session_id")
                .assign(source="notes")
            )
            frames.append(m[["session_id", "compound", "source"]])

    if not frames:
        return pd.DataFrame(columns=["session_id", "compound", "source"])

    out = pd.concat(frames, ignore_index=True)
    out = out.drop_duplicates("session_id", keep="first").reset_index(drop=True)
    return out
