#!/usr/bin/env bash
# Shows what the memory of a running client is made of (Linux), and compares the steps of a scenario.
#
# Usage: ./memory.sh                        the running client
#        ./memory.sh --pid 1234             another process
#        ./memory.sh --step idle            the same, and records it as a step of the scenario
#        ./memory.sh --report               the recorded steps side by side
#        ./memory.sh --file steps.jsonl     where the steps are kept (default: flowrate-memory.jsonl in the
#                                           current directory)
#
# The scenario: start, idle for 5 min, chat with media, call, watched screen, idle again. What matters
# is whether the memory comes back after a step.
#
# The .NET heap and the malloc arenas are told apart by their shape, as the kernel does not name them:
# the heap is the large reserved range, an arena a 64 MB aligned piece. In a JIT build the heap also
# takes in memory of the runtime that lies next to it.
set -euo pipefail
command -v python3 >/dev/null || { echo "error: python3 is not installed" >&2; exit 1; }
[[ -r /proc/self/smaps ]] || { echo "error: only Linux has /proc/<pid>/smaps" >&2; exit 1; }
case "${1:-}" in -h|--help) sed -n '2,16p' "$(readlink -f "$0")"; exit 0 ;; esac

exec python3 - "$@" <<'PY'
import argparse, glob, json, os, re, sys, time

HEADER = re.compile(r"^([0-9a-f]+)-([0-9a-f]+) (\S+) \S+ \S+ (\d+) *(.*)$")
ARENA = 64 << 20
GC_RESERVE = 1 << 30
GUARD = 4096
GROUPS = ["total", ".NET heap", "malloc arenas", "brk", "stacks", "other anonymous",
          "files: FlowRate", "files: Mesa, LLVM", "files: other", "GPU mappings", "shared memory"]


def find_client():
    pids = []
    for path in glob.glob("/proc/[0-9]*/comm"):
        try:
            with open(path) as file:
                if file.read().strip() == "FlowRate":
                    pids.append(int(path.split("/")[2]))
        except OSError:
            pass
    if not pids:
        sys.exit("error: the client is not running (give --pid)")
    if len(pids) > 1:
        sys.exit("error: several clients are running, give --pid: " + " ".join(map(str, sorted(pids))))
    return pids[0]


def read_maps(pid):
    maps = []
    try:
        with open(f"/proc/{pid}/smaps") as file:
            for line in file:
                if match := HEADER.match(line):
                    maps.append({"start": int(match[1], 16), "end": int(match[2], 16), "perms": match[3],
                                 "name": match[5], "pss": 0, "swap": 0})
                elif line.startswith("Pss:"):
                    maps[-1]["pss"] = int(line.split()[1])
                elif line.startswith("SwapPss:"):
                    maps[-1]["swap"] = int(line.split()[1])
    except OSError as error:
        sys.exit(f"error: {error}")
    return maps


def group_of_file(name):
    base = os.path.basename(name.removesuffix(" (deleted)"))
    if name.startswith(("/dev/dri", "/dev/nvidia", "/dmabuf")) or "anon_inode:" in name:
        return "GPU mappings"
    if name.startswith(("/memfd:doublemapper", "/memfd:", "/dev/shm", "/SYSV", "/dev/zero")):
        return "shared memory"
    if re.search(r"LLVM|gallium|mesa|libGL|libEGL|radeonsi|_dri\.so|libvulkan|libdrm|nvidia", base, re.I):
        return "files: Mesa, LLVM"
    if base.startswith("FlowRate"):
        return "files: FlowRate"
    return "files: other"


def is_anonymous(entry):
    return entry["name"] == "" or entry["name"].startswith("[anon")


def classify(maps):
    """Sets the group of every mapping; the anonymous ones by the contiguous run they are in."""
    index = 0
    while index < len(maps):
        entry = maps[index]
        if not is_anonymous(entry):
            if entry["name"] == "[heap]":
                entry["group"] = "brk"
            elif entry["name"].startswith("[stack"):
                entry["group"] = "stacks"
            else:
                entry["group"] = group_of_file(entry["name"]) if entry["name"].startswith(("/", "anon_inode")) \
                    else "other anonymous"
            index += 1
            continue

        end = index
        while end + 1 < len(maps) and is_anonymous(maps[end + 1]) and maps[end + 1]["start"] == maps[end]["end"]:
            end += 1
        classify_run(maps[index:end + 1])
        index = end + 1


def classify_run(run):
    # The .NET heap reserves far more than anything else does, and can touch arenas and stacks
    is_heap = any(e["perms"].startswith("---") and e["end"] - e["start"] >= GC_RESERVE for e in run)

    for entry in run:
        entry["group"] = ".NET heap" if is_heap else "other anonymous"

    for entry, following in zip(run, run[1:] + [None]):
        # An arena: 64 MB aligned, in use at first and reserved up to 64 MB
        if entry["start"] % ARENA == 0 and entry["perms"].startswith("rw"):
            end = entry["start"] + ARENA
            if following is not None and following["perms"].startswith("---") and following["end"] == end or \
                    entry["end"] == end and not is_heap:
                entry["group"] = "malloc arenas"

        # A stack of a thread: right above its guard page
        if following is not None and entry["perms"].startswith("---") and \
                entry["end"] - entry["start"] == GUARD and following["perms"].startswith("rw") and \
                128 << 10 <= following["end"] - following["start"] <= 16 << 20:
            following["group"] = "stacks"


def status(pid):
    with open(f"/proc/{pid}/status") as file:
        values = dict(line.rstrip("\n").split(":", 1) for line in file if ":" in line)
    return {"rss": int(values["VmRSS"].split()[0]), "threads": int(values["Threads"])}


def gpu_memory(pid):
    """Video memory the kernel counts to the process, by kind, each client once, in KB."""
    clients = {}
    for path in glob.glob(f"/proc/{pid}/fdinfo/*"):
        try:
            with open(path) as file:
                values = dict(line.rstrip("\n").split(":", 1) for line in file if ":" in line)
        except OSError:
            continue
        if "drm-client-id" in values:
            clients[(values.get("drm-pdev"), values["drm-client-id"].strip())] = values
    units = {"": 1 / 1024, "KiB": 1, "MiB": 1024}
    total = {}
    for values in clients.values():
        for key, value in values.items():
            kind = next((key.removeprefix(prefix) for prefix in ("drm-resident-", "drm-memory-")
                         if key.startswith(prefix)), None)
            if kind is None or (key.startswith("drm-memory-") and f"drm-resident-{kind}" in values):
                continue
            number, _, unit = value.strip().partition(" ")
            total[kind] = total.get(kind, 0) + int(number) * units.get(unit.strip(), 1)
    return {kind: kb for kind, kb in total.items() if kb >= 1}


def measure(pid):
    maps = read_maps(pid)
    classify(maps)
    groups = dict.fromkeys(GROUPS, 0)
    for entry in maps:
        groups[entry["group"]] += entry["pss"]
        groups["total"] += entry["pss"]
    arenas = sum(1 for e in maps if e["group"] == "malloc arenas" and e["start"] % ARENA == 0)
    return {"time": time.strftime("%Y-%m-%d %H:%M:%S"), "pid": pid, **status(pid), "arenas": arenas,
            "swap": sum(e["swap"] for e in maps), "groups": groups, "gpu": gpu_memory(pid)}


def rows(step):
    yield from ((name, step["groups"][name] / 1024) for name in GROUPS)
    yield "swap", step["swap"] / 1024
    yield "RSS", step["rss"] / 1024
    yield from ((f"GPU {kind}", kb / 1024) for kind, kb in sorted(step["gpu"].items()))
    yield "threads", step["threads"]
    yield "arenas (count)", step["arenas"]


def show(steps):
    names = list(dict.fromkeys(name for step in steps for name, _ in rows(step)))
    tables = [dict(rows(step)) for step in steps]
    titles = [step.get("step") or f"pid {step['pid']}" for step in steps]
    widths = [max(len(title), 8) for title in titles]
    print(f"{'PSS, MB':20}" + "".join(f"  {title:>{width}}" for title, width in zip(titles, widths)))
    for name in names:
        print(f"{name:20}" + "".join(
            f"  {table.get(name, 0):>{width}.0f}" for table, width in zip(tables, widths)))


parser = argparse.ArgumentParser(prog="memory.sh")
parser.add_argument("--pid", type=int)
parser.add_argument("--step")
parser.add_argument("--report", action="store_true")
parser.add_argument("--file", default="flowrate-memory.jsonl")
options = parser.parse_args()

if options.report:
    try:
        with open(options.file) as file:
            recorded = [json.loads(line) for line in file if line.strip()]
    except OSError as error:
        sys.exit(f"error: {error}")
    show(recorded) if recorded else sys.exit("error: no steps recorded")
else:
    result = measure(options.pid or find_client())
    if options.step:
        result["step"] = options.step
        with open(options.file, "a") as file:
            file.write(json.dumps(result) + "\n")
    show([result])
PY
