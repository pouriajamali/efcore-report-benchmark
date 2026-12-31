"""Rebuild per-customer expectations and read each actual plan. Standard library only."""
import csv
import hashlib
import json
import math
import statistics
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path

NS = "{http://schemas.microsoft.com/sqlserver/2004/07/showplan}"
MODES = ("MultipleParameters", "Parameter", "Constant")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def expected():
    # Generate by sale number rather than by customer ranges in the C# oracle.
    counts, totals = Counter(), Counter()
    for i in range(1_000_000):
        customer = 1 + i // 9000 if i < 900_000 else 101 + (i - 900_000) // 10
        if i % 10:
            counts[customer] += 1
            totals[customer] += 100 + (37 * i + 17) % 1_000_000
    require(len(counts) == 10100 and sum(counts.values()) == 900000, "generator")
    result = {}
    for band, start in (("small", 101), ("large", 1)):
        for size in (1, 5, 50):
            ids = range(start, start + size)
            text = ";".join(f"{i}:{counts[i]}:{totals[i]}" for i in ids)
            for mode in MODES:
                result[f"{band}_{size}_{mode}"] = (
                    size, sum(counts[i] for i in ids), sum(totals[i] for i in ids),
                    hashlib.sha256(text.encode("ascii")).hexdigest())
    return result


def plan(root, item, oracle):
    name = item["Name"]
    band, size, mode = name.split("_")
    require((item["Band"], item["Size"], item["Mode"]) == (band, int(size), mode), name)
    require(item["File"] == name + ".sqlplan", name)
    tree = ET.parse(root / item["File"])
    nodes = list(tree.iter(NS + "RelOp"))
    require(Counter(n.attrib["PhysicalOp"] for n in nodes) == item["Operators"], name + " operators")
    access, = [node for node in nodes if any(o.get("Table") == "[Sales]"
               for o in node.findall(f"{NS}IndexScan/{NS}Object"))]
    counters = access.findall(f"{NS}RunTimeInformation/{NS}RunTimeCountersPerThread")
    require(counters and access.get("PhysicalOp") == item["Access"], name + " access")
    require(float(access.attrib["EstimateRows"]) == item["EstimatedRowsPerExecution"], name + " estimate")
    require(sum(int(x.attrib["ActualExecutions"]) for x in counters) == item["Executions"] > 0, name + " loops")
    require(sum(int(x.attrib["ActualRows"]) for x in counters) == item["ActualRows"] > 0, name + " rows")
    require(item["ResultSha256"] == oracle[name][-1], name + " diagnostic output")
    n = item["ParameterCount"]
    require(n == 0 if mode == "Constant" else n == 1 if mode == "Parameter" else n >= int(size), name + " SQL")


def verify(root):
    data = json.loads((root / "skew.json").read_text(encoding="utf8"))
    require((data["Version"], data["Sales"], data["Customers"], data["Paid"]) ==
            ("0.2.0", 1000000, 10100, 900000), "seed metadata")
    oracle = expected()
    times = defaultdict(dict)
    for row in data["Samples"]:
        name = row["Name"]
        position = row["Round"], row["Iteration"]
        require(position not in times[name], "repeated sample " + name)
        require(math.isfinite(row["Ms"]) and row["Ms"] >= 0, "invalid time")
        times[name][position] = row["Ms"]
        require(tuple(row[k] for k in ("Groups", "PaidCount", "Total", "ResultSha256"))
                == oracle[name], "wrong customer result " + name)
    require(set(times) == set(oracle), "incomplete case coverage")
    for section in ("Summary", "Plans"):
        require(Counter(row["Name"] for row in data[section]) == Counter(oracle.keys()), section)
    for p in data["Plans"]:
        plan(root, p, oracle)
    comparisons = []
    for summary in data["Summary"]:
        name = summary["Name"]
        require(set(times[name]) == {(r, i) for r in range(1, 4) for i in range(10)}, name)
        t = sorted(times[name].values())
        require((summary["N"], summary["MinMs"], summary["MedianMs"], summary["P95Ms"], summary["MaxMs"])
                == (30, t[0], statistics.median(t), t[math.ceil(.95 * len(t))-1], t[-1]), name + " distribution")
        p = next(p for p in data["Plans"] if p["Name"] == name)
        comparisons.append({**summary, "PaidRows": oracle[name][1], "TotalMinor": oracle[name][2],
                            **{k: p[k] for k in ("Access", "EstimatedRowsPerExecution", "Executions", "ActualRows")}})
    return comparisons


if __name__ == "__main__":
    rows = verify(Path(sys.argv[1]))
    writer = csv.DictWriter(sys.stdout, fieldnames=rows[0].keys(), lineterminator="\n")
    writer.writeheader()
    writer.writerows(rows)
    print("PASS: 540 customer results, 18 distributions and 18 actual plans.", file=sys.stderr)
