"""Track registry: canonical names, coordinates, timezones.

Maintained by hand — when a new track appears in filenames, add it here with
approximate lat/lon (main straight is fine) and the IANA timezone. Coordinates
are only used to query Open-Meteo historical weather, so 3 decimal places is
plenty.

This file only maps *names* to a pooled canonical track id. Which layout of
a venue was actually driven (and whether the logger's lap beacon was on the
right start/finish line) is decided from GPS in :mod:`.layouts`, which holds
the per-venue gate geometry.
"""

from __future__ import annotations

from dataclasses import dataclass
from zoneinfo import ZoneInfo


@dataclass(frozen=True)
class TrackInfo:
    canonical: str  # stable ID for joins and directory names
    display: str  # human-readable name
    lat: float
    lon: float
    timezone: str  # IANA TZ; consumers wrap in ZoneInfo

    def tzinfo(self) -> ZoneInfo:
        return ZoneInfo(self.timezone)


# Canonical list. Keys are the lowercased track name tokens as they appear in
# AIM filenames (e.g. "Tsukuba"). Alias map below handles common variants.
_TRACKS: dict[str, TrackInfo] = {
    # Coordinates are the start/finish line as measured from GPS traces in the
    # dataset (they must stay within ~10 km of layouts.VENUES — tested). The
    # original Tsukuba/Sodegaura values were 28 km / 9 km off, so weather
    # fetched before 2026-10 for those venues came from the wrong place.
    "tsukuba_2000": TrackInfo(
        canonical="tsukuba_2000",
        display="Tsukuba Circuit (2000)",
        lat=36.150,
        lon=139.919,
        timezone="Asia/Tokyo",
    ),
    "sodegaura": TrackInfo(
        canonical="sodegaura",
        display="Sodegaura Forest Raceway",
        lat=35.395,
        lon=140.088,
        timezone="Asia/Tokyo",
    ),
    "fuji": TrackInfo(
        canonical="fuji",
        display="Fuji Speedway",
        lat=35.372,
        lon=138.927,
        timezone="Asia/Tokyo",
    ),
    "motegi": TrackInfo(
        canonical="motegi",
        display="Mobility Resort Motegi",
        lat=36.533,
        lon=140.228,
        timezone="Asia/Tokyo",
    ),
    "marutai": TrackInfo(
        canonical="marutai",
        display="Marutai Circuit",
        lat=35.290,
        lon=140.140,
        timezone="Asia/Tokyo",
    ),
    "suzuka": TrackInfo(
        canonical="suzuka",
        display="Suzuka Circuit",
        lat=34.844,
        lon=136.537,
        timezone="Asia/Tokyo",
    ),
    "minami": TrackInfo(
        # "MINAMI" / "MINAMI_CHIBA_1" in AIM metadata: Minami Chiba Circuit.
        # Coordinates measured from the GPS trace (S/F line).
        canonical="minami",
        display="Minami Chiba Circuit",
        lat=35.488,
        lon=140.251,
        timezone="Asia/Tokyo",
    ),
    "okayama": TrackInfo(
        # Okayama International Circuit (formerly TI Circuit Aida). No logs
        # yet: the control line as read in the Okayama iBox orthophoto (#558).
        canonical="okayama",
        display="Okayama International Circuit",
        lat=34.914,
        lon=134.219,
        timezone="Asia/Tokyo",
    ),
}

# Map arbitrary filename tokens (after lowercasing + stripping) to canonical IDs.
_ALIASES: dict[str, str] = {
    "tsukuba": "tsukuba_2000",
    "tsukuba2000": "tsukuba_2000",
    "tc2000": "tsukuba_2000",
    # Dash variants ("Tsukuba_Car" / "Tsukuba_Bike" in the Venue metadata):
    # same tarmac, S/F lines within ~2 m of each other.
    "tsukubacar": "tsukuba_2000",
    "tsukubabike": "tsukuba_2000",
    "sodegaura": "sodegaura",
    "fuji": "fuji",
    "fujispeedway": "fuji",
    "fujigp": "fuji",  # AIM files encode the GP layout as "Fuji GP" in the filename
    "fujishort": "fuji",
    "fujigpsh": "fuji",  # "Fuji GP Sh" (short/shortened GP layout variant)
    "motegi": "motegi",
    "motegieast": "motegi",
    "marutai": "marutai",
    "suzuka": "suzuka",
    "suzukacar": "suzuka",
    # Suzuka layouts pool under one venue (like Fuji GP/Short, Motegi/East).
    # Which layout was actually driven is decided from GPS in layouts.py.
    "suzukawest": "suzuka",
    "suzukaeast": "suzuka",
    "minami": "minami",
    "minamichiba": "minami",
    "minamichiba1": "minami",
    "okayama": "okayama",
    "okayamagp": "okayama",
    "okayamainternational": "okayama",
    "okayamainternationalcircuit": "okayama",
    "okayamacircuit": "okayama",
    "tiaida": "okayama",
    "ticircuitaida": "okayama",
    "aida": "okayama",
}


def normalize_track_name(raw: str) -> str | None:
    """Map a raw filename track token to a canonical track ID.

    Returns None if the token is unknown. Callers should then record the raw
    value in the ``track`` column and leave ``track_canonical`` as null.
    """
    key = "".join(c.lower() for c in raw if c.isalnum())
    return _ALIASES.get(key)


def get_track(canonical: str) -> TrackInfo | None:
    return _TRACKS.get(canonical)


def known_canonicals() -> list[str]:
    return sorted(_TRACKS.keys())
