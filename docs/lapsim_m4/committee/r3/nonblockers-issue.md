Found while reviewing the M4 steering replay for #1137 (code at `81f33cfaea31`, the top of the stack #1138–#1152). None of these blocked that work and none has been investigated further; each line is a reviewer's or experimenter's observation.

**Fit agreement check**
- [ ] The "best three starts within 1%" check (`turn_score.py`, near line 126) passes while fits differ: in one training split two of eight starts ended 69% worse, and in another only two of eight reached the best basin while the two best minima differed by 0.14 in front grip C. It also does not look at whether the compared fits stopped on the evaluation budget.

**Formula baseline and calibration**
- [ ] `turn_score._split` gives setup C the lag of setup B's gyro installation, although C's sessions have a different median in `docs/lapsim_m4/M4-calibration.csv`.
- [ ] `turns.fit` leaves the simple formula about 0.1 s early on training turns (setup A RMSE 4.108 → 3.626°/s with a 0.12 s shift).
- [ ] `turn_score.py` (near lines 114–119) fits the formula's scale and lag per setup period; #813's text says only the extra steering is per period.
- [ ] `turns.py` (near line 89) selects windows on steering over 10°, so steer-space fits (`turns.fit`, the balance number) are truncated on their dependent variable at low lateral g.

**Two-wheel model**
- [ ] Normal load in `bicycle._forces` ignores bank, grade and crest, although `circuit.load_terms` provides them.
- [ ] Derived, not isolated: the two-stage integrator at 5 ms is unstable for a rear stiffness above about 40.8 × speed (326/rad at 8 m/s); any experiment that raises the stiffness bound should stay well below that.
- [ ] One setup-C direction-change window (Tsukuba, 2026-10-23, 1,043 samples) turns extreme at delays of 0.16 s and above with otherwise fitted values.

**Handoff and tooling**
- [ ] The equal arm's objective is described in `docs/lapsim_m4/README.md` but is not in the checked-in code, so that arm cannot be refitted from the stack.
- [ ] `uv` warns on every run that the `if-necessary-or-explicit` pre-release mode in the project settings is deprecated.
- [ ] mypy reports an unused override section in `pyproject.toml` (`respx.*`, `tkinterdnd2.*`).
