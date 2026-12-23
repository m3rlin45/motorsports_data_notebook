"""Track registry: canonical names, coordinates, timezones."""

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
    "autopolis": TrackInfo(
        canonical="autopolis",
        display="Autopolis International Racing Course",
        lat=33.039,
        lon=130.973,
        timezone="Asia/Tokyo",
    ),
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
        canonical="minami",
        display="Minami Chiba Circuit",
        lat=35.488,
        lon=140.251,
        timezone="Asia/Tokyo",
    ),
    "okayama": TrackInfo(
        canonical="okayama",
        display="Okayama International Circuit",
        lat=34.914,
        lon=134.219,
        timezone="Asia/Tokyo",
    ),
    "sugo": TrackInfo(
        canonical="sugo",
        display="Sportsland SUGO",
        lat=38.142,
        lon=140.778,
        timezone="Asia/Tokyo",
    ),
}

_ALIASES: dict[str, str] = {
    "autopolis": "autopolis",
    "autopoliscircuit": "autopolis",
    "autopolisinternationalracingcourse": "autopolis",
    "tsukuba": "tsukuba_2000",
    "tsukuba2000": "tsukuba_2000",
    "tc2000": "tsukuba_2000",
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
    "sugo": "sugo",
    "sportslandsugo": "sugo",
    "sportslandsugointernationalracingcourse": "sugo",
}


def normalize_track_name(raw: str) -> str | None:
    """Map a raw filename track token to a canonical track ID."""
    key = "".join(c.lower() for c in raw if c.isalnum())
    return _ALIASES.get(key)


def get_track(canonical: str) -> TrackInfo | None:
    return _TRACKS.get(canonical)


def known_canonicals() -> list[str]:
    return sorted(_TRACKS.keys())
