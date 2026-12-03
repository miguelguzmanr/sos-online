#!/usr/bin/env bash
# The host's join decisions that no other test reaches, each through tests/dropin.sh (a third player joins about
# f860):
#   approval    Join Mode Approval: the joiner waits until the host chooses "Let Player@27102 In" (f1300).
#   return      A reload joiner with no area entry ahead (ANYWHERE=0) waits until the host chooses Return to Area
#               Start (f1500): everyone reloads the area entry save, the joiner with them.
#   endmidjoin  The host ends co-op 60 frames into the joiner's catch-up replay (capped at 20 frames a second).
# Usage: tests/host-joins.sh [case...]   (default: all three). Prints each case's join states on the host and the
# joiner, its pause screen choices, and the drop-in checks; any error is printed too.
cd "$(dirname "$0")/.." || exit 1
. tests/game-dir.sh; O="$GAME/BepInEx/SosOnline"
SAVES="$LOCALAPPDATA/../LocalLow/Sabotage Studio/Sea of Stars"
CASES="${*:-approval return endmidjoin}"

summary() {
  echo "--- host (27100) join states and choices"
  grep -h -E "\[jointracker\]|\[test\] f[0-9]+ pause screen|\[return\]|\[session\] ended" "$O/log-27100.txt" | cut -c1-200
  echo "--- joiner (27102) join states"
  grep -h -E "\[guestjoin\]|\[toast\] (The host|Co-op|You're in|Welcome|Asked)" "$O/log-27102.txt" | cut -c1-200
  for p in 27100 27101 27102; do
    grep -h -E "\[Error|Exception" "$O/log-$p.txt" | grep -v "During invoking" | head -5 | sed "s/^/[$p] /"
  done
}

for c in $CASES; do
  echo "=== $c"
  taskkill //F //IM SeaOfStars.exe > /dev/null 2>&1; sleep 2
  rm -rf "$SAVES"/SosOnlineTest-* "$SAVES"/SosOnlineSession-27*
  case $c in
    approval)
      HOSTFLAGS="--sosonline-joinmode=ask" HOSTONLY="--sosonline-pauseopen=1290 --sosonline-pausechoose=1300:Let_Player@27102_In" \
        bash tests/dropin.sh ;;
    return)
      ANYWHERE=0 HOSTFLAGS="--sosonline-nocatchup --sosonline-joinmode=auto" JOINFLAGS=--sosonline-nocatchup \
        HOSTONLY="--sosonline-pauseopen=1500 --sosonline-pausechoose=1510:Return_to_Area_Start,1520:Return" \
        bash tests/dropin.sh ;;
    endmidjoin)
      JOINFLAGS="--sosonline-catchupfps=20" HOSTONLY="--sosonline-oncatchup=60:end:1" bash tests/dropin.sh ;;
    *) echo "unknown case $c"; continue ;;
  esac
  summary
done
rm -rf "$SAVES"/SosOnlineTest-* "$SAVES"/SosOnlineSession-27*
