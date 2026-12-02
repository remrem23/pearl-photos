"""Convert the Phosphor icons Pearl Photos uses into WPF geometries.

Reads the raw (stroke-based, 256-unit grid) SVGs of Phosphor Icons core 2.1.1 plus Pearl's own icons in
tools/icons/custom, and writes:

  src/PearlPhotos.Desktop/Themes/PearlIconGeometries.xaml   one frozen Geometry per icon, variant, size and layer
  src/PearlPhotos.Desktop/Controls/PearlIconKind.g.cs        the PearlIconKind enum and the stroke weight per size

Only the icons listed in tools/icons/icons.json are converted. Every source SVG is checked against the SHA-256
recorded in tools/icons/phosphor-2.1.1.sha256 (run with --update-lock after adding an icon to the manifest).

What the conversion does, per icon and size:
  * scales the 256 grid to the target size (16, 20, 24, 32 or 40 px) so nothing is scaled at run time;
  * turns rects, circles, ellipses, lines, polylines, arcs and quadratic curves into M/L/C/Z path data;
  * snaps the icon to the pixel grid: the straight horizontal and vertical lines are moved (by at most half a
    pixel) so their centres fall on pixel centres for the 1.5 px stroke (or on pixel edges for the 2 px stroke and
    for filled shapes), and everything between them is moved proportionally so the shape stays continuous;
  * keeps three layers apart: Stroke (drawn with the round-capped pen), Fill (solid parts, such as the dot of
    "info") and Tint (the low-opacity duotone layer).

Usage (Python 3.10+, standard library only):
  python -I tools/icons/convert_phosphor.py --source <phosphor core checkout or .tar.gz> [--update-lock] [--no-snap]
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import math
import re
import sys
import tarfile
import xml.etree.ElementTree as ET
from dataclasses import dataclass, field
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TOOL = Path(__file__).resolve().parent
MANIFEST = TOOL / "icons.json"
LOCK = TOOL / "phosphor-2.1.1.sha256"
CUSTOM = TOOL / "custom"
OUT_XAML = REPO / "src" / "PearlPhotos.Desktop" / "Themes" / "PearlIconGeometries.xaml"
OUT_CS = REPO / "src" / "PearlPhotos.Desktop" / "Controls" / "PearlIconKind.g.cs"

GRID = 256.0
SVG_NS = "{http://www.w3.org/2000/svg}"


# ---------------------------------------------------------------------------------------------------------------
# Path model: a figure is a start point, a list of segments ("L", (x, y)) or ("C", (x1, y1), (x2, y2), (x, y)),
# and a closed flag.

@dataclass
class Figure:
    start: tuple[float, float]
    segments: list = field(default_factory=list)
    closed: bool = False


@dataclass
class Layers:
    stroke: list = field(default_factory=list)
    fill: list = field(default_factory=list)
    tint: list = field(default_factory=list)


NUMBER = re.compile(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")


def tokenize(d: str):
    i = 0
    while i < len(d):
        c = d[i]
        if c.isalpha():
            yield c
            i += 1
        elif c in " ,\t\r\n":
            i += 1
        else:
            m = NUMBER.match(d, i)
            if not m:
                raise ValueError(f"bad path data near {d[i:i + 20]!r}")
            yield float(m.group(0))
            i = m.end()


def parse_path(d: str) -> list[Figure]:
    tokens = list(tokenize(d))
    figures: list[Figure] = []
    pos = 0
    cmd = None
    cur = (0.0, 0.0)
    start = (0.0, 0.0)
    last_ctrl = None
    last_cmd = None
    fig: Figure | None = None

    def num():
        nonlocal pos
        value = tokens[pos]
        if isinstance(value, str):
            raise ValueError(f"expected a number in {d!r}")
        pos += 1
        return value

    def flag():
        # Arc flags may be written without separators ("a8,8,0,01,..."); the tokenizer reads "01" as 1.0, so
        # Phosphor's data (which always separates them) is required here.
        return num() != 0

    def ensure_figure():
        nonlocal fig
        if fig is None:
            fig = Figure(cur)
            figures.append(fig)
        return fig

    while pos < len(tokens):
        if isinstance(tokens[pos], str):
            cmd = tokens[pos]
            pos += 1
        elif cmd is None:
            raise ValueError(f"path data starts with a number: {d!r}")
        rel = cmd.islower()
        c = cmd.upper()
        ox, oy = cur if rel else (0.0, 0.0)
        if c == "M":
            cur = (ox + num(), oy + num())
            start = cur
            fig = Figure(cur)
            figures.append(fig)
            cmd = "l" if rel else "L"
            last_ctrl = None
        elif c == "Z":
            if fig is not None:
                fig.closed = True
            cur = start
            fig = None
            last_ctrl = None
        elif c in "LHV":
            if c == "L":
                cur = (ox + num(), oy + num())
            elif c == "H":
                cur = ((cur[0] if rel else 0.0) + num(), cur[1])
            else:
                cur = (cur[0], (cur[1] if rel else 0.0) + num())
            ensure_figure().segments.append(("L", cur))
            last_ctrl = None
        elif c in "CS":
            if c == "C":
                p1 = (ox + num(), oy + num())
            else:
                p1 = (2 * cur[0] - last_ctrl[0], 2 * cur[1] - last_ctrl[1]) if last_cmd in "CS" and last_ctrl else cur
            p2 = (ox + num(), oy + num())
            end = (ox + num(), oy + num())
            ensure_figure().segments.append(("C", p1, p2, end))
            last_ctrl = p2
            cur = end
        elif c in "QT":
            if c == "Q":
                q = (ox + num(), oy + num())
            else:
                q = (2 * cur[0] - last_ctrl[0], 2 * cur[1] - last_ctrl[1]) if last_cmd in "QT" and last_ctrl else cur
            end = (ox + num(), oy + num())
            p1 = (cur[0] + 2 / 3 * (q[0] - cur[0]), cur[1] + 2 / 3 * (q[1] - cur[1]))
            p2 = (end[0] + 2 / 3 * (q[0] - end[0]), end[1] + 2 / 3 * (q[1] - end[1]))
            ensure_figure().segments.append(("C", p1, p2, end))
            last_ctrl = q
            cur = end
        elif c == "A":
            rx, ry, angle = num(), num(), num()
            large, sweep = flag(), flag()
            end = (ox + num(), oy + num())
            ensure_figure().segments.extend(arc_to_cubics(cur, rx, ry, angle, large, sweep, end))
            cur = end
            last_ctrl = None
        else:
            raise ValueError(f"unsupported path command {cmd!r}")
        last_cmd = c
    return figures


def arc_to_cubics(p0, rx, ry, angle, large, sweep, p1):
    """SVG elliptical arc (endpoint form) to cubic Bezier segments of at most 90 degrees."""
    if p0 == p1:
        return []
    if rx == 0 or ry == 0:
        return [("L", p1)]
    phi = math.radians(angle)
    cos_phi, sin_phi = math.cos(phi), math.sin(phi)
    dx, dy = (p0[0] - p1[0]) / 2, (p0[1] - p1[1]) / 2
    x1p = cos_phi * dx + sin_phi * dy
    y1p = -sin_phi * dx + cos_phi * dy
    rx, ry = abs(rx), abs(ry)
    lam = (x1p ** 2) / (rx ** 2) + (y1p ** 2) / (ry ** 2)
    if lam > 1:
        scale = math.sqrt(lam)
        rx, ry = rx * scale, ry * scale
    num = rx ** 2 * ry ** 2 - rx ** 2 * y1p ** 2 - ry ** 2 * x1p ** 2
    den = rx ** 2 * y1p ** 2 + ry ** 2 * x1p ** 2
    coef = math.sqrt(max(0.0, num / den)) if den else 0.0
    if large == sweep:
        coef = -coef
    cxp, cyp = coef * rx * y1p / ry, -coef * ry * x1p / rx
    cx = cos_phi * cxp - sin_phi * cyp + (p0[0] + p1[0]) / 2
    cy = sin_phi * cxp + cos_phi * cyp + (p0[1] + p1[1]) / 2

    def angle_of(ux, uy, vx, vy):
        a = math.atan2(ux * vy - uy * vx, ux * vx + uy * vy)
        return a

    theta1 = angle_of(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry)
    delta = angle_of((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry)
    if not sweep and delta > 0:
        delta -= 2 * math.pi
    elif sweep and delta < 0:
        delta += 2 * math.pi

    count = max(1, math.ceil(abs(delta) / (math.pi / 2) - 1e-9))
    step = delta / count
    k = 4 / 3 * math.tan(step / 4)
    segments = []
    t = theta1

    def point(a):
        x, y = rx * math.cos(a), ry * math.sin(a)
        return (cos_phi * x - sin_phi * y + cx, sin_phi * x + cos_phi * y + cy)

    def derivative(a):
        x, y = -rx * math.sin(a), ry * math.cos(a)
        return (cos_phi * x - sin_phi * y, sin_phi * x + cos_phi * y)

    for index in range(count):
        a0, a1 = t, t + step
        s, e = point(a0), point(a1)
        d0, d1 = derivative(a0), derivative(a1)
        c1 = (s[0] + k * d0[0], s[1] + k * d0[1])
        c2 = (e[0] - k * d1[0], e[1] - k * d1[1])
        if index == count - 1:
            e = p1
        segments.append(("C", c1, c2, e))
        t = a1
    return segments


def rect_figures(x, y, w, h, rx, ry):
    if rx is None and ry is None:
        rx = ry = 0.0
    rx = ry if rx is None else rx
    ry = rx if ry is None else ry
    rx, ry = min(rx, w / 2), min(ry, h / 2)
    if rx == 0 or ry == 0:
        return [Figure((x, y), [("L", (x + w, y)), ("L", (x + w, y + h)), ("L", (x, y + h))], True)]
    d = (f"M{x + rx},{y} L{x + w - rx},{y} A{rx},{ry},0,0,1,{x + w},{y + ry} L{x + w},{y + h - ry} "
         f"A{rx},{ry},0,0,1,{x + w - rx},{y + h} L{x + rx},{y + h} A{rx},{ry},0,0,1,{x},{y + h - ry} "
         f"L{x},{y + ry} A{rx},{ry},0,0,1,{x + rx},{y} Z")
    return parse_path(d)


def ellipse_figures(cx, cy, rx, ry):
    d = (f"M{cx + rx},{cy} A{rx},{ry},0,0,1,{cx},{cy + ry} A{rx},{ry},0,0,1,{cx - rx},{cy} "
         f"A{rx},{ry},0,0,1,{cx},{cy - ry} A{rx},{ry},0,0,1,{cx + rx},{cy} Z")
    return parse_path(d)


def points_figures(points: str, closed: bool):
    values = [float(v) for v in NUMBER.findall(points)]
    pairs = list(zip(values[0::2], values[1::2]))
    return [Figure(pairs[0], [("L", p) for p in pairs[1:]], closed)]


def element_figures(el) -> list[Figure]:
    tag = el.tag.replace(SVG_NS, "")
    a = el.attrib
    f = lambda name, default=None: float(a[name]) if name in a else default
    if tag == "path":
        return parse_path(a["d"])
    if tag == "rect":
        return rect_figures(f("x", 0.0), f("y", 0.0), f("width"), f("height"), f("rx"), f("ry"))
    if tag == "circle":
        return ellipse_figures(f("cx", 0.0), f("cy", 0.0), f("r"), f("r"))
    if tag == "ellipse":
        return ellipse_figures(f("cx", 0.0), f("cy", 0.0), f("rx"), f("ry"))
    if tag == "line":
        return [Figure((f("x1", 0.0), f("y1", 0.0)), [("L", (f("x2", 0.0), f("y2", 0.0)))])]
    if tag == "polyline":
        return points_figures(a["points"], False)
    if tag == "polygon":
        return points_figures(a["points"], True)
    raise ValueError(f"unsupported element <{tag}>")


def read_layers(svg_text: str, name: str) -> Layers:
    root = ET.fromstring(svg_text)
    layers = Layers()
    for el in root.iter():
        tag = el.tag.replace(SVG_NS, "")
        if tag in ("svg", "g", "title", "desc"):
            if tag == "g" and el.attrib:
                raise ValueError(f"{name}: grouped elements with attributes are not supported")
            continue
        a = el.attrib
        if "transform" in a:
            raise ValueError(f"{name}: transforms are not supported (pick another icon or flatten it)")
        stroke = a.get("stroke", "none") != "none"
        fill = a.get("fill", "currentColor") != "none"
        if tag == "rect" and not stroke and not fill:
            continue  # Phosphor's invisible 256x256 bounding box
        if stroke:
            if a.get("stroke-width", "16") != "16":
                raise ValueError(f"{name}: unexpected stroke width {a.get('stroke-width')}")
            if a.get("stroke-linecap", "round") != "round" or a.get("stroke-linejoin", "round") != "round":
                raise ValueError(f"{name}: only round caps and joins are supported (one pen draws every icon)")
        figures = element_figures(el)
        if "opacity" in a:
            layers.tint.extend(figures)
            continue
        if stroke:
            layers.stroke.extend(figures)
        if fill:
            layers.fill.extend(figures)
    return layers


# ---------------------------------------------------------------------------------------------------------------
# Scaling and pixel snapping.

def map_figures(figures, fx, fy):
    out = []
    for fig in figures:
        nf = Figure((fx(fig.start[0]), fy(fig.start[1])), [], fig.closed)
        for seg in fig.segments:
            if seg[0] == "L":
                nf.segments.append(("L", (fx(seg[1][0]), fy(seg[1][1]))))
            else:
                nf.segments.append(("C",) + tuple((fx(p[0]), fy(p[1])) for p in seg[1:]))
        out.append(nf)
    return out


def stems(figures, axis):
    """Coordinates of the straight lines parallel to the other axis (vertical lines for x, horizontal for y)."""
    found = []
    for fig in figures:
        prev = fig.start
        points = [seg[-1] for seg in fig.segments]
        if fig.closed:
            points.append(fig.start)
        for seg_end in points:
            other = 1 - axis
            if abs(seg_end[axis] - prev[axis]) < 1e-6 and abs(seg_end[other] - prev[other]) >= 0.5:
                found.append(prev[axis])
            prev = seg_end
    return found


def unique_sorted(coords):
    unique = []
    for c in sorted(coords):
        if not unique or c - unique[-1] > 0.05:
            unique.append(c)
    return unique


def anchor_function(anchors):
    """A piecewise-linear map through (from, to) anchors; outside them it is the nearest anchor's shift."""
    if not anchors:
        return lambda v: v
    anchors = sorted(anchors)

    def f(v):
        if v <= anchors[0][0]:
            return v + anchors[0][1] - anchors[0][0]
        if v >= anchors[-1][0]:
            return v + anchors[-1][1] - anchors[-1][0]
        for (c0, t0), (c1, t1) in zip(anchors, anchors[1:]):
            if c0 <= v <= c1:
                return t0 if c1 == c0 else t0 + (v - c0) * (t1 - t0) / (c1 - c0)
        return v

    return f


def snap_function(coords, size, offset):
    """A monotone map that moves each stem to the nearest pixel position (k + offset), one stem at a time."""
    if not coords:
        return lambda v: v
    center = size / 2

    def nearest(c):
        below = math.floor(c - offset) + offset
        above = below + 1
        if abs((c - below) - (above - c)) < 1e-6:
            return below if c > center else above  # a tie moves towards the middle
        return below if c - below < above - c else above

    anchors = []
    for c in unique_sorted(coords):
        t = nearest(c)
        if anchors and t < anchors[-1][1]:
            t = anchors[-1][1]
        anchors.append((c, t))
    return anchor_function(anchors)


def is_symmetric(coords, size):
    """The stems of this axis mirror each other around the middle of the icon box."""
    unique = unique_sorted(coords)
    return bool(unique) and all(any(abs((size - c) - o) < 0.05 for o in unique) for c in unique)


def symmetric_anchors(coords, size, offset, axis):
    """
    Snap mirrored stems in pairs around one axis, so the result stays mirror-symmetric: each pair keeps the same
    distance from the axis, rounded so both land on pixel positions (k + offset). A stem on the axis itself needs the
    axis on a pixel position too, so with a centre line the axis moves half a pixel (size/2 - 0.5). Returns the
    anchors and a score: how far the stems moved, plus a penalty when gaps that were equal no longer are (three equal
    rows must stay equal). None when this axis cannot hold the stems.
    """
    center = size / 2
    frac = (offset - axis) % 1.0
    anchors = []
    moved = 0.0
    for c in unique_sorted(coords):
        if c < center - 0.025:
            continue
        d = c - center
        if abs(d) < 0.025:
            if abs(((axis - offset) % 1.0)) > 1e-6 and abs(((axis - offset) % 1.0) - 1) > 1e-6:
                return None
            anchors.append((center, axis))
            moved += abs(axis - center)
            continue
        low = math.floor(d - frac) + frac
        high = low + 1
        distance = low if d - low <= high - d + 1e-9 else high  # a tie moves towards the axis
        if distance <= 0.25:
            distance = high if high > 0.25 else high + 1
        anchors.append((c, axis + distance))
        anchors.append((size - c, axis - distance))
        moved += abs(axis + distance - c) + abs(axis - distance - (size - c))
    anchors.sort()
    gaps = [(b[0] - a[0], b[1] - a[1]) for a, b in zip(anchors, anchors[1:])]
    if any(new <= 0 for _, new in gaps):
        return None
    penalty = 0.0
    for i in range(len(gaps)):
        for j in range(i + 1, len(gaps)):
            if abs(gaps[i][0] - gaps[j][0]) < 0.05:
                penalty += 2 * abs(gaps[i][1] - gaps[j][1])
    return anchors, moved + penalty


def shape_is_symmetric(figures, size, axis, tolerance=0.15):
    """
    Every point of the shape (ends and control points) has a mirror image across the middle of the box, within
    0.15 px (Phosphor's own drawings are not always exact: gear-six-fill's bottom tooth is 0.12 px off at 24 px).
    """
    points = []
    for fig in figures:
        points.append(fig.start)
        for seg in fig.segments:
            points.extend(seg[1:])
    if not points:
        return False
    for p in points:
        mirrored = size - p[axis]
        if not any(abs(q[axis] - mirrored) < tolerance and abs(q[1 - axis] - p[1 - axis]) < tolerance for q in points):
            return False
    return True


def symmetric_stems(figures, size):
    """
    The stems of each axis; when the whole shape is mirror-symmetric on that axis, each stem is paired with its mirror
    image even where the mirror side is drawn as a curve (gear-six-fill has one straight edge on the left only), so
    snapping keeps the shape centred instead of shifting it with its one straight edge.
    """
    result = []
    for axis in (0, 1):
        coords = stems(figures, axis)
        if coords and not is_symmetric(coords, size) and shape_is_symmetric(figures, size, axis):
            coords = coords + [size - c for c in coords]
        result.append(coords)
    return result


def axis_functions(stems_x, stems_y, size, offset):
    """
    The snapping maps for x and y. Symmetric axes are snapped in mirrored pairs (symmetric_anchors); when both axes
    are symmetric they share one axis position, so a square stays square (the large grid, compact grid and list icons
    keep the same frame). Other axes are snapped stem by stem.
    """
    center = size / 2
    candidates = [center, center - 0.5]
    symmetric = [is_symmetric(stems_x, size), is_symmetric(stems_y, size)]
    coords = [stems_x, stems_y]
    result = [None, None]
    if all(symmetric):
        best = None
        for axis in candidates:
            options = [symmetric_anchors(coords[i], size, offset, axis) for i in (0, 1)]
            if any(option is None for option in options):
                continue
            score = sum(option[1] for option in options)
            if best is None or score < best[0] - 1e-9:
                best = (score, options)
        if best is not None:
            result = [anchor_function(best[1][0][0]), anchor_function(best[1][1][0])]
    for i in (0, 1):
        if result[i] is not None:
            continue
        if symmetric[i]:
            options = [option for option in (symmetric_anchors(coords[i], size, offset, axis) for axis in candidates) if option]
            if options:
                result[i] = anchor_function(min(options, key=lambda option: option[1])[0])
                continue
        result[i] = snap_function(coords[i], size, offset)
    return result


def convert(layers: Layers, size: int, stroke_px: float, snap: bool) -> Layers:
    s = size / GRID
    scaled = Layers(*(map_figures(getattr(layers, n), lambda v: v * s, lambda v: v * s) for n in ("stroke", "fill", "tint")))
    if not snap:
        return scaled
    if scaled.stroke:
        # Line centres on pixel centres for an odd-looking 1.5 px pen (one solid pixel plus soft edges), on pixel
        # edges for the 2 px pen (two solid pixels).
        offset = 0.5 if round(stroke_px) % 2 == 1 or stroke_px < 2 else 0.0
        fx, fy = axis_functions(*symmetric_stems(scaled.stroke, size), size, offset)
    else:
        # Filled outlines: edges on pixel edges.
        fx, fy = axis_functions(*symmetric_stems(scaled.fill, size), size, 0.0)
    return Layers(*(map_figures(getattr(scaled, n), fx, fy) for n in ("stroke", "fill", "tint")))


def fmt(v: float) -> str:
    text = f"{v:.3f}".rstrip("0").rstrip(".")
    return "0" if text in ("-0", "") else text


def path_data(figures, filled: bool) -> str:
    parts = ["F1"] if filled else []
    for fig in figures:
        parts.append(f"M{fmt(fig.start[0])},{fmt(fig.start[1])}")
        for seg in fig.segments:
            if seg[0] == "L":
                parts.append(f"L{fmt(seg[1][0])},{fmt(seg[1][1])}")
            else:
                parts.append("C" + " ".join(f"{fmt(p[0])},{fmt(p[1])}" for p in seg[1:]))
        if fig.closed:
            parts.append("Z")
    return " ".join(parts)


# ---------------------------------------------------------------------------------------------------------------
# Sources.

class Source:
    """A Phosphor core checkout (folder) or the GitHub source archive (.tar.gz) of the recorded commit."""

    def __init__(self, path: Path):
        self.path = path
        self.files: dict[str, bytes] = {}
        if path.is_dir():
            self.root = path
            self.archive_sha256 = None
        else:
            data = path.read_bytes()
            self.archive_sha256 = hashlib.sha256(data).hexdigest()
            self.root = None
            with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as tar:
                for member in tar.getmembers():
                    parts = member.name.split("/", 1)
                    if member.isfile() and len(parts) == 2 and parts[1].startswith("raw/"):
                        self.files[parts[1][len("raw/"):]] = tar.extractfile(member).read()

    def read(self, relative: str) -> bytes:
        if self.root is not None:
            return (self.root / "raw" / relative).read_bytes()
        return self.files[relative]


def load_lock() -> dict[str, str]:
    lock = {}
    if LOCK.exists():
        for line in LOCK.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if line and not line.startswith("#"):
                digest, name = line.split(None, 1)
                lock[name.strip()] = digest
    return lock


def write_lock(lock: dict[str, str], manifest) -> None:
    src = manifest["source"]
    lines = [
        f"# SHA-256 of every Phosphor Icons {src['version']} raw SVG that Pearl Photos converts (sha256sum format).",
        f"# Source: {src['repository']} at commit {src['commit']} ({src['package']} {src['version']}).",
        "# tools/icons/convert_phosphor.py refuses a source file whose hash differs.",
    ]
    lines += [f"{digest}  {name}" for name, digest in sorted(lock.items())]
    LOCK.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


# ---------------------------------------------------------------------------------------------------------------
# Output.

XAML_HEADER = """<!--
    GENERATED by tools/icons/convert_phosphor.py from tools/icons/icons.json. Do not edit by hand.

    Icons: Phosphor Icons {version} ({repository}, commit {commit}), MIT License,
    Copyright (c) 2023 Phosphor Icons. Full text: docs/PHOSPHOR_ICONS_LICENSE.txt.
    Icons with "custom" in icons.json ({custom}) are Pearl's own, drawn in the same style (tools/icons/custom).

    Keys: Kind.Variant.Size.Layer. Coordinates are already in pixels of the target size and snapped to the
    pixel grid; PearlIcon draws Tint (duotone layer), then Fill, then Stroke (a round-capped pen).
-->
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:po="http://schemas.microsoft.com/winfx/2006/xaml/presentation/options"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                    mc:Ignorable="po">
"""

CS_TEMPLATE = """// <auto-generated>
// Generated by tools/icons/convert_phosphor.py from tools/icons/icons.json. Do not edit by hand.
// </auto-generated>

namespace PearlPhotos.Desktop;

/// <summary>The icons of Pearl Photos (Phosphor Icons {version}, MIT, plus Pearl's own Live icon).</summary>
public enum PearlIconKind
{{
{members}
}}

internal static partial class PearlIconData
{{
    /// <summary>The sizes every icon is drawn for (px).</summary>
    public static readonly int[] StandardSizes = [{standard}];

    /// <summary>The stroke weight of the Regular and Duotone variants at each size, in pixels.</summary>
    public static double StrokeThickness(int size) => size switch
    {{
{thickness}
        _ => 1.5
    }};
}}
"""


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--source", required=True, type=Path, help="phosphor-icons/core checkout or source .tar.gz")
    parser.add_argument("--update-lock", action="store_true", help="record hashes of newly added source files")
    parser.add_argument("--no-snap", action="store_true", help="skip pixel snapping (for comparisons only)")
    parser.add_argument("--xaml", type=Path, default=OUT_XAML)
    parser.add_argument("--cs", type=Path, default=OUT_CS)
    args = parser.parse_args()

    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    src_info = manifest["source"]
    source = Source(args.source)
    if source.archive_sha256 and source.archive_sha256 != src_info["archiveSha256"]:
        print(f"note: archive SHA-256 {source.archive_sha256} differs from the recorded {src_info['archiveSha256']};"
              " the per-file hashes below decide.", file=sys.stderr)

    lock = load_lock()
    standard = manifest["standardSizes"]
    thickness = {int(k): v for k, v in manifest["strokeThickness"].items()}
    variant_folder = {"Regular": "regular", "Fill": "fill", "Duotone": "duotone"}
    variant_suffix = {"Regular": "", "Fill": "-fill", "Duotone": "-duotone"}

    entries = []
    kinds = []
    for icon in manifest["icons"]:
        kind = icon["kind"]
        kinds.append((kind, icon))
        sizes = sorted(set(standard) | set(icon.get("extraSizes", [])))
        for variant in ["Regular"] + [v for v in icon.get("variants", []) if v != "Regular"]:
            if "custom" in icon:
                file = CUSTOM / f"{icon['custom']}{variant_suffix[variant]}.svg"
                svg = file.read_text(encoding="utf-8")
                label = f"custom/{file.name}"
            else:
                relative = f"{variant_folder[variant]}/{icon['phosphor']}{variant_suffix[variant]}.svg"
                data = source.read(relative)
                digest = hashlib.sha256(data).hexdigest()
                if relative not in lock:
                    if not args.update_lock:
                        raise SystemExit(f"{relative} has no recorded hash: run with --update-lock and review the diff")
                    lock[relative] = digest
                elif lock[relative] != digest:
                    raise SystemExit(f"{relative}: SHA-256 {digest} differs from the recorded {lock[relative]}")
                svg = data.decode("utf-8")
                label = relative
            layers = read_layers(svg, label)
            if variant == "Duotone":
                # Pearl's duotone: the tint layer from Phosphor's duotone file under the Regular lines, so the
                # outline matches the Regular icon exactly.
                regular = read_layers(
                    source.read(f"regular/{icon['phosphor']}.svg").decode("utf-8") if "custom" not in icon
                    else (CUSTOM / f"{icon['custom']}.svg").read_text(encoding="utf-8"), label)
                layers = Layers(regular.stroke, regular.fill, layers.tint)
            for size in sizes:
                converted = convert(layers, size, thickness.get(size, 1.5), not args.no_snap)
                for layer_name in ("tint", "fill", "stroke"):
                    figures = getattr(converted, layer_name)
                    if figures:
                        key = f"{kind}.{variant}.{size}.{layer_name.capitalize()}"
                        entries.append((key, path_data(figures, layer_name != "stroke")))

    if args.update_lock:
        used = {f"{variant_folder[v]}/{icon['phosphor']}{variant_suffix[v]}.svg"
                for _, icon in kinds if "phosphor" in icon
                for v in ["Regular"] + icon.get("variants", []) + (["Regular"] if "Duotone" in icon.get("variants", []) else [])}
        lock = {name: digest for name, digest in lock.items() if name in used}
        write_lock(lock, manifest)

    custom = ", ".join(kind for kind, icon in kinds if "custom" in icon)
    xaml = [XAML_HEADER.format(custom=custom, **src_info)]
    for key, data in entries:
        xaml.append(f'    <Geometry x:Key="{key}" po:Freeze="True">{data}</Geometry>\n')
    xaml.append("</ResourceDictionary>\n")
    args.xaml.write_text("".join(xaml), encoding="utf-8", newline="\r\n")

    members = []
    for kind, icon in kinds:
        origin = f"Pearl's own ({icon['custom']})" if "custom" in icon else f"Phosphor \"{icon['phosphor']}\""
        variants = ", ".join(["Regular"] + [v for v in icon.get("variants", []) if v != "Regular"])
        members.append(f"    /// <summary>{icon.get('use', kind)}. {origin}; {variants}.</summary>\n    {kind},")
    cs = CS_TEMPLATE.format(
        version=src_info["version"],
        members="\n".join(members).rstrip(","),
        standard=", ".join(str(s) for s in standard),
        thickness="\n".join(f"        {size} => {fmt(value)}," for size, value in sorted(thickness.items())),
    )
    args.cs.write_text(cs, encoding="utf-8", newline="\r\n")
    print(f"{len(kinds)} icons, {len(entries)} geometries -> {args.xaml.relative_to(REPO)}, {args.cs.relative_to(REPO)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
