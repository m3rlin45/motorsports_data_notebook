"""Tests for the joint (multi-task, partially supervised) compound EM."""

from __future__ import annotations

import hashlib
from dataclasses import dataclass

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.compound_infer import (
    apply_condition_seeds,
    fit_compounds_em,
)

CORNERS = ("fl", "fr", "rl", "rr")


@dataclass
class _FP:
    value: float


TAU = {("ToyCar", c, "dry"): _FP(200.0) for c in CORNERS}


def _session_laps(sid: str, k_true: float, n_laps: int = 12, noise: float = 1.0) -> pd.DataFrame:
    rng = np.random.default_rng(int(hashlib.sha1(sid.encode()).hexdigest()[:8], 16))
    t = np.linspace(120, 120 * n_laps, n_laps)
    g2 = rng.uniform(0.5, 1.1, n_laps)
    frac = 1 - np.exp(-t / 200.0)
    rows = {
        "session_id": [sid] * n_laps,
        "car": ["ToyCar"] * n_laps,
        "condition": ["dry"] * n_laps,
        "track_canonical": ["track_a"] * n_laps,
        "t_cum_s": t,
        "on_track_s": np.full(n_laps, 100.0),
        "heat_proxy": g2 * 100.0,
    }
    for c in CORNERS:
        rows[f"delta_t_{c}"] = k_true * g2 * frac + rng.normal(0, noise, n_laps)
    return pd.DataFrame(rows)


def _labels(entries: dict[str, str]) -> pd.DataFrame:
    return pd.DataFrame(
        [
            {"session_id": sid, "compound": comp, "source": "sidecar"}
            for sid, comp in entries.items()
        ]
    )


def _mixture_frame() -> pd.DataFrame:
    parts = [
        _session_laps("soft1", 30.0),
        _session_laps("soft2", 30.0),
        _session_laps("hard1", 60.0),
        _session_laps("hard2", 60.0),
        _session_laps("mystery_soft", 30.0),
        _session_laps("mystery_hard", 60.0),
        _session_laps("ambiguous", 45.0),
    ]
    return pd.concat(parts, ignore_index=True)


class TestFitCompoundsEM:
    def test_recovers_unlabeled_assignments_and_k(self):
        laps = _mixture_frame()
        labels = _labels({"soft1": "SOFT", "soft2": "SOFT", "hard1": "HARD", "hard2": "HARD"})
        k, assignments, multipliers = fit_compounds_em(laps, labels, TAU)

        by_unit = {(a.session_id, a.axle): a for a in assignments}
        assert by_unit[("mystery_soft", "all")].compound == "SOFT"
        assert by_unit[("mystery_soft", "all")].responsibility > 0.95
        assert by_unit[("mystery_hard", "all")].compound == "HARD"
        assert by_unit[("mystery_hard", "all")].responsibility > 0.95
        # Selection is forced: the mid-K session gets an assignment but is
        # flagged as fitting no known compound well.
        assert by_unit[("ambiguous", "all")].poor_fit
        # The decomposition keeps clusters honest despite the forced
        # assignment of a mid-K session.
        assert k[("ToyCar", "SOFT", "fl", "dry")][0] == pytest.approx(30.0, abs=3.0)
        assert k[("ToyCar", "HARD", "fl", "dry")][0] == pytest.approx(60.0, abs=3.0)
        m = multipliers["ToyCar"]
        assert m["HARD"] / m["SOFT"] == pytest.approx(2.0, rel=0.15)

    def test_pinned_labels_never_flip(self):
        laps = _mixture_frame()
        # Deliberately mislabel a hard session as SOFT: it must stay pinned.
        labels = _labels(
            {
                "soft1": "SOFT",
                "soft2": "SOFT",
                "hard1": "HARD",
                "hard2": "HARD",
                "mystery_hard": "SOFT",
            }
        )
        _, assignments, _m = fit_compounds_em(laps, labels, TAU)
        by_unit = {(a.session_id, a.axle): a for a in assignments}
        a = by_unit[("mystery_hard", "all")]
        assert a.pinned and a.compound == "SOFT" and a.responsibility == 1.0

    def test_single_compound_car_fits_without_latents(self):
        laps = pd.concat(
            [_session_laps("s1", 40.0), _session_laps("s2", 40.0), _session_laps("un", 40.0)],
            ignore_index=True,
        )
        labels = _labels({"s1": "ONLY", "s2": "ONLY"})
        k, assignments, multipliers = fit_compounds_em(laps, labels, TAU)
        assert k[("ToyCar", "ONLY", "fl", "dry")][0] == pytest.approx(40.0, abs=2.0)
        # Forced selection: the unlabeled session joins the only compound,
        # whose multiplier is anchored at 1.
        by_unit = {(a.session_id, a.axle): a for a in assignments}
        assert by_unit[("un", "all")].compound == "ONLY"
        assert multipliers["ToyCar"]["ONLY"] == pytest.approx(1.0, abs=0.01)

    def test_no_labels_no_output(self):
        laps = _mixture_frame()
        k, assignments, multipliers = fit_compounds_em(laps, laps.iloc[0:0], TAU)
        assert k == {} and assignments == [] and multipliers == {}


class TestApplyConditionSeeds:
    def test_seeds_uniform_condition_sessions_only(self):
        laps = pd.DataFrame(
            {
                "session_id": ["dry1", "dry1", "wet1", "mixed", "mixed"],
                "car": ["KK-SII"] * 5,
                "condition": ["dry", "dry", "wet", "dry", "wet"],
            }
        )
        labels = pd.DataFrame(columns=["session_id", "compound", "source"])
        out = apply_condition_seeds(labels, laps, {"KK-SII": {"dry": "DRY", "wet": "WET"}})
        got = dict(zip(out.session_id, out.compound))
        assert got == {"dry1": "DRY", "wet1": "WET"}  # mixed stays unlabeled

    def test_existing_labels_win(self):
        laps = pd.DataFrame({"session_id": ["s1"], "car": ["KK-SII"], "condition": ["dry"]})
        labels = pd.DataFrame(
            [
                {
                    "session_id": "s1",
                    "compound_front": "WET",
                    "compound_rear": "WET",
                    "source": "sidecar",
                }
            ]
        )
        out = apply_condition_seeds(labels, laps, {"KK-SII": {"dry": "DRY"}})
        assert len(out) == 1 and out.iloc[0].compound_front == "WET"

    def test_seeds_match_the_raw_car_not_the_pooled_one(self):
        """#393: a seed belongs to the tyres a raw car runs; the fit's pooling
        (``car`` = FJ) does not move it."""
        laps = pd.DataFrame(
            {
                "session_id": ["f1", "f2", "s1"],
                "car": ["FJ", "FJ", "FJ"],
                "raw_car": ["KK-F", "KK-F-V2", "KK-SII"],
                "condition": ["dry", "wet", "dry"],
            }
        )
        labels = pd.DataFrame(columns=["session_id", "compound", "source"])
        out = apply_condition_seeds(labels, laps, {"KK-F": {"dry": "DRY", "wet": "WET"}})
        assert dict(zip(out.session_id, out.compound)) == {"f1": "DRY"}
        pooled = apply_condition_seeds(labels, laps, {"FJ": {"dry": "DRY"}})
        assert pooled.empty

    def test_the_committed_seeds_cover_every_fj_car_alike(self):
        """The KK-SII, the KK-F and the KK-F-V2 run the same DRY/WET pair, so
        every raw car the fit pools as the FJ carries the same seed."""
        from motorsports_data_notebook.tire_etl.paths import default_dataset_root
        from motorsports_data_notebook.tire_model.compounds import load_condition_seeds
        from motorsports_data_notebook.tire_model.warmup_table import CAR_FIT_ALIASES

        seeds = load_condition_seeds(default_dataset_root())
        fj = sorted(raw for raw, pooled in CAR_FIT_ALIASES.items() if pooled == "FJ")
        assert fj == ["KK-F", "KK-F-V2", "KK-SII"]
        assert all(seeds.get(car) == {"dry": "DRY", "wet": "WET"} for car in fj)


def test_set_pressure_prior_resolves_a_thermally_ambiguous_session() -> None:
    """Compounds are run at characteristic cold pressures. A noisy session
    whose heat sits between the two toy clusters is called HARD on the
    thermal evidence alone; its 1.30 bar set pressure says SOFT, and with
    the labeled sessions' pressures as a prior the EM follows the pressure.
    (SOFT / HARD are the toy fixture's compound names, nothing more.)"""

    def with_pressure(df: pd.DataFrame, p: float) -> pd.DataFrame:
        df = df.copy()
        df["stint_id"] = 1
        for c in CORNERS:
            df[f"p_start_{c}"] = p
        return df

    noise = 5.0
    laps = pd.concat(
        [
            with_pressure(_session_laps("soft1", 30.0, noise=noise), 1.30),
            with_pressure(_session_laps("soft2", 30.0, noise=noise), 1.26),
            with_pressure(_session_laps("soft3", 30.0, noise=noise), 1.35),
            with_pressure(_session_laps("hard1", 60.0, noise=noise), 1.90),
            with_pressure(_session_laps("hard2", 60.0, noise=noise), 1.95),
            with_pressure(_session_laps("hard3", 60.0, noise=noise), 2.05),
            with_pressure(_session_laps("ambiguous", 50.0, noise=noise), 1.30),
        ],
        ignore_index=True,
    )
    labels = _labels(
        {
            "soft1": "SOFT",
            "soft2": "SOFT",
            "soft3": "SOFT",
            "hard1": "HARD",
            "hard2": "HARD",
            "hard3": "HARD",
        }
    )
    _, without, _ = fit_compounds_em(laps, labels, TAU, pressure_prior=False)
    _, with_prior, _ = fit_compounds_em(laps, labels, TAU)
    amb_without = next(a for a in without if a.session_id == "ambiguous")
    amb_with = next(a for a in with_prior if a.session_id == "ambiguous")
    assert amb_without.compound == "HARD"
    assert amb_with.compound == "SOFT" and amb_with.responsibility > 0.9


def test_the_fit_is_the_same_whatever_the_hash_seed(tmp_path) -> None:  # type: ignore[no-untyped-def]
    """The pressure prior sums the pinned sessions' pressures in an order of
    their own: the EM's numbers are bit for bit the same under any
    ``PYTHONHASHSEED`` (a set iterated in hash order moved the last bit)."""
    import os
    import subprocess
    import sys

    script = (
        "import pickle, sys\n"
        "from tests.tire_model import test_compound_infer as t\n"
        "import pandas as pd\n"
        "def wp(df, p):\n"
        "    df = df.copy(); df['stint_id'] = 1\n"
        "    for c in t.CORNERS: df[f'p_start_{c}'] = p\n"
        "    return df\n"
        "ps = {'s1': (30.0, 1.1), 's2': (30.0, 1.7), 's3': (30.0, 1.3), 's4': (30.0, 1.23),\n"
        "      'h1': (60.0, 1.91), 'h2': (60.0, 1.97), 'h3': (60.0, 2.03), 'x': (50.0, 1.3)}\n"
        "laps = pd.concat([wp(t._session_laps(s, k, noise=5.0), p) for s, (k, p) in ps.items()],\n"
        "                 ignore_index=True)\n"
        "labels = t._labels({s: ('SOFT' if s[0] == 's' else 'HARD') for s in ps if s != 'x'})\n"
        "out = t.fit_compounds_em(laps, labels, t.TAU)\n"
        "sys.stdout.write(repr(out))\n"
    )
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    runs = {
        subprocess.run(
            [sys.executable, "-c", script],
            check=True,
            capture_output=True,
            text=True,
            cwd=root,
            env={**os.environ, "PYTHONHASHSEED": str(seed)},
        ).stdout
        for seed in (1, 2, 3, 4)
    }
    assert len(runs) == 1
