"""Prepare a map/building projection from converted content; no force or troop fields."""
from __future__ import annotations
import hashlib
import json
from pathlib import Path

from travel import MAX_DAYS, estimate_connections

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "local/generated/content"
OUTPUT = ROOT / "local/generated/map-network-preview"
SCHEMA = 9
# Explicit content references for the preview's chosen movement profile.
REFERENCE_LAND_ID = 8
REFERENCE_WATER_ID = 22


def read(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def catalog(content: Path = CONTENT):
    result = []
    for item in read(content / "catalog.json")["scenarios"]:
        package = content / item["package"]
        info = read(package / "content.json")["preview"]
        result.append({"id": item["id"], "package": item["package"],
                       "title": info["title"], "year": info["year"],
                       "category": "历史" if info["categoryId"] == "historical" else "虚构"})
    return result


def prepare(scenario_id: str, content: Path = CONTENT, output: Path = OUTPUT):
    item = next((s for s in catalog(content) if s["id"] == scenario_id), None)
    if item is None:
        raise ValueError("Unknown converted scenario")
    manifest_path = content / item["package"] / "content.json"
    manifest = read(manifest_path)
    paths = {key: content / manifest[key] for key in ("scenario", "definitions", "geography", "locations")}
    digest = hashlib.sha256(b"".join(p.read_bytes() for p in [manifest_path, *paths.values()])).hexdigest()
    target = output / f"map-{scenario_id}.json"
    if target.exists():
        old = read(target)
        if old.get("sourceHash") == digest and old.get("schema") == SCHEMA:
            return target
    # Only the list of active military sites is scenario-specific on the published map.
    source = read(paths["scenario"])
    definitions = read(paths["definitions"])
    rules = definitions["military"]
    if "military" in source["definitionOverrides"]:
        raise ValueError("The preview requires unmodified shared military rules")
    shared = read(paths["geography"])
    geography = shared["military"]
    region_cities = shared["regionCityIds"]
    region_keys = shared["regionNameKeys"]
    locations = read(paths["locations"])
    names = locations["labels"]
    formations = {f["id"]: f["name"] for f in definitions["information"]["formations"]}
    width, height = geography["width"], geography["height"]
    region_ids = geography["regionIds"]
    types = {f["id"]: f for f in rules["facilities"]}
    nodes = []
    for building in source["militaryPlaces"]:
        site = locations["sites"][str(building["id"])]
        x, y = site["cell"]["x"], site["cell"]["y"]
        region = region_ids[y * width + x]
        facility = types[building["facilityTypeId"]]
        kind = ("city" if site["isCity"] else "port" if facility["isHarbor"]
                else "fort" if not facility["buildable"] else "facility")
        nodes.append({"id": building["id"], "name": site["name"], "region": region,
                      "regionName": names[region_keys[str(region)]], "city": region_cities.get(str(region)),
                      "x": x, "y": y, "type": facility["id"], "kind": kind})
    regions = [{"id": int(key), "name": names[name], "city": region_cities.get(key)}
               for key, name in region_keys.items()]
    land = next(f for f in rules["formations"] if f["id"] == REFERENCE_LAND_ID)
    naval = next(f for f in rules["formations"] if f["id"] == REFERENCE_WATER_ID)
    if land["travelMode"] != 0 or naval["travelMode"] != 1:
        raise ValueError("Reference formations must use land and water travel respectively")
    connections = estimate_connections(width, height, geography["terrainIds"], rules["terrains"],
                                       geography["blockedCells"], nodes, land["movementBudget"], naval["movementBudget"])
    blocked = {p["y"] * width + p["x"] for p in geography["geography"]["blockedCells"]}
    payload = {"schema": SCHEMA, "sourceHash": digest, "scenario": {k: item[k] for k in ["id", "title", "year", "category"]},
               "width": width, "height": height, "nodes": nodes, "regions": regions,
               "connections": connections,
               "reference": {"landName": formations[land["id"]],
                             "waterName": formations[naval["id"]],
                             "landBudget": land["movementBudget"], "waterBudget": naval["movementBudget"],
                             "maximumDays": MAX_DAYS, "unitsPerCell": 5},
               "grid": {"terrain": geography["terrainIds"], "elevation": geography["elevations"],
                        "region": region_ids, "blocked": sorted(blocked)},
               "terrains": rules["terrains"], "blockedCells": geography["blockedCells"]}
    output.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    return target


if __name__ == "__main__":
    print(prepare("19"))
