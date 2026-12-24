#!/usr/bin/env bash
# A friend who joined by replay takes a character over while the leader plays an idle animation on the friend's PC only
# (a replay has its own idle history, findings §39). The character must face the same way on both PCs.
# Pass: every "ok". EXTRA=--sosonline-nosnapfacing: the game's own way, which fails.
# Usage: tests/takeover.sh   env: EXTRA
cd "$(dirname "$0")/.." || exit 1
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
SAVES="$LOCALAPPDATA/../LocalLow/Sabotage Studio/Sea of Stars"
S="$(cygpath -m "$PWD/tests/scripts")"
COMMON="--sosonline-delay=3 --sosonline-quit=2700 --sosonline-partyprobe=2400-2690 $EXTRA"
rm -f "$O/log-27100.txt" "$O/log-27101.txt" "$O/state-27100.log" "$O/state-27101.log"
# The merge is on f2500 whenever the friend gets there, so the takeover is a few frames later in every run.
tests/session.sh 27100 "--sosonline-dropinanywhere --sosonline-start=0 --sosonline-guests=0 --sosonline-seed=777 --sosonline-mergeat=2500 --sosonline-script=$S/host-walk.txt $COMMON" \
  "--sosonline-playidle=2490:0:knuckle $COMMON" 22
sleep 10; t=0; while tasklist | grep -qi SeaOfStars && [ $t -lt 60 ]; do sleep 2; t=$((t+1)); done
rm -rf "$SAVES"/SosOnlineTest-27* "$SAVES"/SosOnlineSession-27*
python3 - "$O/log-27100.txt" "$O/log-27101.txt" <<'PY'
import re, sys
def load(p):
    text = open(p, encoding='utf-8', errors='replace').read()
    frames = {int(f): [(n, a) for n, a in re.findall(r'(\w+)\(Clone\)@\S+(?: inactive)? look (\d+)', rest)]
              for f, rest in re.findall(r'\[party\] f(\d+) (.*)', text)}
    return text, frames
(ht, h), (gt, g) = load(sys.argv[1]), load(sys.argv[2])
def check(ok, what): print(('ok    ' if ok else 'FAIL  ') + what)
took = re.search(r'\[turns\] f(\d+) P2 owns', gt)
f = int(took[1]) if took else -1
check(2500 <= f < 2520, f'the friend took a character over on f{f}')
check('plays KnuckleCrack' in gt, "the leader's idle animation ran on the friend's PC only")
common = sorted(set(h) & set(g))
diff = [x for x in common if h[x] != g[x]]
check(len(common) > 250 and not diff, f'facings: {len(common)} frames, {len(diff)} differ {[(x, h[x], g[x]) for x in diff[:2]]}')
PY
