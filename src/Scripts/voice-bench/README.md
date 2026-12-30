# Voice bench

Measures how long the voices of a session fall silent when a network breaks, and how much of the sound is made up for
lost packets. It runs the real server, SFU and client code (`Client.TestBot`) on one machine.

## Running

Linux only. Needs Docker, the .NET SDK, Python 3.10+, the GStreamer runtime of the client
(`src/Client/Client.GStreamer/Build/README.md`) and a checkout of FlowRate-Server next to this repository.

```bash
./voice-bench.py --list
./voice-bench.py --build --out results/baseline
./voice-bench.py --only 'S1 .* 10 s|S9' --out results/try
```

`--build` builds the images of the server from its checkout; without it the last ones are used. `--out` is a new folder:
`table.md` is the summary, `results.json` its numbers, and each scenario leaves the logs and voice logs of the bots.

Several scenarios run side by side (`--lanes`), each lane with a server and a network of its own, `frtest-<n>` and
`10.77.<n>.0/24`. The containers and volumes of the lanes are deleted before and after a run. Give the machine fewer
lanes when it is busy: a starved bot sounds like a bad network, which shows as silence in S0 or in "Others".

## How it works

Three bots all speak, each with a tone of its own, and all listen. The network of the **victim** breaks with `iptables`
or changes its address; the **witness** stays on a clean network. Losses, delays and narrow links come from `tc`: the
uplink on the side of the **speaker**, the downlink on the way from the SFU to the victim.

| Column | Meaning |
|---|---|
| Victim hears, Victim is heard | The longest silence / all silences in seconds, from the fault to the end |
| Back after | Seconds from the repair of the network to the sound; `never` when it had not come back by the end |
| Others | Silence between the two whose network is fine |
| Rejoins, Logins | New transports and new coordinator connections: speaker / victim / witness |
| Loss, Concealed, FEC, Jitter, Buffer | The voice of the speaker at the victim while the fault lasts |

The bot keeps its session while the coordinator is away. So do the desktop and mobile apps with a server that keeps the
place (`session-resume`); with an older one, and in calls, they leave the voice at once and join again after the login,
so in S1 they do worse than the table.
