"""Plot every style of a solved apartment.json as a top-down plan (one panel per style).

Usage:
    python plot_layouts.py --apartment CoreTests/out/solved_apartment.json \
        --catalog ../Assets/ReStage/Resources/ReStage/catalog.json --out layouts.png
"""
import argparse
import json
import math

import matplotlib.pyplot as plt
from matplotlib.patches import Polygon


def wall(room, i):
    p = room["floor_polygon"]
    a, b = p[i], p[(i + 1) % len(p)]
    L = math.dist(a, b)
    d = ((b[0] - a[0]) / L, (b[1] - a[1]) / L)
    return a, d, (-d[1], d[0]), L


def rect_corners(cx, cy, ang, hx, hy):
    c, s = math.cos(ang), math.sin(ang)
    pts = []
    for lx, ly in ((-hx, -hy), (hx, -hy), (hx, hy), (-hx, hy)):
        pts.append((cx + c * lx - s * ly, cy + s * lx + c * ly))
    return pts


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apartment", required=True)
    ap.add_argument("--catalog", required=True)
    ap.add_argument("--out", default="layouts.png")
    args = ap.parse_args()

    apt = json.load(open(args.apartment))
    cat = {it["id"]: it for it in json.load(open(args.catalog))["items"]}
    styles = sorted({s for r in apt["rooms"] for s in r.get("designs", {})})

    fig, axes = plt.subplots(1, len(styles), figsize=(6.2 * len(styles), 6.4))
    if len(styles) == 1:
        axes = [axes]
    for ax, style in zip(axes, styles):
        for room in apt["rooms"]:
            poly = room["floor_polygon"]
            ax.add_patch(Polygon(poly, closed=True, fc="#f7f5f0", ec="#333", lw=2.2))
            cx = sum(p[0] for p in poly) / len(poly)
            cy = sum(p[1] for p in poly) / len(poly)
            for o in room.get("openings", []):
                a, d, n, _ = wall(room, o["wall_index"])
                p0 = (a[0] + d[0] * o["offset"], a[1] + d[1] * o["offset"])
                p1 = (p0[0] + d[0] * o["width"], p0[1] + d[1] * o["width"])
                col = "#3a7bd5" if o["kind"] == "window" else "#ffffff"
                ax.plot([p0[0], p1[0]], [p0[1], p1[1]], color=col, lw=4 if o["kind"] == "window" else 5, solid_capstyle="butt")
                if o["kind"] != "window":
                    depth = max(0.9, o["width"] if o.get("swing", "").startswith("in") else 0)
                    zone = [p0, p1, (p1[0] + n[0] * depth, p1[1] + n[1] * depth), (p0[0] + n[0] * depth, p0[1] + n[1] * depth)]
                    ax.add_patch(Polygon(zone, closed=True, fc="#e05d5d", alpha=0.12, ec="none"))
            design = room.get("designs", {}).get(style)
            if not design:
                continue
            # floor-layer first (rugs)
            items = sorted(design["furniture"], key=lambda f: cat.get(f["asset"], {}).get("layer") != "floor")
            for f in items:
                spec = cat.get(f["asset"])
                if spec is None:
                    continue
                w, d_, _ = spec["size"]
                ang = math.radians(f["rot_deg"])
                x, y = f["pos"]
                corners = rect_corners(x, y, ang, w / 2, d_ / 2)
                is_rug = spec.get("layer") == "floor"
                ax.add_patch(Polygon(corners, closed=True, fc=spec.get("color", "#aaa"), ec="#222",
                                     lw=0.6 if is_rug else 1.0, alpha=0.45 if is_rug else 0.9))
                if not is_rug:
                    # front marker
                    fx, fy = -math.sin(ang), math.cos(ang)
                    ax.plot([x, x + fx * d_ / 2], [y, y + fy * d_ / 2], color="#111", lw=1.2)
                    ax.text(x, y, f.get("role", f["asset"]).replace("_", " "), fontsize=6.5, ha="center", va="center", color="#111")
            ax.text(cx, cy - 0.15 if room["type"] != "living_room" else 3.6, "", fontsize=7)
        ax.set_title(style.capitalize(), fontsize=13)
        ax.set_aspect("equal")
        ax.autoscale_view()
        ax.set_xlim(-0.4, 9.3)
        ax.set_ylim(-0.4, 7.5)
        ax.grid(alpha=0.15)
        ax.set_xlabel("x (m)")
    axes[0].set_ylabel("y (m)")
    fig.suptitle("ReStage layout solver: demo apartment, all styles (red = door clearance, blue = windows)", fontsize=12)
    fig.tight_layout()
    fig.savefig(args.out, dpi=150)
    print("wrote", args.out)


if __name__ == "__main__":
    main()
