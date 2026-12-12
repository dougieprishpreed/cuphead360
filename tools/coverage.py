"""What host_native_cov's runs executed (tools/build_console.py --coverage; CH360_COVERAGE_OUT), as the list code
paging reads (tools/paging.py): every translated function by name, ran or never ran. From cult360's, 2026-12-12.

  python tools/coverage.py work/cov/*.bin [--map work/maps/<crc>.map] [--out work/managed/ran_functions.txt]
  python tools/coverage.py --console-log work/console/hw57/cuphead360.txt   (only adds to console_ran.txt)

Several files are merged (a function run in any counts as run). The console's own loads of paged code
(work/managed/console_ran.txt, from its logs' CODEPAGE lines: --console-log, by the groups' names the XEX build kept
in work/maps/paged_<build>.txt.gz) count as run too, so code the PC's runs never reached but a console play did stays
in the next build's XEX.

The list: "R <calls> <first frame> <name>" for a function that ran, "N <name>" for one that didn't. Names stay with a
method across builds where its number (fN) does not. The run must be of the C the names come from (build_managed's
LINKMAP and work/managed/c/player.h): the coverage host is built from that C.
"""
import argparse
import glob
import os
import re
import struct
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "tools"))
CONSOLE_RAN = os.path.join(ROOT, "work", "managed", "console_ran.txt")


def read_cov(paths):
    calls, first = {}, {}
    for p in paths:
        data = open(p, "rb").read()
        n = len(data) // 8
        vals = struct.unpack("<%dI" % (2 * n), data[:8 * n])
        for i in range(n):
            c = vals[2 * i]
            if c:
                calls[i] = calls.get(i, 0) + c
                fr = vals[2 * i + 1]
                first[i] = min(first.get(i, fr), fr)
    return calls, first


def map_sizes(path):
    """fN -> bytes of its console code, from the GNU ld map: each symbol's address to the next symbol or input
    section start in .text."""
    sym = re.compile(r"^ {16}0x([0-9a-f]{8,16})\s+(\S+)\s*$")
    sec = re.compile(r"^ \.text\S*\s+0x([0-9a-f]{8,16})\s+0x([0-9a-f]+)")
    marks = []
    text_lo = text_hi = None
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            if text_lo is None:
                m = re.match(r"^\.text\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)", line)
                if m:
                    text_lo = int(m.group(1), 16)
                    text_hi = text_lo + int(m.group(2), 16)
                continue
            m = sym.match(line)
            if m:
                ad = int(m.group(1), 16)
                if text_lo <= ad < text_hi:
                    marks.append((ad, m.group(2)))
                continue
            m = sec.match(line)
            if m:
                ad = int(m.group(1), 16)
                if text_lo <= ad < text_hi:
                    marks.append((ad, ""))
                    marks.append((ad + int(m.group(2), 16), ""))
            elif line.startswith(".") and not line.startswith(".text"):
                if marks:
                    break
    marks.sort()
    sizes = {}
    for (ad, name), (nx, _) in zip(marks, marks[1:]):
        if name and re.match(r"^f\d+$", name):
            sizes[int(name[1:])] = nx - ad
    return sizes


def console_ran():
    out = set()
    if os.path.exists(CONSOLE_RAN):
        with open(CONSOLE_RAN, encoding="utf-8") as f:
            for line in f:
                line = line.rstrip("\n")
                if line and not line.startswith("#"):
                    out.add(line)
    return out


def add_console_log(path):
    """The groups a console log's CODEPAGE lines loaded, by name, added to console_ran.txt. Returns (groups, names
    added)."""
    import gzip
    build, groups = None, set()
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            m = re.search(r"paging: build ([0-9a-f]{8}),", line)
            if m:
                build = m.group(1)
            m = re.match(r"CODEPAGE group (\d+) ", line)
            if m:
                groups.add(int(m.group(1)))
    if not groups:
        return 0, 0
    if build is None:
        sys.exit("%s: CODEPAGE lines but no \"paging: build\" line" % path)
    gz = os.path.join(ROOT, "work", "maps", "paged_%s.txt.gz" % build)
    if not os.path.exists(gz):
        sys.exit("%s: no %s (console/xsdk/build.sh keeps each build's)" % (path, gz))
    want, g = set(), None
    with gzip.open(gz, "rt", encoding="utf-8") as f:
        for line in f:
            line = line.rstrip("\n")
            if line.startswith("g "):
                g = int(line[2:])
            elif g in groups and not line.startswith("build "):
                want.add(line)
    have = console_ran()
    new = sorted(want - have)
    if new:
        with open(CONSOLE_RAN, "a", encoding="utf-8", newline="\n") as f:
            if not have:
                f.write("# methods the console paged in (tools/coverage.py --console-log): kept in the next build's XEX\n")
            for n in new:
                f.write(n + "\n")
    return len(groups), len(new)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cov", nargs="*")
    ap.add_argument("--console-log", action="append", default=[],
                    help="a console log (cuphead360.txt): the groups its CODEPAGE lines loaded join console_ran.txt")
    ap.add_argument("--map", help="an XEX link map of the same C (work/maps/<crc>.map): sizes for the summary")
    ap.add_argument("--out")
    a = ap.parse_args()
    for log in a.console_log:
        g, n = add_console_log(log)
        print("%s: %d groups paged in, %d methods new to %s" % (log, g, n, os.path.relpath(CONSOLE_RAN, ROOT)))
    if not a.cov:
        return
    paths = []
    for p in a.cov:
        paths += sorted(glob.glob(p)) or [p]
    calls, first = read_cov(paths)
    from build_managed import function_names, LINKMAP
    names = function_names(LINKMAP, os.path.join(ROOT, "work", "managed", "c", "player.h"))
    fns = sorted(int(k[1:]) for k in names)
    by_name = dict((names["f%d" % f], f) for f in fns)
    extra = set(n for n in console_ran() if n in by_name and by_name[n] not in calls)
    ran = [f for f in fns if f in calls]
    print("%d coverage files; functions %d: ran %d, the console's loads add %d, never ran %d" % (
        len(paths), len(fns), len(ran), len(extra), len(fns) - len(ran) - len(extra)))
    if a.map:
        sizes = map_sizes(a.map)
        total = sum(sizes.get(f, 0) for f in fns)
        rb = sum(sizes.get(f, 0) for f in fns if f in calls or names["f%d" % f] in extra)
        print("console code (%s): %.1f MB in all, %.1f MB ran (%.1f%%), %.1f MB never ran" % (
            os.path.basename(a.map), total / 1048576, rb / 1048576, 100.0 * rb / max(1, total), (total - rb) / 1048576))
        marks = [0, 600, 1800, 3600, 7200, 14400, 1 << 30]
        for lo, hi in zip(marks, marks[1:]):
            fs = [f for f, fr in first.items() if lo <= fr < hi]
            if fs:
                print("  first run in frames %d-%d: %d functions, %.1f MB" % (lo, hi - 1, len(fs), sum(sizes.get(f, 0) for f in fs) / 1048576))
    if a.out:
        with open(a.out, "w", encoding="utf-8", newline="\n") as f:
            f.write("# host_native_cov runs (tools/coverage.py) and the console's CODEPAGE loads: every function of the build, by name;\n")
            f.write("# R <calls> <first frame> <name>: ran; N <name>: never ran. The C stage pages the N ones (tools/paging.py).\n")
            for fn in fns:
                n = names["f%d" % fn]
                if fn in calls:
                    f.write("R %d %d %s\n" % (calls[fn], first[fn], n))
                elif n in extra:
                    f.write("R 0 -1 %s\n" % n)
                else:
                    f.write("N %s\n" % n)
        print("wrote", a.out)


if __name__ == "__main__":
    main()
