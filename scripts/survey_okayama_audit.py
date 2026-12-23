"""Inspect the Okayama road, kerb footprints and pit joins in both orthophotos."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_okayama as so
from motorsports_data_notebook.tire_model.lapsim import survey_okayama_registration as reg
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura as sd
from motorsports_data_notebook.tire_model.lapsim.survey_imagery import Displacement
from motorsports_data_notebook.tire_model.lapsim.survey_kerbs import fit_bright_band_section
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

CREDIT = f"{reg.IBOX_ATTRIBUTION}\n{reg.GSI_ATTRIBUTION}"


def photo_samples(
    photo: sv.Ortho, east: np.ndarray, north: np.ndarray, displacement: Displacement | None
) -> np.ndarray:
    if displacement is not None:
        delta = displacement(np.column_stack((east.ravel(), north.ravel())))
        east = east + delta[:, 0].reshape(east.shape)
        north = north + delta[:, 1].reshape(north.shape)
    return so.ortho_bilinear(photo, east, north)


def edge_strip(
    track: SurveyTrack, side: str, photo: sv.Ortho, displacement: Displacement | None
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Bilinear RGB strips in the iBox frame, with distance outward of the surveyed edge."""
    ss = np.arange(10 * len(track.s)) / 10.0
    d = np.arange(-40, 81) / 20.0
    sign = 1 if side == "left" else -1

    def at(key: str) -> np.ndarray:
        return np.asarray(np.interp(ss, track.s, track.columns[key], period=track.length_m))

    # Include the closing interval without unwrapping backwards across the gate.
    heading = np.interp(
        ss,
        np.r_[track.s, track.length_m],
        np.r_[
            track.heading,
            track.heading[0]
            + 2 * np.pi * np.rint((track.heading[-1] - track.heading[0]) / (2 * np.pi)),
        ],
    )
    off = sign * (at(side + "_m")[:, None] + d)
    east = at("x_m")[:, None] - np.sin(heading)[:, None] * off
    north = at("y_m")[:, None] + np.cos(heading)[:, None] * off
    return ss, d, photo_samples(photo, east, north, displacement)


def inner_edge_offsets(
    s: np.ndarray, d: np.ndarray, rgb: np.ndarray, *, native: bool
) -> tuple[np.ndarray, np.ndarray]:
    """First half-rise on a 3 m centred P75 grey section, with contrast screening."""
    grey = rgb.mean(axis=-1)
    near = (np.round(s * 10).astype(int)[:, None] + np.arange(-15, 16)) % len(grey)
    q = np.percentile(grey[near], 75, axis=1)
    delta = 3 if native else 6
    ramp = q[:, 24 + delta : 57 + delta] - q[:, 24 - delta : 57 - delta]
    peak = np.max(ramp, axis=1)
    inner = d[np.argmax(ramp, axis=1) + 24]
    base = np.median(q[:, 10:25], axis=1)
    top = np.max(q[:, 30:55], axis=1)
    h = q[:, 24:61] - ((base + top) / 2)[:, None]
    rising = (h[:, :-1] <= 0) & (h[:, 1:] > 0)
    j = np.argmax(rising, axis=1)
    k = np.arange(len(s))
    mid = d[24 + j] + 0.05 * (-h[k, j]) / (h[k, j + 1] - h[k, j] + 1e-6)
    good = (
        (peak >= (20 if native else 12))
        & (top - base >= (24 if native else 16))
        & rising.any(axis=1)
        & (np.abs(inner - mid) < 0.20)
    )
    return mid, good


def draw_strips(
    s: np.ndarray,
    d: np.ndarray,
    rgb: np.ndarray,
    track: SurveyTrack,
    side: str,
    source: str,
    out: Path,
) -> None:
    from matplotlib import pyplot as plt

    width = track.columns[f"{side}_kerb_m"] - track.columns[f"{side}_m"]
    # Display the full lap in 200 m strips. Interpolation cannot recover detail.
    for first in range(0, len(track.s), 1200):
        rows = range(first, min(first + 1200, len(track.s)), 200)
        fig, axes = plt.subplots(len(rows), 1, squeeze=False, figsize=(16, len(rows) * 2))
        for ax, start in zip(axes[:, 0], rows, strict=True):
            stop = min(start + 200, len(track.s))
            data = (s >= start) & (s < stop)
            on = (track.s >= start) & (track.s < stop)
            ax.imshow(
                np.clip(rgb[data].transpose(1, 0, 2) / 255, 0, 1),
                extent=(start, stop, d[-1], d[0]),
                aspect="auto",
                interpolation="none",
            )
            ax.axhline(0, color="cyan", lw=0.5)
            ax.plot(track.s[on], width[on], color="yellow", lw=0.7)
            ax.set(ylim=(d[-1], d[0]), ylabel="outward (m)", xlim=(start, stop))
        fig.suptitle(f"{source}, {side}: cyan asphalt edge, yellow outer kerb")
        fig.text(0.01, 0.01, CREDIT, fontsize=7)
        fig.tight_layout(rect=(0, 0.04, 1, 0.94))
        fig.savefig(out / f"{side}_{source}_{first:04d}.png", dpi=125)
        plt.close(fig)


def check_kerbs(track: SurveyTrack, before: SurveyTrack, photo: sv.Ortho, out: Path) -> None:
    """Width fit on the alternating-block spans, independently of the new footprint tips."""
    rows = []
    compare = []
    # At these strips the outer painted band or detached side road makes
    # the white-block fit a different geometric feature.
    excluded = {("left", 3316), ("right", 2239), ("right", 2312)}
    for side in ("left", "right"):
        old = before.columns[f"{side}_kerb_m"] - before.columns[f"{side}_m"]
        new = track.columns[f"{side}_kerb_m"] - track.columns[f"{side}_m"]
        for a, b in so._runs_closed(np.isfinite(old)):
            values = []
            for start in range(a, b - 4, 5):
                stop = start + 5
                fit = fit_bright_band_section(before, photo, side, start, stop, 1.05)
                mask = (track.s >= start) & (track.s < stop)
                revised = float(np.nanmedian(new[mask]))
                rows.append(
                    (
                        side,
                        start,
                        stop,
                        fit.inner_m,
                        fit.outer_m,
                        fit.table_width_m,
                        revised,
                        fit.blur_m,
                        fit.rms_grey,
                        fit.contrast_grey,
                        fit.at_bound,
                    )
                )
                if (side, a) not in excluded:
                    values.append((fit.table_width_m - fit.outer_m, revised - fit.outer_m))
            compare.extend(values)
    import csv

    with (out / "kerb_fits.csv").open("w", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(
            [
                "side",
                "from_m",
                "to_m",
                "inner_m",
                "outer_m",
                "before_width_m",
                "revised_width_m",
                "blur_m",
                "rms_grey",
                "contrast_grey",
                "at_bound",
            ]
        )
        writer.writerows(rows)
    errors = np.asarray(compare)
    print(f"{len(errors)} five-metre fits on single contiguous bright bands")
    for k, time in enumerate(("before", "after")):
        v = errors[:, k]
        print(
            f"{time}: signed median {np.median(v):+.3f} m, "
            f"absolute median/P90 {np.percentile(abs(v), [50, 90]).round(3)} m"
        )
    print("Same-image agreement; excludes the two outer red bands and the service-road junction.")


def draw_joins(
    track: SurveyTrack,
    pit: SurveyTrack,
    photo: sv.Ortho,
    gsi: sv.Ortho,
    warp: Displacement,
    out: Path,
) -> None:
    from matplotlib import pyplot as plt

    road = sp._Track(track.columns)
    traces = []
    for t, color in ((track, "cyan"), (pit, "magenta")):
        for side in ("left", "right"):
            s, d = road.foot(t.columns[f"{side}_x_m"], t.columns[f"{side}_y_m"])
            traces.append((s, -d, color))
    c = track.columns
    for name, spans in (
        ("entry", [(2990, 3050), (3050, 3110), (3110, 3170)]),
        ("exit", [(0, 60), (60, 120), (120, 180)]),
    ):
        fig, axes = plt.subplots(3, 2, figsize=(18, 13))
        for k, (a, b) in enumerate(spans):
            s = np.arange(a, b + 0.01, 0.125)
            d = np.arange(-9, 26, 0.125)
            h = np.interp(s, track.s, track.heading)
            x, y = np.interp(s, track.s, track.x), np.interp(s, track.s, track.y)
            east = x[None, :] + np.sin(h)[None, :] * d[:, None]
            north = y[None, :] - np.cos(h)[None, :] * d[:, None]
            for j, (im, field, title) in enumerate(
                ((photo, None, "iBox"), (gsi, warp, "aligned GSI"))
            ):
                ax = axes[k, j]
                rgb = photo_samples(im, east, north, field)
                ax.imshow(np.clip(rgb / 255, 0, 1), extent=(a, b, d[-1], d[0]), aspect="equal")
                for st, dist, color in traces:
                    on = (st >= a) & (st <= b) & (dist >= d[0]) & (dist <= d[-1])
                    ax.plot(st[on], dist[on], ".-", ms=2, color=color, lw=0.7)
                on = (track.s >= a) & (track.s <= b)
                for column, color in (("right_kerb_m", "lime"), ("right_blend_m", "orange")):
                    ax.plot(track.s[on], c[column][on], ".-", ms=2, lw=0.8, color=color)
                ax.set(xlim=(a, b), ylim=(d[-1], d[0]), title=title, xticks=np.arange(a, b + 1, 5))
                ax.grid(color="gray", alpha=0.25)
        fig.suptitle("Cyan track edge, magenta pit edge, green outer kerb, orange blend")
        fig.text(0.01, 0.01, CREDIT, fontsize=8)
        fig.tight_layout(rect=(0, 0.04, 1, 0.95))
        fig.savefig(out / f"{name}.png", dpi=150)
        plt.close(fig)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--table", type=Path, default=so.default_table_path())
    parser.add_argument(
        "--before", type=Path, help="Unrefined table for the five-metre kerb comparisons."
    )
    parser.add_argument("--cache", type=Path, default=reg.DEFAULT_CACHE)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    from matplotlib import font_manager, pyplot as plt

    family = "Noto Sans CJK JP"
    try:
        font_manager.findfont(family, fallback_to_default=False, rebuild_if_missing=False)
    except ValueError:
        # A font installed after Matplotlib cached its font list can be
        # present on disk but missing from that list. Register it for this
        # process without replacing the user's font cache.
        font_path = next(
            (
                path
                for path in sorted(font_manager.findSystemFonts())
                if "NotoSansCJK-Regular" in Path(path).name
            ),
            None,
        )
        if font_path is None:
            parser.error(
                "Install Noto Sans CJK for the Japanese photo credits (fonts-noto-cjk on Debian)."
            )
        font_manager.fontManager.addfont(font_path)
        family = font_manager.FontProperties(fname=font_path).get_name()
    plt.rcParams["font.family"] = family
    out = args.out
    out.mkdir(parents=True, exist_ok=True)
    track = SurveyTrack.load(args.table, residuals=False)
    pit = SurveyTrack.load(args.table.with_name("okayama_gp_pit.csv"), residuals=False)
    photo = reg.load_ibox_mosaic(args.cache, offline=args.offline)
    gsi = sd.ortho_mosaic(args.cache, track.x, track.y, fetch=not args.offline, plane=so.PLANE)
    warp = reg.registration_displacement(args.cache, offline=args.offline)
    print(CREDIT)
    for side in ("left", "right"):
        for source, raster, field in (("ibox", photo, None), ("gsi", gsi, warp)):
            s, d, rgb = edge_strip(track, side, raster, field)
            offset, good = inner_edge_offsets(track.s, d, rgb, native=field is None)
            v = offset[good]
            print(
                f"{side} {source}: {len(v)} / {len(track.s)} usable; "
                f"median {np.median(v):+.3f} m, P90 absolute {np.percentile(abs(v), 90):.3f} m"
            )
            np.savetxt(
                out / f"{side}_{source}_edge.csv",
                np.c_[track.s, offset, good, track.columns[f"{side}_bridged"]],
                fmt="%.4f",
                delimiter=",",
                header="s_m,half_rise_m,usable,bridged",
            )
            draw_strips(s, d, rgb, track, side, source, out)
            del rgb
    if args.before:
        check_kerbs(track, SurveyTrack.load(args.before, residuals=False), photo, out)
    draw_joins(track, pit, photo, gsi, warp, out)


if __name__ == "__main__":
    main()
