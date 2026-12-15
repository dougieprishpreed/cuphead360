#!/usr/bin/env python3
"""Full-size sprite pages for the console: the atlas pages' sprites, cut out
at full size and packed by animation, so a scene loads the sprites it draws
rather than whole 4096 px pages.

    cluster_console.py --data work/GameData [--page 2048] [--report]

The game's atlas pages are 4096 px (the DLC island map's 8192, the cowgirl
background's 4096 x 8192). At 720p their sprites are drawn at 1 to 1.45
screen pixels a texel (the DLC map's at 1.8), so convert_console.py's
pages halved to 2048 (to fit the console's memory: 16 MB a page at full
size in DXT5) blurred them, the Root Pack's most. A scene draws a fraction of its pages: the
potato's fight drew 18 MB of sprites from 208 MB of pages.

Reads the SpriteAtlas objects (<data>/objects, convert_objects.py) and the
full-size pages (<data>/ctex4k: convert_console.py --max-size 8192 --out
<data>/ctex4k --halved-only; a page smaller than its texture has its
sprites cut at that scale). Each sprite's textureRect, widened by 2
texels and out to whole 4x4 blocks (a bilinear sample at its edge reads
half a texel beyond it), is copied as DXT blocks: the same bytes the full
page holds, nothing re-encoded. A sprite's animation is its name without
the frame number (veggie_onion_idle_0004 -> veggie_onion_idle); each
animation takes pages of its own (small ones share, in name order), each
packed at the width that wastes least, 4 MB at most (a sprite larger than
that alone on a page, then cut into tiles: tile_pages). Writes <data>/ctexc/<atlas>_c<N>.ctx (convert_console.py's
CTX1 format; a tile <atlas>_c<N>_t<M>.ctx) and <data>/ctexc/ctexmap.bin, which console/ch360_imports.c
(remap_load) reads from the texture pack:

  'CHRM' u32 version (1) pages boxes targets string-bytes
  pages:   u32 hash_hi hash_lo first count   (FNV-1a 64 of the page's key, sorted)
  boxes:   f32 u0 v0 u1 v1 (the sprite's rect and a texel, in the page's uv)
           f32 su ou sv ov (u' = u * su + ou on the target), u32 target (TILE_BIT set: one of a sprite's tiles, the
           part of its rect that tile owns; its tiles' boxes abut along the cuts)
  targets: u32 offset of the target's key in the strings
  strings: the keys, each NUL-terminated

    cluster_console.py --data work/GameData --tile-only

cuts the pages of an existing layout that are over 4 MB into tiles and rewrites the table (no ctex4k needed).

Deterministic. Everything written comes from the player's own game files.
"""
import argparse
import os
import re
import struct
import sys
import time

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import chob  # noqa: E402

MARGIN = 2
SMALL = 128 * 1024                # texels: an animation this small shares a page
POOL_CAP = int(1024 * 1024 * 0.85)  # texels of small animations a shared page takes
# Texels of one animation a page takes before the next: at most 4 MB of DXT5. Pages of up to 16 MB
# (4096 square) could not be made in the memory a level leaves: the console keeps 24 MB free for the
# player and refused the run-and-gun level's 14 MB "Bravo!" page and the map's 12 MB pages with
# 33-37 MB free (the eighteenth run), so they were drawn without their textures.
BIG_CAP = int(2048 * 2048 * 0.85)
MAX_WIDTH = 2048                    # page width, unless one sprite is wider
# A page over this (one sprite larger than a page takes, alone on it) is cut into tiles of at most BIG_CAP texels.
# The console keeps its memory floors for pages of 4 MB at most (console/xsdk/main.cpp PAGE_MAX): the DLC island map's
# four layers (6.5-12.5 MB pages, the water's 4352 x 3004) each took an image, a staging buffer and a decode buffer of
# that size at once, past those floors, and the console froze making the water's on the first trip to that island
# (the fifty-fifth, fifty-sixth, fifty-eighth, fifty-ninth and sixty-third runs).
PAGE_BYTES_MAX = 4 << 20
TILE_PAD = 4                        # texels of the neighbouring tiles copied around each (one DXT block; bilinear
                                    # filtering reads half a texel past the cut)
TILE_BIT = 0x80000000               # in a box's target: one of a sprite's tiles


def fnv64(key):
    h = 0xcbf29ce484222325
    for c in key.encode("utf-8"):
        h = ((h ^ c) * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF
    return h


def base_name(name):
    b = re.sub(r"[_\-\s.]*\d+$", "", name)
    return b or name


def read_ctx(path):
    with open(path, "rb") as f:
        magic, kind, w, h, ow, oh, n = struct.unpack("<4s6I", f.read(28))
        if magic != b"CTX1":
            raise ValueError("not a CTX1 file: " + path)
        data = f.read(n)
    return kind, w, h, data


def file_key(objects, path):
    k = os.path.relpath(path, objects).replace("\\", "/").replace("/", "_")
    return k[:-5] if k.endswith(".chob") else k


def atlases(objects, only=None):
    """Per SpriteAtlas: (its key, [(sprite name, page key, (x, y, w, h))])."""
    out = []
    for dirpath, _, files in os.walk(objects):
        for f in sorted(files):
            if not f.endswith(".chob"):
                continue
            path = os.path.join(dirpath, f)
            if only and not any(o in path.replace("\\", "/") for o in only.split(",")):
                continue
            with open(path, "rb") as fh:
                if b"SpriteAtlas" not in fh.read():
                    continue
            c = chob.load(path)
            fk = file_key(objects, path)
            for pid, (cid, tn, tree) in sorted(c.objects.items()):
                if tn != "SpriteAtlas":
                    continue
                rdm = {(tuple(k[0].values()), k[1]): v for k, v in tree["m_RenderDataMap"]}
                sprites = []
                for nm, sp in zip(tree["m_PackedSpriteNamesToIndex"], tree["m_PackedSprites"]):
                    so = c.objects.get(sp.path) if sp.file == 0 else None
                    if so is None:
                        continue
                    rk = so[2].get("m_RenderDataKey")
                    rd = rdm.get((tuple(rk[0].values()), rk[1])) if rk else None
                    if rd is None or rd["texture"].file != 0:
                        continue
                    r = rd["textureRect"]
                    sprites.append((nm, fk + "_" + str(rd["texture"].path), (r["x"], r["y"], r["width"], r["height"])))
                out.append((fk + "_" + str(pid), fk, sprites))
    return out


def read_table(path):
    """An existing ctexmap.bin: [(source page hash, [(u0, v0, u1, v1, su, ou, sv, ov, target index, tile)])], [target
    keys]; tile 1 for a tile's box (TILE_BIT, taken off the index)."""
    d = open(path, "rb").read()
    magic, version, npages, nboxes, ntargets, nstrings = struct.unpack_from("<4s5I", d, 0)
    if magic != b"CHRM" or version != 1:
        sys.exit("%s: not a version 1 table" % path)
    at = 24
    heads = [struct.unpack_from("<4I", d, at + 16 * i) for i in range(npages)]
    at += 16 * npages
    boxes = [struct.unpack_from("<8fI", d, at + 36 * i) for i in range(nboxes)]
    boxes = [b[:8] + (b[8] & ~TILE_BIT, 1 if b[8] & TILE_BIT else 0) for b in boxes]
    at += 36 * nboxes
    offs = struct.unpack_from("<%dI" % ntargets, d, at)
    strings = d[at + 4 * ntargets:]
    keys = [strings[o:strings.index(b"\0", o)].decode("utf-8") for o in offs]
    return [((hi << 32) | lo, boxes[first:first + count]) for hi, lo, first, count in heads], keys


def write_table(out_dir, pages, targets):
    """ctexmap.bin from [(source page hash, [box])] and the target keys (a box's tenth value, if any: a tile's)."""
    pages = sorted(pages)
    strings = bytearray()
    offs = []
    for t in targets:
        offs.append(len(strings))
        strings += t.encode("utf-8") + b"\0"
    blob = bytearray(b"CHRM" + struct.pack("<5I", 1, len(pages), sum(len(v) for _, v in pages), len(targets), len(strings)))
    first = 0
    for h, boxes in pages:
        blob += struct.pack("<4I", h >> 32, h & 0xFFFFFFFF, first, len(boxes))
        first += len(boxes)
    for h, boxes in pages:
        for b in boxes:
            blob += struct.pack("<8fI", *(tuple(b[:8]) + (b[8] | (TILE_BIT if len(b) > 9 and b[9] else 0),)))
    for o in offs:
        blob += struct.pack("<I", o)
    blob += strings
    with open(os.path.join(out_dir, "ctexmap.bin.tmp"), "wb") as f:
        f.write(blob)
    os.replace(os.path.join(out_dir, "ctexmap.bin.tmp"), os.path.join(out_dir, "ctexmap.bin"))


def write_page(dst, kind, w, h, payload):
    """A CTX1 page; an unchanged page keeps its file (and time: stage_console.py packs again only for changes)."""
    head = b"CTX1" + struct.pack("<6I", kind, w, h, w, h, len(payload))
    if not (os.path.exists(dst) and os.path.getsize(dst) == len(head) + len(payload) and open(dst, "rb").read() == head + payload):
        with open(dst + ".tmp", "wb") as f:
            f.write(head)
            f.write(payload)
        os.replace(dst + ".tmp", dst)


def tile_grid(w, h):
    """(columns, rows): the fewest tiles of a w x h page, each with its padding at most MAX_WIDTH wide and BIG_CAP texels."""
    best = None
    for cols in range(1, 65):
        tw = -(-w // cols) + 2 * TILE_PAD + 4
        if tw > MAX_WIDTH:
            continue
        for rows in range(1, 65):
            th = -(-h // rows) + 2 * TILE_PAD + 4
            if ((tw + 31) // 32 * 32) * th <= BIG_CAP:
                if best is None or cols * rows < best[0] * best[1]:
                    best = (cols, rows)
                break
    if best is None:
        sys.exit("a %dx%d page can't be cut into tiles" % (w, h))
    return best


def tile_cuts(n, parts):
    """Where a length n is cut into parts, on whole 4 x 4 blocks."""
    return [0] + [int(round(n * i / parts / 4.0)) * 4 for i in range(1, parts)] + [n]


def tile_group(boxes, u0, v0, u1, v1):
    """The tile boxes (of one page's boxes) of a page cut into tiles that hold the uv rectangle together, or [].
    A cut's edge is the same float in both tiles' boxes, so one page's tiles join edge to edge; another sprite's tiles
    overlapping them (sprite rectangles overlap on the atlases) don't (console/ch360_imports.c remap_tiles)."""
    def abuts(a, b):
        return (((a[2] == b[0] or a[0] == b[2]) and a[1] == b[1] and a[3] == b[3]) or
                ((a[3] == b[1] or a[1] == b[3]) and a[0] == b[0] and a[2] == b[2]))
    cand = [b for b in boxes if len(b) > 9 and b[9] and b[0] < u1 and b[2] > u0 and b[1] < v1 and b[3] > v0]
    left = list(cand)
    while left:
        group = [left.pop(0)]
        for g in group:
            more = [b for b in left if abuts(g, b)]
            left = [b for b in left if b not in more]
            group += more
        bu0, bv0 = min(b[0] for b in group), min(b[1] for b in group)
        bu1, bv1 = max(b[2] for b in group), max(b[3] for b in group)
        area = sum((b[2] - b[0]) * (b[3] - b[1]) for b in group)
        span = (bu1 - bu0) * (bv1 - bv0)
        if bu0 <= u0 and bv0 <= v0 and bu1 >= u1 and bv1 >= v1 and abs(area - span) <= span * 1e-5:
            return group
    return []


def tile_pages(out_dir, pages, targets):
    """Pages over PAGE_BYTES_MAX cut into tiles, each a page of its own (<key>_t<n>, TILE_PAD texels of its neighbours
    around it, its width out to 32s), the page itself removed. A box on such a page that reaches more than one tile
    becomes a box per tile: its match the part of its rect the tile owns (the tiles' parts abut along the cuts, the same
    floats on both sides), its scale and offset onto the tile, TILE_BIT; console/ch360_imports.c (remap_split) draws an
    item spanning them as one item per tile, its triangles clipped to each part. Returns (pages, targets, the pages cut
    as {key: [tile keys]})."""
    big = {}
    for t, key in enumerate(targets):
        try:
            with open(os.path.join(out_dir, key + ".ctx"), "rb") as f:
                magic, kind, w, h, ow, oh, n = struct.unpack("<4s6I", f.read(28))
        except (OSError, struct.error):
            continue
        if magic == b"CTX1" and kind in (1, 2) and n > PAGE_BYTES_MAX:
            big[t] = (key, kind, w, h)
    if not big:
        return pages, targets, {}
    keep = [t for t in range(len(targets)) if t not in big]
    index = {t: i for i, t in enumerate(keep)}
    new_targets = [targets[t] for t in keep]
    tiles, cut = {}, {}
    for t, (key, kind, W, H) in sorted(big.items()):
        _, _, _, data = read_ctx(os.path.join(out_dir, key + ".ctx"))
        bs = 8 if kind == 1 else 16
        src = np.frombuffer(data, np.uint8).reshape(H // 4, W // 4, bs)
        cols, rows = tile_grid(W, H)
        xs, ys = tile_cuts(W, cols), tile_cuts(H, rows)
        cells = []
        for r in range(rows):
            for c in range(cols):
                cx0, cx1 = max(0, xs[c] - TILE_PAD), min(W, xs[c + 1] + TILE_PAD)
                cy0, cy1 = max(0, ys[r] - TILE_PAD), min(H, ys[r + 1] + TILE_PAD)
                TW, TH = (cx1 - cx0 + 31) // 32 * 32, cy1 - cy0
                out = np.zeros((TH // 4, TW // 4, bs), np.uint8)
                if kind == 1:
                    out[..., 4:] = 0xFF   # three-colour mode, every texel index 3: transparent
                out[:, :(cx1 - cx0) // 4] = src[cy0 // 4:cy1 // 4, cx0 // 4:cx1 // 4]
                tkey = "%s_t%d" % (key, len(cells))
                write_page(os.path.join(out_dir, tkey + ".ctx"), kind, TW, TH, out.tobytes())
                cells.append((len(new_targets), xs[c], ys[r], xs[c + 1], ys[r + 1], cx0, cy0, TW, TH,
                              c == 0, r == 0, c == cols - 1, r == rows - 1))
                new_targets.append(tkey)
        tiles[t] = (W, H, cells)
        cut[key] = [new_targets[e[0]] for e in cells]
        os.remove(os.path.join(out_dir, key + ".ctx"))
        print("cluster_console: %s (%dx%d, %.1f MB) cut into %d x %d tiles" % (key, W, H, len(data) / 2**20, cols, rows),
              flush=True)
    out_pages = []
    for h, boxes in pages:
        nb = []
        for b in boxes:
            if b[8] not in tiles:
                nb.append(tuple(b[:8]) + (index[b[8]],) + tuple(b[9:10]))
                continue
            u0, v0, u1, v1, su, ou, sv, ov = b[:8]
            W, H, cells = tiles[b[8]]
            parts = []
            for ti, x0, y0, x1, y1, cx0, cy0, TW, TH, left, top, right, bottom in cells:
                # the tile's own part in the source page's uv (the page's texel x is (u * su + ou) * W)
                a0 = u0 if left else max(u0, (x0 / W - ou) / su)
                a1 = u1 if right else min(u1, (x1 / W - ou) / su)
                c0 = v0 if top else max(v0, (y0 / H - ov) / sv)
                c1 = v1 if bottom else min(v1, (y1 / H - ov) / sv)
                if a1 > a0 and c1 > c0:
                    parts.append((a0, c0, a1, c1, su * W / TW, (ou * W - cx0) / TW, sv * H / TH, (ov * H - cy0) / TH, ti))
            if len(parts) == 1:   # wholly on one tile: an ordinary box, its whole rect
                nb.append(tuple(b[:4]) + parts[0][4:] + (0,))
            else:
                nb += [p + (1,) for p in parts]
        out_pages.append((h, nb))
    return out_pages, new_targets, cut


class Page:
    """A target page packed by MaxRects, bottom-left first (the page is cut to the height it uses).
    Free space is the maximal free rectangles (x0, y0, x1, y1); a skyline left ~45% of the bee
    level's pages empty."""

    def __init__(self, width, height):
        self.w, self.h = width, height
        self.free = np.array([[0, 0, width, height]], np.int32)
        self.top = 0
        self.items = []   # (source key, sx, sy, w, h, dx, dy)

    def place(self, w, h):
        f = self.free
        fits = ((f[:, 2] - f[:, 0]) >= w) & ((f[:, 3] - f[:, 1]) >= h)
        if not fits.any():
            return None
        idx = np.nonzero(fits)[0]
        score = (f[idx, 1].astype(np.int64) + h) * 65536 + f[idx, 0]
        x, y = int(f[idx[np.argmin(score)], 0]), int(f[idx[np.argmin(score)], 1])
        r = np.array([x, y, x + w, y + h], np.int32)
        hit = (f[:, 0] < r[2]) & (f[:, 2] > r[0]) & (f[:, 1] < r[3]) & (f[:, 3] > r[1])
        keep, cut = f[~hit], f[hit]
        parts = [keep]
        for side in range(4):
            c = cut.copy()
            if side == 0:
                c[:, 2] = r[0]          # left of it
            elif side == 1:
                c[:, 0] = r[2]          # right of it
            elif side == 2:
                c[:, 3] = r[1]          # below it
            else:
                c[:, 1] = r[3]          # above it
            parts.append(c[(c[:, 2] > c[:, 0]) & (c[:, 3] > c[:, 1])])
        f = np.concatenate(parts)
        # drop free rectangles inside another one
        inside = ((f[:, None, 0] >= f[None, :, 0]) & (f[:, None, 1] >= f[None, :, 1]) &
                  (f[:, None, 2] <= f[None, :, 2]) & (f[:, None, 3] <= f[None, :, 3]))
        np.fill_diagonal(inside, False)
        same = (f[:, None, :] == f[None, :, :]).all(axis=2)
        later_twin = np.triu(same, 1).any(axis=0)
        strictly = inside & ~same
        self.free = f[~(strictly.any(axis=1) | later_twin)]
        self.top = max(self.top, y + h)
        return x, y

    def used(self):
        return self.top


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--data", required=True)
    ap.add_argument("--page", type=int, default=2048)
    ap.add_argument("--report", action="store_true", help="per atlas sizes")
    ap.add_argument("--only", help="atlases whose object file path holds one of these (comma-separated; a check: the "
                    "table then has only those, unless --merge)")
    ap.add_argument("--merge", action="store_true",
                    help="with --only: cut those atlases again and keep the rest of the existing table and pages "
                         "(<data>/ctex4k then needs only their pages)")
    ap.add_argument("--tile-only", action="store_true",
                    help="only cut the existing layout's pages over 4 MB into tiles (tile_pages) and rewrite the table; "
                         "prints each cut page's tiles as 'TILES <page> <tile> ...'")
    a = ap.parse_args()
    if a.merge and not a.only:
        sys.exit("--merge goes with --only")
    objects = os.path.join(a.data, "objects")
    full = os.path.join(a.data, "ctex4k")
    out_dir = os.path.join(a.data, "ctexc")
    os.makedirs(out_dir, exist_ok=True)
    if a.tile_only:
        pages, targets = read_table(os.path.join(out_dir, "ctexmap.bin"))
        pages, targets, cut = tile_pages(out_dir, pages, targets)
        write_table(out_dir, pages, targets)
        for key, tl in sorted(cut.items()):
            print("TILES %s %s" % (key, " ".join(tl)))
        print("cluster_console: %d pages cut into tiles; %d sprite pages, %d boxes" % (
            len(cut), len(targets), sum(len(v) for _, v in pages)))
        return 0
    t0 = time.time()
    found = atlases(objects, a.only)
    print("cluster_console: %d atlases, %d sprites (%.0f s)" % (len(found), sum(len(s) for _, _, s in found), time.time() - t0), flush=True)
    # A page convert_console.py halved needs its full-size copy: without it its sprites would get no pages, and a
    # whole run would delete the pages it made before (ctex4k may hold only the atlases a --merge run cut).
    missing = set()
    for _, _, sprites in found:
        for _, pk, _ in sprites:
            if pk not in missing and not os.path.exists(os.path.join(full, pk + ".ctx")):
                try:
                    with open(os.path.join(a.data, "ctex", pk + ".ctx"), "rb") as f:
                        magic, kind, w, h, ow, oh, n = struct.unpack("<4s6I", f.read(28))
                    if (w, h) != (ow, oh):
                        missing.add(pk)
                except (OSError, struct.error):
                    pass
    if missing:
        sys.exit("cluster_console: %d halved atlas pages have no full-size copy in %s (convert_console.py --max-size 8192 "
                 "--out %s --halved-only), for example %s" % (len(missing), full, full, sorted(missing)[0]))

    pages_cache = {}

    def page(key):
        if key not in pages_cache:
            p = os.path.join(full, key + ".ctx")
            pages_cache[key] = read_ctx(p) if os.path.exists(p) else None   # one atlas's pages at a time
        return pages_cache[key]

    remap = {}       # source page key -> [(u0, v0, u1, v1, su, ou, sv, ov, target)]
    targets = []     # target keys
    written = total_src = 0
    sizes = {}
    for akey, fk, sprites in found:
        # what each sprite's page is, at full size (pages not halved stay as they are)
        info = {}
        for nm, pk, r in sprites:
            if pk not in info:
                p = os.path.join(full, pk + ".ctx")
                if os.path.exists(p):
                    with open(p, "rb") as f:
                        magic, kind, w, h, ow, oh, n = struct.unpack("<4s6I", f.read(28))
                    info[pk] = (kind, w, h, w / ow, h / oh) if kind in (1, 2) else None
                    if info[pk] and (w, h) != (ow, oh):
                        print("cluster_console: %s is %dx%d, its texture %dx%d: its sprites cut at %.0f%%"
                              % (pk, w, h, ow, oh, 100.0 * w / ow), flush=True)
                else:
                    info[pk] = None
        groups = {}
        for nm, pk, (x, y, w, h) in sprites:
            pi = info.get(pk)
            if pi is None:
                continue
            kind, W, H, fx, fy = pi
            # the sprite's rectangle is in its texture's texels; the page read may be smaller (convert_console's
            # --max-size: the DLC map's 8192 page cut from a 4096 copy had every rectangle at twice its place)
            x, y, w, h = x * fx, y * fy, w * fx, h * fy
            x0 = max(0, int(np.floor((x - MARGIN) / 4)) * 4)
            y0 = max(0, int(np.floor((y - MARGIN) / 4)) * 4)
            x1 = min(W, int(np.ceil((x + w + MARGIN) / 4)) * 4)
            y1 = min(H, int(np.ceil((y + h + MARGIN) / 4)) * 4)
            if x1 <= x0 or y1 <= y0:
                continue
            # not clamped to the page: a sprite at its edge has uvs a rounding below 0 or above 1
            match = ((x - 1) / W, (y - 1) / H, (x + w + 1) / W, (y + h + 1) / H)
            groups.setdefault((kind, base_name(nm)), []).append((pk, x0, y0, x1 - x0, y1 - y0, match, W, H))
        if not groups:
            continue
        # Bins: an animation's frames on pages of their own (split at BIG_CAP texels), so a scene
        # loads only what it plays: bins of several animations in name order made the Root Pack
        # fight touch 162 MB of sprite pages for 31 MB of frames, and the console evicted and
        # reloaded Cuphead's pages as he moved (a hitch each). Animations under SMALL share pages in
        # name order up to POOL_CAP, so a static scene's many small sprites aren't a texture each.
        # Each bin is then packed tallest first.
        kpages = {1: [], 2: []}
        placed = []   # (kind, page index, page, source key, sx, sy, dx, dy, match, W, H)
        for kind in (1, 2):
            bins, pool, pool_area = [], [], 0
            for (k, base) in sorted(g for g in groups if g[0] == kind):
                uniq = {}
                for b in groups[(k, base)]:
                    uniq.setdefault(b[:5], []).append(b)
                boxes = sorted(uniq, key=lambda b: (b[0], b[1], b[2]))
                area = sum(b[3] * b[4] for b in boxes)
                if area < SMALL:
                    if pool and pool_area + area > POOL_CAP:
                        bins.append(pool)
                        pool, pool_area = [], 0
                    pool += [(b, uniq[b]) for b in boxes]
                    pool_area += area
                    continue
                cur, cur_area = [], 0
                for b in boxes:
                    if cur and cur_area + b[3] * b[4] > BIG_CAP:
                        bins.append(cur)
                        cur, cur_area = [], 0
                    cur.append((b, uniq[b]))
                    cur_area += b[3] * b[4]
                bins.append(cur)
            if pool:
                bins.append(pool)
            plist = kpages[kind]
            queue = list(bins)
            while queue:
                items = sorted(queue.pop(0), key=lambda e: (-e[0][4], -e[0][3], e[0][0], e[0][1], e[0][2]))
                # The page width that wastes least: frames 1024-1536 px wide were half the bee
                # level's, one to a row of a 2048 px page. Widths in 32s (the GPU's tiling).
                widest = max(e[0][3] for e in items)
                tallest = max(e[0][4] for e in items)
                best = None
                for cand in sorted({widest, 2 * widest, 3 * widest, 1024, 1536, 2048}):
                    cw = (cand + 31) // 32 * 32
                    if cw < widest or cw > max(MAX_WIDTH, (widest + 31) // 32 * 32):
                        continue
                    # 4 MB of texels at most (what spills goes on the next page), unless one sprite is taller
                    pg = Page(cw, min(4096, max(tallest, 2048 * 2048 // cw)))
                    got, spill = [], []
                    for e in items:
                        at = pg.place(e[0][3], e[0][4])
                        (spill if at is None else got).append((e, at))
                    area = sum(e[0][3] * e[0][4] for e, _ in got)
                    if not got:
                        continue
                    # fewest spilled boxes first, then the least page area for the boxes placed
                    key = (len(spill), pg.w * max(4, pg.used()) / area)
                    if best is None or key < best[0]:
                        best = (key, pg, got, [e for e, _ in spill])
                if best is None:
                    sys.exit("a %dx%d sprite box doesn't fit a page" % (items[0][0][3], items[0][0][4]))
                _, pg, got, spill = best
                for e, at in got:
                    b = e[0]
                    pg.items.append(b + at)
                    for bb in e[1]:
                        placed.append((kind, len(plist), pg, b[0], b[1], b[2], at[0], at[1], bb[5], bb[6], bb[7]))
                plist.append(pg)
                if spill:
                    queue.insert(0, spill)
        # write the pages, then the boxes against their final heights
        names = {}
        for kind, plist in kpages.items():
            for i, pg in enumerate(plist):
                ph = max(4, pg.used())
                bs = 8 if kind == 1 else 16
                bw, bh = pg.w // 4, ph // 4
                out = np.zeros((bh, bw, bs), np.uint8)
                if kind == 1:
                    out[..., 4:] = 0xFF   # three-colour mode, every texel index 3: transparent
                for pk, sx, sy, w, h, dx, dy in pg.items:
                    skind, W, H, data = page(pk)
                    src = np.frombuffer(data, np.uint8).reshape(H // 4, W // 4, bs)
                    out[dy // 4:(dy + h) // 4, dx // 4:(dx + w) // 4] = src[sy // 4:(sy + h) // 4, sx // 4:(sx + w) // 4]
                tkey = "%s_c%d%03d" % (akey, kind, i)
                payload = out.tobytes()
                head = b"CTX1" + struct.pack("<6I", kind, pg.w, ph, pg.w, ph, len(payload))
                dst = os.path.join(out_dir, tkey + ".ctx")
                # an unchanged page keeps its file (and time: stage_console.py packs again only for changes)
                if not (os.path.exists(dst) and os.path.getsize(dst) == len(head) + len(payload) and open(dst, "rb").read() == head + payload):
                    with open(dst + ".tmp", "wb") as f:
                        f.write(head)
                        f.write(payload)
                    os.replace(dst + ".tmp", dst)
                names[id(pg)] = (len(targets), pg.w, ph)
                targets.append(tkey)
                written += len(payload)
                sizes[akey] = sizes.get(akey, 0) + len(payload)
        for kind, pi, pg, pk, sx, sy, dx, dy, match, W, H in placed:
            t, PW, PH = names[id(pg)]
            su, sv = W / PW, H / PH
            remap.setdefault(pk, []).append(match + (su, (dx - sx) / PW, sv, (dy - sy) / PH, t))
        total_src += sum(w * h // (2 if k == 1 else 1) for k, w, h, _, _ in (v for v in info.values() if v))
        pages_cache.clear()
        if a.report:
            print("  %-70s %3d pages, %6.1f MB" % (akey[:70], sum(len(p) for p in kpages.values()), sizes.get(akey, 0) / 2**20), flush=True)

    # the table
    pages = sorted((fnv64(k), remap[k]) for k in remap)
    if len(set(h for h, _ in pages)) != len(pages):
        sys.exit("two source pages share a hash")
    redone = tuple(akey + "_c" for akey, _, _ in found)
    if a.merge:
        # the other atlases' source pages and boxes as the existing table has them, their targets first in its order
        old_pages, old_targets = read_table(os.path.join(out_dir, "ctexmap.bin"))
        new_hashes = set(h for h, _ in pages)
        keep_t, keep_p = set(), []
        for h, boxes in old_pages:
            if any(old_targets[b[8]].startswith(redone) for b in boxes):
                continue
            if h in new_hashes:
                sys.exit("a source page kept from the table is cut again")
            keep_p.append((h, boxes))
            keep_t.update(b[8] for b in boxes)
        order = sorted(keep_t)
        index = {t: i for i, t in enumerate(order)}
        base = len(order)
        merged = [(h, [b[:8] + (index[b[8]],) + b[9:] for b in boxes]) for h, boxes in keep_p]
        merged += [(h, [b[:8] + (b[8] + base,) for b in boxes]) for h, boxes in pages]
        print("cluster_console: merged: %d source pages and %d sprite pages kept, %d and %d cut again"
              % (len(keep_p), base, len(pages), len(targets)), flush=True)
        pages = sorted(merged)
        targets = [old_targets[t] for t in order] + targets
    pages, targets, _ = tile_pages(out_dir, pages, targets)
    write_table(out_dir, pages, targets)
    # pages an earlier layout wrote that this one doesn't (stage_console.py packs every page here)
    if not a.only or a.merge:
        keep = set(t + ".ctx" for t in targets)
        stale = [f for f in os.listdir(out_dir) if f.endswith(".ctx") and f not in keep and (not a.merge or f.startswith(redone))]
        for f in stale:
            os.remove(os.path.join(out_dir, f))
        if stale:
            print("cluster_console: %d pages of an earlier layout removed" % len(stale), flush=True)
    print("cluster_console: %d source pages -> %d sprite pages, %.1f MB (the source pages at full size: %.1f MB); "
          "%d boxes; %.0f s" % (len(pages), len(targets), written / 2**20, total_src / 2**20,
                                 sum(len(v) for _, v in pages), time.time() - t0))
    return 0


if __name__ == "__main__":
    sys.exit(main())
