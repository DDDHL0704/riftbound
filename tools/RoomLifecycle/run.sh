#!/usr/bin/env bash
# From the repository root on the Windows test worker with .NET 10 and PostgreSQL 16:
#   bash tools/RoomLifecycle/run.sh 20261231
#   bash tools/RoomLifecycle/run.sh 20261231 preflight  # release checks, 10 minute runtime limit
#   bash tools/RoomLifecycle/run.sh 20261231 deadlines  # adds real 10 and 2 minute waits
#   bash tools/RoomLifecycle/run.sh 20261231 retries single 1  # one room first
#   bash tools/RoomLifecycle/run.sh 20261231 retries  # three rooms per format
# Reuse the seed for the same client choices. Server shuffles and tournament draws stay random.
# Only this run's owner can reach the temporary Unix socket.
set -euo pipefail
if ! command -v initdb >/dev/null; then export PATH="$(pg_config --bindir):$PATH"; fi
work=$(mktemp -d)
cleanup() {
    if [[ -f "$work/data/postmaster.pid" ]]; then
        pg_ctl -D "$work/data" -m fast -w stop >/dev/null || return 1
    fi
    rm -rf -- "$work"
}
trap cleanup EXIT
initdb -D "$work/data" --no-locale --encoding=UTF8 --auth-local=trust --auth-host=reject >/dev/null
pg_ctl -D "$work/data" -o "-k $work -h ''" -l "$work/pg.log" -w start >/dev/null
createdb -h "$work" room_walk
for migration in src/Riftbound.Persistence/Sql/*.sql; do
    PGOPTIONS='--client-min-messages=warning' psql -X -h "$work" -d room_walk -q -v ON_ERROR_STOP=1 -f "$migration" >/dev/null
done
export ConnectionStrings__Riftbound="Host=$work;Database=room_walk;Username=$(id -un);SSL Mode=Disable"
dotnet build src/Riftbound.Api -m:1 -v:q
dotnet build tools/RoomLifecycle -m:1 -v:q
dotnet tools/RoomLifecycle/bin/Debug/net10.0/RoomLifecycle.dll "$@"
