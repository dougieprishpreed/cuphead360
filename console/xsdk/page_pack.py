#!/usr/bin/env python3
"""Code paging's packer (tools/paging.py writes the groups; console/xsdk/paging.c loads them).

  page_pack.py extern --objdir DIR --out paged_extern.ld
      EXTERN() of every symbol the groups' objects use and don't define, for the XEX's link: what only paged
      code calls (a library routine, a resident file nothing resident calls) stays in the image.
  page_pack.py pack --elf cuphead360 --objdir DIR --list paged.txt --out CODE.PAK
      Each group's object laid out (code, then its constants), its relocations applied: calls within the group and
      to the XEX's code (through trampolines at the group's end: lis, addi, mtctr, bctr to an absolute address) need
      nothing at load; only references to the group's own constants (ADDR16_HA/LO/HI, ADDR32) are left as fixups
      against where the group lands.
  page_pack.py verify --elf cuphead360 --pak CODE.PAK --objdir DIR --list paged.txt [--groups N] [--ld LD]
      Each checked group loaded at an address as paging.c does it, against GNU ld linking the same object there with
      the XEX's symbols: every instruction equal, but a branch, whose destination (through ld's stub or ours) must be.

CODE.PAK, big-endian: "CPAK", version 1, build id, groups, slots, the directory's offset (32), 0, 0; per group (16
bytes) its offset, code bytes, fixups, functions; per group its code, its fixups (u32 type << 28 | offset, u32 value:
an offset in the group) and its functions (u32 slot, u32 offset). Fixup types: 0 ADDR32, 1 ADDR16_LO, 2 ADDR16_HI,
3 ADDR16_HA.
"""
import argparse
import os
import re
import struct
import subprocess
import sys
import tempfile

SHF_WRITE, SHF_ALLOC, SHF_EXEC = 1, 2, 4
SHT_PROGBITS, SHT_SYMTAB, SHT_NOBITS, SHT_RELA = 1, 2, 8, 4
R_PPC_NONE, R_PPC_ADDR32, R_PPC_ADDR16_LO, R_PPC_ADDR16_HI, R_PPC_ADDR16_HA = 0, 1, 4, 5, 6
R_PPC_REL24, R_PPC_REL14, R_PPC_REL32 = 10, 11, 26
FIX_ADDR32, FIX_LO, FIX_HI, FIX_HA = 0, 1, 2, 3
TRAMP = 16


class Elf:
    def __init__(self, path):
        with open(path, "rb") as f:
            self.data = d = f.read()
        if d[:4] != b"\x7fELF" or d[4] != 1 or d[5] != 2:
            raise SystemExit("%s: not a 32-bit big-endian ELF" % path)
        self.path = path
        (shoff,) = struct.unpack_from(">I", d, 0x20)
        shentsize, shnum, shstrndx = struct.unpack_from(">HHH", d, 0x2E)
        self.sh = []
        for i in range(shnum):
            name, typ, flags, addr, off, size, link, info, align, entsize = struct.unpack_from(">10I", d, shoff + i * shentsize)
            self.sh.append(dict(name=name, type=typ, flags=flags, addr=addr, off=off, size=size, link=link, info=info,
                                align=max(align, 1), entsize=entsize))
        strtab = self.sh[shstrndx]
        for s in self.sh:
            s["sname"] = self.cstr(strtab["off"] + s["name"])
        self.syms = []
        for s in self.sh:
            if s["type"] == SHT_SYMTAB:
                st = self.sh[s["link"]]
                for k in range(s["size"] // 16):
                    name, value, size, info, other, shndx = struct.unpack_from(">IIIBBH", d, s["off"] + k * 16)
                    self.syms.append(dict(name=self.cstr(st["off"] + name), value=value, size=size, bind=info >> 4,
                                          type=info & 15, shndx=shndx))

    def cstr(self, at):
        end = self.data.index(b"\0", at)
        return self.data[at:end].decode("utf-8", "replace")

    def relas(self):
        for s in self.sh:
            if s["type"] == SHT_RELA:
                out = []
                for k in range(s["size"] // 12):
                    off, info, addend = struct.unpack_from(">IIi", self.data, s["off"] + k * 12)
                    out.append((off, info & 0xFF, info >> 8, addend))
                yield s["info"], out


def ha(v):
    return ((v + 0x8000) >> 16) & 0xFFFF


def objects(objdir):
    out = {}
    for root, _, files in os.walk(objdir):
        for f in files:
            m = re.match(r"^g(\d+)\.c\.(o|obj)$", f)
            if m:
                out[int(m.group(1))] = os.path.join(root, f)
    return out


def read_list(path):
    groups = {}
    with open(path, encoding="utf-8") as f:
        head = f.readline().split()
        build, slots, ngroups = int(head[1], 16), int(head[3]), int(head[5])
        for line in f:
            parts = line.split()
            if parts and parts[0] == "g":
                g = int(parts[1])
                groups[g] = [(p.split(":")[0], int(p.split(":")[1])) for p in parts[2:]]
    if len(groups) != ngroups:
        raise SystemExit("%s: %d groups listed of %d" % (path, len(groups), ngroups))
    return build, slots, ngroups, groups


def cmd_extern(a):
    objs = objects(a.objdir)
    if a.list:
        # objects left from an earlier build with more groups don't count
        ngroups = read_list(a.list)[2]
        objs = dict((g, p) for g, p in objs.items() if g < ngroups)
    undef = set()
    for g, path in sorted(objs.items()):
        e = Elf(path)
        defined = set(s["name"] for s in e.syms if s["shndx"] != 0 and s["name"])
        for s in e.syms:
            if s["shndx"] == 0 and s["name"] and s["name"] not in defined:
                undef.add(s["name"])
    names = sorted(undef)
    with open(a.out + ".tmp", "w") as f:
        f.write("/* the symbols code paging's groups use (console/xsdk/page_pack.py extern) */\n")
        for k in range(0, len(names), 8):
            f.write("EXTERN(%s)\n" % " ".join(names[k:k + 8]))
    if not os.path.exists(a.out) or open(a.out).read() != open(a.out + ".tmp").read():
        os.replace(a.out + ".tmp", a.out)
    else:
        os.remove(a.out + ".tmp")
    print("page_pack extern: %d objects, %d symbols they use from the XEX" % (len(objs), len(names)))


def layout(e):
    """The object's allocated sections in the blob: code first. Returns {section index: offset}, size."""
    order = [i for i, s in enumerate(e.sh) if s["flags"] & SHF_ALLOC and s["flags"] & SHF_EXEC and s["size"]]
    order += [i for i, s in enumerate(e.sh) if s["flags"] & SHF_ALLOC and not s["flags"] & SHF_EXEC and s["size"]]
    base, at = {}, 0
    for i in order:
        s = e.sh[i]
        if s["type"] == SHT_NOBITS or s["flags"] & SHF_WRITE:
            raise SystemExit("%s: section %s (%d bytes) is writable or uninitialised: paged code keeps no state"
                             % (e.path, s["sname"], s["size"]))
        at = (at + s["align"] - 1) & ~(s["align"] - 1)
        base[i] = at
        at += s["size"]
    return base, at


def pack_group(e, image, funcs):
    """The group's bytes, fixups and functions; image: the XEX's symbols (name -> address)."""
    base, size = layout(e)
    blob = bytearray(size)
    for i, off in base.items():
        s = e.sh[i]
        blob[off:off + s["size"]] = e.data[s["off"]:s["off"] + s["size"]]
    tramp_at = (size + 15) & ~15
    tramps = {}
    fixups = []
    missing = set()

    def sym_value(k):
        s = e.syms[k]
        if s["shndx"] == 0:
            if s["name"] not in image:
                missing.add(s["name"])
                return None, False
            return image[s["name"]], False
        if s["shndx"] == 0xFFF1:
            return s["value"], False
        if s["shndx"] not in base:
            raise SystemExit("%s: a relocation against %s in section %s, which isn't laid out"
                             % (e.path, s["name"] or "?", e.sh[s["shndx"]]["sname"]))
        return base[s["shndx"]] + s["value"], True

    for target, relas in e.relas():
        if target not in base:
            continue   # a debug section's
        for off, typ, k, addend in relas:
            p = base[target] + off
            sv, inside = sym_value(k)
            if sv is None:
                continue
            v = sv + addend
            if typ == R_PPC_NONE:
                continue
            if typ == R_PPC_REL24:
                if inside:
                    d = v - p
                else:
                    if v not in tramps:
                        tramps[v] = tramp_at + TRAMP * len(tramps)
                    d = tramps[v] - p
                if not -(1 << 25) <= d < (1 << 25) or d & 3:
                    raise SystemExit("%s: a branch at %#x out of reach (%d)" % (e.path, p, d))
                (ins,) = struct.unpack_from(">I", blob, p)
                struct.pack_into(">I", blob, p, (ins & ~0x03FFFFFC) | (d & 0x03FFFFFC))
            elif typ == R_PPC_REL14:
                if not inside:
                    raise SystemExit("%s: a conditional branch at %#x out of the group (%s)" % (e.path, p, e.syms[k]["name"]))
                d = v - p
                if not -(1 << 15) <= d < (1 << 15) or d & 3:
                    raise SystemExit("%s: a conditional branch at %#x out of reach" % (e.path, p))
                (ins,) = struct.unpack_from(">I", blob, p)
                struct.pack_into(">I", blob, p, (ins & ~0xFFFC) | (d & 0xFFFC))
            elif typ == R_PPC_REL32:
                if not inside:
                    raise SystemExit("%s: a relative word at %#x to outside the group (%s)" % (e.path, p, e.syms[k]["name"]))
                struct.pack_into(">i", blob, p, v - p)
            elif typ == R_PPC_ADDR32:
                if inside:
                    fixups.append((FIX_ADDR32, p, v))
                    struct.pack_into(">I", blob, p, 0)
                else:
                    struct.pack_into(">I", blob, p, v & 0xFFFFFFFF)
            elif typ in (R_PPC_ADDR16_LO, R_PPC_ADDR16_HI, R_PPC_ADDR16_HA):
                if inside:
                    fixups.append(({R_PPC_ADDR16_LO: FIX_LO, R_PPC_ADDR16_HI: FIX_HI, R_PPC_ADDR16_HA: FIX_HA}[typ], p, v))
                    struct.pack_into(">H", blob, p, 0)
                else:
                    half = v & 0xFFFF if typ == R_PPC_ADDR16_LO else (v >> 16) & 0xFFFF if typ == R_PPC_ADDR16_HI else ha(v)
                    struct.pack_into(">H", blob, p, half)
            else:
                raise SystemExit("%s: relocation type %d at %#x not handled" % (e.path, typ, p))
    if missing:
        raise SystemExit("%s: the XEX defines none of %s (page_pack.py extern's list should have kept them)"
                         % (e.path, ", ".join(sorted(missing)[:20])))
    blob.extend(b"\0" * (tramp_at - len(blob)))
    for t, at in sorted(tramps.items(), key=lambda kv: kv[1]):
        blob.extend(struct.pack(">4I", 0x3D800000 | ha(t), 0x398C0000 | (t & 0xFFFF), 0x7D8903A6, 0x4E800420))
    while len(blob) & 15:
        blob.append(0)
    defs = {s["name"]: s for s in e.syms if s["shndx"] not in (0, 0xFFF1) and s["name"]}
    entries = []
    for name, slot in funcs:
        s = defs.get(name)
        if s is None or s["shndx"] not in base:
            raise SystemExit("%s: %s isn't defined in its group" % (e.path, name))
        if slot >= 0:
            entries.append((slot, base[s["shndx"]] + s["value"]))
    return bytes(blob), fixups, entries, len(tramps)


def image_symbols(path):
    e = Elf(path)
    return {s["name"]: s["value"] for s in e.syms if s["shndx"] != 0 and s["name"]}


def cmd_pack(a):
    build, nslots, ngroups, groups = read_list(a.list)
    objs = objects(a.objdir)
    image = image_symbols(a.elf)
    if image.get("ch360_page_build") is None:
        raise SystemExit("%s: no ch360_page_build (the stubs aren't linked)" % a.elf)
    out = bytearray()
    dir_at = 32
    data_at = dir_at + 16 * ngroups
    data_at = (data_at + 511) & ~511
    body = bytearray()
    dirent = []
    total = fixn = funcn = trampn = 0
    biggest = 0
    for g in range(ngroups):
        if g not in objs:
            raise SystemExit("no object for group %d in %s" % (g, a.objdir))
        blob, fixups, entries, nt = pack_group(Elf(objs[g]), image, groups[g])
        at = data_at + len(body)
        body += blob
        for typ, p, v in fixups:
            body += struct.pack(">II", (typ << 28) | p, v)
        for slot, off in entries:
            body += struct.pack(">II", slot, off)
        while len(body) & 15:
            body.append(0)
        dirent.append((at, len(blob), len(fixups), len(entries)))
        total += len(blob)
        biggest = max(biggest, len(blob))
        fixn += len(fixups)
        funcn += len(entries)
        trampn += nt
    out += struct.pack(">4sIIIIIII", b"CPAK", 1, build, ngroups, nslots, dir_at, biggest, 0)
    for d in dirent:
        out += struct.pack(">4I", *d)
    out += b"\0" * (data_at - len(out))
    out += body
    with open(a.out, "wb") as f:
        f.write(out)
    print("page_pack: %d groups, %.1f MB of code (largest %d KB), %d fixups, %d trampolines, %d of %d slots set -> %s (%.1f MB)"
          % (ngroups, total / 1048576, biggest >> 10, fixn, trampn, funcn, nslots, a.out, len(out) / 1048576))
    if funcn != nslots:
        raise SystemExit("page_pack: %d functions with slots in the groups, %d slots in the XEX" % (funcn, nslots))


def load_like_console(pak, g, base):
    """Group g's code as paging.c leaves it at base."""
    (magic, ver, build, ngroups, nslots, dir_at, biggest, _) = struct.unpack_from(">4sIIIIIII", pak, 0)
    at, size, nfix, nfunc = struct.unpack_from(">4I", pak, dir_at + 16 * g)
    code = bytearray(pak[at:at + size])
    p = at + size
    for k in range(nfix):
        w, v = struct.unpack_from(">II", pak, p + 8 * k)
        typ, off = w >> 28, w & 0x0FFFFFFF
        v = (base + v) & 0xFFFFFFFF
        if typ == FIX_ADDR32:
            struct.pack_into(">I", code, off, v)
        elif typ == FIX_LO:
            struct.pack_into(">H", code, off, v & 0xFFFF)
        elif typ == FIX_HI:
            struct.pack_into(">H", code, off, v >> 16)
        else:
            struct.pack_into(">H", code, off, ha(v))
    funcs = [struct.unpack_from(">II", pak, p + 8 * nfix + 8 * k) for k in range(nfunc)]
    return bytes(code), funcs


def branch_dest(code, base, p, follow):
    """The destination of the branch at p (base + p), through a trampoline or ld's stub when follow can read it."""
    (ins,) = struct.unpack_from(">I", code, p)
    op = ins >> 26
    if op == 18:
        d = ins & 0x03FFFFFC
        if d & 0x02000000:
            d -= 0x04000000
        t = (d if ins & 2 else base + p + d) & 0xFFFFFFFF
    elif op == 16:
        d = ins & 0xFFFC
        if d & 0x8000:
            d -= 0x10000
        t = (d if ins & 2 else base + p + d) & 0xFFFFFFFF
    else:
        return None
    return follow(t)


def cmd_verify(a):
    build, nslots, ngroups, groups = read_list(a.list)
    objs = objects(a.objdir)
    pak = open(a.pak, "rb").read()
    image = image_symbols(a.elf)
    picks = list(range(ngroups)) if a.groups <= 0 else sorted(set(int(i * ngroups / a.groups) for i in range(a.groups)))
    # where the console puts groups: the region's start (in reach of the XEX's code once paging has shrunk it, so ld
    # links calls directly where ours go through trampolines)
    base = image.get("ch360_page_region", 0x8C000000)
    bad = 0
    with tempfile.TemporaryDirectory() as tmp:
        for g in picks:
            code, funcs = load_like_console(pak, g, base)
            e = Elf(objs[g])
            # the XEX's symbols, less the group's own (a function with a stub is called directly inside its group, as
            # the packer resolves it; a script's assignment would override the object's definition)
            own = set(x["name"] for x in e.syms if x["shndx"] != 0 and x["name"])
            syms = os.path.join(tmp, "image.ld")
            with open(syms, "w") as f:
                for n, v in image.items():
                    if n not in own and re.match(r"^[A-Za-z_.$][A-Za-z0-9_.$]*$", n):
                        f.write("%s = 0x%08x;\n" % (n, v))
            lbase, size = layout(e)
            # ld: the object's sections in the same order at base, the XEX's symbols defined absolutely
            script = os.path.join(tmp, "g.ld")
            with open(script, "w") as f:
                f.write("SECTIONS {\n . = 0x%08x;\n" % base)
                for i in sorted(lbase, key=lambda i: lbase[i]):
                    s = e.sh[i]
                    f.write(" . = 0x%08x;\n .s%d : { *(%s) }\n" % (base + lbase[i], i, s["sname"]))
                f.write(" .stubs : { *(.text.*stub*) *(.branch_lt) *(.glink) }\n /DISCARD/ : { *(.comment) *(.gnu.attributes) }\n}\n")
            out = os.path.join(tmp, "g.elf")
            r = subprocess.run([a.ld, "-o", out, "-T", script, syms, objs[g], "--no-warn-mismatch", "-e", "0",
                                "--no-relax"], capture_output=True, text=True)
            if r.returncode != 0:
                print("group %d: ld: %s" % (g, (r.stderr or r.stdout).strip()[:400]))
                bad += 1
                continue
            le = Elf(out)
            lmem = {}
            for s in le.sh:
                if s["flags"] & SHF_ALLOC and s["type"] == SHT_PROGBITS:
                    for k in range(0, s["size"], 4):
                        lmem[s["addr"] + k] = struct.unpack_from(">I", le.data, s["off"] + k)[0]

            def ld_follow(t):
                # ld's long-branch stub: lis r12,hi; addi r12,r12,lo; mtctr r12; bctr (or lis/ori)
                w = [lmem.get(t + 4 * k) for k in range(4)]
                if None not in w and w[2] == 0x7D8903A6 and w[3] == 0x4E800420 and w[0] >> 16 == 0x3D80:
                    hi = w[0] & 0xFFFF
                    lo = w[1] & 0xFFFF
                    if w[1] >> 16 == 0x398C:
                        return ((hi << 16) + (lo - 0x10000 if lo & 0x8000 else lo)) & 0xFFFFFFFF
                    if w[1] >> 16 == 0x618C:
                        return (hi << 16) | lo
                return t

            def our_follow(t):
                off = t - base
                if 0 <= off <= len(code) - 16:
                    w = struct.unpack_from(">4I", code, off)
                    if w[2] == 0x7D8903A6 and w[3] == 0x4E800420 and w[0] >> 16 == 0x3D80 and w[1] >> 16 == 0x398C:
                        lo = w[1] & 0xFFFF
                        return (((w[0] & 0xFFFF) << 16) + (lo - 0x10000 if lo & 0x8000 else lo)) & 0xFFFFFFFF
                return t

            diffs = 0
            for p in range(0, size - size % 4, 4):
                mine = struct.unpack_from(">I", code, p)[0]
                theirs = lmem.get(base + p)
                if theirs is None:
                    # padding between sections (ld places nothing there): ours must be zero
                    if mine != 0:
                        if diffs < 5:
                            print("group %d: +%#x ours %08x, nothing in ld's" % (g, p, mine))
                        diffs += 1
                    continue
                if mine == theirs:
                    continue
                d1 = branch_dest(code, base, p, our_follow)
                d2 = branch_dest(struct.pack(">I", theirs), base + p, 0, ld_follow) if (theirs >> 26) in (16, 18) else None
                if d1 is not None and d1 == d2 and (mine & 0xFC000003) == (theirs & 0xFC000003):
                    continue
                if diffs < 5:
                    print("group %d: +%#x ours %08x ld %08x (%s / %s)" % (g, p, mine, theirs, d1, d2))
                diffs += 1
            if diffs:
                bad += 1
            print("group %d: %d bytes, %d words differ" % (g, size, diffs))
    print("page_pack verify: %d of %d groups checked, %d with differences" % (len(picks), ngroups, bad))
    if bad:
        sys.exit(1)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("extern")
    p.add_argument("--objdir", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--list")
    p = sub.add_parser("pack")
    p.add_argument("--elf", required=True)
    p.add_argument("--objdir", required=True)
    p.add_argument("--list", required=True)
    p.add_argument("--out", required=True)
    p = sub.add_parser("verify")
    p.add_argument("--elf", required=True)
    p.add_argument("--pak", required=True)
    p.add_argument("--objdir", required=True)
    p.add_argument("--list", required=True)
    p.add_argument("--groups", type=int, default=40)
    p.add_argument("--ld", default="powerpc-xsdk-elf-ld")
    a = ap.parse_args()
    {"extern": cmd_extern, "pack": cmd_pack, "verify": cmd_verify}[a.cmd](a)


if __name__ == "__main__":
    main()
