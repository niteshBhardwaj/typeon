"""Build the bundled word list from the pinned upstream SCOWL archive."""
import hashlib
from pathlib import Path
import re
import sys
import tarfile

VERSION = "2020.12.07"
ARCHIVE_SHA256 = "5587667caa20c4891390c2d42dbb4d5c4c3f41bee77af1457ece3ba23fb859cc"
LIST = re.compile(r"(english|american|british|british_z|canadian|australian|variant_1)-(words|contractions)\.(\d+)")
WORD = re.compile(r"[a-z]+(?:'[a-z]+)*")

archive = Path(sys.argv[1])
assert hashlib.sha256(archive.read_bytes()).hexdigest() == ARCHIVE_SHA256
destination = Path(__file__).parent
tiers = {}
regions = {}
region_bits = {"american": 1, "british": 2 | 16, "british_z": 2 | 16,
               "canadian": 4, "australian": 8, "english": 31, "variant_1": 31}
with tarfile.open(archive, "r:gz") as source:
    notice = source.extractfile(f"scowl-{VERSION}/Copyright").read()
    for item in source:
        if not item.name.startswith(f"scowl-{VERSION}/final/") or not item.isfile():
            continue
        if (match := LIST.fullmatch(Path(item.name).name)) is None:
            continue
        tier = int(match.group(3))
        if tier > 70:
            continue
        for word in source.extractfile(item).read().decode("latin-1").splitlines():
            if not WORD.fullmatch(word):
                continue
            region = match.group(1)
            ranked_tier = tier + (5 if region not in {"english", "american"} else 0)
            tiers[word] = min(ranked_tier, tiers.get(word, ranked_tier))
            regions[word] = regions.get(word, 0) | region_bits[region]

(destination / "scowl-license.txt").write_bytes(notice)
with (destination / "english.tsv").open("w", encoding="ascii", newline="\n") as output:
    for word, tier in sorted(tiers.items()):
        output.write(f"{word}\t{tier}\n")
(destination / "regions.bin").write_bytes(bytes(regions[word] for word in sorted(tiers)))
print(f"{len(tiers):,} word forms")
