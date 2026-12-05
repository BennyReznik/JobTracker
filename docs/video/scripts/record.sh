#!/bin/sh
# Runs inside the jt-video-tools container (see README.md).
# Starts a throwaway copy of Job Tracker with an empty data folder at http://localhost:5100
# (inside the container only, so your real tracker is never touched), then records the clips.
set -e
APP_BIN=${APP_BIN:-/opt/jobtracker/JobTracker}
DATA=$(mktemp -d)

mkdir -p /home/you
HOME=/home/you "$APP_BIN" --urls http://localhost:5100 --DataDirectory="$DATA" --OpenBrowser=false > /tmp/jobtracker.log 2>&1 &
PID=$!
i=0
until curl -sf http://localhost:5100/api/jobs > /dev/null; do
  i=$((i + 1))
  if [ $i -gt 30 ]; then echo "Job Tracker did not start:"; cat /tmp/jobtracker.log; exit 1; fi
  sleep 1
done

APP_URL=http://localhost:5100 node scripts/record.mjs
kill $PID
