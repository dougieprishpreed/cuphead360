"""Code paging, the C stage's part (from cult360, 2026-12-12): the translated functions that never ran
(work/managed/ran_functions.txt, from host_native_cov runs over the whole game: tools/coverage.py, and the console's
own group loads: tools/coverage.py --console-log) leave the player's files for groups of their own, paged/gNNNNN.c, which the
console compiles apart and console/xsdk/page_pack.py packs into GameData/CODE.PAK. The XEX keeps a 16-byte stub for
each paged function something outside its group calls or takes the address of, and a slot holding where the function
is: at first a thunk naming its group, which loads the group into the .jit region (console/xsdk/paging.c) and sets its
slots.

The PC's host_native compiles the groups with the rest (no stubs there): build_console.py adds paged/*.c.
"""
import os
import random
import re
import sys

# The console's code per byte of translated C (2026-12-12, 9381198: 52.7 MB of fN code from 266 MB of C).
PPC_PER_C = 52.7 / 266.0
# A group's console code at most, about (one load: a USB read of this much, and the region keeps it until evicted).
GROUP_BYTES = 48 << 10
# A function smaller than this stays resident: its stub (16 bytes) and slot (4) would cost most of what paging saves.
MIN_BYTES = 96

SIG = re.compile(r"^(\w+) (f(\d+))\((wasmModuleInstance\* instance[^)]*)\) \{$")
REF = re.compile(r"\bf(\d+)\b")
PROTO = re.compile(r"^\w+ f(\d+)\(wasmModuleInstance\*[^;]*\);$")


def read_list(path):
    ran, never = set(), set()
    with open(path, encoding="utf-8") as f:
        for line in f:
            if line.startswith("R "):
                ran.add(line.rstrip("\n").split(" ", 3)[3])
            elif line.startswith("N "):
                never.add(line[2:].rstrip("\n"))
    return ran, never


def split_file(text, eol):
    """A player file's lines as ('text', lines) runs and ('fn', fN, name-line, lines) functions."""
    parts, cur, depth, fn = [], None, 0, None
    plain = []
    for ln in text.split(eol):
        if cur is None:
            m = SIG.match(ln)
            if not m:
                plain.append(ln)
                continue
            if plain:
                parts.append(("text", plain))
                plain = []
            cur, fn, depth = [], int(m.group(3)), 0
        cur.append(ln)
        depth += ln.count("{") - ln.count("}")
        if depth == 0:
            parts.append(("fn", fn, cur))
            cur = None
    if cur is not None:
        raise SystemExit("paging: a function without its end (f%d)" % fn)
    if plain:
        parts.append(("text", plain))
    return parts


def split_paged(cdir, ran_list, names, keep_names=(), group_bytes=GROUP_BYTES, min_bytes=MIN_BYTES, seed=None):
    """Moves the never-run functions to cdir/paged/. names: fN -> method name (build_managed.function_names)."""
    ran, never = read_list(ran_list)
    pdir = os.path.join(cdir, "paged")
    if os.path.isdir(pdir):
        for f in os.listdir(pdir):
            os.remove(os.path.join(pdir, f))
    else:
        os.makedirs(pdir)
    keep = set(keep_names)
    files = sorted(f for f in os.listdir(cdir) if re.match(r"m6_player\.s\d+(_cold)?\.c$", f))
    paged = {}          # fN -> body text (eol-joined)
    resident_refs = set()
    eol = "\n"
    n_fn = n_new = n_small = n_ran = 0
    bytes_paged = bytes_kept = 0
    for name in files:
        path = os.path.join(cdir, name)
        with open(path, "rb") as f:
            text = f.read().decode("utf-8")
        eol = "\r\n" if "\r\n" in text else "\n"
        out = []
        for part in split_file(text, eol):
            if part[0] == "text":
                out.extend(part[1])
                for ln in part[1]:
                    resident_refs.update(int(x) for x in REF.findall(ln))
                continue
            _, fn, lines = part
            n_fn += 1
            body = eol.join(lines)
            method = names.get("f%d" % fn)
            est = len(body) * PPC_PER_C
            if method is None or method not in never or method in keep:
                if method is not None and method not in ran and method not in never:
                    n_new += 1
                else:
                    n_ran += 1
                why = None
            elif est < min_bytes:
                n_small += 1
                why = None
            else:
                why = "page"
            if why:
                paged[fn] = body
                bytes_paged += est
            else:
                out.extend(lines)
                bytes_kept += est
                resident_refs.update(int(x) for x in REF.findall(body))
        with open(path, "wb") as f:
            f.write(eol.join(out).encode("utf-8"))
    # the player's other files (the table, the exports, the import stubs) are resident too
    for name in os.listdir(cdir):
        if name.endswith(".c") and not re.match(r"m6_player\.s\d+(_cold)?\.c$", name):
            with open(os.path.join(cdir, name), "rb") as f:
                resident_refs.update(int(x) for x in REF.findall(f.read().decode("utf-8", "replace")))

    # groups: by method name (a type's methods together), up to group_bytes of estimated code each
    order = sorted(paged, key=lambda fn: names.get("f%d" % fn, ""))
    groups, cur, cur_bytes = [], [], 0
    for fn in order:
        est = len(paged[fn]) * PPC_PER_C
        if cur and cur_bytes + est > group_bytes:
            groups.append(cur)
            cur, cur_bytes = [], 0
        cur.append(fn)
        cur_bytes += est
    if cur:
        groups.append(cur)
    if len(groups) > 32767:
        raise SystemExit("paging: %d groups, more than a thunk's li can name" % len(groups))
    group_of = {fn: g for g, fns in enumerate(groups) for fn in fns}

    # which paged functions need a stub: called or named outside their own group
    needs = set(fn for fn in resident_refs if fn in group_of)
    group_refs = []
    for g, fns in enumerate(groups):
        refs = set()
        for fn in fns:
            refs.update(int(x) for x in REF.findall(paged[fn]))
        group_refs.append(refs)
        for r in refs:
            if r in group_of and group_of[r] != g:
                needs.add(r)
    slots = sorted(needs)
    slot_of = {fn: k for k, fn in enumerate(slots)}

    # the header the groups include: player.h without its function declarations (each group names its own)
    with open(os.path.join(cdir, "player.h"), "rb") as f:
        htext = f.read().decode("utf-8")
    heol = "\r\n" if "\r\n" in htext else "\n"
    protos = {}
    hout = []
    for ln in htext.split(heol):
        m = PROTO.match(ln)
        if m:
            protos[int(m.group(1))] = ln
        else:
            hout.append(ln)
    with open(os.path.join(pdir, "player_paged.h"), "wb") as f:
        f.write(heol.join(hout).encode("utf-8"))

    build_id = (seed if seed is not None else random.SystemRandom().getrandbits(32)) & 0xFFFFFFFF
    for g, fns in enumerate(groups):
        decl = sorted(r for r in group_refs[g] | set(fns) if r in protos)
        text = ["#include \"w2c2_base.h\"", "", "#include \"player_paged.h\"", ""]
        text += [protos[r] for r in decl]
        text.append("")
        for fn in fns:
            text.append(paged[fn])
        with open(os.path.join(pdir, "g%05d.c" % g), "wb") as f:
            f.write("\n".join(text).replace("\r\n", "\n").encode("utf-8"))

    # the stubs, slots and thunks the XEX keeps (console/xsdk/paging_entry.S has the thunks' target)
    s = []
    s.append("/* The paged functions' stubs, slots and group thunks (tools/paging.py; console/xsdk/paging.c). */")
    s.append("\t.macro STUB name, n")
    s.append("\t.globl \\name")
    s.append("\t.type \\name,@function")
    s.append("\\name:")
    s.append("\tlis 12,(ch360_page_slots+4*\\n)@ha")
    s.append("\tlwzu 11,(ch360_page_slots+4*\\n)@l(12)")
    s.append("\tmtctr 11")
    s.append("\tbctr")
    s.append("\t.size \\name,16")
    s.append("\t.endm")
    s.append("\t.section .text.ch360_page_stubs,\"ax\",@progbits")
    s.append("\t.align 4")
    for fn in slots:
        s.append("\tSTUB f%d, %d" % (fn, slot_of[fn]))
    s.append("\t.section .text.ch360_page_thunks,\"ax\",@progbits")
    s.append("\t.align 4")
    s.append("\t.globl ch360_page_thunks")
    s.append("ch360_page_thunks:")
    for g in range(len(groups)):
        s.append("\tli 0,%d" % g)
        s.append("\tb ch360_page_fault")
    s.append("\t.section .data.ch360_page_slots,\"aw\",@progbits")
    s.append("\t.align 4")
    s.append("\t.globl ch360_page_slots")
    s.append("ch360_page_slots:")
    for fn in slots:
        s.append("\t.long ch360_page_thunks+%d" % (8 * group_of[fn]))
    s.append("\t.section .rodata.ch360_page_info,\"a\",@progbits")
    s.append("\t.align 2")
    s.append("\t.globl ch360_page_build")
    s.append("ch360_page_build:")
    s.append("\t.long 0x%08x" % build_id)
    s.append("\t.globl ch360_page_slot_count")
    s.append("ch360_page_slot_count:")
    s.append("\t.long %d" % len(slots))
    s.append("\t.globl ch360_page_group_count")
    s.append("ch360_page_group_count:")
    s.append("\t.long %d" % len(groups))
    s.append("")
    with open(os.path.join(pdir, "stubs.S"), "wb") as f:
        f.write("\n".join(s).encode("utf-8"))

    # the packer's list: the build, then each group's functions with their slots (-1: none)
    with open(os.path.join(pdir, "paged.txt"), "w", encoding="utf-8") as f:
        f.write("build %08x slots %d groups %d\n" % (build_id, len(slots), len(groups)))
        for g, fns in enumerate(groups):
            f.write("g %d %s\n" % (g, " ".join("f%d:%d" % (fn, slot_of.get(fn, -1)) for fn in fns)))
    # each group's method names (gzip), kept per build (console/xsdk/build.sh: work/maps/paged_<build>.txt.gz) so
    # the console's CODEPAGE lines name what ran there (tools/coverage.py --console-log -> work/managed/console_ran.txt)
    import gzip
    with gzip.open(os.path.join(pdir, "names.txt.gz"), "wt", encoding="utf-8", newline="\n") as f:
        f.write("build %08x\n" % build_id)
        for g, fns in enumerate(groups):
            f.write("g %d\n" % g)
            for fn in fns:
                f.write("%s\n" % names.get("f%d" % fn, "f%d" % fn))
    print("paging: %d of %d functions paged (~%.1f MB of console code) in %d groups, %d stubs (%.1f MB with their "
          "slots); resident ~%.1f MB: %d that ran, %d new since the list, %d too small" % (
              len(paged), n_fn, bytes_paged / 1048576, len(groups), len(slots), len(slots) * 20 / 1048576,
              bytes_kept / 1048576, n_ran, n_new, n_small))
    return len(paged)
