# Round 2 brief for committee members

Round 1's five experiments are reported in `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/exp-x1.md` to `exp-x5.md` (raw outputs in `r1/x1/` to `r1/x5/`), against the
slate `r1/slate.md`. Read all five reports yourself; the chair is deliberately not summarizing them for you. The charter still binds.
This is round 2 of at most 3.

## Your task this round

Write `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/<your-name>.md` (at most about 120 lines), independently of the other members:

1. **Verdicts on your own round-1 hypotheses**: confirmed, killed, or open, with the numbers from the reports. Say plainly where
   you were wrong. Note any report whose method or reading you do not trust, and why.
2. **What the evidence now says** about (a) why the replay spins and why fits depend on the start, (b) why parameters sit on
   bounds, (c) why gentle turns over-respond. Separate what is established on development turns from what is still conjecture.
3. **Round-2 proposals, at most three, ranked.** Each is either a hypothesis still worth testing or a component of a candidate.
   Same six fields as round 1 (claim, mechanism, prediction, test, kill criterion, if true). Tests use the shared harness
   (`data/harness.py`), the protocol in `r1/m4-validation.md`, and development turns only. Say what the harness would need added.
4. **Candidate.** If you think a candidate can be assembled now, define it completely: model change, input rule, which parameters
   are fitted, fixed or tied and their bounds, the fit procedure (turns, loss, starts, budget), and the selection rule. For each
   element say whether it is inside #814's specification or needs the owner's decision, and whether it could be read as tuning a
   term to pass a gate (AGENTS.md) and why it is not. If you think no candidate is ready, say what is missing.
5. **Freeze rule.** What the candidate must show on development turns before the chair may read the held-out score once
   (bounds, extremes at +-10%, agreement of starts, #814's physics checks, inner-validation margins with standard errors).

## Constraints

- Round 3 is the last. Prefer proposals that can end in a frozen candidate or a clear "no candidate" over open-ended exploration.
- No new analysis runs beyond reading the reports and their raw outputs, unless a number you need is missing from them; then at
  most 4 cores and 10 minutes, development turns only, scripts under `r2/<your-name>/`.
- No held-out scores, nothing in `chair_only/`, no edits to tracked files, no commits, pushes, PRs or issue comments.

## Reply

Write your reply to the chair INTO the memo file itself as its first section, "Summary for the chair" (at most 200 words:
verdicts in one line each, your ranked proposals, and whether you think a candidate is ready). Then stop.
