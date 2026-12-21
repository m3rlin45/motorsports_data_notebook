#!/usr/bin/env -S uv run --quiet --script
# /// script
# requires-python = ">=3.10"
# dependencies = ["fonttools[woff]>=4.50", "brotli>=1.1.0"]
# ///
"""Regenerate the web calculator's embedded Noto Sans JP subset.

The subset covers the web translations, printable ASCII, and the degree sign.
The source font and its license are pinned to the same google/fonts revision.

    uv run scripts/regen_tire_web_font.py --cache-dir /tmp/tire-web-font

Node.js loads the web translations. The source font is downloaded and cached
on first run. Both the download and cached copy must match the recorded digest.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

from fontTools.subset import Options, Subsetter  # type: ignore[import-untyped]
from fontTools.ttLib import TTFont  # type: ignore[import-untyped]
from fontTools.varLib.instancer import instantiateVariableFont  # type: ignore[import-untyped]

# The variable font at the last commit of google/fonts that changed it
# (295d98a, 2022-11-03, "Noto Sans JP: Version 2.004-H2 added"), which is also
# what main serves as of 2026-12-17: a fixed commit, so the file cannot change
# under the build.
SOURCE_FONT_URL = (
    "https://raw.githubusercontent.com/google/fonts/"
    "295d98a7a0c17c68f1341eaeea354e7960ea70d3/ofl/notosansjp/NotoSansJP%5Bwght%5D.ttf"
)
# SHA-256 of that file (9,589,900 bytes), read on 2026-12-17. A download or a
# cached copy with any other digest is refused.
SOURCE_FONT_SHA256 = "c2f3b4d463500a2ddcd3849cded1fceeb9fd6d1c32e6cbecd568453ba50fc68f"
# A failed download (a 504 has been seen) is tried again after these pauses, in
# seconds; each try gives up after DOWNLOAD_TIMEOUT seconds without an answer.
DOWNLOAD_PAUSES = (10, 30, 60)
DOWNLOAD_TIMEOUT = 120
TARGET_FAMILY_NAME = "Noto Sans JP"
WEB_ROOT = Path(__file__).resolve().parents[1] / "tire_pressure_calculator" / "web"


def collect_characters() -> str:
    """Load the translations and return the characters needing glyph coverage."""
    translations = subprocess.check_output(
        [
            "node",
            "--input-type=module",
            "-e",
            "const { STRINGS } = await import(process.argv[1]); "
            "process.stdout.write(JSON.stringify(STRINGS));",
            (WEB_ROOT / "js" / "strings.js").as_uri(),
        ],
        text=True,
        encoding="utf-8",
    )
    data = json.loads(translations)
    chars: set[str] = set()
    for lang in data.values():
        for value in lang.values():
            chars.update(value)
    ja_chars = "".join(sorted(c for c in chars if ord(c) > 0x7F))
    # Include basic ASCII printables + the degree sign, so the font can render
    # any text the UI throws at it without falling through to a different font
    # for Latin glyphs (which would look stylistically off).
    return "".join(chr(c) for c in range(0x20, 0x7F)) + "°" + ja_chars


def download_source_font() -> bytes:
    """The source font's bytes, tried again after each pause in DOWNLOAD_PAUSES.

    A try fails on a network error, an HTTP error or a digest that is not
    SOURCE_FONT_SHA256 (a truncated or replaced file); the last failure ends
    the build.
    """
    tries = len(DOWNLOAD_PAUSES) + 1
    for attempt in range(1, tries + 1):
        print(f"  Downloading {SOURCE_FONT_URL} (try {attempt} of {tries})")
        try:
            with urllib.request.urlopen(SOURCE_FONT_URL, timeout=DOWNLOAD_TIMEOUT) as resp:
                data: bytes = resp.read()
            digest = hashlib.sha256(data).hexdigest()
            if digest == SOURCE_FONT_SHA256:
                return data
            problem = f"SHA-256 {digest}, not the recorded {SOURCE_FONT_SHA256}"
        except OSError as error:  # URLError, HTTPError and timeouts are all OSErrors
            problem = str(error)
        print(f"  Download failed: {problem}")
        if attempt < tries:
            pause = DOWNLOAD_PAUSES[attempt - 1]
            print(f"  Trying again in {pause} s")
            time.sleep(pause)
    raise SystemExit(f"error: the source font could not be downloaded in {tries} tries")


def ensure_source_font(cache_dir: Path) -> Path:
    """Download the upstream Noto Sans JP variable font once, and check it."""
    cache_dir.mkdir(parents=True, exist_ok=True)
    source = cache_dir / "NotoSansJP-VF.ttf"
    if source.exists():
        if hashlib.sha256(source.read_bytes()).hexdigest() == SOURCE_FONT_SHA256:
            return source
        print("  The cached source font is not the recorded one; downloading it again")
    data = download_source_font()
    # Written beside the cache and then renamed, so that a build stopped midway
    # leaves no partial file to be taken for the font.
    partial = source.with_suffix(".partial")
    partial.write_bytes(data)
    partial.replace(source)
    return source


def rename_family(font: TTFont, family: str) -> None:
    """Set the family names after instancing so they describe the regular font."""
    name_table = font["name"]
    # Family (1) + Full (4) + Typographic family (16) + Postscript (6)
    for record_id, value in [
        (1, family),
        (4, family),
        (6, family.replace(" ", "")),
        (16, family),
    ]:
        # Set across all (platform, encoding, language) combos that already exist.
        for record in list(name_table.names):
            if record.nameID == record_id:
                record.string = value.encode(record.getEncoding())


def build_subset(source: Path, output: Path, text: str) -> None:
    """Instance the variable font at wght=400 and subset to `text`."""
    font = TTFont(str(source))
    instantiateVariableFont(font, {"wght": 400}, inplace=True)
    rename_family(font, TARGET_FAMILY_NAME)

    options = Options()
    options.layout_features = ["*"]
    options.hinting = False
    options.desubroutinize = True
    options.recalc_bounds = True
    options.recalc_timestamp = False
    options.notdef_glyph = True
    options.notdef_outline = True
    subsetter = Subsetter(options=options)
    subsetter.populate(text=text)
    subsetter.subset(font)

    output.parent.mkdir(parents=True, exist_ok=True)
    font.save(str(output))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache-dir", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=WEB_ROOT / "fonts" / "NotoSansJP-Subset.ttf")
    args = parser.parse_args()

    text = collect_characters()
    ja_chars = [c for c in text if ord(c) > 0x7F]
    print(f"  Subsetting {len(ja_chars)} unique non-ASCII characters from the web translations")

    source = ensure_source_font(args.cache_dir)
    build_subset(source, args.output, text)
    size_kb = args.output.stat().st_size / 1024
    print(f"  Wrote {args.output} ({size_kb:.1f} KB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
