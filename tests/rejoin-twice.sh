#!/usr/bin/env bash
# Two rejoins in one area (findings §30): three players on the World Map (endgame-worldmap), with lag. P2 goes out of
# sync at D2 (default 1900) and rejoins by replay; then P3 at D3 (default 2600), whose replay must play P2's leave and
# rejoin too. Both guests walk after the rejoins. Prints who owns which character on each PC and compares each guest
# with the host after its rejoin. P2X / P3X: flags for one guest (P2X=--sosonline-hpdivergeagain: the reload fallback).
cd "$(dirname "$0")/.." || exit 1
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
SAVES="$LOCALAPPDATA/../LocalLow/Sabotage Studio/Sea of Stars"
F1="$(cygpath -m "$PWD/tests/saves/endgame-worldmap/SOS_SaveSlot0.sos")"
F2="$(cygpath -m "$PWD/tests/saves/SOS_SaveDataIndex.sos")"
GEN="$(cygpath -m "$(mktemp -d)")"

# The host dismisses Hortence's intro, then walks a loop.
cat > "$GEN/host.txt" <<'X'
950 UI_Confirm 4
995 UI_Confirm 4
1040 UI_Confirm 4
1085 UI_Confirm 4
1130 UI_Confirm 4
1175 UI_Confirm 4
1220 UI_Confirm 4
1265 UI_Confirm 4
1310 UI_Confirm 4
1355 UI_Confirm 4
1400 UI_Confirm 4
1445 UI_Confirm 4
1700 MoveHorizontal 90 1
1820 MoveVertical 90 -1
1940 MoveHorizontal 90 -1
2060 MoveVertical 90 1
2200 MoveHorizontal 120 1
2360 MoveVertical 120 -1
2520 MoveHorizontal 120 -1
2680 MoveVertical 120 1
2840 MoveHorizontal 90 1
3000 MoveVertical 90 -1
3160 MoveHorizontal 90 -1
X
cat > "$GEN/p2.txt" <<'X'
1520 Join 6
1720 MoveHorizontal 40 1
2400 MoveVertical 30 -1
3300 MoveHorizontal 60 1
3450 MoveVertical 60 -1
X
cat > "$GEN/p3.txt" <<'X'
1520 Join 6
1760 MoveHorizontal 40 -1
2400 MoveVertical 30 1
3300 MoveHorizontal 60 -1
3450 MoveVertical 60 1
X

COMMON="--sosonline-delay=3 --sosonline-lag=20 --sosonline-jitter=15 --sosonline-quit=${QUIT:-3700}"
rm -f "$O"/log-2710[0-2].txt "$O"/state-2710[0-2].log
bash tests/display-prefs.sh save > /dev/null 2>&1
tests/session.sh 27100 \
  "--sosonline-dropinanywhere --sosonline-start=0 --sosonline-guests=2 --sosonline-seed=777 --sosonline-sandboxfile=$F1,$F2 --sosonline-script=$GEN/host.txt $COMMON" \
  "--sosonline-script=$GEN/p2.txt --sosonline-hpdiverge=${D2:-1900} $COMMON $P2X" 4 \
  "--sosonline-script=$GEN/p3.txt --sosonline-hpdiverge=${D3:-2600} $COMMON $P3X" 4
sleep 10; while tasklist | grep -qi SeaOfStars; do sleep 3; done
bash tests/display-prefs.sh restore > /dev/null 2>&1
rm -rf "$SAVES"/SosOnlineTest-27* "$SAVES"/SosOnlineSession-27* "$GEN"

for p in 27100 27101 27102; do
  echo "--- $p"
  grep -h -E "\[resync\]|\[catchup\] (merging|caught up|.*replay diverged)|\[dropin\] .*joining at" "$O/log-$p.txt" | cut -c1-170
  echo "owners: $(grep -h -o -E "\[turns\] f[0-9]+ P[23] owns [A-Z]+" "$O/log-$p.txt" | tail -2 | sed 's/\[turns\] //' | tr '\n' ' ')"
done
rc=0
for p in 27101 27102; do python3 - "$O" $p <<'PY' || rc=1
import re, sys
O, p = sys.argv[1], sys.argv[2]
def load(f):
    d = {}
    for line in open(f, encoding='utf-8'):
        t = line.rstrip('\n').split(' ', 2)
        if len(t) > 2 and not t[2].startswith('loading'): d.setdefault(int(t[1].lstrip('f')), t[2])
    return d
h, g = load(f"{O}/state-27100.log"), load(f"{O}/state-{p}.log")
js = [int(m.group(1)) for l in open(f"{O}/log-{p}.txt", encoding='utf-8') for m in [re.search(r'\[(?:dropin\] joining|catchup\] merging) at f(\d+)', l)] if m]
if not js: print(f"{p}: never rejoined"); sys.exit(1)
common = [f for f in g if f in h and f > max(js) + 120]
diff = [f for f in common if h[f] != g[f]]
print(f"{p}: rejoined at f{max(js)}; afterwards {len(common)} snapshots compared, {len(diff)} differ" + (f", first f{diff[0]}" if diff else ""))
sys.exit(1 if diff or not common else 0)
PY
done
exit $rc
