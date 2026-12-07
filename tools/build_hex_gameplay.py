"""Adapt the approved hex regions to the existing gameplay data contract."""
import json
import argparse
import math
import struct
from collections import defaultdict
from pathlib import Path
import numpy as np
from scipy.spatial import cKDTree

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "Assets/Resources/Data"
HEX = DATA / "HexWorld"


def gameplay_raster(cells, cols, rows, folder):
    width, height = cols * 4, rows * 4
    def evaluate(gcols, grows):
        wx = (np.arange(width, dtype=np.float32) + .5) / width * (gcols * np.float32(1.7320508))
        wy = (np.arange(height, dtype=np.float32) + .5)[:, None] / height * (grows * np.float32(1.5))
        q = np.float32(1.7320508 / 3) * wx - wy / 3
        r = np.broadcast_to(wy * np.float32(2 / 3), q.shape)
        s = -q - r
        rq, rr, rs = np.rint(q), np.rint(r), np.rint(s)
        dq, dr, ds = np.abs(rq - q), np.abs(rr - r), np.abs(rs - s)
        rq = np.where((dq > dr) & (dq > ds), -rr - rs, rq)
        rr = np.where(~((dq > dr) & (dq > ds)) & (dr > ds), -rq - rs, rr)
        rr = np.clip(rr.astype(np.int32), 0, grows - 1)
        return (rq.astype(np.int32) + rr // 2) % gcols, rr
    cx, cy = evaluate(cols, rows)
    region_grid = np.array([c[0] for c in cells], dtype=np.uint16).reshape(rows, cols)
    raster = region_grid[cy, cx]
    ids = raster.astype(np.uint32) + 1
    rgba = np.stack((ids & 255, (ids >> 8) & 255, np.zeros_like(ids), np.full_like(ids, 255)), axis=2).astype(np.uint8)
    (folder / "gameplay_id_map.bytes").write_bytes(struct.pack("<HH", width, height) + rgba.tobytes())
    return raster


def allocate(total, weights):
    weight_sum = sum(weights)
    values = [total * w / weight_sum for w in weights]
    result = [math.floor(v) for v in values]
    for i in sorted(range(len(values)), key=lambda i: (-(values[i] - result[i]), i))[:total - sum(result)]:
        result[i] += 1
    return result


def build(folder=HEX):
    regions = json.loads((folder / "hex_regions.json").read_text(encoding="utf-8"))
    meta = json.loads((folder / "hex_world_meta.json").read_text(encoding="utf-8"))
    countries = json.loads((DATA / "countries.json").read_text(encoding="utf-8-sig"))
    old = json.loads((DATA / "MapV2/provinces.json").read_text(encoding="utf-8-sig"))["provinces"]
    active = {c["tag"]: c for c in meta["countries"]}
    cells = list(struct.iter_unpack("<HBBff", (folder / "hex_cells.bytes").read_bytes()[16:]))
    cols, rows = meta["cols"], meta["rows"]
    raster = gameplay_raster(cells, cols, rows, folder)
    land = [r for r in regions if r["is_land"]]
    tree = cKDTree([(r["lon"] * .78, r["lat"]) for r in land])
    old_by_tag, new_by_tag = defaultdict(list), defaultdict(list)
    for p in old:
        if p["type"] != "land":
            continue
        tag = p["owner_tag"]
        if tag not in active:
            lon, lat = p["cx"] * 360 - 180, p["cy"] * 135 - 60
            tag = land[int(tree.query((lon * .78, lat))[1])]["owner_tag"]
        old_by_tag[tag].append(p)
    output = []
    for r in regions:
        rid = r["region_id"]
        encoding = rid + 1
        row, col = divmod(r["center_cell_id"], cols)
        cx, cy = (col + .5 * (row % 2)) / cols, row / rows
        members = [cells[i] for i in r["cell_ids"]]
        us = [(c[4] + 180) / 360 for c in members]
        vs = [(c[3] + 60) / 141 for c in members]
        p = dict(id=f"hex_{rid:05d}", name=r.get("name") or (f"Deniz {rid}" if not r["is_land"] else f"Bölge {rid}"),
                 type="land" if r["is_land"] else ("ocean" if r["tier"] == 2 else "sea"),
                 group="land" if r["is_land"] else "sea", owner_tag=r["owner_tag"] if r["is_land"] else "SEA",
                 core_owner_tag=r["owner_tag"] if r["is_land"] else "SEA",
                 color=f"#{encoding & 255:02X}{encoding >> 8 & 255:02X}{encoding >> 16:02X}", encoding=encoding,
                 cx=cx, cy=cy,
                 min_x=min(us), max_x=max(us), min_y=min(vs), max_y=max(vs),
                 ekonomi=0, nufus=0, sadakat=100, neighbors=[f"hex_{n:05d}" for n in r["neighbors"]])
        output.append(p)
        if r["is_land"]:
            new_by_tag[r["owner_tag"]].append((p, r))
    for tag, entries in new_by_tag.items():
        source = old_by_tag[tag]
        weights = [r["hex_count"] for _, r in entries]
        for field in ("ekonomi", "nufus"):
            total = sum(int(p.get(field, 0)) for p in source)
            for (p, _), value in zip(entries, allocate(total, weights)):
                p[field] = value
        if source:
            source_tree = cKDTree([(p["cx"], p["cy"]) for p in source])
            for p, r in entries:
                nearest = source[int(source_tree.query((p["cx"], (r["lat"] + 60) / 135))[1])]
                p["name"] = nearest.get("name", p["name"])
    capitals = []
    filtered = {}
    for tag, c in active.items():
        record = dict(countries.get(tag, {}))
        record.update(tag=tag, name=c["name"], primary_color=c["primary_color"],
                      capital_province_id=f"hex_{c['capital_region_id']:05d}")
        record.pop("initial_label", None)  # Recompute labels against the new footprint.
        record["province_ids"] = [p["id"] for p, _ in new_by_tag[tag]]
        filtered[tag] = record
        capitals.append(dict(tag=tag, province_id=record["capital_province_id"]))
    (folder / "gameplay_provinces.json").write_text(json.dumps(dict(provinces=output), ensure_ascii=False), encoding="utf-8")
    (folder / "gameplay_countries.json").write_text(json.dumps(filtered, ensure_ascii=False), encoding="utf-8")
    (folder / "gameplay_capitals.json").write_text(json.dumps(dict(capitals=capitals), ensure_ascii=False), encoding="utf-8")
    by_id = {p["id"]: p for p in output}
    adjacency = {p["id"]: dict(land_neighbors=[n for n in p["neighbors"] if by_id[n]["type"] == "land"],
                              sea_neighbors=[n for n in p["neighbors"] if by_id[n]["type"] != "land"]) for p in output}
    (folder / "gameplay_adjacency.json").write_text(json.dumps(adjacency), encoding="utf-8")
    height, width = raster.shape
    ordered = np.argsort(raster.ravel(), kind="stable")
    counts = np.bincount(raster.ravel(), minlength=len(regions))
    offsets = np.concatenate(([0], np.cumsum(counts)))
    placements = []
    land_mask = np.array([r["is_land"] for r in regions])[raster]
    coast = land_mask & (~np.roll(land_mask, 1, axis=0) | ~np.roll(land_mask, -1, axis=0)
                         | ~np.roll(land_mask, 1, axis=1) | ~np.roll(land_mask, -1, axis=1))
    for p, r in zip(output, regions):
        indices = ordered[offsets[r["region_id"]]:offsets[r["region_id"] + 1]]
        slots = []
        if r["is_land"] and len(indices):
            dx = np.abs(indices % width + .5 - p["cx"] * width)
            distances = np.minimum(dx, width - dx) ** 2 + (indices // width + .5 - p["cy"] * height) ** 2
            nearest = indices[np.argsort(distances)]
            for kind in range(2, 7):
                pixel = int(nearest[min((kind - 2) * 3, len(nearest) - 1)])
                slots.append(dict(kind=kind, x=pixel % width, y=pixel // width))
            shore = nearest[coast.ravel()[nearest]]
            if len(shore) and adjacency[p["id"]]["sea_neighbors"]:
                for kind in (0, 1):
                    pixel = int(shore[min(kind * 2, len(shore) - 1)])
                    slots.append(dict(kind=kind, x=pixel % width, y=pixel // width))
        placements.append(dict(provinceId=p["id"], iconPixels=1.2 if slots else 0, slots=slots))
    (folder / "gameplay_building_positions.json").write_text(json.dumps(dict(version=1, width=width, height=height,
         sourceHash="uniform-hex-world-grid", provinces=placements)), encoding="utf-8")
    assert sum(p["nufus"] for p in output) == sum(p.get("nufus", 0) for p in old if p["type"] == "land")
    assert sum(p["ekonomi"] for p in output) == sum(p.get("ekonomi", 0) for p in old if p["type"] == "land")
    print(f"Gameplay adapter: {len(output)} regions, {len(filtered)} countries; total population/economy conserved.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hex-dir", type=Path, default=HEX)
    build(parser.parse_args().hex_dir)
