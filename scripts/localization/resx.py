#!/usr/bin/env python3
"""Adds entries to a .resx file from a tab-separated list.

Usage:
    resx.py add <file.resx> <entries.tsv>

Each line is `key<TAB>value`. Blank lines and lines starting with # are skipped.
add merges the entries into the file and sorts them by key. An existing key keeps
its value unless you pass --overwrite.

    resx.py check <repo root>

check prints keys that a source file uses but the resource file lacks, and keys
that no source file uses. It also checks that every satellite holds the same
keys as the neutral file. It fails on names that differ only by case, because
resgen keeps one of them and a lookup for the other returns the key name.
"""

import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

HEADER = """<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype">
    <value>text/microsoft-resx</value>
  </resheader>
  <resheader name="version">
    <value>2.0</value>
  </resheader>
  <resheader name="reader">
    <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
  </resheader>
  <resheader name="writer">
    <value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
  </resheader>
</root>
"""


def read_entries(path):
    if not path.exists():
        return {}
    tree = ET.parse(path)
    entries = {}
    for data in tree.getroot().findall("data"):
        name = data.get("name")
        value = data.findtext("value")
        entries[name] = value if value is not None else ""
    return entries


def write_entries(path, entries):
    lines = [HEADER.replace("</root>\n", "").rstrip("\n")]
    for key in sorted(entries, key=lambda k: (k.lower(), k)):
        name = (
            key.replace("&", "&amp;")
            .replace("<", "&lt;")
            .replace(">", "&gt;")
            .replace('"', "&quot;")
        )
        value = (
            entries[key]
            .replace("&", "&amp;")
            .replace("<", "&lt;")
            .replace(">", "&gt;")
            .replace("\r\n", "\n")
        )
        lines.extend(
            [
                '  <data name="%s" xml:space="preserve">' % name,
                "    <value>%s</value>" % value,
                "  </data>",
            ]
        )
    lines.append("</root>")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def add(path, tsv, overwrite):
    entries = read_entries(path)
    added = 0
    for raw in Path(tsv).read_text(encoding="utf-8").splitlines():
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue
        if "\t" not in raw:
            raise SystemExit("line has no tab: %r" % raw)
        key, value = raw.split("\t", 1)
        key = key.rstrip("\r")
        value = value.replace("\\n", "\n")
        if key in entries and not overwrite:
            continue
        if key not in entries:
            added += 1
        entries[key] = value
    path.parent.mkdir(parents=True, exist_ok=True)
    write_entries(path, entries)
    print("%s: %d entries, %d added" % (path, len(entries), added))


REFERENCE = re.compile(
    r'\b(Common|Auth|Board|Dialogs|Settings|Ai|Stats|System)\[\s*"((?:[^"\\]|\\.)*)"'
)
RESX_GLOB = "*.resx"


def case_duplicates(entries):
    groups = {}
    for key in entries:
        groups.setdefault(key.casefold(), []).append(key)
    return [sorted(keys) for keys in groups.values() if len(keys) > 1]


def collect_references(src):
    references = {}
    for path in list(src.rglob("*.cs")) + list(src.rglob("*.razor")):
        if "/bin/" in str(path) or "/obj/" in str(path):
            continue
        text = path.read_text(encoding="utf-8", errors="ignore")
        for table, key in REFERENCE.findall(text):
            key = key.replace('\\"', '"').replace("\\\\", "\\")
            references.setdefault(table, {}).setdefault(key, set()).add(str(path))
    return references


def check_case_duplicates(localization_dir):
    failures = 0
    for resx in sorted(localization_dir.glob(RESX_GLOB)):
        for keys in case_duplicates(read_entries(resx)):
            failures += 1
            print(
                "case duplicate %s: %s"
                % (resx.name, ", ".join('"%s"' % key for key in keys))
            )
    return failures


def check_translations(resx, table, entries, cultures):
    failures = 0
    for culture in sorted(cultures):
        satellite = resx.parent / (table + "." + culture + ".resx")
        if not satellite.exists():
            failures += 1
            print("missing satellite %s[%s]" % (table, culture))
            continue
        translated = read_entries(satellite)
        for key in sorted(set(entries) - set(translated)):
            failures += 1
            print("untranslated %s[%s] %s" % (table, culture, key))
        for key in sorted(set(translated) - set(entries)):
            failures += 1
            print("stale key    %s[%s] %s" % (table, culture, key))
    return failures


def check_neutral_file(resx, references, cultures):
    table = resx.stem
    entries = read_entries(resx)
    used = references.get(table, {})
    missing = sorted(set(used) - set(entries))
    unused = sorted(set(entries) - set(used))
    failures = 0
    for key in missing:
        failures += 1
        print(
            'missing  %s["%s"]  (%s)' % (table, key, ", ".join(sorted(used[key])[:3]))
        )
    for key in unused:
        failures += 1
        print('unused   %s["%s"]' % (table, key))
    failures += check_translations(resx, table, entries, cultures)
    return failures


def check(root):
    root = Path(root)
    src = root / "src"
    references = collect_references(src)

    failures = 0
    tables = set()
    localization_dir = src / "App.Shared.RCL" / "Localization"
    neutral_files = sorted(
        f for f in localization_dir.glob(RESX_GLOB) if f.stem.count(".") == 0
    )
    cultures = {
        f.name[len(f.stem.split(".")[0]) + 1 : -len(".resx")]
        for f in localization_dir.glob(RESX_GLOB)
        if f.stem.count(".") > 0
    }
    failures += check_case_duplicates(localization_dir)
    for resx in neutral_files:
        tables.add(resx.stem)
        failures += check_neutral_file(resx, references, cultures)
    for table in sorted(set(references) - tables):
        failures += 1
        print("unknown table %s" % table)
    print("localization check: %d problem(s)" % failures)
    return 1 if failures else 0


if __name__ == "__main__":
    if len(sys.argv) >= 4 and sys.argv[1] == "add":
        add(Path(sys.argv[2]), sys.argv[3], "--overwrite" in sys.argv)
    elif len(sys.argv) == 3 and sys.argv[1] == "check":
        raise SystemExit(check(sys.argv[2]))
    else:
        raise SystemExit(__doc__)
