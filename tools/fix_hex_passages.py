"""Open narrow sea passages on the common hex grid, keeping each passage cell separate."""
import heapq
import json
import math
import shutil
import struct
from collections import Counter
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "Assets/Resources/Data/HexWorld"
PASSAGES = {
    "canakkale": ("Çanakkale Boğazı", [(25.7, 39.8), (26.4, 40.2), (27.0, 40.7)]),
    "istanbul": ("İstanbul Boğazı", [(27.0, 40.7), (28.1, 40.7), (29.0, 41.1), (29.6, 41.7)]),
    "kerch": ("Kerç Boğazı", [(36.6, 44.6), (36.6, 45.2), (36.6, 45.8)]),
    "gibraltar": ("Cebelitarık Boğazı", [(-6.5, 36), (-5.6, 36), (-4.5, 36)]),
    "suez": ("Süveyş Geçidi", [(32, 32), (32.35, 31.3), (32.5, 30.5), (32.6, 29.8), (33.5, 28.1), (34.8, 25.8)]),
    "bab_el_mandeb": ("Babülmendep Boğazı", [(42, 15), (43, 13), (43.4, 12.5), (44.5, 12), (46, 12)]),
}


def cell_at(lon, lat, cols, rows, bottom, top):
    # Same axial rounding as HexWorldData and the shaders, without the retired Turkey grid.
    wx = ((lon + 180) / 360 % 1) * cols * 1.7320508
    wy = min(max((lat - bottom) / (top - bottom), 0), .9999) * rows * 1.5
    q, r = (1.7320508 / 3) * wx - wy / 3, (2 / 3) * wy
    s = -q - r
    rq, rr, rs = round(q), round(r), round(s)
    dq, dr, ds = abs(rq - q), abs(rr - r), abs(rs - s)
    if dq > dr and dq > ds:
        rq = -rr - rs
    elif dr > ds:
        rr = -rq - rs
    row = min(max(rr, 0), rows - 1)
    return row * cols + (rq + row // 2) % cols


def passage_cells(cells, cols, rows, bottom, top):
    from build_hex_world import hex_neighbors
    at = lambda point: cell_at(*point, cols, rows, bottom, top)
    # The European bank remains a full, ordinary Turkish hex.
    bank = at((28.1, 41.6))
    cells[bank].update(is_land=True, owner_tag="TR", terrain=max(2, cells[bank]["terrain"]))
    paths = {}
    for key, (name, points) in PASSAGES.items():
        route = []
        for a, b in zip(points, points[1:]):
            allowed = set()
            steps = max(1, math.ceil(max(abs(a[0] - b[0]), abs(a[1] - b[1])) / .05))
            for step in range(steps + 1):
                t = step / steps
                index = at((a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t))
                allowed.add(index)
                allowed.update(n for n in hex_neighbors(index % cols, index // cols, cols, rows) if n >= 0)
            allowed.discard(bank)
            start, end = at(a), at(b)
            pending, costs, previous = [(0, start)], {start: 0}, {}
            while pending:
                cost, current = heapq.heappop(pending)
                if cost != costs[current]:
                    continue
                if current == end:
                    break
                for neighbor in hex_neighbors(current % cols, current // cols, cols, rows):
                    if neighbor not in allowed:
                        continue
                    candidate = cost + 1 + (9 if cells[neighbor]["is_land"] else 0)
                    if candidate < costs.get(neighbor, float("inf")):
                        costs[neighbor] = candidate
                        previous[neighbor] = current
                        heapq.heappush(pending, (candidate, neighbor))
            if end not in costs:
                raise ValueError(f"No local hex route for {key}")
            segment = [end]
            while segment[-1] != start:
                segment.append(previous[segment[-1]])
            segment.reverse()
            route.extend(segment if not route else segment[1:])
        paths[key] = dict(name=name, points=points, cell_ids=route)
        for index in route:
            cells[index].update(is_land=False, owner_tag="", terrain=1, passage_name=name)
    cells[at((27.7, 40.7))]["passage_name"] = "Marmara Denizi"
    return paths, bank


def fix_saved_world(folder=DATA):
    from build_hex_world import hex_neighbors
    folder = Path(folder)
    binary = (folder / "hex_cells.bytes").read_bytes()
    magic, cols, rows, bottom, top = struct.unpack_from("<4sHHff", binary)
    records = list(struct.iter_unpack("<HBBff", binary[16:]))
    regions = json.loads((folder / "hex_regions.json").read_text(encoding="utf-8"))
    meta = json.loads((folder / "hex_world_meta.json").read_text(encoding="utf-8"))
    by_owner = {c["owner_idx"]: c for c in meta["countries"]}
    by_tag = {c["tag"]: c for c in meta["countries"]}
    cells = [dict(region_id=r, owner_idx=o, terrain=t, lat=lat, lon=lon,
                  is_land=t >= 2, owner_tag=by_owner[o]["tag"] if t >= 2 else "") for r, o, t, lat, lon in records]
    paths, bank = passage_cells(cells, cols, rows, bottom, top)
    affected = {bank} | {i for path in paths.values() for i in path["cell_ids"]}
    changed_regions = set()
    for index in sorted(affected):
        cell = cells[index]
        old = regions[cell["region_id"]]
        changed_regions.add(old["region_id"])
        if len(old["cell_ids"]) > 1:
            old["cell_ids"].remove(index)
            rid = len(regions)
            regions.append(dict(region_id=rid, cell_ids=[index], neighbors=[]))
            cell["region_id"] = rid
        changed_regions.add(cell["region_id"])
        cell["owner_idx"] = by_tag[cell["owner_tag"]]["owner_idx"] if cell["is_land"] else 0
        region = regions[cell["region_id"]]
        if cell.get("passage_name"):
            region["name"] = cell["passage_name"]
    for rid in changed_regions:
        region = regions[rid]
        members = region["cell_ids"]
        first = cells[members[0]]
        region.update(is_land=first["is_land"], owner_idx=first["owner_idx"], owner_tag=first["owner_tag"],
                      terrain=first["terrain"], hex_count=len(members), center_cell_id=members[0],
                      tier=0 if len(members) == 1 else region.get("tier", 1),
                      lat=round(sum(cells[i]["lat"] for i in members) / len(members), 4),
                      lon=round(sum(cells[i]["lon"] for i in members) / len(members), 4))
    neighbors = [set() for _ in regions]
    for index, cell in enumerate(cells):
        for other in hex_neighbors(index % cols, index // cols, cols, rows):
            if other >= 0 and cells[other]["region_id"] != cell["region_id"]:
                neighbors[cell["region_id"]].add(cells[other]["region_id"])
    for region, adjacent in zip(regions, neighbors):
        region["neighbors"] = sorted(adjacent)
    for country in meta["countries"]:
        owned = [r for r in regions if r["is_land"] and r["owner_idx"] == country["owner_idx"]]
        country["region_count"] = len(owned)
        country["micro_hex_count"] = sum(r["hex_count"] for r in owned)
        if not any(r["region_id"] == country["capital_region_id"] for r in owned):
            capital = min(owned, key=lambda r: (r["lat"] - country["center_lat"]) ** 2 + (r["lon"] - country["center_lon"]) ** 2)
            country.update(capital_region_id=capital["region_id"], center_lat=capital["lat"], center_lon=capital["lon"])
    meta.update(total_regions=len(regions), land_regions=sum(r["is_land"] for r in regions), sea_regions=sum(not r["is_land"] for r in regions))
    for land, key in ((True, "land_tiers"), (False, "sea_tiers")):
        count = Counter(r["tier"] for r in regions if r["is_land"] == land)
        meta[key] = {"L0_1hex": count[0], "L1_7hex": count[1], "L2_49hex": count[2]}
    out = bytearray(struct.pack("<4sHHff", magic, cols, rows, bottom, top))
    owner = np.zeros((rows * cols, 4), dtype=np.uint8)
    region_pixels = np.zeros_like(owner)
    for i, c in enumerate(cells):
        rid = c["region_id"]
        out.extend(struct.pack("<HBBff", rid, c["owner_idx"], c["terrain"], c["lat"], c["lon"]))
        owner[i] = (c["owner_idx"], c["terrain"], 255 if c["is_land"] else 0, 255)
        region_pixels[i] = (rid & 255, rid >> 8, regions[rid]["tier"] * 100, 255)
    (folder / "hex_cells.bytes").write_bytes(out)
    (folder / "hex_regions.json").write_text(json.dumps(regions, ensure_ascii=False) + "\n", encoding="utf-8")
    (folder / "hex_world_meta.json").write_text(json.dumps(meta, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    Image.fromarray(owner.reshape(rows, cols, 4)[::-1]).save(folder / "hex_owner_init.png")
    Image.fromarray(region_pixels.reshape(rows, cols, 4)[::-1]).save(folder / "hex_region_map.png")
    (folder / "sea_passages.json").write_text(json.dumps(dict(version=1, cols=cols, rows=rows, paths=paths), ensure_ascii=False, indent=2), encoding="utf-8")
    changed = sum((c["terrain"] >= 2) != (records[i][2] >= 2) or c["owner_idx"] != records[i][1] for i, c in enumerate(cells))
    print(f"Opened {len(paths)} sea corridors; {changed} land/owner cells corrected; {len(regions)} regions, passage cells remain separate.")


if __name__ == "__main__":
    backup = ROOT / "tmp/hex-passages-before"
    backup.mkdir(parents=True, exist_ok=True)
    for source in DATA.iterdir():
        if source.is_file() and not (backup / source.name).exists():
            shutil.copy2(source, backup / source.name)
    fix_saved_world()
