"""Print a console run's blackbox.bin (console/xsdk/main.cpp, "the black box") in order, the newest record last.

The console writes 1024-byte records into a ring of 2048: one each 10 ms in its fast mode (a load's hold-ups, the 3 s
after a load, a save, the first 5 s of a stall), each 100 ms in the rest of a load and the 6 s after it, each second in
a stall past 5 s. After a freeze the last record is the console's state within 10 ms of it. Records marked "fast" or
"slow"; "write N ms" is what the record before cost the drive.

    python tools/blackbox.py work/console/hw58/blackbox.bin            # every record kept
    python tools/blackbox.py work/console/hw58/blackbox.bin --last 20  # the last 20
"""
import argparse
import re
import sys

RECORD = 1024


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("path", help="blackbox.bin copied off the USB drive")
    ap.add_argument("--last", type=int, default=0, help="only the last N records")
    args = ap.parse_args()
    data = open(args.path, "rb").read()
    records = []
    for at in range(0, len(data) - RECORD + 1, RECORD):
        text = data[at:at + RECORD].decode("latin-1").rstrip()
        m = re.match(r"BB (\d+) at (\d+) ms", text)
        if m:
            records.append((int(m.group(1)), text))
    if not records:
        print("no records (the black box never wrote one, or noblackbox.txt was beside the XEX)")
        return 1
    records.sort()
    first, last = records[0][0], records[-1][0]
    print(f"{len(records)} records kept, {first} to {last} ({last + 1} written)")
    gaps = [b[0] for a, b in zip(records, records[1:]) if b[0] != a[0] + 1]
    if gaps:
        print(f"(missing before records {gaps[:10]}: overwritten or never written)")
    shown = records[-args.last:] if args.last > 0 else records
    for _, text in shown:
        print(re.sub(r"[ ]{2,}\n", "\n", text))
        print()
    return 0


if __name__ == "__main__":
    sys.exit(main())
