#!/usr/bin/env python3
"""Generate the unified 3D Globe + 2D 3-Tier Multi-Resolution Hex World dataset.

Uses a crisp micro-hex grid (392 x 168 = 65,856 micro-hexes, cols=392=8*49 for
seamless L0/L1/L2 horizontal wrap) with exact mathematical 3-tier Aperture-7 hierarchy:
  - L0 (1 micro-hex)  : Europe, Turkey, Japan, coastlines, country borders, small/medium countries.
  - L1 (7 micro-hex)  : Mid-distance seas, medium-large country interiors.
  - L2 (49 micro-hex) : Open Atlantic/Pacific/Indian oceans & deep interiors of giant countries
                        (Russia, Canada, USA, China, Brazil, Australia, Sahara, Kazakhstan, etc.).

Outputs to Assets/Resources/Data/HexWorld/ (leaving MapV2 untouched):
  - hex_world_meta.json   : grid dimensions, projection bounds, country & region summary
  - hex_regions.json      : playable region (province) table with centers, tier (0/1/2), neighbors
  - hex_cells.bytes       : compact binary micro-hex array
  - hex_owner_init.png    : 392 x 168 RGBA data texture (R=ownerIdx, G=terrain, B=isLand, A=255)
  - hex_region_map.png    : 392 x 168 RGBA texture storing 16-bit region_id (R=low, G=high, B=tier, A=255)
  - hex_palette.png       : 256 x 1 RGBA country colour lookup texture
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import struct
import unicodedata
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from shapely.geometry import Point, shape
from shapely.strtree import STRtree

# ── Grid & Projection Constants ────────────────────────────────────────────────
# 588 = 12 * 49, so the denser grid still wraps at every aggregation tier.
# Playable latitude band extended to -60..+81 so Greenland & northern islands are never clipped.
DEFAULT_COLS = 588
DEFAULT_ROWS = 252
LAT_BOTTOM = -60.0
LAT_TOP = 81.0
LON_MIN = -180.0
LON_MAX = 180.0
TARGET_COUNTRIES = 83

# Thresholds (in L0 micro-hexes) for land aggregation
L1_LAND_THRESHOLD = 200
L2_LAND_THRESHOLD = 600

AFRICA_TAGS = {
    "DZ", "AO", "BJ", "BW", "BF", "BI", "CM", "CV", "CF", "TD", "KM", "CG", "CD", "CI", "DJ", "EG",
    "GQ", "ER", "SZ", "ET", "GA", "GM", "GH", "GN", "GW", "KE", "LS", "LR", "LY", "MG", "MW", "ML",
    "MR", "MU", "MA", "MZ", "NA", "NE", "NG", "RW", "ST", "SN", "SC", "SL", "SO", "ZA", "SS", "SD",
    "TZ", "TG", "TN", "UG", "ZM", "ZW", "EH",
}

TERRAIN_OCEAN = 0
TERRAIN_COASTAL_WATER = 1
TERRAIN_PLAINS = 2
TERRAIN_FOREST = 3
TERRAIN_DESERT = 4
TERRAIN_MOUNTAIN = 5
TERRAIN_TUNDRA = 6

PROTECTED_TAGS = {
    "TR", "US", "RU", "CN", "IN", "BR", "DE", "FR", "GB", "IT", "ES", "JP",
    "KR", "IR", "EG", "SA", "CA", "AU", "MX", "AR", "ZA", "NG", "ID", "UA",
    "PL", "GR", "SE", "NO", "FI", "PK", "VN", "TH", "PH", "CO", "PE", "CL",
    "VE", "DZ", "MA", "LY", "ET", "KE", "CD", "TZ", "AO", "SD", "IQ", "SY",
    "KZ", "UZ", "AF", "MM", "MY", "NZ", "PT", "RO", "CZ", "HU", "RS", "HR", "NL", "AT",
    "BG", "GL", "IE", "IS", "BY", "CU", "MG", "MZ", "BO", "EC", "SO", "YE", "OM",
    "ML", "NE", "TD", "CM", "GH", "ZW", "ZM", "MN",
}
FIXED_BORDERS = {"GR", "IS", "GL"}
SWISS_NEIGHBORS = ("AT", "DE", "FR", "IT")
CAPITAL_COORDINATES = {"TR": (32.85, 39.93), "GR": (23.73, 37.98), "BG": (23.32, 42.70),
                       "HU": (19.04, 47.50), "RS": (20.46, 44.81), "HR": (15.98, 45.81),
                       "IS": (-21.94, 64.15), "GL": (-51.72, 64.18)}
COASTAL_ANCHORS = {"TR": [(26.56, 41.65), (27.14, 38.42), (30.70, 36.90)],
                   "GR": [CAPITAL_COORDINATES["GR"]], "IS": [CAPITAL_COORDINATES["IS"]]}

EVEN_ROW_OFFSETS = [(+1, 0), (0, +1), (-1, +1), (-1, 0), (-1, -1), (0, -1)]
ODD_ROW_OFFSETS = [(+1, 0), (+1, +1), (0, +1), (-1, 0), (0, -1), (+1, -1)]

# Aperture-7 flower center offset table by (3*q + r) % 7
APERTURE7_OFFSET_BY_REM = {
    0: (0, 0),
    3: (1, 0),
    1: (0, 1),
    5: (-1, 1),
    4: (-1, 0),
    6: (0, -1),
    2: (1, -1),
}


def ascii_name(value: str) -> str:
    normalized = unicodedata.normalize("NFKD", value)
    return "".join(c for c in normalized if not unicodedata.combining(c)).encode("ascii", "ignore").decode("ascii")


def normalize_tag(properties: dict) -> str | None:
    tag = str(properties.get("ISO_A2") or "").upper()
    if tag in ("", "-99"):
        tag = str(properties.get("ISO_A2_EH") or "").upper()
    if "-" in tag and tag != "-99":
        alt = str(properties.get("ISO_A2_EH") or "").upper()
        tag = alt if len(alt) == 2 and alt != "-99" else tag.split("-")[-1]
    if tag in ("", "-99"):
        adm0 = str(properties.get("ADM0_A3") or "").upper()
        if adm0 == "KOS":
            return "XK"
        if adm0 == "SOL":
            return "SO"
        if adm0 == "CYN":
            return "CY"
        return None
    if tag == "AQ":
        return None
    return tag


def hex_to_rgb(hex_color: str) -> tuple[int, int, int]:
    h = hex_color.strip().lstrip("#")
    if len(h) != 6:
        return (120, 160, 120)
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def rgb_to_hex(rgb: tuple[int, int, int]) -> str:
    return f"#{rgb[0]:02X}{rgb[1]:02X}{rgb[2]:02X}"


def deterministic_pleasant_color(tag: str) -> str:
    digest = hashlib.sha256(tag.encode("ascii", "ignore")).digest()
    hue = (digest[0] + digest[1] * 256) % 360
    sat = 0.48 + (digest[2] / 255.0) * 0.28
    val = 0.58 + (digest[3] / 255.0) * 0.26
    c = val * sat
    x = c * (1.0 - abs(((hue / 60.0) % 2.0) - 1.0))
    m = val - c
    if hue < 60:
        r, g, b = c, x, 0
    elif hue < 120:
        r, g, b = x, c, 0
    elif hue < 180:
        r, g, b = 0, c, x
    elif hue < 240:
        r, g, b = 0, x, c
    elif hue < 300:
        r, g, b = x, 0, c
    else:
        r, g, b = c, 0, x
    return rgb_to_hex((int((r + m) * 255), int((g + m) * 255), int((b + m) * 255)))


def oddr_to_axial(col: int, row: int) -> tuple[int, int]:
    return col - (row // 2), row


def axial_to_oddr(q: int, r: int, cols: int) -> tuple[int, int]:
    return (q + (r // 2)) % cols, r


def aperture7_keys(col: int, row: int, cols: int) -> tuple[tuple[int, int], tuple[int, int]]:
    """Return exact wrap-consistent (L1_key, L2_key) for (col, row).
    L1 = 7 micro-hexes; L2 = 7 L1 flowers = 49 micro-hexes.
    Requires cols % 49 == 0 and cols % 2 == 0 for seamless horizontal wrap.
    """
    q, r = oddr_to_axial(col, row)
    # Level 1 (7-hex flower)
    rem1 = (3 * q + r) % 7
    dq1, dr1 = APERTURE7_OFFSET_BY_REM[rem1]
    q1, r1 = q - dq1, r - dr1
    l1_col, l1_row = axial_to_oddr(q1, r1, cols)

    # Convert L1 center to L1-basis axial coordinates (Q1, R1)
    # Since q1 = 2*Q1 - R1 and r1 = Q1 + 3*R1 -> Q1 = (3*q1 + r1)/7, R1 = (-q1 + 2*r1)/7
    Q1 = (3 * q1 + r1) // 7
    R1 = (-q1 + 2 * r1) // 7

    # Level 2 (49-hex super-super-flower = 7 L1 flowers)
    rem2 = (3 * Q1 + R1) % 7
    dQ2, dR2 = APERTURE7_OFFSET_BY_REM[rem2]
    Q2, R2 = Q1 - dQ2, R1 - dR2
    # Convert L2 center back to L0 odd-r so wrap modulo cols identifies the exact same L2 flower across seam!
    l2_q0 = 2 * Q2 - R2
    l2_r0 = Q2 + 3 * R2
    l2_col, l2_row = axial_to_oddr(l2_q0, l2_r0, cols)

    return (l1_col, l1_row), (l2_col, l2_row)


def hex_neighbors(col: int, row: int, cols: int, rows: int) -> list[int]:
    offsets = ODD_ROW_OFFSETS if (row & 1) else EVEN_ROW_OFFSETS
    result: list[int] = []
    for dc, dr in offsets:
        nr = row + dr
        if nr < 0 or nr >= rows:
            result.append(-1)
        else:
            nc = (col + dc) % cols
            result.append(nr * cols + nc)
    return result


def hex_center_uv_latlon(col: int, row: int, cols: int, rows: int) -> tuple[float, float, float, float]:
    u = ((col + (0.5 if (row & 1) else 0.0)) / cols) % 1.0
    v = row / rows
    lon = LON_MIN + u * (LON_MAX - LON_MIN)
    lat = LAT_BOTTOM + v * (LAT_TOP - LAT_BOTTOM)
    return u, v, lon, lat


def load_geojson_index(geojson_path: Path):
    data = json.loads(geojson_path.read_text(encoding="utf-8"))
    geometries = []
    tag_by_idx: dict[int, str] = {}
    name_by_tag: dict[str, tuple[str, float]] = {}
    en_by_tag: dict[str, str] = {}

    for feat in data.get("features", []):
        props = feat.get("properties") or {}
        tag = normalize_tag(props)
        if not tag:
            continue
        geom_raw = feat.get("geometry")
        if not geom_raw:
            continue
        geom = shape(geom_raw)
        if geom.is_empty:
            continue
        if not geom.is_valid:
            geom = geom.buffer(0)
            if geom.is_empty:
                continue
        idx = len(geometries)
        geometries.append(geom)
        tag_by_idx[idx] = tag
        tr_name = str(props.get("NAME_TR") or props.get("NAME_EN") or props.get("NAME") or tag)
        en_name = str(props.get("NAME_EN") or props.get("NAME") or tag)
        area = float(geom.area)
        if tag not in name_by_tag or area > name_by_tag[tag][1]:
            name_by_tag[tag] = (tr_name, area)
            en_by_tag[tag] = en_name

    tree = STRtree(geometries)
    tr_names = {t: v[0] for t, v in name_by_tag.items()}
    return geometries, tree, tag_by_idx, tr_names, en_by_tag


def query_tag_at(lon: float, lat: float, tree: STRtree, tag_by_idx: dict[int, str]) -> str | None:
    if lon < -180.0:
        lon += 360.0
    elif lon > 180.0:
        lon -= 360.0
    if lat < -89.9 or lat > 89.9:
        return None
    pt = Point(lon, lat)
    hits = tree.query(pt, predicate="intersects")
    if len(hits):
        return tag_by_idx[int(hits[0])]
    return None


def sample_relief(lon: float, lat: float, normal_img: np.ndarray | None) -> float:
    if normal_img is None:
        return 0.0
    h, w = normal_img.shape[:2]
    u = (lon - (-180.0)) / 360.0
    v_top = (75.0 - lat) / (75.0 - (-60.0))
    px = int(np.clip(round(u * (w - 1)), 0, w - 1))
    py = int(np.clip(round(v_top * (h - 1)), 0, h - 1))
    # This atlas is a tangent-space normal map: flat ground is (128, 128, 255),
    # whose grayscale value (142) must never be interpreted as elevation.
    patch = normal_img[max(0, py - 8):min(h, py + 9), max(0, px - 8):min(w, px + 9), :2]
    slopes = (patch.astype(np.float32) - 128.0) / 127.0
    return float(np.percentile(np.sqrt(np.sum(slopes * slopes, axis=2)), 85))


def classify_land_terrain(lon: float, lat: float, relief: float) -> int:
    if relief >= 0.42:
        return TERRAIN_MOUNTAIN
    if lat >= 61.5 or lat <= -50.0:
        return TERRAIN_TUNDRA
    in_sahara_arabia = (14.0 <= lat <= 32.0) and (-16.0 <= lon <= 60.0)
    in_central_asia_desert = (36.0 <= lat <= 46.0) and (54.0 <= lon <= 105.0)
    in_outback = (-30.0 <= lat <= -19.0) and (116.0 <= lon <= 142.0)
    in_sw_usa = (26.0 <= lat <= 36.0) and (-116.0 <= lon <= -104.0)
    if in_sahara_arabia or in_central_asia_desert or in_outback or in_sw_usa:
        return TERRAIN_DESERT
    in_amazon = (-14.0 <= lat <= 6.0) and (-76.0 <= lon <= -48.0)
    in_congo = (-8.0 <= lat <= 6.0) and (10.0 <= lon <= 30.0)
    in_se_asia = (-8.0 <= lat <= 22.0) and (95.0 <= lon <= 145.0)
    in_boreal = (50.0 <= lat < 61.5)
    if in_amazon or in_congo or in_se_asia or in_boreal:
        return TERRAIN_FOREST
    return TERRAIN_PLAINS


def redistribute_switzerland(cells, geometries, tags):
    borders = {
        tag: [geom for index, geom in enumerate(geometries) if tags[index] == tag]
        for tag in SWISS_NEIGHBORS
    }
    for cell in cells:
        if cell["owner_tag"] != "CH":
            continue
        point = Point(cell["lon"], cell["lat"])
        cell["owner_tag"] = min(borders, key=lambda tag: min(point.distance(g) for g in borders[tag]))


def consolidate_countries(cells: list[dict], target_count: int) -> dict[str, str]:
    by_tag: dict[str, list[int]] = defaultdict(list)
    for cell in cells:
        if cell["is_land"] and cell["owner_tag"]:
            by_tag[cell["owner_tag"]].append(cell["id"])

    merged_into: dict[str, str] = {}
    while len(by_tag) > target_count:
        candidates = [(len(ids), tag) for tag, ids in by_tag.items() if tag not in PROTECTED_TAGS]
        if not candidates:
            break
        candidates.sort()
        _, victim = candidates[0]
        victim_ids = by_tag[victim]

        border_counts: Counter[str] = Counter()
        for cid in victim_ids:
            for nid in cells[cid]["neighbors"]:
                if nid < 0:
                    continue
                ncell = cells[nid]
                if ncell["is_land"] and ncell["owner_tag"] and ncell["owner_tag"] != victim and ncell["owner_tag"] not in FIXED_BORDERS:
                    border_counts[ncell["owner_tag"]] += 1

        if border_counts:
            absorber = max(border_counts.items(), key=lambda kv: (kv[1], len(by_tag[kv[0]])))[0]
        else:
            v_lat = sum(cells[cid]["lat"] for cid in victim_ids) / len(victim_ids)
            v_lon = sum(cells[cid]["lon"] for cid in victim_ids) / len(victim_ids)
            best_dist = 1e18
            absorber = None
            for other_tag, other_ids in by_tag.items():
                if other_tag == victim or other_tag in FIXED_BORDERS:
                    continue
                o_lat = sum(cells[cid]["lat"] for cid in other_ids) / len(other_ids)
                o_lon = sum(cells[cid]["lon"] for cid in other_ids) / len(other_ids)
                dlon = min(abs(v_lon - o_lon), 360.0 - abs(v_lon - o_lon))
                dlat = v_lat - o_lat
                dist = dlon * dlon + dlat * dlat
                if dist < best_dist:
                    best_dist = dist
                    absorber = other_tag

        if not absorber:
            break
        for cid in victim_ids:
            cells[cid]["owner_tag"] = absorber
        by_tag[absorber].extend(victim_ids)
        del by_tag[victim]
        merged_into[victim] = absorber

    return merged_into


def build_3tier_regions(
    cells: list[dict],
    cols: int,
    rows: int,
    l1_threshold: int,
    l2_threshold: int,
) -> list[dict]:
    """3-Tier Aperture-7 region builder:
    Pass 1 (L2 = 49 micro-hexes):
      - Open oceans where all cells in the L2 flower are water (and none are directly coastal).
      - Deep interiors of giant countries (>= l2_threshold) where all 49 cells belong to the same country.
    Pass 2 (L1 = 7 micro-hexes):
      - Remaining sea flowers with >= 3 water cells.
      - Remaining land flowers of countries >= l1_threshold where all 7 cells belong to the same country
        (or >= 5 cells in sparse tundra/desert/forest biomes away from other countries).
    Pass 3 (L0 = 1 micro-hex):
      - All remaining crisp cells (Europe, Turkey, Japan, coastlines, country borders, small/medium countries).
    """
    country_counts = Counter(c["owner_tag"] for c in cells if c["is_land"] and c["owner_tag"])
    l1_countries = {tag for tag, cnt in country_counts.items() if cnt >= l1_threshold}
    l2_countries = {tag for tag, cnt in country_counts.items() if cnt >= l2_threshold}

    l1_groups: dict[tuple[int, int], list[int]] = defaultdict(list)
    l2_groups: dict[tuple[int, int], list[int]] = defaultdict(list)
    for cell in cells:
        k1, k2 = aperture7_keys(cell["col"], cell["row"], cols)
        l1_groups[k1].append(cell["id"])
        l2_groups[k2].append(cell["id"])

    regions: list[dict] = []
    assigned = [False] * len(cells)

    def add_region(member_ids: list[int], tier: int) -> int:
        rid = len(regions)
        first = cells[member_ids[0]]
        is_land = first["is_land"]
        owner_tag = first["owner_tag"] if is_land else ""
        terrain = Counter(cells[i]["terrain"] for i in member_ids).most_common(1)[0][0]
        mean_lat = sum(cells[i]["lat"] for i in member_ids) / len(member_ids)
        sin_s = sum(math.sin(math.radians(cells[i]["lon"])) for i in member_ids)
        cos_s = sum(math.cos(math.radians(cells[i]["lon"])) for i in member_ids)
        mean_lon = math.degrees(math.atan2(sin_s, cos_s))

        center_cid = min(
            member_ids,
            key=lambda i: (cells[i]["lat"] - mean_lat) ** 2
            + min(abs(cells[i]["lon"] - mean_lon), 360.0 - abs(cells[i]["lon"] - mean_lon)) ** 2,
        )

        for i in member_ids:
            cells[i]["region_id"] = rid
            cells[i]["tier"] = tier
            # CRITICAL: Unify terrain across every micro-hex inside a super-region so
            # super-hexes NEVER contain mismatched single-hex sub-colors/textures!
            cells[i]["terrain"] = terrain
            assigned[i] = True

        regions.append(
            {
                "region_id": rid,
                "is_land": is_land,
                "tier": tier,  # 0 = 1-hex, 1 = 7-hex super, 2 = 49-hex mega-super
                "hex_count": len(member_ids),
                "owner_tag": owner_tag,
                "terrain": terrain,
                "center_cell_id": center_cid,
                "lat": cells[center_cid]["lat"],
                "lon": cells[center_cid]["lon"],
                "cell_ids": member_ids,
            }
        )
        return rid

    # Keep narrow passages independent from surrounding sea super-regions.
    for cell in cells:
        if cell.get("passage_name"):
            rid = add_region([cell["id"]], tier=0)
            regions[rid]["name"] = cell["passage_name"]

    def split_connected(member_ids: list[int]) -> list[list[int]]:
        """Ensure every region is a single connected hex component (no disconnected islands merged)."""
        if len(member_ids) <= 1:
            return [member_ids]
        id_set = set(member_ids)
        visited: set[int] = set()
        comps: list[list[int]] = []
        for start in member_ids:
            if start in visited:
                continue
            comp: list[int] = []
            stack = [start]
            visited.add(start)
            while stack:
                cur = stack.pop()
                comp.append(cur)
                for nid in cells[cur]["neighbors"]:
                    if nid in id_set and nid not in visited:
                        visited.add(nid)
                        stack.append(nid)
            comps.append(comp)
        return comps

    def add_connected_regions(member_ids: list[int], tier: int, min_size: int = 1) -> None:
        for comp in split_connected(member_ids):
            if len(comp) >= min_size:
                add_region(comp, tier=tier)

    # ── PASS 1: L2 (49-hex mega-super-hexes) ──
    # Tuned so: RU ~500, CA ~350, US ~350-400, CN ~300-350 while keeping Europe/Turkey/Japan crisp L0.
    for _, member_ids in l2_groups.items():
        if len(member_ids) >= 30 and all(not cells[i]["is_land"] for i in member_ids):
            touches_coast = any(cells[i]["terrain"] == TERRAIN_COASTAL_WATER for i in member_ids)
            if not touches_coast:
                add_connected_regions(member_ids, tier=2, min_size=20)
                continue

        land_ids = [i for i in member_ids if cells[i]["is_land"]]
        if not land_ids:
            continue
        by_owner: dict[str, list[int]] = defaultdict(list)
        for i in land_ids:
            by_owner[cells[i]["owner_tag"]].append(i)

        for tag, tag_ids in by_owner.items():
            if tag not in l2_countries:
                continue
            avg_lat = sum(cells[i]["lat"] for i in tag_ids) / len(tag_ids)
            avg_lon = sum(cells[i]["lon"] for i in tag_ids) / len(tag_ids)
            if len(tag_ids) == 49:
                add_connected_regions(tag_ids, tier=2, min_size=30)
            elif tag in ("CD", "ML", "DZ", "ZA") and len(tag_ids) >= 38:
                add_connected_regions(tag_ids, tier=2, min_size=28)
            elif tag == "RU" and (avg_lat >= 65.0 or avg_lon >= 85.0) and len(tag_ids) >= 26:
                # Far Siberia & Arctic Russia -> large L2; European & Central Russia stay detailed (~500 total)
                add_connected_regions(tag_ids, tier=2, min_size=18)
            elif tag == "CA" and avg_lat >= 57.0 and len(tag_ids) >= 18:
                # Northern & Arctic Canada -> large L2 (~350 total)
                add_connected_regions(tag_ids, tier=2, min_size=14)
            elif tag == "US" and avg_lat >= 60.0 and len(tag_ids) >= 24:
                # Northern Alaska -> L2; contiguous US & southern Alaska detailed (~370 total)
                add_connected_regions(tag_ids, tier=2, min_size=16)

    # ── PASS 2: L1 (7-hex super-hexes) ──
    for _, member_ids in l1_groups.items():
        unassigned = [i for i in member_ids if not assigned[i]]
        if not unassigned:
            continue
        water_ids = [i for i in unassigned if not cells[i]["is_land"]]
        land_ids = [i for i in unassigned if cells[i]["is_land"]]

        if len(water_ids) >= 3:
            # Keep coastal water cells separate from open ocean L1 super-hexes so super-hexes stay uniform!
            open_water = [i for i in water_ids if cells[i]["terrain"] != TERRAIN_COASTAL_WATER]
            if len(open_water) >= 3:
                add_connected_regions(open_water, tier=1, min_size=3)

        if land_ids:
            by_owner: dict[str, list[int]] = defaultdict(list)
            for i in land_ids:
                by_owner[cells[i]["owner_tag"]].append(i)
            for tag, tag_ids in by_owner.items():
                avg_lat = sum(cells[i]["lat"] for i in tag_ids) / len(tag_ids)
                avg_lon = sum(cells[i]["lon"] for i in tag_ids) / len(tag_ids)
                if tag in l1_countries and len(tag_ids) == 7:
                    add_connected_regions(tag_ids, tier=1, min_size=4)
                elif tag in ("CD", "ML", "DZ") and len(tag_ids) >= 5:
                    add_connected_regions(tag_ids, tier=1, min_size=4)
                elif tag == "RU" and (avg_lat >= 63.0 or avg_lon >= 82.0) and len(tag_ids) >= 4:
                    add_connected_regions(tag_ids, tier=1, min_size=4)
                elif tag == "CA" and avg_lat >= 53.0 and len(tag_ids) >= 4:
                    add_connected_regions(tag_ids, tier=1, min_size=4)
                elif tag == "US" and avg_lat >= 60.0 and len(tag_ids) >= 5:
                    add_connected_regions(tag_ids, tier=1, min_size=4)
                elif tag in l2_countries and len(tag_ids) >= 5 and len(by_owner) == 1:
                    dominant_t = Counter(cells[i]["terrain"] for i in tag_ids).most_common(1)[0][0]
                    if dominant_t in (TERRAIN_TUNDRA, TERRAIN_DESERT, TERRAIN_FOREST):
                        add_connected_regions(tag_ids, tier=1, min_size=4)

    # ── PASS 3: L0 (1-hex crisp detail) ──
    for cell in cells:
        if not assigned[cell["id"]]:
            add_region([cell["id"]], tier=0)

    # Compute region-level adjacency
    for reg in regions:
        adj: set[int] = set()
        for cid in reg["cell_ids"]:
            for nid in cells[cid]["neighbors"]:
                if nid >= 0:
                    nrid = cells[nid]["region_id"]
                    if nrid != reg["region_id"]:
                        adj.add(nrid)
        reg["neighbors"] = sorted(adj)

    return regions


def render_flat_preview(
    cells: list[dict],
    cols: int,
    rows: int,
    country_colors: dict[str, tuple[int, int, int]],
    out_path: Path,
    crop_lon: tuple[float, float] | None = None,
    crop_lat: tuple[float, float] | None = None,
    width: int = 2800,
) -> None:
    if crop_lon and crop_lat:
        lon0, lon1 = crop_lon
        lat0, lat1 = crop_lat
        u0 = (lon0 - LON_MIN) / (LON_MAX - LON_MIN)
        u1 = (lon1 - LON_MIN) / (LON_MAX - LON_MIN)
        v0 = (lat0 - LAT_BOTTOM) / (LAT_TOP - LAT_BOTTOM)
        v1 = (lat1 - LAT_BOTTOM) / (LAT_TOP - LAT_BOTTOM)
    else:
        u0, u1, v0, v1 = 0.0, 1.0, 0.0, 1.0

    world_w = cols * math.sqrt(3.0)
    world_h = rows * 1.5 + 0.5
    span_w = (u1 - u0) * world_w
    span_h = (v1 - v0) * world_h
    scale = width / span_w
    height = max(200, int(round(span_h * scale)))

    img = Image.new("RGB", (width, height), (20, 42, 72))
    draw = ImageDraw.Draw(img)

    corner_angles = [math.radians(a) for a in (-30, 30, 90, 150, 210, 270)]
    hex_r = 1.04 * scale

    def cell_xy(c: int, r: int) -> tuple[float, float]:
        wx = (c + (0.5 if (r & 1) else 0.0)) * math.sqrt(3.0)
        wy = (r + 0.5) * 1.5
        px = (wx - u0 * world_w) * scale
        py = height - (wy - v0 * world_h) * scale
        return px, py

    region_edges_land: list[tuple[tuple[float, float], tuple[float, float]]] = []
    region_edges_sea: list[tuple[tuple[float, float], tuple[float, float]]] = []
    coast_segments: list[tuple[tuple[float, float], tuple[float, float]]] = []
    country_segments: list[tuple[tuple[float, float], tuple[float, float]]] = []

    for cell in cells:
        px, py = cell_xy(cell["col"], cell["row"])
        if px < -hex_r * 2 or px > width + hex_r * 2 or py < -hex_r * 2 or py > height + hex_r * 2:
            continue

        pts = [(px + hex_r * math.cos(a), py - hex_r * math.sin(a)) for a in corner_angles]

        if not cell["is_land"]:
            if cell["terrain"] == TERRAIN_COASTAL_WATER:
                fill = (35, 84, 130)
            elif cell["tier"] == 2:
                fill = (18, 44, 78)  # Deep ocean L2 slightly richer blue
            else:
                fill = (24, 58, 98)
        else:
            base = country_colors.get(cell["owner_tag"], (130, 170, 120))
            t = cell["terrain"]
            if t == TERRAIN_MOUNTAIN:
                fill = tuple(max(0, int(v * 0.86)) for v in base)
            elif t == TERRAIN_TUNDRA:
                fill = tuple(min(255, int(v * 0.82 + 44)) for v in base)
            elif t == TERRAIN_DESERT:
                fill = (min(255, int(base[0] * 0.92 + 20)), min(255, int(base[1] * 0.92 + 14)), max(0, int(base[2] * 0.86)))
            else:
                fill = base

        draw.polygon(pts, fill=fill)

        for edge_i, nid in enumerate(cell["neighbors"]):
            p1 = pts[edge_i]
            p2 = pts[(edge_i + 1) % 6]
            if nid < 0:
                if cell["is_land"]:
                    coast_segments.append((p1, p2))
                continue
            ncell = cells[nid]
            if ncell["region_id"] == cell["region_id"]:
                continue
            if cell["is_land"] and not ncell["is_land"]:
                coast_segments.append((p1, p2))
            elif cell["is_land"] and ncell["is_land"]:
                if ncell["owner_tag"] != cell["owner_tag"]:
                    country_segments.append((p1, p2))
                else:
                    region_edges_land.append((p1, p2))
            elif (not cell["is_land"]) and (not ncell["is_land"]):
                region_edges_sea.append((p1, p2))

    sea_w = max(1, int(round(scale * 0.09)))
    land_w = max(1, int(round(scale * 0.11)))
    coast_w = max(1, int(round(scale * 0.20)))
    country_w = max(2, int(round(scale * 0.34)))

    for p1, p2 in region_edges_sea:
        draw.line([p1, p2], fill=(34, 72, 114), width=sea_w)
    for p1, p2 in region_edges_land:
        draw.line([p1, p2], fill=(40, 40, 44), width=land_w)
    for p1, p2 in coast_segments:
        draw.line([p1, p2], fill=(14, 26, 44), width=coast_w)
    for p1, p2 in country_segments:
        draw.line([p1, p2], fill=(18, 15, 14), width=country_w)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    img.save(out_path)


def render_globe_preview(
    owner_tex: np.ndarray,
    region_id_grid: np.ndarray,
    palette_rgb: np.ndarray,
    cols: int,
    rows: int,
    out_path: Path,
    center_lon_deg: float = -15.0,
    center_lat_deg: float = 30.0,
    size: int = 900,
) -> None:
    """Render orthographic 3D globe showing Atlantic L2 mega-hexes + Europe/Africa/Americas."""
    y_idx, x_idx = np.mgrid[0:size, 0:size]
    nx = (x_idx - size * 0.5) / (size * 0.44)
    ny = (size * 0.5 - y_idx) / (size * 0.44)
    r2 = nx * nx + ny * ny
    inside = r2 <= 1.0

    nz = np.zeros_like(nx)
    nz[inside] = np.sqrt(np.maximum(0.0, 1.0 - r2[inside]))

    phi0 = math.radians(center_lat_deg)
    lam0 = math.radians(center_lon_deg)

    rho = np.sqrt(np.maximum(0.0, nx * nx + ny * ny))
    c = np.arcsin(np.clip(rho, 0.0, 1.0))
    sin_c = np.sin(c)
    cos_c = np.cos(c)

    lat = np.zeros_like(nx)
    lon = np.zeros_like(nx)
    safe_rho = np.where(rho > 1e-6, rho, 1.0)
    lat[inside] = np.arcsin(
        np.clip(cos_c[inside] * math.sin(phi0) + (ny[inside] * sin_c[inside] * math.cos(phi0)) / safe_rho[inside], -1.0, 1.0)
    )
    lon[inside] = lam0 + np.arctan2(
        nx[inside] * sin_c[inside],
        rho[inside] * math.cos(phi0) * cos_c[inside] - ny[inside] * math.sin(phi0) * sin_c[inside],
    )

    lat_deg = np.degrees(lat)
    lon_deg = ((np.degrees(lon) + 180.0) % 360.0) - 180.0

    img = np.zeros((size, size, 3), dtype=np.uint8)
    img[:, :, 0] = 10
    img[:, :, 1] = 18
    img[:, :, 2] = 34

    in_band = inside & (lat_deg >= LAT_BOTTOM) & (lat_deg <= LAT_TOP)
    in_polar = inside & (~in_band)

    # Polar cap polygon mask (pentagon + surrounding hexagon ring silhouette instead of a plain circle!)
    # Project polar cap onto tangent plane around North/South pole and compute distance to a 5-fold hex/pentagon star-ring
    is_north_pole = lat_deg > 0.0
    # Radial distance from pole in degrees: North cap spans 0..15 deg (90 - 75), South spans 0..32 deg (90 - 58)
    pole_dist = np.where(is_north_pole, 90.0 - lat_deg, 90.0 + lat_deg)
    cap_radius = np.where(is_north_pole, 90.0 - LAT_TOP, 90.0 + LAT_BOTTOM)
    # Modulate outer boundary into crisp 5-pentagon / 6-hexagon facet segments (non-circular faceted rim!)
    # A 15-sided / 5-petalled hex-ring outer contour: r(theta) follows flat polygon chord segments
    ang = np.radians(lon_deg)
    # 5 outer hexagonal petals around a central pentagon -> 15 flat edges around the pole
    sector = (2.0 * math.pi) / 15.0
    local_ang = ((ang % sector) - sector * 0.5)
    # Alternate slight petal protrusion so it reads unmistakably as joined pentagon+hexagon ice cap
    petal_idx = np.floor((ang % (2.0 * math.pi)) / sector).astype(np.int32)
    petal_scale = np.where((petal_idx % 3) == 1, 1.05, 0.96)
    facet_radius = cap_radius * petal_scale / np.maximum(0.85, np.cos(local_ang))

    # Any pixel inside the faceted polar polygon belongs to the non-clickable polar cap
    in_polar = inside & (pole_dist <= facet_radius)
    in_band = inside & (~in_polar)
    # Crisp outer border of the polar cap (no interior clickable subdivisions!)
    polar_rim = in_polar & ((facet_radius - pole_dist) < 0.75)

    u = (lon_deg[in_band] - LON_MIN) / (LON_MAX - LON_MIN)
    v = np.clip((lat_deg[in_band] - LAT_BOTTOM) / (LAT_TOP - LAT_BOTTOM), 0.0, 0.9999)
    wx = u * (cols * math.sqrt(3.0))
    wy = v * (rows * 1.5)

    qf = (math.sqrt(3.0) / 3.0 * wx - (1.0 / 3.0) * wy)
    rf = ((2.0 / 3.0) * wy)
    sf = -qf - rf

    rq = np.rint(qf)
    rr = np.rint(rf)
    rs = np.rint(sf)
    dq = np.abs(rq - qf)
    dr = np.abs(rr - rf)
    ds = np.abs(rs - sf)

    cond_q = (dq > dr) & (dq > ds)
    cond_r = (~cond_q) & (dr > ds)
    rq = np.where(cond_q, -rr - rs, rq)
    rr = np.where(cond_r, -rq - rs, rr)

    row_i = np.clip(rr.astype(np.int32), 0, rows - 1)
    col_i = (rq.astype(np.int32) + (row_i // 2)) % cols

    hex_cx = (col_i + np.where((row_i & 1) == 1, 0.5, 0.0)) * math.sqrt(3.0)
    hex_cy = row_i * 1.5
    lx_h = wx - hex_cx
    world_w = cols * math.sqrt(3.0)
    lx_h = np.where(lx_h > world_w * 0.5, lx_h - world_w, lx_h)
    lx_h = np.where(lx_h < -world_w * 0.5, lx_h + world_w, lx_h)
    ly_h = wy - hex_cy

    half_w = math.sqrt(3.0) * 0.5
    edge_angles = [0.0, 60.0, 120.0, 180.0, 240.0, 300.0]
    edge_dists = np.stack(
        [half_w - (lx_h * math.cos(math.radians(a)) + ly_h * math.sin(math.radians(a))) for a in edge_angles],
        axis=1,
    )
    min_edge_dist = np.min(edge_dists, axis=1)
    nearest_edge = np.argmin(edge_dists, axis=1)

    texel = owner_tex[row_i, col_i]
    owner_i = texel[:, 0]
    terrain_i = texel[:, 1]
    is_land_i = texel[:, 2] > 0
    reg_i = region_id_grid[row_i, col_i]

    is_odd = (row_i & 1) == 1
    dc_even = np.array([1, 0, -1, -1, -1, 0], dtype=np.int32)
    dr_even = np.array([0, 1, 1, 0, -1, -1], dtype=np.int32)
    dc_odd = np.array([1, 1, 0, -1, 0, 1], dtype=np.int32)
    dr_odd = np.array([0, 1, 1, 0, -1, -1], dtype=np.int32)

    n_dc = np.where(is_odd, dc_odd[nearest_edge], dc_even[nearest_edge])
    n_dr = np.where(is_odd, dr_odd[nearest_edge], dr_even[nearest_edge])
    n_row = np.clip(row_i + n_dr, 0, rows - 1)
    n_col = (col_i + n_dc) % cols
    n_owner = owner_tex[n_row, n_col, 0]
    n_land = owner_tex[n_row, n_col, 2] > 0
    n_reg = region_id_grid[n_row, n_col]

    colors = np.zeros((len(owner_i), 3), dtype=np.float32)
    colors[~is_land_i] = np.where(
        (terrain_i[~is_land_i] == TERRAIN_COASTAL_WATER)[:, None],
        np.array([34, 84, 130], dtype=np.float32),
        np.array([20, 48, 84], dtype=np.float32),
    )
    colors[is_land_i] = palette_rgb[owner_i[is_land_i]].astype(np.float32)

    is_country_border = is_land_i & ((~n_land) | (owner_i != n_owner))
    is_land_region_border = is_land_i & n_land & (owner_i == n_owner) & (reg_i != n_reg)
    is_sea_region_border = (~is_land_i) & (~n_land) & (reg_i != n_reg)

    colors[is_country_border & (min_edge_dist < 0.22)] *= 0.22
    colors[is_land_region_border & (min_edge_dist < 0.11)] *= 0.85
    colors[is_sea_region_border & (min_edge_dist < 0.12)] *= 1.24

    lx, ly, lz = -0.38, 0.42, 0.82
    ndotl = np.clip(nx[in_band] * lx + ny[in_band] * ly + nz[in_band] * lz, 0.0, 1.0)
    shade = 0.58 + 0.48 * ndotl
    colors = np.clip(colors * shade[:, None], 0, 255)
    img[in_band] = colors.astype(np.uint8)

    # Polar cap: filled single non-clickable ice region with crisp faceted pentagon/hexagon outer edge (no interior grid)
    ndotl_p = np.clip(nx[in_polar] * lx + ny[in_polar] * ly + nz[in_polar] * lz, 0.0, 1.0)
    shade_p = 0.68 + 0.36 * ndotl_p
    polar_base = np.where((lat_deg[in_polar] > 0)[:, None], np.array([194, 218, 236], dtype=np.float32), np.array([214, 228, 242], dtype=np.float32))
    # Subtle soft ice bevel near outer faceted rim
    rim_in_polar = polar_rim[in_polar]
    polar_base[rim_in_polar] = np.array([38, 66, 98], dtype=np.float32)
    img[in_polar] = np.clip(polar_base * shade_p[:, None], 0, 255).astype(np.uint8)

    rim = inside & (nz < 0.35)
    rim_factor = np.clip((0.35 - nz[rim]) / 0.35, 0.0, 1.0) ** 2 * 0.45
    img[rim] = np.clip(
        img[rim].astype(np.float32) * (1.0 - rim_factor[:, None]) + np.array([110, 185, 255]) * rim_factor[:, None],
        0,
        255,
    ).astype(np.uint8)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(img, mode="RGB").save(out_path)


def refresh_terrain(out_dir: Path, normal_img: np.ndarray | None) -> None:
    """Refresh biomes while preserving every existing region, owner and neighbor."""
    path = out_dir / "hex_cells.bytes"
    data = bytearray(path.read_bytes())
    magic, cols, rows, _, _ = struct.unpack_from("<4sHHff", data)
    if magic not in (b"HXW2", b"HXW3") or len(data) != 16 + cols * rows * 12:
        raise ValueError("Invalid existing hex cell data")
    terrain_by_region: dict[int, list[int]] = defaultdict(list)
    records = list(struct.iter_unpack("<HBBff", data[16:]))
    for region, _, terrain, lat, lon in records:
        if terrain >= TERRAIN_PLAINS:
            terrain_by_region[region].append(classify_land_terrain(lon, lat, sample_relief(lon, lat, normal_img)))
    dominant = {region: Counter(values).most_common(1)[0][0] for region, values in terrain_by_region.items()}
    for index, (region, _, terrain, _, _) in enumerate(records):
        if terrain >= TERRAIN_PLAINS:
            data[16 + index * 12 + 3] = dominant[region]
    regions_path = out_dir / "hex_regions.json"
    regions = json.loads(regions_path.read_text(encoding="utf-8"))
    for region in regions:
        if region["region_id"] in dominant:
            region["terrain"] = dominant[region["region_id"]]
    path.write_bytes(data)
    regions_path.write_text(json.dumps(regions, ensure_ascii=False) + "\n", encoding="utf-8")
    # This PNG encodes cell data, rather than artwork (G = terrain).
    owner_path = out_dir / "hex_owner_init.png"
    owner_data = np.array(Image.open(owner_path).convert("RGBA"))
    owner_data[:, :, 1] = np.frombuffer(data[16:], dtype=np.uint8).reshape(rows, cols, 12)[:, :, 3][::-1]
    Image.fromarray(owner_data).save(owner_path)
    print("[HexWorld] Terrain refreshed; cell/region IDs, ownership and adjacency preserved.")
    print(Counter(data[16 + index * 12 + 3] for index in range(cols * rows)))


def main() -> None:
    parser = argparse.ArgumentParser(description="Build 3-Tier Aperture-7 HexWorld dataset.")
    parser.add_argument("--geojson", type=Path, default=Path("tools/hex_map_sources/ne_50m_admin_0_countries.geojson"))
    parser.add_argument("--existing-countries", type=Path, default=Path("Assets/Resources/Data/countries.json"))
    parser.add_argument("--elevation", type=Path, default=Path("Assets/HegomonyaHaritaVerileri/YükseltiMapi_HOI4_6528x2432.bmp"))
    parser.add_argument("--out-dir", type=Path, default=Path("Assets/Resources/Data/HexWorld"))
    parser.add_argument("--preview-dir", type=Path, default=Path("output/hex_world_preview"))
    parser.add_argument("--cols", type=int, default=DEFAULT_COLS)
    parser.add_argument("--rows", type=int, default=DEFAULT_ROWS)
    parser.add_argument("--target-countries", type=int, default=TARGET_COUNTRIES)
    parser.add_argument("--l1-threshold", type=int, default=L1_LAND_THRESHOLD)
    parser.add_argument("--l2-threshold", type=int, default=L2_LAND_THRESHOLD)
    parser.add_argument("--refresh-terrain-only", action="store_true", help="Update biomes without regenerating regions or borders")
    args = parser.parse_args()

    elev_img = None
    if args.elevation.exists():
        print(f"[HexWorld] Loading relief normal map: {args.elevation}")
        elev_img = np.asarray(Image.open(args.elevation).convert("RGB"), dtype=np.uint8)
    if args.refresh_terrain_only:
        if elev_img is None:
            raise FileNotFoundError(args.elevation)
        refresh_terrain(args.out_dir, elev_img)
        return

    cols = args.cols
    rows = args.rows
    if cols % 98 != 0:
        raise ValueError(f"--cols ({cols}) must be divisible by 98 (2*49) for seamless L0/L1/L2 wrap.")
    total_hexes = cols * rows

    print(f"[HexWorld] Loading GeoJSON: {args.geojson}")
    geometries, tree, tag_by_idx, tr_names, en_names = load_geojson_index(args.geojson)

    existing_countries: dict = {}
    if args.existing_countries.exists():
        existing_countries = json.loads(args.existing_countries.read_text(encoding="utf-8-sig"))

    dlon_step = (LON_MAX - LON_MIN) / cols
    dlat_step = (LAT_TOP - LAT_BOTTOM) / rows
    sample_offsets = [(0.0, 0.0)]
    for deg in (30, 90, 150, 210, 270, 330):
        rad = math.radians(deg)
        # Tighter 0.26 sampling radius keeps narrow straits (Irish Sea, English Channel, Bosphorus) crisp!
        sample_offsets.append((0.26 * dlon_step * math.cos(rad), 0.26 * dlat_step * math.sin(rad)))

    print(f"[HexWorld] Sampling {total_hexes} micro-hexes ({cols}x{rows})...")
    cells: list[dict] = []
    for row in range(rows):
        for col in range(cols):
            cid = row * cols + col
            u, v, lon, lat = hex_center_uv_latlon(col, row, cols, rows)
            votes: Counter[str] = Counter()
            center_tag = query_tag_at(lon, lat, tree, tag_by_idx)
            if center_tag:
                votes[center_tag] += 3  # Strong center authority prevents bridges across narrow channels
            for ox, oy in sample_offsets[1:]:
                t = query_tag_at(lon + ox, lat + oy, tree, tag_by_idx)
                if t:
                    votes[t] += 1

            # Center must be land OR at least 4 of 6 inner samples must be land -> crisp UK/Ireland separation!
            is_land = (center_tag is not None) or (sum(votes.values()) >= 4)
            owner_tag = votes.most_common(1)[0][0] if is_land else ""
            elev = sample_relief(lon, lat, elev_img) if is_land else 0.0
            terrain = classify_land_terrain(lon, lat, elev) if is_land else TERRAIN_OCEAN

            cells.append(
                {
                    "id": cid,
                    "col": col,
                    "row": row,
                    "u": round(u, 6),
                    "v": round(v, 6),
                    "lon": round(lon, 4),
                    "lat": round(lat, 4),
                    "is_land": is_land,
                    "owner_tag": owner_tag,
                    "terrain": terrain,
                    "neighbors": hex_neighbors(col, row, cols, rows),
                    "region_id": -1,
                    "tier": 0,
                }
            )

    raw_country_count = len({c["owner_tag"] for c in cells if c["is_land"] and c["owner_tag"]})
    print(f"[HexWorld] Raw countries: {raw_country_count}. Consolidating to ~{args.target_countries}...")
    from fix_hex_passages import cell_at, passage_cells
    for tag, anchors in COASTAL_ANCHORS.items():
        for lon, lat in anchors:
            if query_tag_at(lon, lat, tree, tag_by_idx) != tag:
                continue
            cell = cells[cell_at(lon, lat, cols, rows, LAT_BOTTOM, LAT_TOP)]
            terrain = classify_land_terrain(lon, lat, sample_relief(lon, lat, elev_img))
            cell.update(is_land=True, owner_tag=tag, terrain=terrain)
    passage_paths, _ = passage_cells(cells, cols, rows, LAT_BOTTOM, LAT_TOP)
    redistribute_switzerland(cells, geometries, tag_by_idx)
    consolidate_countries(cells, args.target_countries)
    for cell in cells:
        if not cell["is_land"] and any(nid >= 0 and cells[nid]["is_land"] for nid in cell["neighbors"]):
            cell["terrain"] = TERRAIN_COASTAL_WATER

    print(f"[HexWorld] Building 3-Tier (L0/L1/L2) regions (L1>={args.l1_threshold}, L2>={args.l2_threshold})...")
    regions = build_3tier_regions(cells, cols, rows, args.l1_threshold, args.l2_threshold)

    country_regions: dict[str, list[int]] = defaultdict(list)
    country_micros: dict[str, list[int]] = defaultdict(list)
    for reg in regions:
        if reg["is_land"] and reg["owner_tag"]:
            country_regions[reg["owner_tag"]].append(reg["region_id"])
    for cell in cells:
        if cell["is_land"] and cell["owner_tag"]:
            country_micros[cell["owner_tag"]].append(cell["id"])

    sorted_tags = sorted(country_regions.keys(), key=lambda t: (-len(country_regions[t]), t))
    tag_to_owner_idx = {tag: idx + 1 for idx, tag in enumerate(sorted_tags)}

    countries_meta: list[dict] = []
    country_colors_rgb: dict[str, tuple[int, int, int]] = {}
    palette_rgb = np.zeros((256, 3), dtype=np.uint8)
    palette_rgb[0] = (20, 48, 84)

    for tag in sorted_tags:
        oidx = tag_to_owner_idx[tag]
        rids = country_regions[tag]
        ex = existing_countries.get(tag, {}) if isinstance(existing_countries, dict) else {}
        name_tr = str(ex.get("name") or tr_names.get(tag) or en_names.get(tag) or tag)
        color_hex = str(ex.get("primary_color") or deterministic_pleasant_color(tag))
        rgb = hex_to_rgb(color_hex)
        country_colors_rgb[tag] = rgb
        palette_rgb[oidx] = rgb

        mean_lat = sum(regions[r]["lat"] for r in rids) / len(rids)
        sin_sum = sum(math.sin(math.radians(regions[r]["lon"])) for r in rids)
        cos_sum = sum(math.cos(math.radians(regions[r]["lon"])) for r in rids)
        mean_lon = math.degrees(math.atan2(sin_sum, cos_sum))
        mean_lon, mean_lat = CAPITAL_COORDINATES.get(tag, (mean_lon, mean_lat))
        longitude_scale = math.cos(math.radians(mean_lat))
        capital_rid = min(
            rids,
            key=lambda r: (regions[r]["lat"] - mean_lat) ** 2
            + (longitude_scale * min(abs(regions[r]["lon"] - mean_lon), 360.0 - abs(regions[r]["lon"] - mean_lon))) ** 2,
        )

        countries_meta.append(
            {
                "owner_idx": oidx,
                "tag": tag,
                "name": name_tr,
                "display_name_ascii": ascii_name(name_tr),
                "primary_color": color_hex,
                "region_count": len(rids),
                "micro_hex_count": len(country_micros[tag]),
                "capital_region_id": capital_rid,
                "center_lat": round(regions[capital_rid]["lat"], 4),
                "center_lon": round(regions[capital_rid]["lon"], 4),
            }
        )

    for cell in cells:
        cell["owner_idx"] = tag_to_owner_idx[cell["owner_tag"]] if cell["is_land"] and cell["owner_tag"] else 0
    for reg in regions:
        reg["owner_idx"] = tag_to_owner_idx[reg["owner_tag"]] if reg["is_land"] and reg["owner_tag"] else 0

    owner_tex = np.zeros((rows, cols, 4), dtype=np.uint8)
    region_tex = np.zeros((rows, cols, 4), dtype=np.uint8)
    region_id_grid = np.zeros((rows, cols), dtype=np.int32)
    for cell in cells:
        rid = cell["region_id"]
        region_id_grid[cell["row"], cell["col"]] = rid
        owner_tex[cell["row"], cell["col"]] = (
            cell["owner_idx"],
            cell["terrain"],
            255 if cell["is_land"] else 0,
            255,
        )
        region_tex[cell["row"], cell["col"]] = (
            rid & 0xFF,
            (rid >> 8) & 0xFF,
            cell["tier"] * 100,
            255,
        )

    args.out_dir.mkdir(parents=True, exist_ok=True)
    (args.out_dir / "sea_passages.json").write_text(json.dumps(
        {"version": 1, "cols": cols, "rows": rows, "paths": passage_paths}, ensure_ascii=False, indent=2), encoding="utf-8")
    Image.fromarray(np.flipud(owner_tex), mode="RGBA").save(args.out_dir / "hex_owner_init.png")
    Image.fromarray(np.flipud(region_tex), mode="RGBA").save(args.out_dir / "hex_region_map.png")
    palette_rgba = np.zeros((1, 256, 4), dtype=np.uint8)
    palette_rgba[0, :, :3] = palette_rgb
    palette_rgba[0, :, 3] = 255
    Image.fromarray(palette_rgba, mode="RGBA").save(args.out_dir / "hex_palette.png")

    bin_path = args.out_dir / "hex_cells.bytes"
    with bin_path.open("wb") as f:
        f.write(struct.pack("<4sHHff", b"HXW3", cols, rows, LAT_BOTTOM, LAT_TOP))
        for cell in cells:
            f.write(struct.pack("<HBBff", cell["region_id"], cell["owner_idx"], cell["terrain"], cell["lat"], cell["lon"]))

    land_regions = sum(1 for r in regions if r["is_land"])
    sea_regions = len(regions) - land_regions
    tier_counts_land = Counter(r["tier"] for r in regions if r["is_land"])
    tier_counts_sea = Counter(r["tier"] for r in regions if not r["is_land"])

    meta = {
        "version": 3,
        "hex_orientation": "pointy_top_odd_r_aperture7_3tier",
        "cols": cols,
        "rows": rows,
        "total_micro_hexes": total_hexes,
        "total_regions": len(regions),
        "land_regions": land_regions,
        "sea_regions": sea_regions,
        "land_tiers": {"L0_1hex": tier_counts_land[0], "L1_7hex": tier_counts_land[1], "L2_49hex": tier_counts_land[2]},
        "sea_tiers": {"L0_1hex": tier_counts_sea[0], "L1_7hex": tier_counts_sea[1], "L2_49hex": tier_counts_sea[2]},
        "projection": {
            "lon_min": LON_MIN,
            "lon_max": LON_MAX,
            "lat_bottom": LAT_BOTTOM,
            "lat_top": LAT_TOP,
            "polar_caps_playable": False,
        },
        "country_count": len(countries_meta),
        "countries": countries_meta,
    }
    (args.out_dir / "hex_world_meta.json").write_text(json.dumps(meta, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (args.out_dir / "hex_regions.json").write_text(json.dumps(regions, ensure_ascii=False) + "\n", encoding="utf-8")

    print(f"[HexWorld] Rendering previews to {args.preview_dir}...")
    render_flat_preview(cells, cols, rows, country_colors_rgb, args.preview_dir / "hex_world_flat_preview.png", width=2800)
    render_flat_preview(
        cells,
        cols,
        rows,
        country_colors_rgb,
        args.preview_dir / "hex_world_turkey_zoom.png",
        crop_lon=(0.0, 62.0),
        crop_lat=(28.0, 60.0),
        width=1800,
    )
    render_globe_preview(
        owner_tex,
        region_id_grid,
        palette_rgb,
        cols,
        rows,
        args.preview_dir / "hex_world_globe_preview.png",
        center_lon_deg=-15.0,
        center_lat_deg=32.0,
        size=900,
    )

    by_tag_meta = {c["tag"]: c for c in countries_meta}
    print(
        json.dumps(
            {
                "micro_hexes": total_hexes,
                "total_regions": len(regions),
                "land_regions": land_regions,
                "sea_regions": sea_regions,
                "land_tiers": meta["land_tiers"],
                "sea_tiers": meta["sea_tiers"],
                "country_count": len(countries_meta),
                "binary_bytes": bin_path.stat().st_size,
                "sample_countries": {
                    t: {
                        "name": by_tag_meta[t]["name"],
                        "regions": by_tag_meta[t]["region_count"],
                        "micro_hexes": by_tag_meta[t]["micro_hex_count"],
                    }
                    for t in ("TR", "DE", "FR", "IT", "GB", "GR", "JP", "RU", "US", "CN", "BR", "CA", "AU", "DZ", "EG")
                    if t in by_tag_meta
                },
            },
            ensure_ascii=False,
            indent=2,
        )
    )


if __name__ == "__main__":
    main()
