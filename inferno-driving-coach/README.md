# inferno-driving-coach

An MCP server for telemetry coaching. It runs on your machine, reads
telemetry files there, and talks to its client over stdio.

## Setup

You need an MCP client that can start local (stdio) servers, and
[uv](https://docs.astral.sh/uv/getting-started/installation/), with
`uvx` on the client's `PATH`. The package runs on Python 3.12 to 3.14,
and uv downloads a Python if you have none. If it picks a newer one, the
install fails: put `--python` and `3.14` before the package name in the
arguments.

In any client, set the command to `uvx` and its one argument to
`inferno-driving-coach`. The first start downloads over 100 MB of
packages, so it can take longer than the client waits.

### Claude Desktop and Claude Code

Add this entry to Claude Desktop's `claude_desktop_config.json` or
Claude Code's project or global MCP settings.

```json
{
  "mcpServers": {
    "inferno-driving-coach": {
      "command": "uvx",
      "args": ["inferno-driving-coach"]
    }
  }
}
```

### Codex

Run `codex mcp add inferno-driving-coach -- uvx inferno-driving-coach`,
or add this to `~/.codex/config.toml`. The timeout leaves room for the
first download; the default is 10 seconds.

```toml
[mcp_servers.inferno-driving-coach]
command = "uvx"
args = ["inferno-driving-coach"]
startup_timeout_sec = 120
```

Type `/mcp` in Codex to see the server.

## Tools and prompts

The first three are tools, which any MCP client can call. The last two
are prompts; whether they show up depends on the client.

- `group_sessions` groups files split by restarts by driver, venue
  and time gap (default 30 minutes).
- `list_profiles` lists vehicle profiles and channel mappings.
- `analyze_session` merges one session's AiM XRK/XRZ or iRacing IBT
  files and returns a JSON report on laps, corner consistency, braking,
  G utilization, suspension and tires. Set `output_dir` for the track
  map and input comparisons.
- `session_analysis` identifies three improvement areas, best execution
  and KPIs in a Markdown coaching report.
- `session_day_review` groups a directory of sessions and tracks
  progress and KPIs across the day.

## License

MIT
