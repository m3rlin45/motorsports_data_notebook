# inferno-driving-coach design

This workspace member packages a stdio MCP server for PyPI. See
[installation and client configuration](README.md) and the
[original implementation plan](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/inferno-driving-coach/PLAN.md#L21-L201).

## Package boundaries

- Share session merging, vehicle lookup, report generation, images and
  grouping through the core library's `session_runner.py`. Preserve
  standalone command-line analysis and file grouping.
- `inferno_driving_coach/__init__.py` creates the server and registers
  `tools.py` and `prompts.py`. Keep the console and module entry points.
- Expose `analyze_session`, `group_sessions` and `list_profiles`.
  Return JSON with report and image paths from analysis. Keep optional
  profile selection, 1.03 top-lap threshold, one-based session numbers
  and output directory. Surface expected I/O and value errors as
  `ToolError` so the client receives the reason.
- Bundle both coaching workflows under `data/`. Adapt only the tool
  invocations from the fallback skills. Preserve the coaching content,
  day ordering and cross-session KPI review.

## Verification

From the repository root run `uv sync` and `just check`. In
`inferno-driving-coach/`, check `uv sync` and `uv run inferno-driving-coach`.
Verify that both prompts appear in the configured client and analyze a
test XRK. Also check `uv run python scripts/analyze_session.py <file>`
from the root.
