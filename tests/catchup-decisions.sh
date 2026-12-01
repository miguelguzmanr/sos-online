#!/usr/bin/env bash
# Host decisions reach a joiner that catches up. Host and guest start together and meet a battle at ENCOUNTER; the host
# takes over or passes turns in it (TURNCMD). At DIVERGE the guest's party HP drops by 1 on its PC only, so it rejoins
# by replaying the area log, across the battle. ONCATCHUP frames after its replay starts, the host changes Team Timing
# and Team Bonus, as from its pause screen.
# Every host decision the host ran ("the host set …", "host's take over/pass") must run on the guest too, on the same
# frame: the logged ones in its replay, the live ones after. Prints what the guest missed and compares the state
# snapshots after the rejoin. HOSTFLAGS goes to the host only, EXTRA to both.
# env: ENCOUNTER DIVERGE TURNCMD ONCATCHUP QUIT LAG JITTER
cd "$(dirname "$0")/.."
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
S="$(cygpath -m "$PWD/tests/scripts")"
NET="--sosonline-lag=${LAG:-20} --sosonline-jitter=${JITTER:-10}"
COMMON="--sosonline-delay=4 --sosonline-encounter=${ENCOUNTER:-1500} --sosonline-bot --sosonline-quit=${QUIT:-5400} --sosonline-ownturns=1 $NET $EXTRA"
ONCATCHUP="${ONCATCHUP:-10:teamtiming:none,12:teambonus:1}"
rm -f "$O/log-27100.txt" "$O/log-27101.txt" "$O/state-27100.log" "$O/state-27101.log"
tests/session.sh 27100 "--sosonline-dropinanywhere --sosonline-start=0 --sosonline-guests=1 --sosonline-seed=777 --sosonline-botphase=0 --sosonline-script=$S/host-walk.txt --sosonline-teamtiming=original --sosonline-turncmd=${TURNCMD:-1712:2} --sosonline-oncatchup=$ONCATCHUP $COMMON $HOSTFLAGS" \
  "--sosonline-botphase=22 --sosonline-script=$S/guest-join-walk.txt --sosonline-hpdiverge=${DIVERGE:-2000} $COMMON" 4
sleep 10; while tasklist | grep -qi SeaOfStars; do sleep 3; done

for p in 27100 27101; do echo "--- $p"; grep -h -E "\[test\] f[0-9]+ (a joiner started|oncatchup|turncmd)|\[resync\]|\[catchup\] (merging|start|.*caught up|.*replay diverged|replaying (Team|turn))|hpdiverge|stopped at frame" "$O/log-$p.txt" | cut -c1-170; done
python3 - "$O" <<'PY'
import sys, re
O = sys.argv[1]
# Host decisions on frames after the replay's start L must run in the guest's replay or live after it: compare the
# host's whole log with the guest's log from its last catch-up start on.
DECISION = re.compile(r"\[(?:teamtiming\] f(\d+) the host set (?:bonus )?\w+|turns\] f(\d+) host.s (?:take over|pass))[^\n]*")
def decisions(lines):
    out = {}
    for l in lines:
        m = DECISION.search(l)
        if m: out[(int(m.group(1) or m.group(2)), m.group(0).split(':')[0])] = m.group(0)[:110]
    return out
guest_lines = open(f"{O}/log-27101.txt", encoding='utf-8').read().splitlines()
start = max((i for i, l in enumerate(guest_lines) if '[catchup] start at f' in l), default=None)
if start is None: print("== the guest never started a catch-up replay")
else:
    L = int(re.search(r'start at f(\d+)', guest_lines[start]).group(1))
    host = {k: v for k, v in decisions(open(f"{O}/log-27100.txt", encoding='utf-8')).items() if k[0] > L}
    guest = decisions(guest_lines[start:])
    acted = sum(1 for v in host.values() if 'nothing to do' not in v)
    print(f"== host decisions after the replay's start f{L}: {len(host)} ({acted} acted); missing on the guest:")
    for k in sorted(host):
        if k not in guest: print(f"  MISSING {host[k]}")
def load(p):
    d = {}
    for line in open(p, encoding='utf-8'):
        t = line.rstrip('\n').split(' ', 2)
        if len(t) > 2 and not t[2].startswith('loading'): d[int(t[1].lstrip('f'))] = t[2]
    return d
h, g = load(f"{O}/state-27100.log"), load(f"{O}/state-27101.log")
def joins(path):
    for l in open(path, encoding='utf-8'):
        m = re.search(r'\[(?:dropin\] joining|catchup\] merging) at f(\d+)', l)
        if m: yield int(m.group(1))
join = max(joins(f"{O}/log-27101.txt"), default=None)
if join is None: print("guest never rejoined"); sys.exit()
common = [f for f in g if f in h and f > join + 120]
diff = [f for f in common if h[f] != g[f]]
print(f"after the rejoin (f{join}): {len(common)} snapshots compared, {len(diff)} differ" + (f", first f{diff[0]}" if diff else ""))
PY
