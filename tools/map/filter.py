"""T191: make a simple thematic map from a Protomaps basemap PMTiles file.

Keeps: land, water (no streams/ditches), country and region borders, highways and major roads,
names of countries, regions, cities, towns and villages. Drops buildings, POIs, land use, minor roads, paths, rail.

usage: python filter.py <in.pmtiles> <out.pmtiles> [maxzoom] [processes]
Writes <out>.stats.json: bytes of unique tile contents per zoom for several label variants.

T203: with PEARL_MAP_MODE=country, the detailed map of a country (tools/map/build-country-map.ps1): the same layers and
names, and also medium and minor roads (the streets), villages, hamlets, suburbs and neighbourhoods, streams and ditches.
Still no buildings, POIs, land use, paths or rail. Only the main label variant is made (no size statistics).
The world map (no PEARL_MAP_MODE) is made exactly as before.
"""
import sys, os, gzip, json, hashlib, collections, zlib
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), 'py'))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mvt
from pmtiles.tile import deserialize_header, deserialize_directory, tileid_to_zxy, Compression, TileType
from pmtiles.writer import Writer

COUNTRY = os.environ.get('PEARL_MAP_MODE', '') == 'country'
KEEP_LAYERS = {'earth', 'water', 'boundaries', 'roads', 'places'}
ROAD_KINDS = {b'highway', b'major_road', b'medium_road', b'minor_road'} if COUNTRY else {b'highway', b'major_road'}
PLACE_DETAIL_DROP = {b'isolated_dwelling', b'farm', b'allotments', b'block'} if COUNTRY else {b'hamlet', b'isolated_dwelling', b'neighbourhood', b'quarter', b'suburb', b'locality', b'farm', b'allotments', b'borough', b'block', b'macrohood'}
WATER_DROP = {b'swimming_pool', b'fountain'} if COUNTRY else {b'stream', b'ditch', b'drain', b'swimming_pool', b'fountain'}
PROP_DROP = {'wikidata', 'population', 'name2', 'name3', 'script', 'script2', 'script3', 'ref:USPS', 'sort_rank'}
# label variants: which name keys stay
VARIANTS = {
    'ru_en': lambda k: k in ('name', 'name:en', 'name:ru'),
    'local_only': lambda k: k == 'name',
    'all_langs': lambda k: k == 'name' or (k.startswith('name:')),
    'no_names': lambda k: False,
}
MAIN = 'ru_en'
if COUNTRY:
    VARIANTS = {MAIN: VARIANTS[MAIN]}
LITE = os.environ.get('LITE', '') != ''
LITE_OPTS = os.environ.get('LITE', '')
LITE_MIN = int(os.environ.get('LITE_MIN', '0'))


def sval(raw):
    """string payload of a Value message, or None"""
    for f, w, v in mvt.fields(raw):
        if f == 1: return bytes(v)
    return None


def filter_tile(gz, z):
    """-> dict variant -> gz bytes (None when the tile has nothing left), plus landcover raw size"""
    t = gzip.decompress(gz)
    layers = []; landcover = b''
    for fn, w, v in mvt.fields(t):
        if fn != 3: continue
        L = mvt.Layer(v)
        if L.name == 'landcover': landcover = mvt.ld(3, bytes(v)); continue
        if L.name not in KEEP_LAYERS: continue
        svals = [sval(x) for x in L.values]
        ki = {k: i for i, k in enumerate(L.keys)}
        kind_i = ki.get('kind'); det_i = ki.get('kind_detail')
        feats = []
        for fb in L.features:
            tags, rest = mvt.feature_tags(fb)
            d = dict(tags)
            kind = svals[d[kind_i]] if kind_i in d else None
            det = svals[d[det_i]] if det_i in d else None
            if L.name == 'roads' and kind not in ROAD_KINDS: continue
            if L.name == 'places' and (det in PLACE_DETAIL_DROP or (kind == b'neighbourhood' and not COUNTRY)): continue
            if L.name == 'water' and (kind in WATER_DROP or det in WATER_DROP): continue
            if LITE and L.name == 'water':
                gt = next((v for f, w, v in rest if f == 3), 0); gl = next((len(v) for f, w, v in rest if f == 4), 0)
                if gt == 3 and kind == b'ocean': continue          # the background already has the water colour
                if gt == 3 and gl < LITE_MIN: continue              # tiny ponds
                if gt == 2 and 'rivers' in LITE_OPTS and z < 9: continue
            feats.append((tags, rest))
        if feats: layers.append((L, feats))
    out = {}
    for name, keep in VARIANTS.items():
        body = bytearray()
        for L, feats in layers:
            nf = []
            for tags, rest in feats:
                nt = []
                for k, vi in tags:
                    key = L.keys[k]
                    if key in PROP_DROP or key.startswith('pgf:'): continue
                    if key.startswith('name') and not keep(key): continue
                    if L.name == 'roads' and key.startswith('name'): continue  # road names are not shown
                    nt.append((key, bytes(L.values[vi])))
                nf.append((nt, rest))
            body += mvt.ld(3, mvt.build_layer(L, nf))
        out[name] = gzip.compress(bytes(body), 9, mtime=0) if body else None
    lc = None
    if landcover and not COUNTRY:
        # main variant with the landcover layer added (green/desert tint at low zoom)
        lc = len(gzip.compress(gzip.decompress(out[MAIN]) + landcover if out[MAIN] else landcover, 9, mtime=0))
    return out, lc


def work(args):
    off, gz, z = args
    out, lc = filter_tile(gz, z)
    return off, out[MAIN], {k: (len(v) if v else 0) for k, v in out.items()}, lc


def entries(f, h):
    def rd(o, l): f.seek(o); return f.read(l)
    def walk(o, l):
        for e in deserialize_directory(rd(o, l)):
            if e.run_length == 0:
                yield from walk(h['leaf_directory_offset'] + e.offset, e.length)
            else:
                yield e
    yield from walk(h['root_offset'], h['root_length'])


def main():
    src, dst = sys.argv[1], sys.argv[2]
    maxzoom = int(sys.argv[3]) if len(sys.argv) > 3 else 99
    procs = int(sys.argv[4]) if len(sys.argv) > 4 else 12
    from multiprocessing import Pool
    f = open(src, 'rb'); h = deserialize_header(f.read(127))
    f.seek(h['metadata_offset']); meta = json.loads(gzip.decompress(f.read(h['metadata_length'])))
    stats = {v: collections.Counter() for v in list(VARIANTS) + ['ru_en+landcover', 'raw']}
    tiles_per_zoom = collections.Counter(); kept_per_zoom = collections.Counter()
    done = {}  # source offset -> (gz main or None)
    seen_out = {v: set() for v in VARIANTS}
    g = open(src, 'rb')

    def jobs():
        seen = set()
        for e in entries(f, h):
            z = tileid_to_zxy(e.tile_id)[0]
            if z > maxzoom: continue
            if e.offset in seen: continue
            seen.add(e.offset)
            g.seek(h['tile_data_offset'] + e.offset)
            yield e.offset, g.read(e.length), z

    # pass 1: filter unique tile contents in parallel, spill main variant to a temp file
    tmp = open(dst + '.tmp', 'wb+'); index = {}
    zoom_of = {}
    for e in entries(f, h):
        z = tileid_to_zxy(e.tile_id)[0]
        if z <= maxzoom:
            tiles_per_zoom[z] += e.run_length
            if e.offset not in zoom_of: zoom_of[e.offset] = (z, e.length)
    for off, (z, ln) in zoom_of.items(): stats['raw'][z] += ln
    n = 0
    with Pool(procs) as pool:
        for off, gzmain, sizes, lc in pool.imap_unordered(work, jobs(), chunksize=64):
            z = zoom_of[off][0]
            for v, s in sizes.items(): stats[v][z] += s
            stats['ru_en+landcover'][z] += lc if lc is not None else sizes[MAIN]
            if gzmain is not None:
                index[off] = (tmp.tell(), len(gzmain)); tmp.write(gzmain)
            n += 1
            if n % 200000 == 0: print(n, 'unique tiles done', flush=True)
    # pass 2: write the archive in tile-id order
    out = open(dst, 'wb'); w = Writer(out)
    for e in entries(f, h):
        z = tileid_to_zxy(e.tile_id)[0]
        if z > maxzoom or e.offset not in index: continue
        o, l = index[e.offset]; tmp.seek(o); data = tmp.read(l)
        for i in range(e.run_length):
            w.write_tile(e.tile_id + i, data)
        kept_per_zoom[z] += e.run_length
    meta['vector_layers'] = [l for l in meta.get('vector_layers', []) if l['id'] in KEEP_LAYERS]
    meta['description'] = ('Detailed country map for Pearl Photos (T203), filtered from the Protomaps basemap' if COUNTRY
                           else 'Simple thematic map for Pearl Photos (T191), filtered from the Protomaps basemap')
    w.finalize({'tile_type': TileType.MVT, 'tile_compression': Compression.GZIP,
                'min_lon_e7': h['min_lon_e7'], 'min_lat_e7': h['min_lat_e7'], 'max_lon_e7': h['max_lon_e7'], 'max_lat_e7': h['max_lat_e7'],
                'center_zoom': 2, 'center_lon_e7': 0, 'center_lat_e7': 0}, meta)
    out.close(); tmp.close(); os.remove(dst + '.tmp')
    res = {'source': src, 'maxzoom': min(maxzoom, h['max_zoom']), 'file_bytes': os.path.getsize(dst),
           'addressed_tiles_per_zoom': dict(tiles_per_zoom), 'kept_tiles_per_zoom': dict(kept_per_zoom),
           'unique_bytes_per_zoom': {v: dict(sorted(c.items())) for v, c in stats.items()}}
    json.dump(res, open(dst + '.stats.json', 'w'), indent=1)
    for v, c in stats.items():
        cum = 0; line = []
        for z in sorted(c): cum += c[z]; line.append('z%d %.1f' % (z, cum / 1e6))
        print('%-16s cumulative MB: %s' % (v, ' | '.join(line)))
    print('file', os.path.getsize(dst) / 1e6, 'MB')


if __name__ == '__main__':
    main()
