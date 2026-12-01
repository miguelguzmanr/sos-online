#!/usr/bin/env bash
# A friend who joined mid-session rejoins by replay. Host (27100) and guest 1 (27101) play with Join Mode MODE (auto:
# the real default, not the tests' catchup); guest 2 (27102) joins JOIN_DELAY seconds later by a reload in place, then
# at DIVERGE its party HP drops by 1 on its PC only. Like a friend in from the start, it should rejoin by replaying the
# area log, not wait for the next area entry and a reload for everyone.
# Prints how it rejoined and compares its state with the host's after that. env: MODE DIVERGE JOIN_DELAY QUIT
cd "$(dirname "$0")/.."
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
S="$(cygpath -m "$PWD/tests/scripts")"
COMMON="--sosonline-delay=3 --sosonline-quit=${QUIT:-5400} --sosonline-dropinanywhere --sosonline-joinmode=${MODE:-auto}"
rm -f "$O"/log-2710[012].txt "$O"/state-2710[012].log
tests/session.sh 27100 "--sosonline-start=0 --sosonline-guests=1 --sosonline-seed=777 --sosonline-script=$S/host-walk.txt $COMMON" \
  "--sosonline-script=$S/guest-join-walk.txt $COMMON" 4 \
  "$COMMON --sosonline-hpdiverge=${DIVERGE:-2400}" "${JOIN_DELAY:-30}"
sleep 10; while tasklist | grep -qi SeaOfStars; do sleep 3; done
grep -h -E "\[dropin\] (.* asks to join|joining at)|\[resync\]|\[catchup\] (start|merging|.*caught up|.*replay diverged)|hpdiverge" "$O/log-27100.txt" "$O/log-27102.txt" | cut -c1-200
python3 - "$O" <<'PY'
import sys, re
O = sys.argv[1]
host = open(f"{O}/log-27100.txt", encoding='utf-8').read()
joiner = open(f"{O}/log-27102.txt", encoding='utf-8').read().splitlines()
div = next((i for i, l in enumerate(joiner) if 'this PC diverged' in l), None)
if div is None: print("RESULT: the joiner never went out of sync (DIVERGE before it joined?)"); sys.exit()
after = joiner[div:]
replay = next((l for l in after if '[catchup] merging at' in l), None)
reload = next((l for l in after if '[dropin] joining at' in l), None)
if replay: print("RESULT: rejoined by replay")
elif reload: print("RESULT: FAIL, rejoined by a reload in place")
else: print("RESULT: FAIL, never rejoined")
m = re.search(r'(?:merging|joining) at f(\d+)', replay or reload or '')
if not m: sys.exit()
join = int(m.group(1))
def load(p):
    d = {}
    for line in open(p, encoding='utf-8'):
        t = line.rstrip('\n').split(' ', 2)
        if len(t) > 2 and not t[2].startswith('loading'): d[int(t[1].lstrip('f'))] = t[2]
    return d
h, g = load(f"{O}/state-27100.log"), load(f"{O}/state-27102.log")
common = [f for f in g if f in h and f > join + 120]
diff = [f for f in common if h[f] != g[f]]
print(f"after the rejoin (f{join}): {len(common)} snapshots compared, {len(diff)} differ" + (f", first f{diff[0]}" if diff else ""))
PY
