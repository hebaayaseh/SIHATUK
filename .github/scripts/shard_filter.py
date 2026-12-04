"""Prints a `dotnet test --filter` expression for one shard of the test classes.
usage: shard_filter.py <shard-index> <shard-count> <source-root> [extra-filter]
Classes are found by scanning the sources, so a new test class is picked up without touching the workflow."""
import re, sys
from pathlib import Path

shard, count, root = int(sys.argv[1]), int(sys.argv[2]), Path(sys.argv[3])
extra = sys.argv[4] if len(sys.argv) > 4 else ""

names = set()
for f in root.rglob("*.cs"):
    if "/obj/" in f.as_posix() or "/bin/" in f.as_posix():
        continue
    text = f.read_text(encoding="utf-8-sig", errors="ignore")
    if not re.search(r"\[(Fact|Theory)", text):
        continue
    m = re.search(r"(?m)^\s*namespace\s+([\w.]+)", text)
    if not m:
        continue
    for c in re.finditer(r"(?m)^\s*public\s+(?:sealed\s+|partial\s+)*class\s+(\w+)", text):
        names.add(f"{m.group(1)}.{c.group(1)}")

ordered = sorted(names)
mine = [n for i, n in enumerate(ordered) if i % count == shard]
if not mine:
    sys.exit("no classes for this shard")
flt = "(" + "|".join(f"FullyQualifiedName~{n}." for n in mine) + ")"
if extra:
    flt += "&" + extra
print(flt)
sys.stderr.write(f"shard {shard}/{count}: {len(mine)} of {len(ordered)} classes\n")
