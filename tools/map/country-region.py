"""T203: the region of one country for `pmtiles extract --region`, and the country list.

usage:
  python country-region.py region <countries.geojson> <ADM0_A3> <out.geojson> [buffer_degrees]
  python country-region.py list <countries.geojson>            (ADM0_A3, English and Russian names, bounds; JSON lines)

<countries.geojson> is Natural Earth's ne_50m_admin_0_countries (public domain; tools/map/data). Its borders are coarse
(1:50m), so the region is the country's polygons plus a small square around every vertex of their rings (by default
0.05 degree, about 5 km): a coast or a border is never cut, and the map of the country reaches a little over it. The
squares overlap the polygons; pmtiles only asks which tiles a region touches, so that is fine.
"""
import json, sys


def load(path):
    with open(path, encoding='utf-8') as f:
        return json.load(f)['features']


def polygons(geometry):
    if geometry['type'] == 'Polygon':
        return [geometry['coordinates']]
    if geometry['type'] == 'MultiPolygon':
        return geometry['coordinates']
    return []


def bounds(feature):
    xs, ys = [], []
    for polygon in polygons(feature['geometry']):
        for ring in polygon:
            for x, y in ring:
                xs.append(x); ys.append(y)
    return [round(min(xs), 4), round(min(ys), 4), round(max(xs), 4), round(max(ys), 4)]


def region(feature, buffer):
    out = []
    for polygon in polygons(feature['geometry']):
        out.append(polygon)
        if buffer <= 0:
            continue
        for ring in polygon:
            for x, y in ring[:-1]:
                w, e = max(-180.0, x - buffer), min(180.0, x + buffer)
                s, n = max(-85.0, y - buffer), min(85.0, y + buffer)
                out.append([[[w, s], [e, s], [e, n], [w, n], [w, s]]])
    return {'type': 'FeatureCollection', 'features': [{'type': 'Feature', 'properties': {}, 'geometry': {'type': 'MultiPolygon', 'coordinates': out}}]}


def main():
    command, source = sys.argv[1], sys.argv[2]
    features = load(source)
    if command == 'list':
        for f in features:
            p = f['properties']
            print(json.dumps({'id': p['ADM0_A3'], 'nameEn': p['NAME_EN'], 'nameRu': p.get('NAME_RU') or p['NAME_EN'], 'bounds': bounds(f)}, ensure_ascii=False))
        return
    code, target = sys.argv[3], sys.argv[4]
    buffer = float(sys.argv[5]) if len(sys.argv) > 5 else 0.05
    match = [f for f in features if f['properties']['ADM0_A3'] == code]
    if not match:
        raise SystemExit(f'No country {code} in {source}')
    with open(target, 'w', encoding='utf-8') as f:
        json.dump(region(match[0], buffer), f)
    p = match[0]['properties']
    print(json.dumps({'id': code, 'nameEn': p['NAME_EN'], 'nameRu': p.get('NAME_RU') or p['NAME_EN'], 'bounds': bounds(match[0])}, ensure_ascii=False))


if __name__ == '__main__':
    main()
