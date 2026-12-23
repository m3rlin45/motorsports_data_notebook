#!/usr/bin/env python3
"""Recreate the offline circuit map from the current survey and package assets."""

from html import escape
from pathlib import Path

import numpy as np
import plotly.graph_objects as go

from motorsports_data_notebook import visualization as vis
from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

STYLE = """
* { box-sizing:border-box; }
body { margin:0; color:#213446; background:#eff3f6; font-family:Arial,sans-serif; }
main { max-width:1380px; margin:auto; padding:clamp(14px,3vw,36px); }
header { margin-bottom:24px; }
h1 { font-size:clamp(25px,4vw,40px); line-height:1.13; margin:0 0 10px; }
p { line-height:1.5; margin:8px 0; }
.stats { display:flex; gap:1px; margin:20px 0 0; background:#dce3e9; border:1px solid #dce3e9; border-radius:8px; overflow:hidden; }
.stats > div { display:flex; flex:1; flex-direction:column; gap:6px; background:white; padding:14px; }
.stats span { font-size:13px; color:#47596a; }
.stats strong { font-size:clamp(17px,2vw,23px); }
.card { background:white; border:1px solid #dce3e9; border-radius:8px; overflow:hidden; margin-bottom:18px; }
.grid { display:grid; grid-template-columns:minmax(0,1fr) minmax(0,1fr); gap:18px; }
footer { font-size:13px; line-height:1.6; padding:8px 0; }
@media(max-width:780px) { .grid { grid-template-columns:minmax(0,1fr); } .stats { flex-wrap:wrap; } }
"""
CONFIG = {"responsive": True, "displaylogo": False, "scrollZoom": True}
FONT = dict(family="Arial, sans-serif", size=12, color="#213446")


def export_profile(circuit: smap.Circuit, out: Path) -> None:
    layout = circuit.layout_id
    path = smap.default_table_path(circuit)
    road = SurveyTrack.load(path)
    pit_path = smap.pit_path(path)
    pit = SurveyTrack.load(pit_path) if pit_path.exists() else None
    c = road.columns
    close = lambda a: np.r_[a, a[:1]]
    lat, lon = close(c["lat"]), close(c["lon"])
    terrain = vis.plot_track_map_3d(
        lat,
        lon,
        outline=layout,
        title="3D course and terrain",
        vertical_exaggeration=1.0,
        height=700,
    )
    terrain.data[-1].name = "Survey reference line"
    # Keep the original SUGO framing, and use the map's normal camera elsewhere.
    if layout == "sugo":
        terrain.update_layout(
            scene_camera=dict(eye=dict(x=-0.1, y=-0.57, z=0.48), up=dict(x=0, y=0, z=1))
        )
    terrain.update_layout(
        width=None,
        autosize=True,
        title_font_size=19,
        font=FONT,
        legend_font_size=11,
    )
    plan = vis.plot_track_map(lat, lon, outline=layout, title="Course plan", height=560)
    plan.data[-1].name = "Survey reference line"
    plan.update_layout(
        width=None,
        autosize=True,
        title_font_size=19,
        font=FONT,
        margin=dict(l=12, r=12, t=84, b=85),
    )
    elevation = go.Figure(
        go.Scatter(
            x=np.r_[road.s, road.length_m],
            y=close(c["z_m"]),
            name="Survey reference line",
            mode="lines",
            line=dict(color="#296998", width=2.5),
            hovertemplate="Station %{x:,.0f} m<br>Elevation %{y:.2f} m<extra></extra>",
        )
    )
    elevation.update_layout(
        template="plotly_white",
        title=dict(text="Elevation along the survey reference line", font_size=19),
        margin=dict(l=62, r=20, t=84, b=85),
        font=FONT,
        autosize=True,
        height=560,
        hovermode="x",
        xaxis=dict(title="Survey station (m)", range=[0, road.length_m]),
        yaxis_title="Elevation (m)",
    )
    assert terrain.layout.meta["track3d"] == layout and terrain.layout.meta["terrain"]
    assert plan.layout.meta["outline"] == layout
    zmin, zmax = np.min(c["z_m"]), np.max(c["z_m"])
    stats = {
        "Reference length": f"{road.length_m:,.1f} m",
        "Elevation": f"{zmin:.1f}–{zmax:.1f} m",
        "Elevation change": f"{zmax-zmin:.1f} m",
    }
    if pit is not None:
        stats["Pit lane length"] = f"{pit.length_m:,.1f} m"
    stats_html = "".join(
        f"<div><span>{label}</span><strong>{value}</strong></div>" for label, value in stats.items()
    )

    def card(figure, name, js=False):
        markup = figure.to_html(full_html=False, include_plotlyjs=js, config=CONFIG, div_id=name)
        return f'<section class="card">{markup}</section>'

    title = escape(circuit.title)
    pit_seed = smap.pit_seed_of(path) if pit is not None else None
    pit_credit = f"<p>Pit lane survey · {escape(pit_seed)}</p>" if pit_seed else ""
    course_note = ""
    if layout == "sugo":
        delta = road.length_m - 3586
        direction = "shorter" if delta < 0 else "longer"
        course_note = f"<p>The fitted line bypasses the motorcycle chicane. Its length is {abs(delta):.1f} m {direction} than the published 3,586 m lap.</p>"
    output = f"""<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title} · circuit survey</title><style>{STYLE}</style></head><body><main>
<header>
<h1>{title}</h1>
<p>{escape(circuit.survey_flown)}</p>
<p>Drag to rotate the terrain and scroll to zoom. Select a legend entry to show or hide a layer.</p>
<div class="stats">{stats_html}</div>
</header>
{card(terrain, f"{layout}-terrain", js=True)}
<div class="grid">{card(plan, f"{layout}-plan")}{card(elevation, f"{layout}-elevation")}</div>
<footer><strong>Survey and terrain sources</strong>
<p>{escape(circuit.attribution)}</p>
{pit_credit}
<p>{escape(circuit.credit_3d)}. {escape(circuit.terrain_credit)}.</p>
<p>Heights · {escape(circuit.heights)}.</p>
<p>Start/finish marker · {escape(circuit.sf_label)}. Limits · {escape(circuit.limits)}.</p>
{course_note}
</footer></main></body></html>"""
    out.write_text(output, encoding="utf-8")
    print(out)
