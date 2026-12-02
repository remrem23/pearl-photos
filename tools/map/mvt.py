"""Minimal Mapbox Vector Tile reader/writer at the protobuf level (no geometry decoding)."""
import struct


def rv(b, i):
    """read varint"""
    r = 0; s = 0
    while True:
        c = b[i]; i += 1
        r |= (c & 0x7F) << s
        if c < 0x80:
            return r, i
        s += 7


def wv(n):
    out = bytearray()
    while True:
        c = n & 0x7F; n >>= 7
        if n:
            out.append(c | 0x80)
        else:
            out.append(c); return bytes(out)


def fields(b):
    """yield (field number, wire type, value) — value is int for varint, bytes for length-delimited/fixed"""
    i = 0; n = len(b)
    while i < n:
        k, i = rv(b, i)
        f, w = k >> 3, k & 7
        if w == 0:
            v, i = rv(b, i)
        elif w == 2:
            l, i = rv(b, i); v = b[i:i + l]; i += l
        elif w == 5:
            v = b[i:i + 4]; i += 4
        elif w == 1:
            v = b[i:i + 8]; i += 8
        else:
            raise ValueError("wire type %d" % w)
        yield f, w, v


def ld(f, payload):
    return wv((f << 3) | 2) + wv(len(payload)) + payload


def value(b):
    for f, w, v in fields(b):
        if f == 1: return v.decode("utf-8", "replace")
        if f == 2: return struct.unpack("<f", v)[0]
        if f == 3: return struct.unpack("<d", v)[0]
        if f in (4, 5): return v
        if f == 6: return (v >> 1) ^ -(v & 1)
        if f == 7: return bool(v)
    return None


class Layer:
    def __init__(self, raw):
        self.name = ""; self.features = []; self.keys = []; self.values = []; self.other = []
        for f, w, v in fields(raw):
            if f == 1: self.name = v.decode()
            elif f == 2: self.features.append(v)
            elif f == 3: self.keys.append(v.decode())
            elif f == 4: self.values.append(v)
            else: self.other.append((f, w, v))


def feature_tags(fb):
    """-> (list of (key index, value index), other raw fields)"""
    tags = []; rest = []
    for f, w, v in fields(fb):
        if f == 2 and w == 2:
            i = 0; t = []
            while i < len(v):
                x, i = rv(v, i); t.append(x)
            tags = list(zip(t[0::2], t[1::2]))
        else:
            rest.append((f, w, v))
    return tags, rest


def enc_field(f, w, v):
    if w == 0: return wv((f << 3) | 0) + wv(v)
    if w == 2: return ld(f, v)
    return wv((f << 3) | w) + v


def build_layer(layer, feats):
    """feats: list of (tags as list of (key string, raw value bytes), rest fields). Rebuilds compact key/value tables."""
    kidx = {}; vidx = {}; out_feats = []
    for tags, rest in feats:
        packed = bytearray()
        for k, vraw in tags:
            ki = kidx.setdefault(k, len(kidx)); vi = vidx.setdefault(vraw, len(vidx))
            packed += wv(ki) + wv(vi)
        fb = bytearray()
        for f, w, v in rest:
            if f == 1: fb += enc_field(f, w, v)
        if packed: fb += ld(2, bytes(packed))
        for f, w, v in rest:
            if f != 1: fb += enc_field(f, w, v)
        out_feats.append(bytes(fb))
    out = bytearray()
    for f, w, v in layer.other:
        if f == 15: out += enc_field(f, w, v)
    out += ld(1, layer.name.encode())
    for fb in out_feats: out += ld(2, fb)
    for k in kidx: out += ld(3, k.encode())
    for v in vidx: out += ld(4, v)
    for f, w, v in layer.other:
        if f != 15: out += enc_field(f, w, v)
    return bytes(out)
