"""Per-session tire-compound labels for model training and prediction.

Two sources, in priority order:

1. ``data/tire_dataset/tire_compounds.yaml`` — the human-curated
   exception list (one compound per session — every run has one tire on
   all four corners): sessions the notes / comment parse cannot label,
   such as a day with no comment whose tire the previous day's notes
   establish. Authoritative wherever it has a value; kept minimal.
2. ``notes_matches.parquet`` — compounds the per-day LLM stage
   (``tire_etl.session_notes``) read from the run notes and from each
   file's own RaceStudio comment, normalized here. Wheel-set labels (``SET:<name>``) resolve
   through the sidecar's optional ``wheel_sets`` mapping (e.g. the 86's
   black wheels carried the RE-71RS set through 2025).

Sessions with no label are assigned jointly with the pressure regression
(EM, see compound_infer) — every run carries exactly one compound.
"""

from __future__ import annotations

import logging
import re
from pathlib import Path

import pandas as pd
import pyarrow.parquet as pq

logger = logging.getLogger(__name__)

COMPOUNDS_FILE = "tire_compounds.yaml"

# Canonical spellings for the tires this team runs. Extend as new tires
# appear in the notes. DRY / WET are the formula cars' generic slick and
# rain tires (the KK-F / KK-SII run one of each, chosen by the weather).
_CANONICAL = ("A052", "RE-71RS", "A050", "NS-2R", "AD09", "CR-S", "ZIII", "DRY", "WET")


def normalize_compound(raw: object) -> str | None:
    """Map a free-text compound mention to its canonical name, or None.

    ``SET:<name>`` wheel-set labels are returned verbatim (upper-cased name)
    so the caller can resolve them via the sidecar's wheel_sets mapping.
    """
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
    """The sidecar's declarative ``condition_seeds`` block.

    Maps ``raw car -> {track_condition -> compound}`` for cars whose tire
    choice follows the weather (the FJ cars' DRY/WET tires): an all-dry
    session seeds as the dry tire, an all-wet one as the wet tire, and a
    session whose laps mix conditions is left for signature inference.
    Keyed by the car the session names, not the pooled fit car
    (:func:`.compound_infer.apply_condition_seeds`).
    """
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
    """Return per-session compound labels: columns
    ``session_id, compound, source``.

    All four corners always run the same compound (team rule), so a label
    is one value per session. Two sources, in precedence order: the
    human-curated sidecar (``source = "sidecar"``) and the per-day parse of
    the run notes and the files' own RaceStudio comments
    (``tire_etl.session_notes``; ``source = "notes"``). Legacy
    per-axle sidecar entries (``front``/``rear``) are accepted and collapse
    to the front value.
    """
    import yaml  # local import to keep top-of-module deps minimal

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
            # One note-session may match several telemetry sessions; keep the
            # highest-confidence row per session.
            m = (
                m.sort_values("match_confidence", ascending=False)
                .drop_duplicates("session_id")
                .assign(source="notes")
            )
            frames.append(m[["session_id", "compound", "source"]])

    if not frames:
        return pd.DataFrame(columns=["session_id", "compound", "source"])

    out = pd.concat(frames, ignore_index=True)
    # Sidecar first (it was appended first) — drop notes rows it covers.
    out = out.drop_duplicates("session_id", keep="first").reset_index(drop=True)
    return out
