#!/usr/bin/env bash
# Presses a confirmation button in the PilotChat MCP tab through PilotUITesting Inspector.
# Usage: ui-confirm.sh <approve|reject> [timeoutSec=90]. Retries until the button appears.
set -u
INS=/c/Users/user/pilot-spike/testing/inspector/PilotUITesting.Inspector.exe
case "$1" in approve) ID=PilotChatMcpApprove ;; reject) ID=PilotChatMcpReject ;; *) echo "approve|reject" >&2; exit 2 ;; esac
END=$(( $(date +%s) + ${2:-90} ))
OUT='C:\Users\user\pilot-spike\out\ui\confirm'
cd /c/Users/user/AppData/Local/Temp/claude/s/221040268656/scratchpad || exit 2
while [ "$(date +%s)" -lt "$END" ]; do
  if "$INS" click Ascon.Pilot.PilotEnterprise "id=$ID" "$OUT" 1000 2>&1 | grep -q '^клик:'; then
    echo "$(date +%H:%M:%S.%3N) clicked $ID"; exit 0
  fi
  sleep 1
done
echo "$(date +%H:%M:%S) button $ID not found within timeout" >&2; exit 1
