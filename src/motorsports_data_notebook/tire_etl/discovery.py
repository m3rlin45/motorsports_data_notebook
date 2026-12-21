"""Discover AIM session files and parse their filenames."""

from __future__ import annotations

import re
from collections.abc import Mapping
from dataclasses import dataclass
from datetime import date as _date
from pathlib import Path
from typing import TYPE_CHECKING

from .tracks import normalize_track_name

if TYPE_CHECKING:
    from .overrides import FileOverride, OverrideKey

_SUFFIX_RE = re.compile(r"_([a-zA-Z])_(\d{3,5})\.xr[kz]$")


@dataclass(frozen=True)
class SessionCandidate:
    path: Path
    date: _date
    driver: str | None
    car: str | None
    track_raw: str | None
    track_canonical: str | None
    session_type: str | None
    run_num: int | None


def parse_filename(path: Path, date_hint: _date | None = None) -> SessionCandidate:
    """Parse an AIM filename into structured fields."""
    stem = path.name
    m = _SUFFIX_RE.search(stem)
    run_num: int | None = None
    if m:
        run_num = int(m.group(2))
        body = stem[: m.start()]
    else:
        body = path.stem

    parts = [p.strip() for p in body.split("_") if p.strip()]

    session_date = date_hint
    parent_name = path.parent.name
    try:
        y, mo, d = parent_name.split("-")
        session_date = _date(int(y), int(mo), int(d))
    except Exception:
        pass
    if session_date is None:
        session_date = _date(1970, 1, 1)

    driver = parts[0] if len(parts) >= 1 else None
    car = parts[1] if len(parts) >= 2 else None
    track_raw = parts[2] if len(parts) >= 3 else None
    session_type = " ".join(parts[3:]) if len(parts) > 3 else None

    track_canonical = normalize_track_name(track_raw) if track_raw else None

    return SessionCandidate(
        path=path,
        date=session_date,
        driver=driver,
        car=car,
        track_raw=track_raw,
        track_canonical=track_canonical,
        session_type=session_type,
        run_num=run_num,
    )


def scan_aim_tree(
    aim_root: Path,
    *,
    since: _date | None = None,
    only_car: str | None = None,
    overrides: Mapping[OverrideKey, FileOverride] | None = None,
) -> list[SessionCandidate]:
    """Walk ``aim_root`` and return parsed session candidates."""
    from .overrides import apply_override

    if not aim_root.exists():
        return []

    candidates: dict[Path, SessionCandidate] = {}
    picked_stems: set[tuple[Path, str]] = set()
    # Two passes: collect xrk first, then xrz only where no xrk exists.
    for ext in (".xrk", ".xrz"):
        for p in sorted(aim_root.rglob(f"*{ext}")):
            if any(seg.startswith(".tmp.") for seg in p.parts):
                continue
            if ext == ".xrz" and stem_key(p) in picked_stems:
                continue
            cand = apply_override(parse_filename(p), overrides)
            if since is not None and cand.date < since:
                continue
            if only_car is not None and (cand.car or "") != only_car:
                continue
            candidates[p] = cand
            picked_stems.add(stem_key(p))

    return list(candidates.values())


def stem_key(path: Path) -> tuple[Path, str]:
    """Identity of a recording regardless of extension and letter case."""
    return (path.parent, path.stem.lower())


def group_split_sessions(
    candidates: list[SessionCandidate],
    *,
    max_run_num_gap: int = 1,
) -> list[list[SessionCandidate]]:
    """Group candidates that belong to the same physical on-track session."""
    if not candidates:
        return []
    ordered = sorted(
        candidates,
        key=lambda c: (
            c.date,
            (c.driver or "").casefold(),
            (c.car or "").casefold(),
            c.track_canonical or "",
            (c.session_type or "").casefold(),
            c.run_num if c.run_num is not None else -1,
        ),
    )

    def _same(a: str | None, b: str | None) -> bool:
        return (a or "").casefold() == (b or "").casefold()

    groups: list[list[SessionCandidate]] = [[ordered[0]]]
    for cand in ordered[1:]:
        prev = groups[-1][-1]
        same_bucket = (
            prev.date == cand.date
            and _same(prev.driver, cand.driver)
            and _same(prev.car, cand.car)
            and prev.track_canonical == cand.track_canonical
            and _same(prev.session_type, cand.session_type)
        )
        sequential = (
            prev.run_num is not None
            and cand.run_num is not None
            and 0 < (cand.run_num - prev.run_num) <= max_run_num_gap
        )
        if same_bucket and sequential:
            groups[-1].append(cand)
        else:
            groups.append([cand])
    return groups
