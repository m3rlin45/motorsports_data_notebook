"""Exercise the generated SUGO HTML offline in Chromium and save screenshots."""

from __future__ import annotations

import argparse
from pathlib import Path
from typing import cast

from playwright.sync_api import Page, sync_playwright  # type: ignore[import-not-found,unused-ignore]


def observe(page: Page) -> tuple[list[str], list[str]]:
    errors: list[str] = []
    external: list[str] = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.on(
        "request",
        lambda request: (
            external.append(request.url) if request.url.startswith(("http:", "https:")) else None
        ),
    )
    return errors, external


def view_state(page: Page) -> dict:
    return cast(dict, page.evaluate("({scale, center:[...center], currentRegion})"))


def check_aerial(page: Page, folder: Path) -> None:
    errors, external = observe(page)
    page.goto((folder / "sugo_aerial.html").resolve().as_uri())
    page.wait_for_function("ready && !frame")
    assert page.locator("#photo").input_value() == "aligned"
    sizes = page.evaluate(
        "Object.fromEntries(Object.entries(photos).map(([k,v]) => [k,[v.naturalWidth,v.naturalHeight]]))"
    )
    assert sizes["aligned"] == sizes["raw"]
    assert sizes["gsi"] != sizes["aligned"]
    assert page.evaluate("data.cell === .2 && data.kerbs.length > 0")

    initial = view_state(page)
    canvas = page.locator("#map")
    page.screenshot(path=folder / "sugo_aerial_overview.png", full_page=True)
    for name in page.evaluate("Object.keys(data.regions)"):
        page.get_by_role("button", name=name, exact=True).click()
        page.wait_for_function("!frame")
        assert view_state(page)["currentRegion"] == name
        assert view_state(page)["scale"] > initial["scale"]

    page.get_by_role("button", name="T1", exact=True).click()
    page.wait_for_function("!frame")
    page.screenshot(path=folder / "sugo_aerial_t1.png", full_page=True)
    detail_state = view_state(page)
    aligned = canvas.evaluate("(element) => element.toDataURL()")
    page.locator("#photo").select_option("raw")
    page.wait_for_function("!frame")
    raw = canvas.evaluate("(element) => element.toDataURL()")
    assert raw != aligned
    assert view_state(page) == detail_state
    page.locator("#photo").select_option("gsi")
    page.wait_for_function("!frame")
    gsi = canvas.evaluate("(element) => element.toDataURL()")
    assert gsi != raw and gsi != aligned
    assert view_state(page) == detail_state

    page.locator("#photo").select_option("aligned")
    page.locator("#compare").select_option("raw")
    page.wait_for_function("!frame")
    assert view_state(page) == detail_state
    mixed = canvas.evaluate("(element) => element.toDataURL()")
    assert mixed != raw and mixed != aligned
    page.screenshot(path=folder / "sugo_aerial_compare_t1.png", full_page=True)

    # With the split at an endpoint the canvas must match the respective full image.
    for value, expected in [("0", raw), ("100", aligned)]:
        page.locator("#wipe").evaluate(
            "(input, value) => { input.value = value; input.dispatchEvent(new Event('input')); }",
            value,
        )
        page.wait_for_function("!frame")
        assert canvas.evaluate("(element) => element.toDataURL()") == expected
        assert view_state(page) == detail_state
    page.locator("#compare").select_option("")
    page.get_by_role("button", name="Fit circuit", exact=True).click()
    page.wait_for_function("!frame")

    for layer in ["road", "pit", "kerbs"]:
        before = canvas.evaluate("(element) => element.toDataURL()")
        page.locator("#" + layer).uncheck()
        page.wait_for_function("!frame")
        assert (
            canvas.evaluate("(element) => element.toDataURL()") != before
        ), f"{layer} failed to toggle"
        page.locator("#" + layer).check()
        page.wait_for_function("!frame")

    bb = canvas.bounding_box()
    assert bb is not None
    x, y = bb["x"] + bb["width"] / 2, bb["y"] + bb["height"] / 2
    page.mouse.move(x, y)
    page.mouse.wheel(0, -250)
    page.wait_for_function("!frame")
    assert view_state(page)["scale"] > initial["scale"]
    start = view_state(page)["center"]
    page.mouse.down()
    page.mouse.move(x + 100, y + 40, steps=10)
    page.mouse.up()
    page.wait_for_function("!frame")
    assert view_state(page)["center"] != start
    page.get_by_role("button", name="Fit circuit", exact=True).click()
    page.wait_for_function("!frame")
    assert view_state(page) == initial
    assert not errors, errors
    assert not external, external
    print(
        "Aerial: offline images, same-view source changes, split comparison, corner jumps, "
        "layers, zoom, drag and reset verified."
    )


def check_profile(page: Page, folder: Path) -> None:
    errors, external = observe(page)
    page.goto((folder / "sugo.html").resolve().as_uri())
    page.wait_for_function(
        "['sugo-terrain', 'sugo-plan', 'sugo-elevation'].every(id => "
        "!!document.getElementById(id)?._fullLayout)"
    )
    page.wait_for_selector("#sugo-terrain canvas")
    page.wait_for_function(
        "!!document.getElementById('sugo-terrain')._fullLayout.scene._scene.getCamera()"
    )
    assert page.evaluate("document.getElementById('sugo-terrain').layout.meta.track3d") == "sugo"
    assert page.evaluate("document.getElementById('sugo-terrain').layout.meta.terrain")
    assert page.evaluate("document.getElementById('sugo-plan').layout.meta.outline") == "sugo"
    assert page.evaluate("document.getElementById('sugo-elevation').data[0].name") == (
        "Survey reference line"
    )
    # Wait for the WebGL view to paint before capture.
    page.wait_for_timeout(1500)
    page.screenshot(path=folder / "sugo_maps.png", full_page=True)

    terrain = page.locator("#sugo-terrain")
    terrain.scroll_into_view_if_needed()
    bounds = terrain.locator("canvas").first.bounding_box()
    assert bounds is not None
    x = bounds["x"] + bounds["width"] * 0.46
    y = bounds["y"] + bounds["height"] * 0.53
    camera = "JSON.stringify(document.getElementById('sugo-terrain')._fullLayout.scene._scene.getCamera())"
    before = page.evaluate(camera)
    page.mouse.move(x, y)
    page.mouse.down()
    page.mouse.move(x + 170, y - 40, steps=12)
    page.mouse.up()
    page.wait_for_function(f"{camera} !== {before!r}")

    legend = terrain.locator(".traces").filter(has_text="Terrain").first.locator(".legendtoggle")
    legend.click()
    page.wait_for_function(
        "document.getElementById('sugo-terrain').data[0].visible === 'legendonly'"
    )
    legend.click()
    page.wait_for_function("document.getElementById('sugo-terrain').data[0].visible === true")
    assert not external, external
    assert not errors, errors
    print("Profile: offline 3D, plan and profile plots, camera rotation and legend verified.")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, help="Folder containing the generated HTML files")
    parser.add_argument("--only", choices=["aerial", "profile"])
    parser.add_argument("--chromium", type=Path, help="Optional path to a Chromium executable")
    args = parser.parse_args()

    with sync_playwright() as p:
        browser = p.chromium.launch(
            executable_path=args.chromium, args=["--enable-unsafe-swiftshader"]
        )
        if args.only in (None, "aerial"):
            page = browser.new_page(viewport={"width": 1400, "height": 960}, offline=True)
            check_aerial(page, args.folder)
            page.close()
        if args.only in (None, "profile"):
            page = browser.new_page(viewport={"width": 1400, "height": 900}, offline=True)
            check_profile(page, args.folder)
            page.close()
        browser.close()


if __name__ == "__main__":
    main()
