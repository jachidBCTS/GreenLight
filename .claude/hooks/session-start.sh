#!/bin/bash
# Owner's request (Dec 16, 2026): every cloud session starts on the newest copy of the work branch, so the
# change queue (docs/QUEUE.md) and notes are current. Never stops the session: on any problem it says so and goes on.
set -uo pipefail

if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then exit 0; fi
cd "${CLAUDE_PROJECT_DIR:-.}" || exit 0

branch=claude/school-agentic-workflow-5wdvee
# The repository was renamed (Dec 2026); use the new address so pushes and PRs need no redirect.
case "$(git remote get-url origin 2>/dev/null)" in
  *legendary-octo-umbrella*) git remote set-url origin https://github.com/jachidBCTS/GreenLight.git ;;
esac

if ! timeout 60 git fetch -q origin "$branch" 2>/dev/null; then
  echo "Session start: could not fetch $branch from GitHub. Run 'git fetch origin $branch' before reading docs/QUEUE.md."
  exit 0
fi

current=$(git rev-parse --abbrev-ref HEAD 2>/dev/null)
if [ "$current" != "$branch" ]; then
  if [ -z "$(git status --porcelain)" ] && git checkout -q -B "$branch" "origin/$branch" 2>/dev/null; then
    echo "Session start: switched to $branch at $(git log -1 --format='%h %s')."
  else
    echo "Session start: on '$current', not $branch; left as is. The newest queue is on origin/$branch."
  fi
  exit 0
fi

if [ "$(git rev-parse HEAD)" = "$(git rev-parse "origin/$branch")" ]; then
  echo "Session start: $branch is up to date ($(git log -1 --format='%h %s'))."
elif [ -n "$(git status --porcelain)" ]; then
  echo "Session start: $branch has uncommitted changes, so it was not updated. Compare with origin/$branch before reading the queue."
elif git merge -q --ff-only "origin/$branch" 2>/dev/null; then
  echo "Session start: updated $branch to $(git log -1 --format='%h %s')."
else
  echo "Session start: $branch has local commits that are not on GitHub, so it was not updated. Check 'git status' before reading the queue."
fi
exit 0
