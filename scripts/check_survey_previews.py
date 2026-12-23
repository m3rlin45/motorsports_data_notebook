"""Exercise generated circuit HTML offline in Chromium and save screenshots."""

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


def check_aerial(page: Page, folder: Path, layout: str) -> None:
    errors, external = observe(page)
    page.goto((folder / f"{layout}_aerial.html").resolve().as_uri())
    page.wait_for_function("ready && !frame")
    keys = page.evaluate("Object.keys(data.photos)")
    assert page.locator("#photo").input_value() == keys[0]
    assert page.locator("#comparison").is_visible() == (len(keys) > 1)
    sizes = page.evaluate(
        "Object.fromEntries(Object.entries(photos).map(([k,v]) => [k,[v.naturalWidth,v.naturalHeight]]))"
    )
    assert len(sizes) == len(keys) and all(min(size) > 0 for size in sizes.values())
    assert page.evaluate("data.cell > 0 && data.road.length > 0")

    initial = view_state(page)
    canvas = page.locator("#map")

    def canvas_image():
        return canvas.evaluate("(element) => element.toDataURL()")

    page.screenshot(path=folder / f"{layout}_aerial_overview.png", full_page=True)
    regions = page.evaluate("Object.keys(data.regions)")
    for name in regions:
        page.get_by_role("button", name=name, exact=True).click()
        page.wait_for_function("!frame")
        assert view_state(page)["currentRegion"] == name
        assert view_state(page)["scale"] > initial["scale"]

    if regions:
        page.get_by_role("button", name=regions[0], exact=True).click()
        page.wait_for_function("!frame")
        suffix = "t1" if layout == "sugo" else "detail"
        page.screenshot(path=folder / f"{layout}_aerial_{suffix}.png", full_page=True)
    else:
        suffix = "detail"
    detail_state = view_state(page)
    images = {keys[0]: canvas_image()}
    for key in keys[1:]:
        page.locator("#photo").select_option(key)
        page.wait_for_function("!frame")
        images[key] = canvas_image()
        assert images[key] != images[keys[0]]
        assert view_state(page) == detail_state

    if len(keys) > 1:
        base, other = keys[:2]
        page.locator("#photo").select_option(base)
        page.locator("#compare").select_option(other)
        page.wait_for_function("!frame")
        mixed = canvas_image()
        assert mixed != images[base] and mixed != images[other]
        assert view_state(page) == detail_state
        page.screenshot(path=folder / f"{layout}_aerial_compare_{suffix}.png", full_page=True)
        for value, expected in [("0", images[other]), ("100", images[base])]:
            page.locator("#wipe").evaluate(
                "(input, value) => { input.value = value; input.dispatchEvent(new Event('input')); }",
                value,
            )
            page.wait_for_function("!frame")
            assert canvas_image() == expected
            assert view_state(page) == detail_state
        page.locator("#compare").select_option("")

    page.get_by_role("button", name="Fit circuit", exact=True).click()
    page.wait_for_function("!frame")

    for layer in ["road", "pit", "kerbs"]:
        if not page.locator("#" + layer).is_visible():
            continue
        before = canvas_image()
        page.locator("#" + layer).uncheck()
        page.wait_for_function("!frame")
        assert canvas_image() != before, f"{layer} failed to toggle"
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


def check_profile(page: Page, folder: Path, layout: str) -> None:
    errors, external = observe(page)
    page.goto((folder / f"{layout}.html").resolve().as_uri())
    terrain_id, plan_id, elevation_id = (
        f"{layout}-{name}" for name in ("terrain", "plan", "elevation")
    )
    page.wait_for_function(
        "ids => ids.every(id => !!document.getElementById(id)?._fullLayout)",
        arg=[terrain_id, plan_id, elevation_id],
    )
    page.wait_for_selector(f"#{terrain_id} canvas")
    page.wait_for_function(
        "id => !!document.getElementById(id)._fullLayout.scene._scene.getCamera()",
        arg=terrain_id,
    )
    assert (
        page.evaluate("(id) => document.getElementById(id).layout.meta.track3d", terrain_id)
        == layout
    )
    assert page.evaluate("(id) => document.getElementById(id).layout.meta.terrain", terrain_id)
    assert (
        page.evaluate("(id) => document.getElementById(id).layout.meta.outline", plan_id) == layout
    )
    assert (
        page.evaluate("(id) => document.getElementById(id).data[0].name", elevation_id)
        == "Survey reference line"
    )
    page.wait_for_timeout(1500)
    page.screenshot(path=folder / f"{layout}_maps.png", full_page=True)

    terrain = page.locator(f"#{terrain_id}")
    terrain.scroll_into_view_if_needed()
    bounds = terrain.locator("canvas").first.bounding_box()
    assert bounds is not None
    x = bounds["x"] + bounds["width"] * 0.46
    y = bounds["y"] + bounds["height"] * 0.53
    camera = f"JSON.stringify(document.getElementById('{terrain_id}')._fullLayout.scene._scene.getCamera())"
    before = page.evaluate(camera)
    page.mouse.move(x, y)
    page.mouse.down()
    page.mouse.move(x + 170, y - 40, steps=12)
    page.mouse.up()
    page.wait_for_function(f"{camera} !== {before!r}")

    legend = terrain.locator(".traces").filter(has_text="Terrain").first.locator(".legendtoggle")
    legend.click()
    page.wait_for_function(
        f"document.getElementById('{terrain_id}').data[0].visible === 'legendonly'"
    )
    legend.click()
    page.wait_for_function(f"document.getElementById('{terrain_id}').data[0].visible === true")
    assert not external, external
    assert not errors, errors
    print("Profile: offline 3D, plan and profile plots, camera rotation and legend verified.")


def main(argv: list[str] | None = None, *, default_layout: str | None = None) -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    if default_layout is None:
        parser.add_argument("layout")
    parser.add_argument("folder", type=Path, help="Folder containing the generated HTML files")
    parser.add_argument("--only", choices=["aerial", "profile"])
    parser.add_argument("--chromium", type=Path, help="Optional path to a Chromium executable")
    args = parser.parse_args(argv)
    layout = default_layout or args.layout

    with sync_playwright() as p:
        browser = p.chromium.launch(
            executable_path=args.chromium, args=["--enable-unsafe-swiftshader"]
        )
        if args.only in (None, "aerial"):
            page = browser.new_page(viewport={"width": 1400, "height": 960}, offline=True)
            check_aerial(page, args.folder, layout)
            page.close()
        if args.only in (None, "profile"):
            page = browser.new_page(viewport={"width": 1400, "height": 900}, offline=True)
            check_profile(page, args.folder, layout)
            page.close()
        browser.close()


if __name__ == "__main__":
    main()
