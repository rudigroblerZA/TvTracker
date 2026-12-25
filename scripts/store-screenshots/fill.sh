#!/usr/bin/env bash
# Fills a running copy of the app (README.md) with invented members, and makes one of them, Tess Harper, the member
# whose screens are shown: on Plus, so nothing is marked as locked, and fond of the shows the pictures feature.
#
#   scripts/store-screenshots/fill.sh
set -euo pipefail
cd "$(dirname "$0")/../.."
gateway="${GATEWAY_URL:-http://localhost:5110}" keycloak="${KEYCLOAK_URL:-http://localhost:8080}"

load() { dotnet run --project src/Tools/TvTracker.LoadGen -- "$@" --url "$gateway" --keycloak "$keycloak" | tail -1; }
field() { python3 -c "import json, sys; print($1)"; }
token() {
  curl -fsS "$keycloak/realms/tvtracker/protocol/openid-connect/token" -d grant_type=password -d client_id=tvtracker-loadgen \
    -d "username=$1" -d "password=$2" | field 'json.load(sys.stdin)["access_token"]'
}
put() { curl -fsS -o /dev/null -X PUT -H "Authorization: Bearer $1" -H 'Content-Type: application/json' -d "$3" "$gateway$2"; }

load personas
load seed --users 14 --months 14

tess=$(token persona-tess load-test)
me=$(curl -fsS -H "Authorization: Bearer $tess" "$gateway/identity/api/v1/profile" | field 'json.load(sys.stdin)["userId"]')
put "$(token admin admin)" "/identity/api/v1/admin/plans/users/$me" '{"plan":"plus"}'

shows=$(curl -fsS "$gateway/catalog/api/v1/shows?pageSize=50")
for title in "The Lighthouse Keepers" "The Cartographer's Daughter" "Glass Republic"; do
  show=$(TITLE="$title" field 'next(s["id"] for s in json.load(sys.stdin)["items"] if s["title"] == __import__("os").environ["TITLE"])' <<< "$shows")
  put "$tess" "/ratings/api/v1/shows/$show/rating" '{"stars":5}'
  for user in 01 02 03 05 07 08 09 11; do
    put "$(token "load-00$user" load-test)" "/ratings/api/v1/shows/$show/rating" "{\"stars\":$((10#$user % 3 == 0 ? 4 : 5))}"
  done
done
echo "Filled. Give the insights a minute or two, then take the pictures."
