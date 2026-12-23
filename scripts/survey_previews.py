"""Export offline circuit aerial inspection and interactive 3D/profile maps."""

from __future__ import annotations

import argparse
import base64
import io
import json
import textwrap
from collections.abc import Callable
from dataclasses import dataclass
from html import escape
from pathlib import Path
from typing import cast

import numpy as np
from PIL import Image

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
from motorsports_data_notebook.tire_model.lapsim import survey_map3d as smap3d

REPO = Path(__file__).resolve().parents[1]
TEMPLATE = Path(__file__).with_name("survey_aerial.html")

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

    @property
    def cell(self) -> float:
        return float((self.bounds[2] - self.bounds[0]) / self.rgb.shape[1])

    @classmethod
    def from_ortho(cls, photo: sv.Ortho) -> Raster:
        west, east, south, north = photo.extent()
        return cls(photo.rgb, (west, south, east, north))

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
    """Shared local survey frame for all imagery and geometry."""

    bounds: Bounds
    cell: float

    def pixels(self, z: np.ndarray) -> list[list[float]]:
        west, _, _, north = self.bounds
        return cast(
            list[list[float]],
            np.round(
                np.column_stack(((z.real - west) / self.cell, (north - z.imag) / self.cell)), 3
            ).tolist(),
        )

    def rect(self, bounds: Bounds) -> list[float]:
        west, south, east, north = bounds
        x, y = self.pixels(np.array([west + 1j * north]))[0]
        return [x, y, (east - west) / self.cell, (north - south) / self.cell]


@dataclass(frozen=True)
class PhotoLayer:
    """A north-up raster with the label and source credit for the offline viewer."""

    raster: Raster
    label: str
    credit: str


def jump_regions(layout: str, road: Columns) -> list[tuple[str, int, int]]:
    if layout == "sugo":
        from motorsports_data_notebook.tire_model.lapsim.survey_sugo_registration import (
            ROAD_REGIONS,
        )

        return list(ROAD_REGIONS)
    # Short, contiguous station ranges for circuits without named panels.
    end = int(np.ceil(road["s_m"][-1]))
    step = 500 if end <= 4000 else 1000
    return [
        (f"{lo:,}–{min(lo + step, end):,} m", lo, min(lo + step, end)) for lo in range(0, end, step)
    ]


def aerial_payload(
    circuit: smap.Circuit,
    road: Columns,
    pit: Columns | None,
    imagery: dict[str, PhotoLayer],
    bounds: Bounds,
    pit_seed: str | None = None,
) -> dict:
    frame = View(bounds, min(layer.raster.cell for layer in imagery.values()))
    regions = {}
    for label, lo, hi in jump_regions(circuit.layout_id, road):
        selected = selection(road, lo, hi)
        if selected.any():
            regions[label] = frame.rect(
                limits(np.concatenate([z[selected] for z in edges(road)]), pad=10)
            )
    if pit is not None:
        regions["Pit lane"] = frame.rect(limits(np.concatenate(edges(pit)), pad=10))
    _, _, width, height = frame.rect(bounds)
    return dict(
        title=circuit.title,
        width=width,
        height=height,
        cell=frame.cell,
        photos={
            key: dict(
                src=layer.raster.data_uri(),
                rect=frame.rect(layer.raster.bounds),
                label=layer.label,
                credit=layer.credit,
                cell=layer.raster.cell,
            )
            for key, layer in imagery.items()
        },
        road=[frame.pixels(z) for z in edges(road)],
        pit=[frame.pixels(z) for z in edges(pit)] if pit is not None else [],
        kerbs=[frame.pixels(z) for z in kerb_outlines(road)],
        regions=regions,
        attribution=circuit.attribution,
        survey_flown=circuit.survey_flown,
        pit_seed=pit_seed,
    )


def export_aerial(
    circuit: smap.Circuit,
    road: Columns,
    pit: Columns | None,
    imagery: dict[str, PhotoLayer],
    bounds: Bounds,
    out: Path,
    *,
    table: Path | None = None,
):
    pit_seed = (
        smap.pit_seed_of(table or smap.default_table_path(circuit)) if pit is not None else None
    )
    payload = aerial_payload(circuit, road, pit, imagery, bounds, pit_seed)
    html = (
        TEMPLATE.read_text(encoding="utf-8")
        .replace("__TITLE__", escape(circuit.title))
        .replace(
            "__SURVEY_DATA__",
            json.dumps(payload, separators=(",", ":"), allow_nan=False).replace("<", r"\u003c"),
        )
    )
    out.write_text(html, encoding="utf-8")
    print(out)


def fuji_photo(
    cache: Path, bounds: Bounds, move: tuple[float, float], table: Path, *, offline: bool
) -> Raster:
    # The survey's cached mosaic lists the sheets it actually used. A clean cache
    # can derive the required sheets from the route, using the same survey helper.
    meta = cache / "mosaic.json"
    if meta.exists():
        codes = json.loads(meta.read_text())["key"]["codes"]
    else:
        road = sv.read_table(table)
        pit = smap.read_pit(table)
        points = np.concatenate(edges(road) + (edges(pit) if pit is not None else []))
        codes = sv.tiles_near(points.real - move[0], points.imag - move[1])
    for code in codes:
        if not offline:
            sv.fetch_tile(cache, "Ortho", code)
        else:
            folder = cache / "Ortho" / code
            archive = folder.with_suffix(".zip")
            if archive.exists():
                sv.unpack(archive, folder)
            if not any(folder.glob("*.tif")):
                raise FileNotFoundError(f"Missing Fuji orthophoto {folder}; run without --offline")
    photo = Raster.from_ortho(sv.ortho_mosaic(cache, codes, fetch=False).moved(*move))
    west, south, east, north = bounds
    pw, ps, pe, pn = photo.bounds
    # A wide inspection window can extend beyond the cached survey sheets.
    # Return their actual coverage rather than extending the photo with zeros.
    clipped = (max(west, pw), max(south, ps), min(east, pe), min(north, pn))
    if clipped[0] >= clipped[2] or clipped[1] >= clipped[3]:
        raise ValueError(f"Fuji orthophoto {photo.bounds} does not overlap {bounds}")
    return photo.crop(clipped)


def select_photos(
    loaders: dict[str, Callable[[], PhotoLayer]], source: str | None
) -> dict[str, PhotoLayer]:
    if source is None:
        return {key: load() for key, load in loaders.items()}
    key = next(iter(loaders)) if source == "default" else source
    if key not in loaders:
        raise ValueError(f"Unknown layer {key!r}; choose from {', '.join(loaders)}")
    return {key: loaders[key]()}


def load_photos(
    layout: str,
    cache: Path,
    bounds: Bounds,
    *,
    offline: bool,
    table: Path | None = None,
    source: str | None = None,
) -> dict[str, PhotoLayer]:
    """Load a circuit's native survey photo and optional comparisons.

    Each layer is georeferenced independently in the survey frame. The first
    returned layer is the default photo. Select one key or "default" to load
    only that raster.
    """
    circuit = smap.circuit(layout)
    table = table or smap.default_table_path(circuit)
    header = [
        line for line in table.read_text(encoding="utf-8").splitlines() if line.startswith("#")
    ]
    move = sv.photo_move(header) or (0.0, 0.0)
    if layout == "sugo":
        from motorsports_data_notebook.tire_model.lapsim import survey_sugo_miyagi as imagery

        return select_photos(
            {
                "aligned": lambda: PhotoLayer(
                    Raster(*imagery.load_miyagi_crop(cache, bounds, aligned=True, offline=offline)),
                    "Miyagi 2023 · aligned",
                    MIYAGI_SOURCE,
                ),
                "raw": lambda: PhotoLayer(
                    Raster(
                        *imagery.load_miyagi_crop(cache, bounds, aligned=False, offline=offline)
                    ),
                    "Miyagi 2023 · original",
                    imagery.MIYAGI_ATTRIBUTION + " Original georeferencing.",
                ),
                "gsi": lambda: PhotoLayer(
                    Raster(*imagery.load_gsi_crop(cache, bounds, offline=offline)),
                    "GSI July 2022",
                    GSI_SOURCE,
                ),
            },
            source,
        )
    if layout == "okayama_gp":
        from motorsports_data_notebook.tire_model.lapsim import (
            survey_okayama_registration as okayama,
        )

        return select_photos(
            {
                "ibox": lambda: PhotoLayer(
                    Raster(*okayama.load_ibox_crop(cache, bounds, offline=offline)),
                    "Okayama iBox · survey reference",
                    okayama.IBOX_ATTRIBUTION,
                ),
                "aligned": lambda: PhotoLayer(
                    Raster(*okayama.load_gsi_crop(cache, bounds, aligned=True, offline=offline)),
                    "GSI · aligned to iBox",
                    okayama.GSI_ATTRIBUTION + " Registered to the iBox orthophoto.",
                ),
                "raw": lambda: PhotoLayer(
                    Raster(*okayama.load_gsi_crop(cache, bounds, aligned=False, offline=offline)),
                    "GSI · original",
                    okayama.GSI_ATTRIBUTION,
                ),
            },
            source,
        )
    if layout == "fuji_gp":
        return select_photos(
            {
                "ortho": lambda: PhotoLayer(
                    fuji_photo(cache, bounds, move, table, offline=offline),
                    "VIRTUAL SHIZUOKA orthophoto",
                    "Shizuoka Prefecture, VIRTUAL SHIZUOKA 2019 orthophoto, CC BY 4.0, processed. "
                    f"Photo moved E {move[0]:+.2f} m, N {move[1]:+.2f} m onto the LiDAR survey.",
                )
            },
            source,
        )
    from motorsports_data_notebook.tire_model.lapsim.survey_sodegaura import ortho_mosaic

    def gsi_photo() -> PhotoLayer:
        west, south, east, north = bounds
        photo = ortho_mosaic(
            cache,
            np.array([west, east]) - move[0],
            np.array([south, north]) - move[1],
            fetch=not offline,
            margin_m=0,
            plane=circuit.plane,
        ).moved(*move)
        return PhotoLayer(
            Raster.from_ortho(photo).crop(bounds),
            "GSI seamless aerial imagery",
            "Geospatial Information Authority of Japan, "
            "https://maps.gsi.go.jp/development/ichiran.html. "
            "Projected onto the survey grid.",
        )

    return select_photos({"gsi": gsi_photo}, source)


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


def plot_section(ax, c: Columns, photo: Raster, label: str, lo: float, hi: float, step: int = 20):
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
    scale = next(m for m in (20, 10, 5, 2, 1) if m <= (x1 - x0) * 0.4)
    ax.plot(
        [sx, sx + scale],
        [sy, sy],
        color="white",
        linewidth=1.8,
        solid_capstyle="butt",
        zorder=5,
        path_effects=[pe.withStroke(linewidth=3.5, foreground="black", alpha=0.8)],
    )
    ax.text(
        sx + scale / 2,
        sy,
        f"{scale} m",
        ha="center",
        va="bottom",
        fontsize=8,
        color="white",
        zorder=5,
        path_effects=[pe.withStroke(linewidth=2.5, foreground="black")],
    )
    for spine in ax.spines.values():
        spine.set_color("#c2cdd6")


def label_page(fig, circuit: smap.Circuit, subtitle: str, source: str):
    from matplotlib.lines import Line2D

    fig.patch.set_facecolor(BACKGROUND)
    fig.suptitle(
        circuit.title + " · " + subtitle,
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
    if circuit.layout_id == "sugo":
        fig.text(0.045, 0.037, source, fontsize=10, color=TEXT)
        fig.text(
            0.045,
            0.017,
            "Survey derived from GSI imagery and DEM1A, with selected kerb widths from Miyagi Prefecture’s "
            "2023 orthophoto (CC BY 4.0, miyagi.dataeye.jp/resources/1522).",
            fontsize=9,
            color=TEXT,
        )
    else:
        import matplotlib.font_manager as fm

        font_path = next(
            (path for path in fm.findSystemFonts() if "NotoSansCJK-Regular" in Path(path).name),
            None,
        )
        font = fm.FontProperties(fname=font_path) if font_path else fm.FontProperties()
        # Wrap full source credits onto several lines so the figure remains attributable.
        credit = textwrap.fill(f"{source} Survey: {circuit.attribution}", width=130)
        fig.text(0.045, 0.025, credit, fontsize=9, color=TEXT, fontproperties=font)


def export_corners(road: Columns, photo: Raster, tag: str, source: str, out: Path):
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    fig, axs = plt.subplots(2, 2, figsize=(16, 13))
    label_page(fig, smap.SUGO, "Turns 1, 2, 4–6", source)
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
    label_page(fig, smap.SUGO, "Final corner", source)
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


def parse_section(value: str) -> tuple[float, float]:
    try:
        start, end = map(float, value.split(":"))
    except ValueError:
        raise argparse.ArgumentTypeError("Section must be START:END in metres") from None
    if not np.isfinite([start, end]).all() or not 0 <= start < end:
        raise argparse.ArgumentTypeError("Section must have finite increasing nonnegative stations")
    return start, end


def export_section(
    circuit: smap.Circuit, road: Columns, layer: PhotoLayer, lo: float, hi: float, out: Path
):
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    fig, ax = plt.subplots(figsize=(16, 13))
    label_page(fig, circuit, "Section inspection", layer.credit)
    fig.subplots_adjust(left=0.045, right=0.955, top=0.86, bottom=0.14)
    step = max(20, 10 * int(np.ceil((hi - lo) / 150)))
    plot_section(ax, road, layer.raster, layer.label, lo, hi, step)
    fig.savefig(out, dpi=170)
    plt.close(fig)
    print(out)


def main(argv: list[str] | None = None, *, default_layout: str | None = None) -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    if default_layout is None:
        parser.add_argument("layout", choices=sorted(smap.CIRCUITS))
    parser.add_argument("--cache", type=Path)
    parser.add_argument("--out-dir", type=Path)
    parser.add_argument(
        "--survey-dir", type=Path, help="Read alternate survey tables for aerial/section inspection"
    )
    parser.add_argument(
        "--section",
        type=parse_section,
        action="append",
        metavar="START:END",
        help="Export a station-range PNG (metres); repeat for multiple sections",
    )
    parser.add_argument(
        "--layer", help="Photo layer key for station-range PNGs (default: first layer)"
    )
    parser.add_argument("--offline", action="store_true", help="Use only cached imagery")
    parser.add_argument(
        "--only",
        choices=["aerial", "corners", "profile"],
        help="Generate one type of preview (corner figures are available for SUGO)",
    )
    args = parser.parse_args(argv)
    layout = default_layout or args.layout
    circuit = smap.circuit(layout)
    if args.only == "corners" and layout != "sugo":
        parser.error("Corner figure panels are currently defined for SUGO.")
    if args.section and args.only:
        parser.error("--section generates its own PNG exports; omit --only")
    if args.layer and not args.section:
        parser.error("--layer requires --section")
    if args.survey_dir and not (args.section or args.only in ("aerial", "corners")):
        parser.error(
            "--survey-dir requires aerial/corner/section output; profile reads committed package assets"
        )
    cache = args.cache or REPO / "workspace/lapsim" / smap3d.terrain_cache(layout)
    out = args.out_dir or REPO / "workspace/track_map" / layout
    out.mkdir(parents=True, exist_ok=True)
    if not args.section and args.only in (None, "profile"):
        from survey_profile import export_profile

        export_profile(circuit, out / f"{layout}.html")
    if args.only == "profile":
        return
    table = (
        (args.survey_dir / circuit.table) if args.survey_dir else smap.default_table_path(circuit)
    )
    road = sv.read_table(table)
    pit = smap.read_pit(table)
    bounds = limits(np.concatenate(edges(road) + (edges(pit) if pit is not None else [])), pad=35)
    if args.section:
        for lo, hi in args.section:
            if not selection(road, lo, hi).any() or hi > road["s_m"][-1] + 1:
                parser.error(f"Section {lo:g}:{hi:g} is outside the course stations")
    try:
        imagery = load_photos(
            layout,
            cache,
            bounds,
            offline=args.offline,
            table=table,
            source=(args.layer or "default") if args.section else None,
        )
    except ValueError as error:
        parser.error(str(error))
    if args.section:
        key = next(iter(imagery))
        for lo, hi in args.section:
            export_section(
                circuit,
                road,
                imagery[key],
                lo,
                hi,
                out / f"{layout}_section_{lo:g}_{hi:g}_{key}.png",
            )
        return
    if args.only in (None, "aerial"):
        export_aerial(
            circuit, road, pit, imagery, bounds, out / f"{layout}_aerial.html", table=table
        )
    if layout == "sugo" and args.only in (None, "corners"):
        for key, tag in (("aligned", "_miyagi"), ("gsi", "")):
            layer = imagery[key]
            export_corners(road, layer.raster, tag, layer.credit, out)


if __name__ == "__main__":
    main()
