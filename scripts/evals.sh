#!/usr/bin/env sh
# Runs the prompt cases on the local model (Ollama, free), skipping the ones for Claude, and says what changed since
# the last run. Before a release, or after editing a prompt: scripts/evals.sh [filter] (EVALS_ALL=1 to include Claude)
set -e
root=$(cd "$(dirname "$0")/.." && pwd)
if ! curl -sf --max-time 3 http://localhost:11434/api/tags > /dev/null; then
    echo 'Ollama non risponde su localhost:11434: avvialo (ollama serve) e riprova.'
    exit 1
fi

set -- ${1:+--filter "$1"}
[ "${EVALS_ALL:-}" = 1 ] || set -- --local-only "$@"
exec dotnet run --project "$root/tests/Buddy.Evals" -- "$@"