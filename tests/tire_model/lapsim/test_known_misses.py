"""The gates' known misses, Okayama's (#558) and Fuji's (#572): reported as
such, the command exits 0 on them and 1 on anything worse or new."""

from __future__ import annotations

import copy

import pytest

from motorsports_data_notebook.tire_model.lapsim import cli, gates
from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_okayama as so

KERB = "kerbs against the by-eye list"
LINES = "pit lane: lines across against the by-eye list"
EDGES = "pit lane: edges off the track"

#: The figures of the build the misses were accepted on.
RECORDED = {
    "width": {"P5 (m)": 11.43, "P95 (m)": 14.53},
    KERB: {
        "missed": 0,
        "false": 0,
        "ends over 3 m": ["right 1108-1259 end", "right 2305-2322 start", "right 3073-3101 start"],
        "largest end error (m)": 6.75,
    },
    LINES: {"missed": [3300.0], "false": [3301.8]},
    EDGES: {"track part (m)": -0.13, "kerb part (m)": -0.22, "kerb stations inside": 1},
}


def _report(passed: dict[str, bool] | None = None) -> gates.GateReport:
    passed = passed or {}
    items = [gates.GateItem("centre-line length", passed.get("centre-line length", True), "1 m")]
    items += [
        gates.GateItem(name, passed.get(name, False), f"measured {k}", f"threshold {k}")
        for k, name in enumerate(RECORDED)
    ]
    items.append(gates.GateItem("sector lines", None, "not seen"))
    return gates.GateReport("SVO", "Okayama", items, notes=["Table: t.csv"])


def _run(monkeypatch, tmp_path, report, figures) -> tuple[int, gates.GateReport, str]:
    def run(*args, **kwargs):
        so.apply_known_misses(report, figures)
        return report

    monkeypatch.setattr(so, "run_survey_okayama", run)
    argv = ["--dataset-root", str(tmp_path), "--workspace", str(tmp_path / "ws"), "survey-okayama"]
    code = cli.main(argv + ["--offline", "--no-figures"])
    return code, report, report.to_markdown()


def _row(text: str, name: str) -> str:
    return next(ln for ln in text.splitlines() if ln.startswith(f"| {name} |"))


def test_known_misses_at_their_recorded_figures_exit_0(monkeypatch, tmp_path):
    code, rep, text = _run(monkeypatch, tmp_path, _report(), copy.deepcopy(RECORDED))
    assert code == 0 and rep.passed
    assert (
        "Overall: pass with 4 known misses (width; " + KERB + "; " + LINES + "; " + EDGES + ")"
        in text
    )
    assert "**FAIL**" not in text
    for k, name in enumerate(RECORDED):
        # the threshold and the measured text kept, the result its own word
        assert _row(text, name) == f"| {name} | threshold {k} | measured {k} | known miss |"
        assert rep.items[k + 1].passed is False
    assert _row(text, "centre-line length").endswith("| pass |")
    assert _row(text, "sector lines").endswith("| reported |")
    assert text.count("Known miss '") == 4 and "KNOWN_MISSES" in text
    assert rep.notes[-1] == "Table: t.csv"  # the misses' notes come first


@pytest.mark.parametrize(
    ("name", "figure", "value"),
    [
        (EDGES, "track part (m)", -0.14),
        (EDGES, "kerb part (m)", -0.226),
        (EDGES, "kerb stations inside", 2),
        (EDGES, "track part (m)", None),  # no edge read: worse
        ("width", "P5 (m)", 11.42),
        ("width", "P95 (m)", 15.01),
        (KERB, "largest end error (m)", 6.86),
        (KERB, "ends over 3 m", ["right 1108-1259 end", "left 267-365 start"]),
        (KERB, "false", 1),
        (LINES, "false", [3301.8, 3393.7]),
        (LINES, "missed", [3210.0]),
    ],
)
def test_worse_than_recorded_is_a_fail(monkeypatch, tmp_path, name, figure, value):
    figs = copy.deepcopy(RECORDED)
    figs[name][figure] = value
    code, rep, text = _run(monkeypatch, tmp_path, _report(), figs)
    assert code == 1 and not rep.passed
    assert "Overall: **FAIL**" in text
    assert _row(text, name).endswith("| **FAIL** |")
    assert sum(_row(text, n).endswith("| known miss |") for n in RECORDED) == 3
    assert f"'{name}' is worse than its known miss" in text


def test_within_rounding_is_still_the_known_miss(monkeypatch, tmp_path):
    figs = copy.deepcopy(RECORDED)
    figs[EDGES]["track part (m)"] = -0.134  # prints -0.13
    figs[KERB]["largest end error (m)"] = 6.84  # prints 6.8
    figs[LINES]["false"] = [3301.84]
    assert _run(monkeypatch, tmp_path, _report(), figs)[0] == 0


def test_a_missing_figure_is_a_fail(monkeypatch, tmp_path):
    figs = copy.deepcopy(RECORDED)
    del figs[LINES]
    code, _, text = _run(monkeypatch, tmp_path, _report(), figs)
    assert code == 1 and _row(text, LINES).endswith("| **FAIL** |")


def test_another_item_failing_exits_1(monkeypatch, tmp_path):
    code, rep, text = _run(
        monkeypatch, tmp_path, _report({"centre-line length": False}), copy.deepcopy(RECORDED)
    )
    assert code == 1 and not rep.passed
    assert "Overall: **FAIL**" in text
    assert _row(text, "centre-line length").endswith("| **FAIL** |")
    assert all(_row(text, n).endswith("| known miss |") for n in RECORDED)


def test_a_known_miss_that_passes_says_its_entry_can_go(monkeypatch, tmp_path):
    code, rep, text = _run(monkeypatch, tmp_path, _report({"width": True}), copy.deepcopy(RECORDED))
    assert code == 0
    assert _row(text, "width").endswith("| pass |")
    assert "Known miss 'width' now passes: its entry in KNOWN_MISSES" in text
    assert "can be removed" in text
    assert "Overall: pass with 3 known misses (" + KERB + "; " in text


def test_a_known_miss_not_measured_stays_reported():
    rep = _report({KERB: None})  # type: ignore[dict-item]
    so.apply_known_misses(rep, copy.deepcopy(RECORDED))
    assert _row(rep.to_markdown(), KERB).endswith("| reported |")
    assert not any(KERB in n for n in rep.notes)


def test_every_known_miss_has_a_reason_and_figures():
    for name, (reason, bounds) in so.KNOWN_MISSES.items():
        assert reason and bounds
        assert {b.figure for b in bounds} <= set(RECORDED[name])


def test_an_ordinary_report_is_unchanged():
    rep = gates.GateReport(
        "B1",
        "t",
        [
            gates.GateItem("a", True, "1", "x"),
            gates.GateItem("b", False, "2", "y"),
            gates.GateItem("c", None, "3", "z", "more"),
        ],
        notes=["n"],
    )
    assert not rep.passed
    assert rep.to_markdown() == (
        "# B1: t\n\nOverall: **FAIL**\n\n| Check | Threshold | Measured | Result |\n"
        "|---|---|---|---|\n| a | x | 1 | pass |\n| b | y | 2 | **FAIL** |\n"
        "| c | z | 3 | reported |\n\nn\n\n## c\n\nmore\n"
    )
    rep.items[1].passed = True
    assert rep.passed and "\nOverall: pass\n" in rep.to_markdown()


# ------------------------------------------------------------------ Fuji (#572)

HEIGHTS = "kerbs' heights"
#: The figures of the build Fuji's known miss was accepted on.
FUJI_RECORDED = {
    HEIGHTS: {"figures off over 1 cm": ["left 2888-2904 top"], "left 2888-2904 top off (cm)": 3.5}
}


def _fuji_report(passed: bool) -> gates.GateReport:
    items = [
        gates.GateItem("track limits", True, "all"),
        gates.GateItem(HEIGHTS, passed, "kinds", "readings within 1 cm"),
    ]
    return gates.GateReport("SV", "Fuji", items, notes=["Cross-slope"])


def test_fuji_known_miss_at_its_recorded_figures():
    rep = _fuji_report(False)
    sv.apply_known_misses(rep, copy.deepcopy(FUJI_RECORDED), sv.KNOWN_MISSES, "survey.py")
    text = rep.to_markdown()
    assert rep.passed and "Overall: pass with 1 known miss (kerbs' heights)" in text
    assert _row(text, HEIGHTS).endswith("| known miss |")
    assert "KNOWN_MISSES in survey.py" in rep.notes[0] and "#627" in rep.notes[0]
    assert rep.notes[-1] == "Cross-slope"


@pytest.mark.parametrize(
    ("figure", "value"),
    [
        ("left 2888-2904 top off (cm)", 3.56),  # further off
        ("figures off over 1 cm", ["left 2888-2904 top", "left 640-720 mid"]),  # another row
        ("figures off over 1 cm", ["left 2888-2904 mid"]),  # another figure of the row
    ],
)
def test_fuji_worse_or_another_figure_is_a_fail(figure, value):
    figs = copy.deepcopy(FUJI_RECORDED)
    figs[HEIGHTS][figure] = value
    rep = _fuji_report(False)
    sv.apply_known_misses(rep, figs, sv.KNOWN_MISSES, "survey.py")
    assert not rep.passed and _row(rep.to_markdown(), HEIGHTS).endswith("| **FAIL** |")
    assert "'kerbs' heights' is worse than its known miss" in rep.notes[0]


def test_fuji_known_miss_that_passes_says_its_entry_can_go():
    rep = _fuji_report(True)
    sv.apply_known_misses(rep, copy.deepcopy(FUJI_RECORDED), sv.KNOWN_MISSES, "survey.py")
    assert rep.passed and "\nOverall: pass\n" in rep.to_markdown()
    assert "its entry in KNOWN_MISSES (survey.py) can be removed" in rep.notes[0]


def test_fuji_known_miss_names_only_what_misses():
    reason, bounds = sv.KNOWN_MISSES[HEIGHTS]
    assert list(sv.KNOWN_MISSES) == [HEIGHTS] and reason
    assert {b.figure for b in bounds} <= set(FUJI_RECORDED[HEIGHTS])
    only = next(b for b in bounds if b.kind == "only")
    assert only.accepted == ("left 2888-2904 top",)
