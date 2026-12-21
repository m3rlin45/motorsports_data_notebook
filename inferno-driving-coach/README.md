# inferno-driving-coach

Run `uvx inferno-driving-coach` for MCP telemetry coaching. Add this
entry to Claude Desktop's `claude_desktop_config.json` or Claude Code's
project or global MCP settings.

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

## Tools and prompts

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
