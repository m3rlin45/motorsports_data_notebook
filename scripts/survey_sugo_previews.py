"""Export offline SUGO aerial comparisons, corner figures and 3D/profile maps."""

from __future__ import annotations

import argparse
import base64
import io
import json
from dataclasses import dataclass
from pathlib import Path
from typing import cast

import numpy as np
from PIL import Image

from motorsports_data_notebook.tire_model.lapsim import survey as sv

REPO = Path(__file__).resolve().parents[1]
SURVEY = REPO / "data/lapsim/survey"
DEFAULT_CACHE = REPO / "workspace/lapsim/sugo"
DEFAULT_OUTPUT = REPO / "workspace/track_map/sugo"
TEMPLATE = Path(__file__).with_name("survey_sugo_aerial.html")
CELL = 0.2
REGIONS = [
    ("T1", 225, 355),
    ("T2", 345, 485),
    ("T4", 700, 855),
    ("T5–T6", 840, 995),
    ("Back straight", 1380, 1810),
    ("Final entry", 2550, 2730),
    ("Final inside", 2710, 2970),
    ("Final exit", 2950, 3200),
]

Bounds = tuple[float, float, float, float]  # west, south, east, north
Columns = dict[str, np.ndarray]


def limits(z: np.ndarray, pad: float = 8) -> Bounds:
    return (
        float(np.floor(z.real.min() - pad)),
        float(np.floor(z.imag.min() - pad)),
        float(np.ceil(z.real.max() + pad)),
        float(np.ceil(z.imag.max() + pad)),
    )


def edges(columns: Columns) -> list[np.ndarray]:
    return [columns[side + "_x_m"] + 1j * columns[side + "_y_m"] for side in ("left", "right")]


def kerb_outlines(columns: Columns, selected: np.ndarray | None = None) -> list[np.ndarray]:
    """Join each contiguous kerb's surveyed asphalt edge to its outer edge."""
    ref = columns["x_m"] + 1j * columns["y_m"]
    normal = 1j * np.exp(1j * columns["heading_rad"])
    outlines = []
    for edge, side, sign in zip(edges(columns), ("left", "right"), (1, -1), strict=True):
        outer = ref + sign * normal * columns[side + "_kerb_m"]
        finite = np.isfinite(outer)
        if selected is not None:
            finite &= selected
        idx = np.flatnonzero(finite)
        for run in np.split(idx, np.flatnonzero(np.diff(idx) > 1) + 1):
            if len(run) > 1:
                outlines.append(np.r_[edge[run], outer[run][::-1]])
    return outlines


def selection(columns: Columns, lo: float, hi: float) -> np.ndarray:
    return (columns["s_m"] >= lo) & (columns["s_m"] <= hi)


@dataclass(frozen=True)
class Raster:
    rgb: np.ndarray
    bounds: Bounds

    def crop(self, bounds: Bounds) -> Raster:
        """A native-pixel subimage covering the requested bounds."""
        west, south, east, north = self.bounds
        x0, y0, x1, y1 = bounds
        if x0 < west or y0 < south or x1 > east or y1 > north:
            raise ValueError(f"Raster {self.bounds} does not cover {bounds}")
        h, w = self.rgb.shape[:2]
        dx = (east - west) / w
        dy = (north - south) / h
        left = max(0, int(np.floor((x0 - west) / dx)))
        right = min(w, int(np.ceil((x1 - west) / dx)))
        top = max(0, int(np.floor((north - y1) / dy)))
        bottom = min(h, int(np.ceil((north - y0) / dy)))
        extent = (west + left * dx, north - bottom * dy, west + right * dx, north - top * dy)
        return Raster(self.rgb[top:bottom, left:right], extent)

    def data_uri(self) -> str:
        buffer = io.BytesIO()
        Image.fromarray(self.rgb).save(
            buffer, format="JPEG", quality=95, subsampling=0, optimize=True
        )
        return "data:image/jpeg;base64," + base64.b64encode(buffer.getvalue()).decode("ascii")


@dataclass(frozen=True)
class View:
    """Shared JGD2011 plane X frame for all imagery and survey geometry."""

    bounds: Bounds

    def pixels(self, z: np.ndarray) -> list[list[float]]:
        west, _, _, north = self.bounds
        return cast(
            list[list[float]],
            np.round(
                np.column_stack(((z.real - west) / CELL, (north - z.imag) / CELL)), 3
            ).tolist(),
        )

    def rect(self, bounds: Bounds) -> list[float]:
        west, south, east, north = bounds
        x, y = self.pixels(np.array([west + 1j * north]))[0]
        return [x, y, (east - west) / CELL, (north - south) / CELL]


def aerial_payload(road: Columns, pit: Columns, imagery: dict[str, Raster], bounds: Bounds) -> dict:
    frame = View(bounds)
    regions = {}
    for label, lo, hi in REGIONS:
        selected = selection(road, lo, hi)
        regions[label] = frame.rect(
            limits(np.concatenate([z[selected] for z in edges(road)]), pad=10)
        )
    _, _, width, height = frame.rect(bounds)
    return dict(
        width=width,
        height=height,
        cell=CELL,
        photos={
            key: dict(src=raster.data_uri(), rect=frame.rect(raster.bounds))
            for key, raster in imagery.items()
        },
        road=[frame.pixels(z) for z in edges(road)],
        pit=[frame.pixels(z) for z in edges(pit)],
        kerbs=[frame.pixels(z) for z in kerb_outlines(road)],
        regions=regions,
    )


def export_aerial(
    road: Columns, pit: Columns, imagery: dict[str, Raster], bounds: Bounds, out: Path
):
    payload = aerial_payload(road, pit, imagery, bounds)
    html = TEMPLATE.read_text(encoding="utf-8").replace(
        "__SURVEY_DATA__", json.dumps(payload, separators=(",", ":"), allow_nan=False)
    )
    out.write_text(html, encoding="utf-8")
    print(out)


def load_photos(cache: Path, bounds: Bounds, *, offline: bool) -> dict[str, Raster]:
    from motorsports_data_notebook.tire_model.lapsim import survey_sugo_miyagi as imagery

    return {
        "aligned": Raster(*imagery.load_miyagi_crop(cache, bounds, aligned=True, offline=offline)),
        "raw": Raster(*imagery.load_miyagi_crop(cache, bounds, aligned=False, offline=offline)),
        "gsi": Raster(*imagery.load_gsi_crop(cache, bounds, offline=offline)),
    }


EDGE = "#31f6ff"
KERB = "#ffe45b"
TEXT = "#233448"
BACKGROUND = "#eff3f6"
GSI_SOURCE = (
    "Photo: Geospatial Information Authority of Japan (GSI), July 2022 seamless aerial imagery, "
    "maps.gsi.go.jp. Processed into local plane coordinates (EPSG:6678)."
)
MIYAGI_SOURCE = (
    "Photo: Miyagi Prefecture, 2023 orthophoto (20 cm source pixels), CC BY 4.0. "
    "miyagi.dataeye.jp/resources/1522. Registered to GSI imagery and cropped (EPSG:6678)."
)


def plot_section(ax, c: Columns, photo: Raster, label: str, lo: int, hi: int, step: int = 20):
    import matplotlib.patheffects as pe
    from matplotlib.patches import Polygon

    s = c["s_m"]
    ref = c["x_m"] + 1j * c["y_m"]
    selected = selection(c, lo, hi)
    bounds = limits(np.concatenate([z[selected] for z in edges(c)]))
    raster = photo.crop(bounds)
    west, south, east, north = raster.bounds
    ax.imshow(raster.rgb, extent=(west, east, south, north), interpolation="nearest", zorder=0)
    for polygon in kerb_outlines(c, selected):
        ax.add_patch(
            Polygon(
                np.column_stack((polygon.real, polygon.imag)),
                closed=True,
                facecolor=(1, 0.89, 0.36, 0.12),
                edgecolor=KERB,
                linewidth=0.85,
                zorder=2,
            )
        )
    for edge in edges(c):
        ax.plot(edge.real[selected], edge.imag[selected], color=EDGE, linewidth=0.85, zorder=3)
    for station in np.arange(np.ceil(lo / step) * step, hi + 1, step):
        index = int(np.argmin(abs(s - station)))
        ax.text(
            ref.real[index],
            ref.imag[index],
            f"{station:.0f}",
            ha="center",
            va="center",
            fontsize=8,
            color="white",
            zorder=4,
            path_effects=[pe.withStroke(linewidth=2.5, foreground="black", alpha=0.8)],
        )
    x0, y0, x1, y1 = bounds
    ax.set(xlim=(x0, x1), ylim=(y0, y1), aspect="equal")
    ax.set_title(
        f"{label}   |   s {lo:,.0f}–{hi:,.0f} m",
        loc="left",
        pad=7,
        color=TEXT,
        fontsize=13,
        fontweight="bold",
    )
    ax.set_xticks([])
    ax.set_yticks([])
    sx, sy = x0 + 0.07 * (x1 - x0), y0 + 0.07 * (y1 - y0)
    ax.plot(
        [sx, sx + 20],
        [sy, sy],
        color="white",
        linewidth=1.8,
        solid_capstyle="butt",
        zorder=5,
        path_effects=[pe.withStroke(linewidth=3.5, foreground="black", alpha=0.8)],
    )
    ax.text(
        sx + 10,
        sy,
        "20 m",
        ha="center",
        va="bottom",
        fontsize=8,
        color="white",
        zorder=5,
        path_effects=[pe.withStroke(linewidth=2.5, foreground="black")],
    )
    for spine in ax.spines.values():
        spine.set_color("#c2cdd6")


def label_page(fig, subtitle: str, source: str):
    from matplotlib.lines import Line2D

    fig.patch.set_facecolor(BACKGROUND)
    fig.suptitle(
        "Sportsland SUGO · " + subtitle,
        x=0.045,
        y=0.975,
        ha="left",
        fontsize=24,
        fontweight="bold",
        color=TEXT,
    )
    fig.legend(
        handles=[
            Line2D([0], [0], color=EDGE, linewidth=2, label="Surveyed asphalt edge"),
            Line2D([0], [0], color=KERB, linewidth=2, label="Surveyed kerb outline"),
        ],
        loc="upper left",
        bbox_to_anchor=(0.04, 0.932),
        frameon=True,
        facecolor="#233448",
        edgecolor="#233448",
        labelcolor="white",
        ncol=2,
        fontsize=11,
    )
    fig.text(
        0.51,
        0.912,
        "White labels: station (m)   ·   North up",
        fontsize=11,
        color=TEXT,
        va="center",
    )
    fig.text(0.045, 0.037, source, fontsize=10, color=TEXT)
    fig.text(
        0.045,
        0.017,
        "Survey derived from GSI imagery and DEM1A, with selected kerb widths from Miyagi Prefecture’s "
        "2023 orthophoto (CC BY 4.0, miyagi.dataeye.jp/resources/1522).",
        fontsize=9,
        color=TEXT,
    )


def export_corners(road: Columns, photo: Raster, tag: str, source: str, out: Path):
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    fig, axs = plt.subplots(2, 2, figsize=(16, 13))
    label_page(fig, "Turns 1, 2, 4–6", source)
    fig.subplots_adjust(left=0.045, right=0.955, top=0.86, bottom=0.075, wspace=0.075, hspace=0.15)
    for ax, (label, lo, hi) in zip(
        axs.flat,
        [("T1", 225, 355), ("T2", 345, 485), ("T4", 720, 855), ("T5–T6", 840, 975)],
        strict=True,
    ):
        plot_section(ax, road, photo, label, lo, hi)
    path = out / f"sugo_turns{tag}.png"
    fig.savefig(path, dpi=170)
    plt.close(fig)
    print(path)

    fig = plt.figure(figsize=(16, 13))
    label_page(fig, "Final corner", source)
    grid = fig.add_gridspec(
        2,
        2,
        left=0.045,
        right=0.955,
        top=0.86,
        bottom=0.075,
        wspace=0.075,
        hspace=0.15,
        width_ratios=[1.25, 1],
    )
    for ax, label, lo, hi in [
        (fig.add_subplot(grid[0, 0]), "Entry", 2550, 2730),
        (fig.add_subplot(grid[:, 1]), "Inside curve", 2710, 2970),
        (fig.add_subplot(grid[1, 0]), "Exit", 2950, 3200),
    ]:
        plot_section(ax, road, photo, label, lo, hi, step=30)
    path = out / f"sugo_final_corner{tag}.png"
    fig.savefig(path, dpi=170)
    plt.close(fig)
    print(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=DEFAULT_CACHE)
    parser.add_argument("--out-dir", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--offline", action="store_true", help="Use only cached imagery")
    parser.add_argument(
        "--only", choices=["aerial", "corners", "profile"], help="Generate one type of preview"
    )
    args = parser.parse_args()
    out = args.out_dir
    out.mkdir(parents=True, exist_ok=True)
    if args.only in (None, "profile"):
        from survey_sugo_profile import export_profile

        export_profile(SURVEY, out / "sugo.html")
    if args.only == "profile":
        return
    road = sv.read_table(SURVEY / "sugo.csv")
    pit = sv.read_table(SURVEY / "sugo_pit.csv")
    bounds = limits(np.concatenate(edges(road) + edges(pit)), pad=35)
    imagery = load_photos(args.cache, bounds, offline=args.offline)
    if args.only in (None, "aerial"):
        export_aerial(road, pit, imagery, bounds, out / "sugo_aerial.html")
    if args.only in (None, "corners"):
        export_corners(road, imagery["aligned"], "_miyagi", MIYAGI_SOURCE, out)
        export_corners(road, imagery["gsi"], "", GSI_SOURCE, out)


if __name__ == "__main__":
    main()
