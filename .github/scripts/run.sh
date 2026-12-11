#!/usr/bin/env bash
# Runs a command, and on failure surfaces the useful lines as annotations on the commit.
set -o pipefail
log="$(mktemp)"
"$@" 2>&1 | tee "$log"
code=$?
if [ $code -ne 0 ]; then
  { grep -E '(^e: |error [A-Z]+[0-9]+|: error|FAIL|FAILED|What went wrong|Exception)' "$log" || true; tail -n 15 "$log"; } |
    head -n 40 | awk '{printf "%s%%0A", $0}' | sed 's/^/::error::/'
  echo
fi
exit $code
