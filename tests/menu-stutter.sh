#!/usr/bin/env bash
# Menus and broken positions, host and guest from the newest save (or SAVE=path/to/SOS_SaveSlotN.sos).
# 1. Party members' positions, velocity and sprite are made NaN on purpose (--sosonline-breakpos): both PCs must put
#    them back on the same frame (findings §35).
# 2. The guest opens and closes the game's Menu four times while only its PC stutters (--sosonline-hitch): the menu
#    must animate and close on the same frames on both PCs (findings §36).
# Usage: tests/menu-stutter.sh [extra flags for both]
cd "$(dirname "$0")/.." || exit 1
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
SAVES="$LOCALAPPDATA/../LocalLow/Sabotage Studio/Sea of Stars"
GEN="$(mktemp -d)"
for t in 760 880 1000 1120; do echo "$t Player_GameMenu 3"; echo "$((t+50)) UI_CloseGameMenu 3"; done > "$GEN/menus.txt"
START="--sosonline-start=0a"
if [ -n "$SAVE" ]; then
  INDEX="$(dirname "$SAVE")/SOS_SaveDataIndex.sos"; [ -f "$INDEX" ] || INDEX="$PWD/tests/saves/SOS_SaveDataIndex.sos"
  START="--sosonline-start=$(basename "$SAVE" | sed -E 's/.*SaveSlot([0-9]+).*/\1/') --sosonline-sandboxfile=$(cygpath -m "$SAVE"),$(cygpath -m "$INDEX")"
fi
COMMON="--sosonline-stateevery=5 --sosonline-quit=${QUIT:-1300} --sosonline-breakpos=560:0:move,600:0:velocity,640:0:sprite,680:0:move:8 --sosonline-menuprobe=755-1250 $*"
rm -f "$O"/log-2710?.txt "$O"/state-2710?.log
tests/session.sh 27100 "$START --sosonline-guests=1 --sosonline-seed=777 $COMMON" \
  "--sosonline-script=$(cygpath -m "$GEN/menus.txt") --sosonline-hitch=770:120,815:120,890:60,932:90,938:90,1055:200,1170:30,1172:30,1174:30,1176:30 $COMMON" 4
sleep 10; while tasklist | grep -qi SeaOfStars; do sleep 1; done
rm -rf "$SAVES"/SosOnlineTest-2710? "$SAVES"/SosOnlineSession-2710? "$GEN"
python3 - "$O" <<'PY'
import re, sys
def lines(p, pattern):
    return [m.groups() for l in open(p, encoding='utf-8') if (m := re.search(pattern, l))]
H, G = (f"{sys.argv[1]}/log-{p}.txt" for p in (27100, 27101))
ok = True
def check(what, good):
    global ok; ok &= good; print(("ok    " if good else "FAIL  ") + what)
fixed = [lines(p, r'\[broken\] f(\d+) (\S+) .*?put back at (\S+) \(repair (\d+), (now valid|STILL NOT VALID)') for p in (H, G)]
check(f"broken positions: {len(fixed[0])} repairs logged, the same on both PCs", len(fixed[0]) >= 4 and fixed[0] == fixed[1])
check("every repair worked", all(r[4] == "now valid" for r in fixed[0] + fixed[1]))
menus = [dict(lines(p, r'\[menuprobe\] f(\d+) (.*)')) for p in (H, G)]
differ = [f for f in menus[0] if menus[0][f] != menus[1].get(f)]
check(f"menus: {len(menus[0])} frames, {len(differ)} differ {differ[:3]}", len(menus[0]) > 400 and not differ)
paused = [sum(v.startswith("paused") for v in m.values()) for m in menus]
check(f"the Menu held the game {paused[0]} and {paused[1]} frames", paused[0] > 100 and paused[0] == paused[1])
state = [dict(lines(f"{sys.argv[1]}/state-{p}.log", r' f(\d+) (.*)')) for p in (27100, 27101)]
both = [f for f in state[0] if f in state[1] and 'loading' not in state[0][f][:8] and 'loading' not in state[1][f][:8]]
differ = [f for f in both if state[0][f] != state[1][f]]
check(f"snapshots: {len(both)}, {len(differ)} differ {differ[:3]}", len(both) > 150 and not differ)
sys.exit(0 if ok else 1)
PY
