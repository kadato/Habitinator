#!/usr/bin/env python3
"""Print a VSTest filter for one shard of a test assembly.

Usage:
    shard-tests.py <test.dll> <shard> <shard-count> [--exclude SUBSTRING ...]

Lists the tests with `dotnet vstest --ListTests`, assigns test methods to shards by
test-case count, and prints a --TestCaseFilter expression for the requested shard
(1-based). Methods from one class go to different shards when possible because
xUnit runs the tests in a class one at a time.
"""

import argparse
import subprocess
from collections import Counter


def list_methods(dll):
    output = subprocess.check_output(
        ["dotnet", "vstest", dll, "--ListTests"], text=True
    )
    counts = Counter()
    for line in output.splitlines():
        if not line.startswith("    "):
            continue
        name = line.strip()
        if "(" in name:
            name = name.split("(", 1)[0]
        if name and "." in name:
            counts[name] += 1
    return counts


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dll")
    parser.add_argument("shard", type=int)
    parser.add_argument("count", type=int)
    parser.add_argument("--exclude", action="append", default=[])
    args = parser.parse_args()
    if not 1 <= args.shard <= args.count:
        parser.error("shard must be between 1 and count")

    methods = {
        name: weight
        for name, weight in list_methods(args.dll).items()
        if not any(part in name for part in args.exclude)
    }
    if not methods:
        raise SystemExit("no tests found")

    loads = [0] * args.count
    classes = [set() for _ in range(args.count)]
    assigned = [[] for _ in range(args.count)]

    def sort_key(name):
        class_name = name.rpartition(".")[0]
        return (-methods[name], class_name, name)

    for name in sorted(methods, key=sort_key):
        class_name = name.rpartition(".")[0]
        candidates = [i for i in range(args.count) if class_name not in classes[i]]
        if not candidates:
            candidates = list(range(args.count))
        shard = min(candidates, key=lambda i: (loads[i], len(assigned[i]), i))
        loads[shard] += methods[name]
        classes[shard].add(class_name)
        assigned[shard].append(name)

    chosen = sorted(assigned[args.shard - 1])
    if chosen:
        print("|".join(f"FullyQualifiedName={name}" for name in chosen))


if __name__ == "__main__":
    main()
