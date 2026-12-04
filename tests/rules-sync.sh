#!/usr/bin/env bash
# The host's session settings (Battle Turns, Team Timing) reach every PC, whichever way it joins: starting together
# from the title screen, catching up, a reload in place (the joiner and the guests already in), two joiners at one
# area entry, a reconnect and a rejoin by replay after a divergence. Each case runs an existing test script with the
# host on non-default settings (TURNS, TEAM) and Team Timing changed mid-co-op on frame CHANGE (to TEAM2), before
# the joiners come in, so a catch-up replays across the change.
#
# Every snapshot carries a "rules" field (StateSync): each PC's settings as it applies them. Pass: in every case
# every PC's rules match the host's on every common frame, the host shows both Team Timing values, and no PC
# reports "rules differs".
# Usage: tests/rules-sync.sh [case …]   (cases: catchup reload two-door reconnect resync; default all, about 12 min)
# Close the game first. Output and each instance's log per case: BepInEx/SosOnline/rules-sync-<case>*.txt.
cd "$(dirname "$0")/.." || exit 1
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
SAVES="$LOCALAPPDATA/../LocalLow/Sabotage Studio/Sea of Stars"
if tasklist | grep -qi SeaOfStars; then echo "Sea of Stars is running: close it first"; exit 1; fi

TURNS=${TURNS:-0} TEAM=${TEAM:-none} TEAM2=${TEAM2:-hitsonly} BONUS=${BONUS:-0} BONUS2=${BONUS2:-1} CHANGE=${CHANGE:-1200}
DELAYAT=${DELAYAT:-}
R="--sosonline-ownturns=$TURNS --sosonline-teamtiming=$TEAM --sosonline-teamtimingat=$CHANGE:$TEAM2 --sosonline-teambonus=$BONUS --sosonline-teambonusat=$CHANGE:$BONUS2${DELAYAT:+ --sosonline-delayat=$DELAYAT}"
# Solo Timing is a player's own setting, kept in the game folder's sosonline.coop.cfg: turn it off in every instance.
export ALLFLAGS="${ALLFLAGS:+$ALLFLAGS }--sosonline-solotiming=0"
CASES=${*:-catchup reload two-door reconnect resync}
FAILED=""

clean() {
  rm -rf "$SAVES"/SosOnlineTest-* "$SAVES"/SosOnlineSession-27*
  rm -f "$O"/state-2710?.log "$O"/log-2710?.txt
}

check() {
  python3 - "$O" "$1" "$TURNS" "$TEAM" "$TEAM2" "$BONUS" "$BONUS2" <<'PY'
import sys, re, glob, os
O, name, turns, team, team2, bonus, bonus2 = sys.argv[1:]
def load(p):
    d = {}
    for line in open(p, encoding='utf-8'):
        t = line.rstrip('\n').split(' ', 2)
        if len(t) < 3 or t[2].startswith('loading'): continue
        m = re.search(r'rules=\[([^\]]*)\]', t[2])
        d[int(t[1].lstrip('f'))] = m.group(1) if m else None
    return d
host = load(f"{O}/state-27100.log") if os.path.exists(f"{O}/state-27100.log") else {}
ok = bool(host)
def strip_delay(v):
    return re.sub(r', delay \d+$', '', v)
values = sorted(set(strip_delay(v) for v in host.values() if v))
want_turns = "custom" if turns != "0" else "original"
names = {m.lower(): m for m in ("Original", "HitsOnly", "None")}
b1 = "on" if bonus != "0" else "off"
b2 = "on" if bonus2 != "0" else "off"
# Solo Timing: every instance runs with it off (ALLFLAGS above).
want = {f"turns {want_turns}, timing {names[team]}/{names[team]}, bonus {b1}/{b1}, solo 0/0",
        f"turns {want_turns}, timing {names[team2]}/{names[team2]}, bonus {b2}/{b2}, solo 0/0"}
if None in host.values(): print(f"{name}: host snapshots without rules"); ok = False
if set(values) != want:
    print(f"{name}: host rules {values}, expected {sorted(want)}"); ok = False
# Only this case's instances (the ones deleted before it): other tests leave state logs on other ports.
for p in sorted(glob.glob(f"{O}/state-2710?.log")):
    port = p[-9:-4]
    if port == "27100": continue
    g = load(p)
    common = sorted(f for f in g if f in host)
    diff = [f for f in common if g[f] != host[f]]
    print(f"{name} {port}: {len(common)} snapshots compared, rules differ in {len(diff)}"
          + (f", first f{diff[0]}: [{g[diff[0]]}] vs host [{host[diff[0]]}]" if diff else ""))
    if not common or diff: ok = False
    log = f"{O}/log-{port}.txt"
    n = sum('rules differs' in l for l in open(log, encoding='utf-8', errors='replace')) if os.path.exists(log) else 0
    if n: print(f"{name} {port}: {n} 'rules differs' report(s)"); ok = False
print(f"{name}: {'PASS' if ok else 'FAIL'}")
sys.exit(0 if ok else 1)
PY
}

run() {
  local name=$1; shift
  clean
  echo "### $name"
  "$@" > "$O/rules-sync-$name.txt" 2>&1
  sleep 5; while tasklist | grep -qi SeaOfStars; do sleep 3; done
  grep -h -E "\[dropin\] .*(join at|joining at)|\[catchup\] (start|merging|replaying Team)|\[teamtiming\]|\[resync\] .*(diverged|rejoins)|\[session\] (lost|reconnect)" "$O"/log-2710?.txt | cut -c1-170
  for f in "$O"/log-2710?.txt; do [ -f "$f" ] && cp "$f" "$O/rules-sync-$name-$(basename "$f")"; done
  check "$name" || FAILED="$FAILED $name"
}

for c in $CASES; do
  case $c in
    catchup)   run catchup env HOSTFLAGS="$R" bash tests/dropin.sh ;;
    reload)    run reload env HOSTFLAGS="$R --sosonline-nocatchup" JOINFLAGS=--sosonline-nocatchup bash tests/dropin.sh ;;
    two-door)  run two-door env DOOR=3000 QUIT=4800 JOIN2_DELAY=5 HOSTFLAGS="$R --sosonline-nocatchup --sosonline-joinmode=auto" JOINFLAGS=--sosonline-nocatchup bash tests/dropin-two.sh ;;
    reconnect) run reconnect env HOSTFLAGS="$R" bash tests/reconnect.sh ;;
    resync)    run resync env HOSTFLAGS="$R" bash tests/resync.sh ;;
    *) echo "unknown case $c"; FAILED="$FAILED $c" ;;
  esac
done
rm -rf "$SAVES"/SosOnlineTest-* "$SAVES"/SosOnlineSession-27*
if [ -n "$FAILED" ]; then echo "FAILED:$FAILED"; exit 1; fi
echo "all passed"
