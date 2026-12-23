"""Measure terrain intersections with the road, kerb and pit surface triangles.

The default checks the packaged 3D assets. Use --flythrough to check the
actual video mesh at its native grid and crop, with the cached source imagery
and elevations. Kerbs are assessed at their road-plane heights (without the
packaged viewer's small graphical lift). Area is horizontal projected area.
"""

from __future__ import annotations

import argparse
from collections.abc import Callable

import numpy as np
from numba import njit  # type: ignore[import-not-found,unused-ignore]
from scipy.spatial import cKDTree

import survey_flythrough as fly
from motorsports_data_notebook.track3d import (
    Mesh,
    PitProjection,
    Projection,
    load_terrain,
    load_track3d,
)


@njit(cache=True)
def cross(a, b):
    return a[0] * b[1] - a[1] * b[0]


@njit(cache=True)
def clip_polygon(polygon, count, distances):
    """Clip by an affine half-plane whose signed values are at the vertices."""
    out = np.empty((8, 3))  # at most 6 vertices in a triangle-triangle intersection
    n = 0
    for i in range(count):
        j = (i + 1) % count
        a, b = distances[i], distances[j]
        if a >= 0:
            out[n] = polygon[i]
            n += 1
        if (a > 0 and b < 0) or (a < 0 and b > 0):
            out[n] = (b * polygon[i] - a * polygon[j]) / (b - a)
            n += 1
    return out, n


@njit(cache=True)
def area(polygon, count):
    result = 0.0
    for i in range(1, count - 1):
        result += cross(polygon[i, :2] - polygon[0, :2], polygon[i + 1, :2] - polygon[0, :2])
    return abs(result) * 0.5


@njit(cache=True)
def intersection(road, ground, threshold):
    """Intersect in plan, then compare the two affine heights on the overlap.

    The difference is affine too, so its maximum lies at an overlap vertex;
    clipping again at the threshold gives the exact area above that height.
    """
    polygon = road.copy()
    count = 3
    g1, g2 = ground[1] - ground[0], ground[2] - ground[0]
    orientation = cross(g1[:2], g2[:2])
    if abs(orientation) < 1e-12:
        return -np.inf, 0.0, 0.0, np.zeros(2)
    for i in range(3):
        edge = ground[(i + 1) % 3, :2] - ground[i, :2]
        distances = np.empty(count)
        for j in range(count):
            distances[j] = cross(edge, polygon[j, :2] - ground[i, :2]) * np.sign(orientation)
        polygon, count = clip_polygon(polygon, count, distances)
        if count < 3:
            return -np.inf, 0.0, 0.0, np.zeros(2)
    overlap = area(polygon, count)
    if overlap < 1e-10:
        return -np.inf, 0.0, 0.0, np.zeros(2)
    delta = np.empty(count)
    for i in range(count):
        q = polygon[i, :2] - ground[0, :2]
        z = ground[0, 2] + (g1[2] * cross(q, g2[:2]) + g2[2] * cross(g1[:2], q)) / orientation
        delta[i] = z - polygon[i, 2]
    k = np.argmax(delta)
    if delta[k] <= threshold:
        return delta[k], overlap, 0.0, polygon[k, :2].copy()
    exposed, n = clip_polygon(polygon, count, delta - threshold)
    return delta[k], overlap, area(exposed, n), polygon[k, :2].copy()


@njit(cache=True)
def compare_triangles(road, ground, starts, ids, threshold):
    maximum = np.full(len(road), -np.inf)
    overlap = np.zeros(len(road))
    exposed = np.zeros(len(road))
    location = np.zeros((len(road), 2))
    for i in range(len(road)):
        for j in ids[starts[i] : starts[i + 1]]:
            m, a, e, xy = intersection(road[i], ground[j], threshold)
            if m > maximum[i]:
                maximum[i] = m
                location[i] = xy
            overlap[i] += a
            exposed[i] += e
    return maximum, overlap, exposed, location


def triangles(mesh: Mesh) -> np.ndarray:
    vertices = np.column_stack([mesh.x, mesh.y, mesh.z])
    return np.stack([vertices[mesh.i], vertices[mesh.j], vertices[mesh.k]], axis=1)


def quads(q: np.ndarray) -> np.ndarray:
    return np.concatenate([q[:, [0, 1, 2]], q[:, [0, 2, 3]]])


def audit(
    road: np.ndarray, ground: np.ndarray, threshold: float, locate: Callable[[float, float], float]
) -> None:
    if not len(road):
        print("No surface triangles")
        return
    # Every intersecting pair has centroids within the sum of their radii.
    rm, gm = road[:, :, :2].mean(1), ground[:, :, :2].mean(1)
    rr = np.linalg.norm(road[:, :, :2] - rm[:, None], axis=2).max(1)
    gr = np.linalg.norm(ground[:, :, :2] - gm[:, None], axis=2).max(1)
    candidates = cKDTree(gm).query_ball_point(rm, rr + gr.max())
    ids = np.concatenate(candidates).astype(np.int64)
    starts = np.r_[0, np.cumsum([len(c) for c in candidates])]
    m, a, e, loc = compare_triangles(road, ground, starts, ids, threshold)
    print(
        f"  Overlap {a.sum():.4f} m²; above {threshold:g} m: {e.sum():.4f} m² "
        f"({(m > threshold).sum()} / {len(m)} surface triangles)"
    )
    if not np.isfinite(m.max()):
        return
    print(
        f"  Maximum terrain minus surface: {m.max():+.4f} m at s={locate(*loc[np.argmax(m)]):.2f} m"
    )
    for i in np.argsort(-e)[:10]:
        if e[i] > 0:
            print(f"    s={locate(*loc[i]):.2f} m, max {m[i]:+.4f} m, area {e[i]:.4f} m²")


def package(layout: str, threshold: float) -> None:
    track, terrain = load_track3d(layout), load_terrain(layout)
    if track is None or terrain is None:
        raise SystemExit(f"No packaged track and terrain for {layout}")
    ground = triangles(terrain.mesh)
    print(f"Packaged {layout}: {terrain.meta['grid_m']} m grid, {terrain.meta['crop_m']} m crop")
    surfaces: list[tuple[str, Mesh, Callable[..., Projection | PitProjection]]] = [
        ("Track", track.ribbon(), track.project),
        (
            "Kerbs",
            track.strip_mesh([st for st in track.strips if st.kind == "kerb"])[0],
            track.project,
        ),
    ]
    if track.pit is not None:
        surfaces.append(("Pit lane", track.pit.ribbon(), track.pit.project))
    for label, mesh, project in surfaces:
        print(label)
        audit(
            triangles(mesh),
            ground,
            threshold,
            lambda x, y: float(project(np.array([x]), np.array([y])).s[0]),
        )


def flythrough(layout: str, threshold: float, source: str | None) -> None:
    fly.setup(layout, source=source)
    print(f"Flythrough {layout}: {fly.GROUND_BLOCK:g} m grid, {fly.GROUND_REACH:g} m crop")
    ground = quads(fly.S.TV)
    # The joined terrain encodes a triangle by repeating a quad vertex.
    ground = ground[
        np.abs(np.cross(ground[:, 1] - ground[:, 0], ground[:, 2] - ground[:, 0])[:, 2]) > 1e-12
    ]
    for label, colours in (
        ("Track", (fly.C_ASPHALT, fly.C_MERGE)),
        (
            "Kerbs",
            (fly.C_KERB_ANY, fly.C_KERB_RAISED, fly.C_KERB_FLAT, fly.C_KERB_RED, fly.C_KERB_WHITE),
        ),
        ("Pit lane", (fly.C_PIT,)),
    ):
        table = fly.S.p if label == "Pit lane" else fly.S.t
        if table is None:
            continue
        tree = cKDTree(np.c_[table["x_m"], table["y_m"]])
        mask = np.any([np.all(fly.S.QC == colour, axis=1) for colour in colours], axis=0)
        print(label)
        audit(
            quads(fly.S.Q[mask]),
            ground,
            threshold,
            lambda x, y: float(table["s_m"][tree.query((x, y))[1]]),
        )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("layout", choices=fly.IMAGERY)
    parser.add_argument("--flythrough", action="store_true")
    parser.add_argument("--source", help="Flythrough photo layer (see survey_flythrough.py)")
    parser.add_argument(
        "--threshold", type=float, default=0.05, help="Terrain intrusion threshold in metres"
    )
    args = parser.parse_args()
    if args.flythrough:
        flythrough(args.layout, args.threshold, args.source)
    else:
        package(args.layout, args.threshold)


if __name__ == "__main__":
    main()
