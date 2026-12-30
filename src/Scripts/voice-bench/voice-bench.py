#!/usr/bin/env python3
"""Measures how the voice survives a bad network.

Starts a coordinator and an SFU in a Docker network of their own, three test bots that all speak and listen, breaks
the network of one of them (or the link between the server and the SFU) and tells how long the voices were silent.
Needs Docker, the .NET SDK and FlowRate-Server next to this repository. See README.md.
"""
import argparse
import json
import os
import queue
import re
import shutil
import statistics
import subprocess
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path

HERE = Path(__file__).resolve().parent
CLIENT = HERE.parents[2]
GSTREAMER = CLIENT / "src/Client/Client.GStreamer/Build/artifacts/linux-x64/gstreamer"

TOOLS_IMAGE = "flowrate-voice-bench:local"
BOT_IMAGE = "mcr.microsoft.com/dotnet/aspnet:10.0"
WS_PORT, RTC_PORT, GRPC_PORT = 26666, 4433, 50051

# The last number of the address and the tone. The victim is the one whose network breaks, the witness stays on a
# clean one
BOTS = {"speaker": (21, 440), "victim": (22, 1000), "witness": (23, 1700)}
SERVER, SFU, MOVED = 10, 11, 32


def run(*command, check=True, **options):
    result = subprocess.run([str(part) for part in command], capture_output=True, text=True, **options)
    if check and result.returncode != 0:
        raise RuntimeError(f"{' '.join(map(str, command))}\n{result.stdout}{result.stderr}")
    return result.stdout


class Lane:
    """A server, an SFU and three bots in a network of their own; the lanes run scenarios side by side."""

    def __init__(self, number, server_repository, work):
        self.number, self.server_repository, self.work = number, server_repository, work
        self.network = f"voice-bench-{number}"
        self.project = f"frtest-{number}"
        self.server, self.sfu = f"{self.project}-server-1", f"{self.project}-mediasoup-1"

    def address(self, host):
        return f"10.77.{self.number}.{host}"

    def container(self, name):
        return f"{self.network}-{name}" if name in BOTS else name

    def inside(self, name, script):
        """Runs a shell script as root in the network of a container."""
        return run("docker", "run", "--rm", "--network", f"container:{self.container(name)}", "--cap-add",
                   "NET_ADMIN", TOOLS_IMAGE, "sh", "-ec", script)

    def compose(self, *command):
        environment = os.environ | {"PUBLIC_IP": self.address(SFU), "LANE": str(self.number)}
        return run("docker", "compose", "-p", self.project, "-f", self.server_repository / "docker-compose.yml",
                   "-f", HERE / "compose.yml", *command, env=environment)


@dataclass
class Scenario:
    code: str
    title: str
    # Breaks the network, waits, repairs it; returns when it broke and when it was whole again, in Unix ms
    act: object
    settle: int = 40
    bot_options: dict = field(default_factory=dict)


# --- What breaks ---

def rules(match, how):
    """The iptables rules that stop what matches, in both directions."""
    target = "REJECT --reject-with tcp-reset" if how == "reset" else "DROP"
    return [f"{chain} {part} -j {target}" for chain, part in match]


def port_of_remote(protocol, port):
    return [("OUTPUT", f"-p {protocol} --dport {port}"), ("INPUT", f"-p {protocol} --sport {port}")]


def outage(match, seconds, how="drop", of_server=False):
    lines = rules(match, how)

    def act(lane):
        out = lane.inside(lane.server if of_server else "victim", "\n".join(
            [f"iptables -I {line}" for line in lines] + ["date +%s%3N", f"sleep {seconds}"] +
            [f"iptables -D {line}" for line in lines] + ["date +%s%3N"]))
        broken, repaired = out.split()[-2:]
        return int(broken), int(repaired)
    return act


WS = port_of_remote("tcp", WS_PORT)
RTC = port_of_remote("udp", RTC_PORT) + port_of_remote("tcp", RTC_PORT)
GRPC = port_of_remote("tcp", GRPC_PORT)
EVERYTHING = [("OUTPUT", "! -o lo"), ("INPUT", "! -i lo")]


def move(lane):
    """The victim gets another address and loses the old one, as on a change from Wi-Fi to a cable."""
    old, new = lane.address(BOTS["victim"][0]), lane.address(MOVED)
    out = lane.inside("victim", f"""
        date +%s%3N
        ip addr add {new}/24 dev eth0
        ip addr del {old}/24 dev eth0
        ip addr show dev eth0 | grep -q {new} || ip addr add {new}/24 dev eth0
        ip route replace default via {lane.address(1)}
        date +%s%3N""")
    broken, repaired = out.split()[-2:]
    return int(broken), int(repaired)


def impair(direction, qdisc, seconds=40):
    """Spoils what the speaker sends (uplink) or what the SFU sends to the victim (downlink)."""
    def act(lane):
        if direction == "uplink":
            name, begin = "speaker", f"tc qdisc add dev eth0 root {qdisc}"
        else:
            name, begin = lane.sfu, "\n".join([
                "tc qdisc add dev eth0 root handle 1: prio bands 4 priomap 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0",
                f"tc qdisc add dev eth0 parent 1:4 {qdisc}",
                f"tc filter add dev eth0 parent 1: protocol ip u32 match ip dst {lane.address(BOTS['victim'][0])}/32 flowid 1:4"])
        out = lane.inside(name, f"{begin}\ndate +%s%3N\nsleep {seconds}\ntc qdisc del dev eth0 root\ndate +%s%3N")
        broken, repaired = out.split()[-2:]
        return int(broken), int(repaired)
    return act


def restart(kind, kill):
    def act(lane):
        name = getattr(lane, kind)
        broken = int(time.time() * 1000)
        run("docker", "kill", "--signal", "KILL", name) if kill else run("docker", "stop", name)
        run("docker", "start", name)
        return broken, int(time.time() * 1000)
    return act


def limited(rate):
    return f"tbf rate {rate} burst 4kb latency 300ms"


# The test picture of --screen is too light to fill a link
CAMERA = {"speaker": ["--camera-noise"], "victim": ["--watch"]}


def scenarios():
    yield Scenario("S0", "clean network", lambda lane: (int(time.time() * 1000), time.sleep(30) or int(time.time() * 1000)), 5)
    for how in ("drop", "reset"):
        for seconds in (3, 10, 30, 90):
            yield Scenario("S1", f"WebSocket {how} {seconds} s", outage(WS, seconds, how), 45)
    for how in ("drop", "reset"):
        for seconds in (3, 10, 30):
            yield Scenario("S2", f"gRPC {how} {seconds} s", outage(GRPC, seconds, how, of_server=True), 45)
    for seconds in (3, 10, 40):
        yield Scenario("S3", f"RTC drop {seconds} s", outage(RTC, seconds), 45)
    for seconds in (3, 10, 30):
        yield Scenario("S4", f"everything drop {seconds} s", outage(EVERYTHING, seconds), 60)
    yield Scenario("S5", "another address", move, 60)
    for direction in ("uplink", "downlink"):
        for loss in (5, 10, 20):
            yield Scenario("S6", f"{direction} loss {loss}%", impair(direction, f"netem loss {loss}%"), 5)
    for delay, jitter in ((50, 30), (150, 30), (150, 80)):
        yield Scenario("S7", f"downlink delay {delay} ms, jitter {jitter} ms",
                       impair("downlink", f"netem delay {delay}ms {jitter}ms distribution normal"), 5)
    for direction in ("uplink", "downlink"):
        for rate in ("256kbit", "1mbit"):
            yield Scenario("S8", f"{direction} {rate}, with a camera", impair(direction, limited(rate)), 5, CAMERA)
    yield Scenario("S9", "SFU killed", restart("sfu", kill=True), 60)
    yield Scenario("S9", "server restarted", restart("server", kill=False), 60)


# --- The bench ---

def start_bot(lane, name, folder, options):
    host, tone = BOTS[name]
    bot, state = lane.work / "bot", lane.work / f"lane{lane.number}" / name
    state.mkdir(parents=True, exist_ok=True)
    run("docker", "run", "-d", "--name", lane.container(name), "--network", lane.network, "--ip", lane.address(host),
        "--user", f"{os.getuid()}:{os.getgid()}", "--entrypoint", "dotnet",
        "-e", "HOME=/state", "-e", "XDG_DATA_HOME=/state", "-e", "XDG_CACHE_HOME=/state",
        "-e", "FLOWRATE_BOT_BUNDLED_GST=1",
        "-v", f"{bot}:/bot:ro", "-v", f"{GSTREAMER}:/bot/gstreamer:ro", "-v", f"{state}:/state", "-v", f"{folder}:/out",
        BOT_IMAGE, "/bot/Client.TestBot.dll", "--server", f"{lane.address(SERVER)}:{WS_PORT}", "--create-session", "Voice bench",
        "--tone", tone, "--verbose", "--voice-log", f"/out/{name}.jsonl", *options)


def stop_bots(lane, folder=None):
    names = [lane.container(name) for name in BOTS]
    if folder:
        run("docker", "stop", "--signal", "INT", "-t", "15", *names, check=False)
        for name in BOTS:
            log = subprocess.run(["docker", "logs", lane.container(name)], capture_output=True, text=True)
            (folder / f"{name}.log").write_text(log.stdout + log.stderr)
    run("docker", "rm", "-f", *names, check=False)


def read(path):
    events = []
    if path.exists():
        for line in path.read_text().splitlines():
            try:
                events.append(json.loads(line))
            except json.JSONDecodeError:
                pass  # the last line of a bot that was killed
    return events


def wait_until(ready, seconds, what):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if ready():
            return
        time.sleep(0.5)
    raise RuntimeError(f"{what} did not happen within {seconds} s")


def settle(folder, repaired, seconds):
    """Waits for the voices to come back: a while after both ways did, or to the end when nothing was ever lost."""
    def is_back(name):
        return any(event["event"] == "gap" and event["isOver"] and
                   repaired < event["from"] + event["ms"] < time.time() * 1000 - 10_000
                   for event in read(folder / f"{name}.jsonl"))

    end = time.monotonic() + seconds
    while time.monotonic() < end and not (is_back("victim") and is_back("witness")):
        time.sleep(1)


def play(lane, scenario, index, out):
    folder = out / f"{index:02}-{re.sub('[^a-z0-9]+', '-', f'{scenario.code} {scenario.title}'.lower()).strip('-')}"
    folder.mkdir(parents=True)
    stop_bots(lane)
    wait_until(lambda: all(run("docker", "inspect", "-f", "{{.State.Health.Status}}", name).strip() == "healthy"
                           for name in (lane.server, lane.sfu)), 90, "the start of the server")
    since = int(time.time())
    try:
        for name in BOTS:
            start_bot(lane, name, folder, scenario.bot_options.get(name, []))
        wait_until(lambda: all(sum(event["event"] == "heard" for event in read(folder / f"{name}.jsonl")) >= 2
                               for name in BOTS), 60, "hearing each other")
        time.sleep(15 if scenario.bot_options else 6)
        broken, repaired = scenario.act(lane)
        settle(folder, repaired, scenario.settle)
        ended = int(time.time() * 1000)
    finally:
        stop_bots(lane, folder)
        logs = subprocess.run(["docker", "logs", "--since", str(since), lane.server], capture_output=True, text=True)
        (folder / "server.log").write_text(logs.stdout + logs.stderr)
    times = {"code": scenario.code, "title": scenario.title, "broken": broken, "repaired": repaired, "ended": ended}
    (folder / "scenario.json").write_text(json.dumps(times, indent=2))
    return measure(folder)


# --- The table ---

def silences(events, user, start, end):
    """The silences of a voice that touch the time from the fault to the end, cut to it."""
    found = []
    for event in events:
        if event["event"] == "gap" and event["user"] == user:
            begin, over = max(event["from"], start - 100), min(event["from"] + event["ms"], end)
            if over > begin and event["from"] + event["ms"] > start:
                found.append((begin, over, event["isOver"]))
    return found


def way(listener, speaker, times):
    """How one bot heard another."""
    user = next((event["user"] for event in speaker if event["event"] == "joined"), None)
    found = silences(listener, user, times["broken"], times["ended"])
    lasting = [gap for gap in found if gap[1] > times["repaired"]]
    # The bots stop one after another at the end, which is not a fault
    lost = any(over >= times["ended"] - 200 for _, over, _ in found)
    return {"longest": max((over - begin for begin, over, _ in found), default=0),
            "total": sum(over - begin for begin, over, _ in found),
            "back": None if lost else max((over for _, over, _ in lasting), default=times["repaired"]) - times["repaired"]}


def measure(folder):
    times = json.loads((folder / "scenario.json").read_text())
    events = {name: read(folder / f"{name}.jsonl") for name in BOTS}
    after = {name: [event for event in events[name] if times["broken"] <= event["time"] <= times["ended"]]
             for name in BOTS}
    speaker = next((event["user"] for event in events["speaker"] if event["event"] == "joined"), None)
    voices = [event for event in after["victim"] if event["event"] == "voice" and event["user"] == speaker
              and event["time"] <= max(times["repaired"], times["broken"] + 1000)]
    trips = [event["rttMs"] for event in after["victim"] if event["event"] == "network" and "rttMs" in event]

    def mean(name):
        return statistics.fmean(event[name] for event in voices) if voices else None

    def count(name, kind, state):
        return sum(event["event"] == kind and event.get("state") == state and event.get("isNew", True)
                   for event in after[name])

    return {"code": times["code"], "title": times["title"],
            "hears": way(events["victim"], events["speaker"], times),
            "heard": way(events["witness"], events["victim"], times),
            "others": way(events["witness"], events["speaker"], times),
            "rejoins": {name: count(name, "transport", "Connected") for name in BOTS},
            "relogins": {name: count(name, "coordinator", "Connected") for name in BOTS},
            "loss": mean("lossPercent"), "concealed": mean("concealedPercent"), "jitter": mean("jitterMs"),
            "buffer": mean("bufferMs"), "kbps": mean("kbps"),
            "fec": sum(event["fecPackets"] for event in voices), "rtt": statistics.median(trips) if trips else None}


def table(results):
    def seconds(value):
        return "never" if value is None else f"{value / 1000:.1f}"

    def number(value):
        return "–" if value is None else f"{value:.1f}"

    def silence(part):
        return f"{seconds(part['longest'])} / {seconds(part['total'])}"

    def counts(values):
        return " / ".join(str(values[name]) for name in BOTS)

    lines = ["| | Scenario | Victim hears | Back after | Victim is heard | Back after | Others | Rejoins | Logins "
             "| Loss % | Concealed % | FEC | Jitter ms | Buffer ms | RTT ms |",
             "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|"]
    for result in results:
        if "error" in result:
            lines.append(f"| {result['code']} | {result['title']} | failed: {result['error']} |" + " |" * 12)
            continue
        lines.append("| " + " | ".join([
            result["code"], result["title"],
            silence(result["hears"]), seconds(result["hears"]["back"]),
            silence(result["heard"]), seconds(result["heard"]["back"]),
            silence(result["others"]), counts(result["rejoins"]), counts(result["relogins"]),
            number(result["loss"]), number(result["concealed"]), str(result["fec"]), number(result["jitter"]),
            number(result["buffer"]), number(result["rtt"])]) + " |")
    return "\n".join(lines) + "\n"


def duration(scenario):
    """Roughly how long a scenario runs: the outage named in its title, and the wait after it."""
    outage_time = re.search(r"(\d+) s$", scenario.title)
    return scenario.settle + (int(outage_time.group(1)) if outage_time else 40 if scenario.settle < 10 else 0)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--server", type=Path, default=CLIENT.parent / "FlowRate-Server", help="the FlowRate-Server repository")
    parser.add_argument("--out", type=Path, required=True, help="a new folder for the logs and the table")
    parser.add_argument("--work", type=Path, default=Path.home() / ".cache/flowrate-voice-bench",
                        help="the build of the bot and the accounts of the bots")
    parser.add_argument("--only", help="a regular expression of the scenarios to run, such as 'S1|S4 .* 10 s'")
    parser.add_argument("--repeat", type=int, default=1, help="how many times to run each scenario")
    parser.add_argument("--list", action="store_true", help="only name the scenarios")
    parser.add_argument("--build", action="store_true", help="build the images of the server again")
    parser.add_argument("--lanes", type=int, default=6, help="how many scenarios run side by side (default: 6)")
    options = parser.parse_args()

    chosen = [scenario for scenario in scenarios()
              if not options.only or re.search(options.only, f"{scenario.code} {scenario.title}")
              for _ in range(options.repeat)]
    if options.list:
        print("\n".join(f"{scenario.code} {scenario.title}" for scenario in chosen))
        return 0
    if not GSTREAMER.exists():
        sys.exit(f"The GStreamer runtime is missing in {GSTREAMER}, see Client.GStreamer/Build/README.md")

    out, work = options.out.resolve(), options.work.resolve()
    server = options.server.resolve()
    out.mkdir(parents=True)
    bot = work / "bot"
    shutil.rmtree(bot, ignore_errors=True)
    print("Building the bot and the tools", flush=True)
    run("dotnet", "publish", CLIENT / "src/Client/Client.TestBot/Client.TestBot.csproj", "-c", "Release", "-r",
        "linux-x64", "--self-contained", "false", "-o", bot)
    (bot / "gstreamer").mkdir(exist_ok=True)
    run("docker", "build", "-t", TOOLS_IMAGE, HERE)
    lanes = [Lane(number + 1, server, work) for number in range(min(options.lanes, len(chosen)))]
    if options.build:
        lanes[0].compose("build")

    # The longest first, so that no lane is left with a long one at the end
    waiting = queue.Queue()
    for item in sorted(enumerate(chosen, 1), key=lambda item: -duration(item[1])):
        waiting.put(item)
    results, lock = {}, threading.Lock()

    def drive(lane):
        try:
            # What an interrupted run left behind; only containers and volumes of this lane
            stop_bots(lane)
            lane.compose("down", "-v")
            shutil.rmtree(work / f"lane{lane.number}", ignore_errors=True)
            lane.compose("up", "-d")
            while True:
                try:
                    index, scenario = waiting.get_nowait()
                except queue.Empty:
                    return
                try:
                    result = play(lane, scenario, index, out)
                except (RuntimeError, OSError, ValueError) as error:
                    result = {"code": scenario.code, "title": scenario.title, "error": str(error).splitlines()[0]}
                with lock:
                    results[index] = result
                    done = [results[key] for key in sorted(results)]
                    (out / "results.json").write_text(json.dumps(done, indent=2))
                    (out / "table.md").write_text(table(done))
                    print(f"[{len(results)}/{len(chosen)}] {scenario.code} {scenario.title}"
                          f"{': ' + result['error'] if 'error' in result else ''}", flush=True)
        finally:
            stop_bots(lane)
            lane.compose("down", "-v")

    with ThreadPoolExecutor(len(lanes)) as pool:
        for finished in [pool.submit(drive, lane) for lane in lanes]:
            finished.result()

    results = [results[key] for key in sorted(results)]
    print(table(results))
    return 1 if any("error" in result for result in results) else 0


if __name__ == "__main__":
    sys.exit(main())
