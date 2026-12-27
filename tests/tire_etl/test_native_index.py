"""Keep the service's unpinned logger aliases in sync with the offline reader.

Regenerate with uv run --extra tire-etl python tests/tire_etl/test_native_index.py.
"""

from collections import defaultdict
import json
from pathlib import Path

from motorsports_data_notebook.profiles import DEFAULT_CHANNEL_NAMES, load_builtin_profiles
from motorsports_data_notebook.tire_etl.archive import load_registry
from motorsports_data_notebook.tire_etl.layouts import _LAYOUT_ALIASES, VENUES

ROOT = Path(__file__).resolve().parents[2]
NATIVE = ROOT / "cloud/Worker/Native.json"


def native_index():
    registry = load_registry(ROOT / "data/telemetry")
    aliases: dict[str, set[str]] = defaultdict(set)
    # iRacing's brake and throttle are fractions and its steering is radians.
    # The service only applies the native aliases below to AiM recordings.
    profiles = load_builtin_profiles()
    names = [
        DEFAULT_CHANNEL_NAMES,
        *(p.channel_names for k, p in profiles.items() if k != "iracing"),
    ]
    for mapping in names:
        for canonical, spec in registry.items():
            name = mapping.get(spec["key"], spec["key"])
            if name:
                aliases[name].add(canonical)
    layouts = dict(_LAYOUT_ALIASES)
    for venue in VENUES.values():
        for layout in venue.layouts:
            layouts[layout.layout_id.replace("_", "")] = layout.layout_id
    return dict(
        channels=[
            dict(name=name, canonical=next(iter(keys)))
            for name, keys in sorted(aliases.items())
            if len(keys) == 1
        ],
        layouts=[dict(name=name, layout=key) for name, key in sorted(layouts.items())],
    )


def test_native_index():
    assert json.loads(NATIVE.read_text()) == native_index()


if __name__ == "__main__":
    NATIVE.write_text(json.dumps(native_index(), separators=(",", ":")) + "\n")
