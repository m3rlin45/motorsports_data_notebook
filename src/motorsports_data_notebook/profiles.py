"""Vehicle profile mapping for AIM telemetry channel names."""

from __future__ import annotations

import importlib.resources
import os
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import TYPE_CHECKING, Any

import yaml

from ._util import validate_channel_names as _validate_channel_names

if TYPE_CHECKING:
    from ._types import LogFile
    from .roll_gradient import TrackWidths
    from .suspension import MotionRatios, ShockCalibration


# All canonical channel keys with their default values (Toyota 86 ZN6 / AiM MXP defaults)
DEFAULT_CHANNEL_NAMES: dict[str, str] = {
    "throttle": "PPS",
    # Throttle (butterfly) angle in degrees from the ECU, where the car logs
    # it next to — or instead of — a percentage (the KK-F's ``TA``).
    "throttle_angle": "",
    "brake": "BrakePress",
    "brake_rear": "",
    "gps_speed": "GPS Speed",
    "gps_latitude": "GPS Latitude",
    "gps_longitude": "GPS Longitude",
    "lateral_g": "LateralAcc",
    "inline_g": "InlineAcc",
    # Raw inertial channels for the tire ETL (``lateral_g`` / ``inline_g``
    # above are the *analysis* choice per vehicle and may point at the
    # logger's GPS-derived accelerations instead of the IMU).
    "imu_lateral_g": "LateralAcc",
    "imu_inline_g": "InlineAcc",
    "vertical_g": "VerticalAcc",
    "yaw_rate": "YawRate",
    "pitch_rate": "PitchRate",
    "roll_rate": "RollRate",
    "gps_altitude": "GPS Altitude",
    "gps_lateral_g": "GPS_LateralAcc",
    "gps_inline_g": "GPS_InlineAcc",
    "gps_yaw_rate": "GPS_Yaw_Rate",
    "steering": "SteerAngle",
    "rpm": "RPM",
    "gear": "Gear",
    "wheel_speed_fl": "WheelSpdFL",
    "wheel_speed_fr": "WheelSpdFR",
    "wheel_speed_rl": "WheelSpdRL",
    "wheel_speed_rr": "WheelSpdRR",
    "shock_fl": "LF_Shock_Pot",
    "shock_fr": "RF_Shock_Pot",
    "shock_rl": "LR_Shock_Pot",
    "shock_rr": "RR_Shock_Pot",
    "tpms_press_fl": "TPMS_Press_LF",
    "tpms_press_fr": "TPMS_Press_RF",
    "tpms_press_rl": "TPMS_Press_LR",
    "tpms_press_rr": "TPMS_Press_RR",
    "tpms_temp_fl": "TPMS_Temp_LF",
    "tpms_temp_fr": "TPMS_Temp_RF",
    "tpms_temp_rl": "TPMS_Temp_LR",
    "tpms_temp_rr": "TPMS_Temp_RR",
    **{f"tire_temp_fl_{i}": f"FL_Ch{i}" for i in range(1, 9)},
    **{f"tire_temp_fr_{i}": f"FR_Ch{i}" for i in range(1, 9)},
    **{f"tire_temp_rl_{i}": f"RL_Ch{i}" for i in range(1, 9)},
    **{f"tire_temp_rr_{i}": f"RR_Ch{i}" for i in range(1, 9)},
}

ALL_CANONICAL_KEYS: list[str] = list(DEFAULT_CHANNEL_NAMES.keys())

# Separator between logger ID and vehicle name in composite profile keys
PROFILE_KEY_SEPARATOR = "/"


@dataclass
class VehicleProfile:

    name: str
    channel_names: dict[str, str] = field(default_factory=lambda: DEFAULT_CHANNEL_NAMES.copy())
    motion_ratios: MotionRatios = field(default_factory=lambda: _default_motion_ratios())
    shock_calibration: ShockCalibration | None = None
    track_widths: TrackWidths | None = None
    corrections: dict[str, Any] = field(default_factory=dict)

    def get_channel_subset(self, keys: list[str]) -> dict[str, str]:
        return {k: self.channel_names[k] for k in keys if k in self.channel_names}


def _default_motion_ratios() -> MotionRatios:
    """Create default MotionRatios (deferred import to avoid circular dependency)."""
    from .suspension import MotionRatios

    return MotionRatios()


def _axle_calibration_to_dict(axle: Any) -> dict[str, Any]:
    data: dict[str, Any] = {
        "wheel_per_sensor": float(axle.wheel_per_sensor),
        "damper_per_sensor": float(axle.damper_per_sensor),
    }
    if axle.damper_per_wheel_fit is not None:
        data["damper_per_wheel"] = float(axle.damper_per_wheel_fit)
    if axle.wheel_r2 is not None:
        data["wheel_r2"] = float(axle.wheel_r2)
    if axle.damper_r2 is not None:
        data["damper_r2"] = float(axle.damper_r2)
    if axle.damper_wheel_r2 is not None:
        data["damper_wheel_r2"] = float(axle.damper_wheel_r2)
    if axle.points:
        data["points"] = [[float(v) for v in row] for row in axle.points]
    if axle.excluded_points:
        data["excluded_points"] = [int(i) for i in axle.excluded_points]
    return data


def _axle_calibration_from_dict(data: Any) -> Any:
    from .suspension import AxleShockCalibration

    if not isinstance(data, dict):
        raise ValueError("axle calibration must be a mapping")
    r2w = data.get("wheel_r2")
    r2d = data.get("damper_r2")
    r2dw = data.get("damper_wheel_r2")
    dpw = data.get("damper_per_wheel")
    return AxleShockCalibration(
        wheel_per_sensor=float(data["wheel_per_sensor"]),
        damper_per_sensor=float(data["damper_per_sensor"]),
        damper_per_wheel_fit=float(dpw) if dpw is not None else None,
        wheel_r2=float(r2w) if r2w is not None else None,
        damper_r2=float(r2d) if r2d is not None else None,
        damper_wheel_r2=float(r2dw) if r2dw is not None else None,
        points=[[float(v) for v in row] for row in (data.get("points") or [])],
        excluded_points=[int(i) for i in (data.get("excluded_points") or [])],
    )


def _profile_to_dict(profile: VehicleProfile) -> dict:
    data: dict[str, Any] = {
        "name": profile.name,
        "channel_names": dict(profile.channel_names),
        "motion_ratios": {
            "front_left": profile.motion_ratios.front_left,
            "front_right": profile.motion_ratios.front_right,
            "rear_left": profile.motion_ratios.rear_left,
            "rear_right": profile.motion_ratios.rear_right,
        },
    }
    if profile.corrections:
        data["corrections"] = profile.corrections
    if profile.shock_calibration is not None:
        data["shock_calibration"] = {
            "front": _axle_calibration_to_dict(profile.shock_calibration.front),
            "rear": _axle_calibration_to_dict(profile.shock_calibration.rear),
        }
    if profile.track_widths is not None:
        data["track_width_mm"] = {
            "front": float(profile.track_widths.front_mm),
            "rear": float(profile.track_widths.rear_mm),
        }
    return data


def _profile_from_dict(data: dict) -> VehicleProfile:
    channel_names = DEFAULT_CHANNEL_NAMES.copy()
    if "channel_names" in data:
        channel_names.update(data["channel_names"])

    from .suspension import MotionRatios, ShockCalibration

    shock_calibration: ShockCalibration | None = None
    cal_data = data.get("shock_calibration")
    if isinstance(cal_data, dict):
        try:
            shock_calibration = ShockCalibration(
                front=_axle_calibration_from_dict(cal_data.get("front")),
                rear=_axle_calibration_from_dict(cal_data.get("rear")),
            )
        except (KeyError, TypeError, ValueError, ZeroDivisionError):
            shock_calibration = None

    if shock_calibration is not None:
        defaults = shock_calibration.pot_wheel_ratios()
    else:
        defaults = MotionRatios.toyota_86_zn6()

    ratios_data = data.get("motion_ratios") or {}
    motion_ratios = MotionRatios(
        front_left=float(ratios_data.get("front_left", defaults.front_left)),
        front_right=float(ratios_data.get("front_right", defaults.front_right)),
        rear_left=float(ratios_data.get("rear_left", defaults.rear_left)),
        rear_right=float(ratios_data.get("rear_right", defaults.rear_right)),
    )

    track_widths = None
    tw_data = data.get("track_width_mm")
    if isinstance(tw_data, dict):
        from .roll_gradient import TrackWidths

        try:
            track_widths = TrackWidths(front_mm=tw_data["front"], rear_mm=tw_data["rear"])
        except (KeyError, TypeError, ValueError):
            track_widths = None

    return VehicleProfile(
        name=data.get("name", "Unknown"),
        channel_names=channel_names,
        motion_ratios=motion_ratios,
        shock_calibration=shock_calibration,
        track_widths=track_widths,
        corrections=data.get("corrections", {}),
    )


def profile_key(logger_id: str, vehicle: str | None = None) -> str:
    """Use the logger serial alone or the logger and vehicle together for loggers shared by multiple
    cars.
    """
    logger_id = str(logger_id).strip()
    if vehicle:
        return f"{logger_id}{PROFILE_KEY_SEPARATOR}{vehicle.strip()}"
    return logger_id


def split_profile_key(key: str) -> tuple[str, str | None]:
    """Inverse of :func:`profile_key`."""
    if PROFILE_KEY_SEPARATOR in key:
        logger_id, vehicle = key.split(PROFILE_KEY_SEPARATOR, 1)
        return logger_id, vehicle or None
    return key, None


def _parse_profiles_yaml(data: Any) -> tuple[dict[str, VehicleProfile], dict[str, VehicleProfile]]:
    if not isinstance(data, dict):
        return {}, {}

    profiles_section = data.get("profiles", {})
    if not isinstance(profiles_section, dict):
        profiles_section = {}

    parsed_profiles: dict[str, VehicleProfile] = {}
    for profile_id, profile_data in profiles_section.items():
        if isinstance(profile_data, dict):
            parsed_profiles[str(profile_id)] = _profile_from_dict(profile_data)

    logger_map = data.get("logger_map", {})
    if not isinstance(logger_map, dict):
        logger_map = {}

    result: dict[str, VehicleProfile] = {}
    for logger_id, entry in logger_map.items():
        logger_id_str = str(logger_id)
        if isinstance(entry, dict):
            default_id = entry.get("default")
            if default_id in parsed_profiles:
                result[profile_key(logger_id_str)] = parsed_profiles[default_id]
            by_vehicle = entry.get("by_vehicle", {})
            if isinstance(by_vehicle, dict):
                for vehicle, pid in by_vehicle.items():
                    if pid in parsed_profiles and vehicle is not None:
                        result[profile_key(logger_id_str, str(vehicle))] = parsed_profiles[pid]
        elif entry in parsed_profiles:
            result[profile_key(logger_id_str)] = parsed_profiles[entry]

    return parsed_profiles, result


def _read_profiles_yaml(path: Path) -> Any:
    """Read a YAML file, returning None if missing or invalid."""
    if not path.exists():
        return None
    try:
        with open(path) as f:
            return yaml.safe_load(f)
    except Exception:
        return None


def _load_profiles_file(path: Path) -> dict[str, VehicleProfile]:
    _, resolved = _parse_profiles_yaml(_read_profiles_yaml(path))
    return resolved


def _load_profile_definitions_file(path: Path) -> dict[str, VehicleProfile]:
    """Parse only the ``profiles`` section of a YAML profiles file (keyed by profile id)."""
    definitions, _ = _parse_profiles_yaml(_read_profiles_yaml(path))
    return definitions


def _get_user_profiles_path() -> Path:
    """Return the path to the user's profiles YAML file."""
    if sys.platform == "win32":
        base = Path(os.environ.get("APPDATA", Path.home() / "AppData" / "Roaming"))
    else:
        base = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config"))
    return base / "motorsports_data_notebook" / "profiles.yaml"


def _builtin_profiles_candidates() -> list[Path]:
    candidates: list[Path] = []
    # Try importlib.resources first (normal Python installs)
    try:
        ref = importlib.resources.files("motorsports_data_notebook.data").joinpath(
            "builtin_profiles.yaml"
        )
        with importlib.resources.as_file(ref) as path:
            candidates.append(Path(path))
    except Exception:
        pass
    # Fallback: relative to this file
    candidates.append(Path(__file__).parent / "data" / "builtin_profiles.yaml")
    # Fallback: PyInstaller _MEIPASS
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        candidates.append(
            Path(meipass) / "motorsports_data_notebook" / "data" / "builtin_profiles.yaml"
        )
    return candidates


def load_builtin_profiles() -> dict[str, VehicleProfile]:
    for path in _builtin_profiles_candidates():
        result = _load_profiles_file(path)
        if result:
            return result
    return {}


def load_profile_definitions() -> dict[str, VehicleProfile]:
    """Load all profile definitions keyed by profile id (e.g. ``"kk_f"``)."""
    definitions: dict[str, VehicleProfile] = {}
    for path in _builtin_profiles_candidates():
        builtin = _load_profile_definitions_file(path)
        if builtin:
            definitions.update(builtin)
            break
    definitions.update(_load_profile_definitions_file(_get_user_profiles_path()))
    return definitions


def load_user_profiles() -> dict[str, VehicleProfile]:
    return _load_profiles_file(_get_user_profiles_path())


def save_user_profiles(profiles: dict[str, VehicleProfile]) -> None:
    path = _get_user_profiles_path()
    path.parent.mkdir(parents=True, exist_ok=True)

    # Group profiles by identity to avoid duplicating profile definitions
    # Use profile name as the dedup key
    profile_defs: dict[str, dict] = {}
    profile_id_map: dict[str, str] = {}  # name -> profile_id

    logger_map: dict[str, Any] = {}

    for key, profile in profiles.items():
        profile_id = profile.name.lower().replace(" ", "_")
        if profile_id not in profile_defs:
            profile_defs[profile_id] = _profile_to_dict(profile)
            profile_id_map[profile.name] = profile_id
        pid = profile_id_map[profile.name]

        logger_id, vehicle = split_profile_key(key)
        existing = logger_map.get(logger_id)
        if vehicle is None:
            if isinstance(existing, dict):
                existing["default"] = pid
            else:
                logger_map[logger_id] = pid
        else:
            if not isinstance(existing, dict):
                entry: dict[str, Any] = {}
                if isinstance(existing, str):
                    entry["default"] = existing
                logger_map[logger_id] = entry
                existing = entry
            existing.setdefault("by_vehicle", {})[vehicle] = pid

    data = {
        "profiles": profile_defs,
        "logger_map": logger_map,
    }

    with open(path, "w") as f:
        yaml.dump(data, f, default_flow_style=False, sort_keys=False, allow_unicode=True)


def _lookup_vehicle(
    profiles: dict[str, VehicleProfile], logger_id: str, vehicle: str
) -> VehicleProfile | None:
    wanted = profile_key(logger_id, vehicle).lower()
    for key, profile in profiles.items():
        if key.lower() == wanted:
            return profile
    return None


def get_profile_for_logger(logger_id: str, vehicle: str | None = None) -> VehicleProfile | None:
    """Match the vehicle case-insensitively. Prefer its user profile, then its builtin profile, then
    logger defaults in the same order.
    """
    logger_id = str(logger_id)
    user_profiles = load_user_profiles()
    builtin_profiles = load_builtin_profiles()

    if vehicle:
        for source in (user_profiles, builtin_profiles):
            match = _lookup_vehicle(source, logger_id, vehicle)
            if match is not None:
                return match

    for source in (user_profiles, builtin_profiles):
        if logger_id in source:
            return source[logger_id]

    return None


def save_profile_for_logger(
    logger_id: str, profile: VehicleProfile, vehicle: str | None = None
) -> None:
    profiles = load_user_profiles()
    profiles[profile_key(logger_id, vehicle)] = profile
    save_user_profiles(profiles)


def get_logger_id(log: LogFile) -> str | None:
    """Return the AIM logger serial, the shared key "iracing" for IBT logs, or None."""
    if not hasattr(log, "metadata") or not isinstance(log.metadata, dict):
        return None
    val = log.metadata.get("Logger ID") or log.metadata.get("logger_id")
    if val is not None:
        return str(val)
    # iRacing: all IBT files use the same channel names
    if "session_info_yaml" in log.metadata:
        return "iracing"
    return None


def _vehicle_from_file_name(file_name: str) -> str | None:
    """Read the vehicle as the second underscore-delimited token of a Race Studio export filename."""
    stem = Path(file_name).name
    if "." in stem:
        stem = stem.rsplit(".", 1)[0]
    parts = stem.split("_")
    if len(parts) < 3:
        return None
    vehicle = parts[1].strip()
    return vehicle or None


def get_vehicle_name(log: LogFile, file_name: str | None = None) -> str | None:
    """Prefer Vehicle metadata. For AIM files without it, use the vehicle token of the Race Studio
    filename.
    """
    metadata = getattr(log, "metadata", None)
    if not isinstance(metadata, dict):
        return None
    for key in ("Vehicle", "Vehicle Name", "vehicle_name", "vehicle"):
        val = metadata.get(key)
        if isinstance(val, str) and val.strip():
            return val.strip()
    # Only AIM files follow the Race Studio naming scheme; "present" means the
    # same thing as in get_logger_id (an empty logger ID counts as absent).
    if not (metadata.get("Logger ID") or metadata.get("logger_id")):
        return None
    log_file_name = getattr(log, "file_name", None)
    if isinstance(log_file_name, str) and log_file_name:
        vehicle = _vehicle_from_file_name(log_file_name)
        if vehicle:
            return vehicle
    if file_name:
        return _vehicle_from_file_name(file_name)
    return None


def get_profile_for_log(log: LogFile) -> VehicleProfile | None:
    """Resolve the profile from both logger serial and vehicle. Return None when the logger is missing
    or unmapped.
    """
    logger_id = get_logger_id(log)
    if not logger_id:
        return None
    return get_profile_for_logger(logger_id, get_vehicle_name(log))


def is_iracing_session(log: LogFile) -> bool:
    return get_logger_id(log) == "iracing"
