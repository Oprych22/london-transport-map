#!/usr/bin/env bash
# Everything that must pass before a merge: the .NET tests, and the web tests once web/ exists, at the same time.
set -uo pipefail
cd "$(dirname "$0")" || exit 1
dotnet=${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}
"$dotnet" test --solution Transport.slnx & net=$!
web=
if [[ -f web/package.json ]]; then (cd web && npm test) & web=$!; fi
failed=0
wait "$net" || failed=1
if [[ -n $web ]]; then wait "$web" || failed=1; fi
exit $failed
