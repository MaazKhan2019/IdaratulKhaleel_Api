#!/usr/bin/env bash
# Incremental, encrypted FTP deploy of a build folder to Plesk (from QuranClass's
# script of the same name). The same file is in the website and API repositories.
#
# Usage: scripts/plesk-ftp-deploy.sh <local-dir>
# Env:   FTP_SERVER, FTP_USERNAME, FTP_PASSWORD
#
# How it works:
#   1. Hash every file in <local-dir> (sha256) into a manifest.
#   2. Download the manifest left on the server by the previous deploy.
#   3. Upload only files whose hash changed. The running site must not notice:
#      Next.js lists its static files once, at start, so it answers 404 for a new
#      script and 500 for a deleted one, and it reads page HTML from disk as pages
#      are opened. So new static files go straight to their place (nothing refers to
#      them yet) and every other file goes to a staging folder first.
#   4. Move the staged files into place (renames, so this takes seconds), move the
#      old page cache aside, and upload tmp/restart.txt so Passenger restarts.
#   5. Only then delete files this build no longer has. Old .next/static files stay
#      for one more deploy, for visitors who still have an older page open.
#
# Files the deploy never uploaded (wwwroot/uploads, .env, logs) are left alone.
# lftp retries on connection resets (ECONNRESET), so one dropped data socket does
# not fail the whole deploy.
set -euo pipefail

LOCAL_DIR="${1:?local dir required}"
: "${FTP_SERVER:?}" "${FTP_USERNAME:?}" "${FTP_PASSWORD:?}"

MANIFEST=".deploy-manifest.sha256"
PARALLEL="${FTP_PARALLEL:-4}"   # simultaneous FTP connections for uploads
RESTART="tmp/restart.txt"
STALE=".deploy-stale"           # old .next/static files to delete on the next deploy
STAGING="tmp/deploy-staging"
PAGE_CACHE=".next/server/route-cache"
# scripts/server-cleanup.cjs empties folders with this prefix when the site starts.
OLD_CACHE="tmp/old-route-cache-$(date -u +%Y%m%d%H%M%S)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# lftp quoting: wrap in single quotes; refuse names that contain one.
q() {
  case "$1" in *"'"*) echo "Unsupported file name: $1" >&2; exit 1 ;; esac
  printf "'%s'" "$1"
}

# The password is passed through LFTP_PASSWORD (open --env-password) so special
# characters in it can never break lftp's command parsing.
export LFTP_PASSWORD="$FTP_PASSWORD"

# Settings shared by every lftp session. TLS is required for the login and the
# files, and the server's certificate must be valid for FTP_SERVER.
lftp_settings() {
  cat <<EOF
set cmd:fail-exit yes
set net:max-retries 10
set net:reconnect-interval-base 5
set net:reconnect-interval-multiplier 1.5
set net:reconnect-interval-max 30
set net:timeout 60
set ftp:passive-mode true
set ftp:ssl-allow yes
set ftp:ssl-force yes
set ftp:ssl-protect-data yes
set ftp:ssl-protect-list yes
set ssl:verify-certificate yes
set ftp:charset UTF-8
set file:charset UTF-8
set xfer:clobber on
open --env-password -u $(q "$FTP_USERNAME") $(q "$FTP_SERVER")
EOF
}

# Some connections to the server hang for good instead of failing, and lftp then waits
# on them. So every session has a time limit in seconds, and runs again when it is over.
# Everything sent this way can safely be sent twice.
session() { timeout -k 10 "$1" lftp -f "$2"; }
again() { # again <command…>: up to three tries
  local try
  for try in 1 2 3; do
    "$@" && return 0
    echo "Try $try of 3 did not finish: $*"
  done
  return 1
}

cd "$LOCAL_DIR"

echo "Hashing local files..."
# -L: Next.js links some packages (.next/node_modules/postcss-…) instead of copying
# them. FTP cannot carry links, so upload the files they point to.
find -L . -type f ! -path "./$MANIFEST" -print0 \
  | sort -z \
  | xargs -0 sha256sum \
  | sed 's#  \./#  #' > "$WORK/new"
echo "Local files: $(wc -l < "$WORK/new")"

echo "Checking FTP login (folders on the server now):"
if ! { lftp_settings; echo "cls -1aF /"; echo "bye"; } | timeout -k 10 120 lftp -f /dev/stdin; then
  echo "::error::Could not log in to ${FTP_SERVER}. Check the FTP secrets and that the Plesk FTP user and firewall allow this runner." >&2
  exit 1
fi

echo "Fetching previous manifest from server..."
if { lftp_settings; echo "get /$MANIFEST -o $WORK/old"; echo "bye"; } | timeout -k 10 120 lftp -f /dev/stdin; then
  echo "Previous manifest has $(wc -l < "$WORK/old") files."
else
  echo "No previous manifest on the server: uploading every file once."
  : > "$WORK/old"
fi
# Missing on the first deploy with this version of the script.
{ lftp_settings; echo "get /$STALE -o $WORK/stale-old"; echo "bye"; } | timeout -k 10 120 lftp -f /dev/stdin 2>/dev/null \
  || : > "$WORK/stale-old"

# Changed or new files (excluding restart.txt, which always goes last).
comm -13 <(sort "$WORK/old") <(sort "$WORK/new") | cut -c67- \
  | grep -vxF "$RESTART" > "$WORK/upload" || true
{ grep '^\.next/static/' "$WORK/upload" || true; } > "$WORK/direct"
{ grep -v '^\.next/static/' "$WORK/upload" || true; } > "$WORK/staged"

# Files present last time but not in this build. Old static files wait one deploy.
cut -c67- "$WORK/new" | sort -u > "$WORK/new-names"
comm -23 <(cut -c67- "$WORK/old" | sort -u) "$WORK/new-names" > "$WORK/gone"
{ grep '^\.next/static/' "$WORK/gone" || true; } > "$WORK/stale-new"
{
  grep -v '^\.next/static/' "$WORK/gone" || true
  # Waited since the previous deploy, and neither used again nor just replaced.
  comm -23 <(sort -u "$WORK/stale-old") <(sort -u "$WORK/new-names" "$WORK/stale-new")
} > "$WORK/remove"

echo "To upload: $(wc -l < "$WORK/upload") files ($(tr '\n' '\0' < "$WORK/upload" | du -ch --files0-from=- 2>/dev/null | tail -1 | cut -f1 || echo '?'))"
echo "To delete: $(wc -l < "$WORK/remove") files"

# 1) Create the folders that the previous deploy did not already have.
parents() { # every parent folder of the files on stdin, parents first
  awk -F/ '{ p = ""; for (i = 1; i < NF; i++) { p = p (i > 1 ? "/" : "") $i; print p } }' | sort -u
}
{
  lftp_settings
  echo "mkdir -p -f $(q "/$STAGING")"
  comm -13 <(cut -c67- "$WORK/old" | parents) <(parents < "$WORK/upload") | while read -r d; do
    echo "mkdir -p -f $(q "/$d")"
  done
  echo "bye"
} > "$WORK/mkdir.lftp"
echo "Creating $(grep -c '^mkdir' "$WORK/mkdir.lftp") folders..."
again session 120 "$WORK/mkdir.lftp"

# Runs the lftp commands in file $2, for at most $1 seconds, over $PARALLEL connections at once. Each
# connection is its own lftp session with its own retries.
run_parallel() {
  [ -s "$2" ] || return 0
  local limit="$1" part pid failed=0 pids=()
  rm -f "$WORK"/part.*
  split -n "r/$PARALLEL" -d "$2" "$WORK/part."
  for part in "$WORK"/part.*; do
    [ -s "$part" ] || continue
    { lftp_settings; cat "$part"; echo "bye"; } > "$part.lftp"
    session "$limit" "$part.lftp" &
    pids+=("$!")
  done
  for pid in "${pids[@]}"; do wait "$pid" || failed=1; done
  return "$failed"
}

# 2) Upload. Nothing the running site uses is touched here.
n=0
while read -r f; do
  echo "put $(q "$f") -o $(q "/$f")"
done < "$WORK/direct" > "$WORK/put.cmd"
: > "$WORK/move.cmd"; : > "$WORK/replace.cmd"
while read -r f; do
  n=$((n + 1))
  echo "put $(q "$f") -o $(q "/$STAGING/$n")" >> "$WORK/put.cmd"
  echo "mv $(q "/$STAGING/$n") $(q "/$f")" >> "$WORK/move.cmd"
  echo "put $(q "$f") -o $(q "/$f")" >> "$WORK/replace.cmd"
done < "$WORK/staged"
echo "Uploading $(wc -l < "$WORK/put.cmd") files..."
if ! again run_parallel 300 "$WORK/put.cmd"; then
  echo "::error::Some uploads failed after retries. The live site was not changed; re-run the deploy." >&2
  exit 1
fi

# 3) Switch to the new build.
echo "Moving $n files into place..."
if ! run_parallel 120 "$WORK/move.cmd"; then
  # A rename that went through just before its connection dropped fails when retried.
  echo "A move failed: uploading those files straight to their place instead."
  if ! again run_parallel 300 "$WORK/replace.cmd"; then
    echo "::error::The new files are only partly in place. Re-run the deploy now." >&2
    exit 1
  fi
fi
{
  lftp_settings
  # Next.js keeps the pages it has rendered in this folder, which is not part of the
  # build, so a new build would keep serving the old pages. One rename, because
  # deleting it file by file over FTP takes many minutes. The API has no such folder.
  echo "set cmd:fail-exit no"
  if grep -q '^\.next/' "$WORK/new-names"; then
    echo "mv $(q "/$PAGE_CACHE") $(q "/$OLD_CACHE")"
  fi
  echo "set cmd:fail-exit yes"
  echo "mkdir -p -f /tmp"
  echo "put $(q "$RESTART") -o $(q "/$RESTART")"
  echo "put $(q "$WORK/new") -o $(q "/$MANIFEST")"
  echo "put $(q "$WORK/stale-new") -o $(q "/$STALE")"
  echo "bye"
} > "$WORK/switch.lftp"
echo "Restarting the app..."
again session 120 "$WORK/switch.lftp"

# 4) Clean up (best effort). A file that cannot be deleted does no harm.
{
  lftp_settings
  echo "set cmd:fail-exit no"
  while read -r f; do
    [ -n "$f" ] && echo "rm -f $(q "/$f")"
  done < "$WORK/remove"
  echo "rm -r -f $(q "/$STAGING")"
  echo "bye"
} > "$WORK/clean.lftp"
echo "Deleting files that are no longer used..."
session 300 "$WORK/clean.lftp" || echo "Some old files could not be deleted."
echo "Deploy complete."
