#!/usr/bin/env bash
# Deploys the app to this machine with Docker Compose (README, Deploying).
#
#   scripts/deploy.sh [directory]        # default: ~/tvtracker
#
# It publishes the AppHost to a compose file, builds each service's image, and starts everything. The directory keeps
# what must survive between deploys: .env (settings and generated secrets), the feature-flag overrides, and the
# compose file. Run it again to deploy a newer checkout; values already in .env are kept.
#
# The first run needs three things, as environment variables (later runs read them from .env):
#   PUBLIC_HOST     the site's host name, e.g. tv.example.com (its DNS must point at this machine). The mobile
#                   gateway is under it, at https://PUBLIC_HOST/api
#   OPERATOR_NAME   who runs the site, shown in the privacy policy and terms
#   CONTACT_EMAIL   where people can write to
# Optional: API_HOST, a host name of its own for the gateway as well, e.g. api.tv.example.com (its DNS likewise).
# Optional: PROXY_PORT, when a reverse proxy of your own (Caddy, nginx, a load balancer) already has ports 80 and 443
#           and holds the certificate: this deployment then listens on that port of this machine only, in plain
#           HTTP, for your proxy to send PUBLIC_HOST to (README, Deploying: behind your own reverse proxy).
#
# Needs: Docker with the compose plugin, the .NET SDK (global.json), the Aspire CLI (dotnet tool install -g Aspire.Cli),
# jq and openssl.
set -euo pipefail

repo=$(cd "$(dirname "$0")/.." && pwd)
home=${1:-$HOME/tvtracker}
apphost=$repo/src/TvTracker.AppHost
# Services that became part of another, as old:new. A deploy stops the old one's container and, once the new one has
# brought its rows across, drops its database (both further down). The same pairs are MergedServices.Queues (a test compares them)
# and each service's MergedDatabases.cs.
merged_services="tracking:catalog ratings:catalog notifications:social"

for tool in docker dotnet aspire jq openssl; do
  command -v "$tool" > /dev/null || { echo "Missing $tool." >&2; exit 1; }
done
docker compose version > /dev/null || { echo "Docker's compose plugin is missing." >&2; exit 1; }

mkdir -p "$home/flags" "$home/keycloak" "$home/backups"
env_file=$home/.env
touch "$env_file" && chmod 600 "$env_file"

# The value a key has: in .env already, else in this shell's environment, else nothing.
current() {
  local value
  value=$(grep -m1 "^$1=" "$env_file" | cut -d= -f2- || true)
  echo "${value:-${!1:-}}"
}

echo "Publishing the compose file..."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Restored first: the AppHost is an AppHost (IsAspireHost) by its Aspire.Hosting.AppHost package, so until that's
# restored `aspire publish` finds no AppHost and stops, printing nothing.
dotnet restore "$apphost" --nologo -v quiet > "$work/restore.log" 2>&1 || { cat "$work/restore.log" >&2; exit 1; }
(cd "$apphost" && aspire publish -o "$work" --non-interactive --nologo > "$work/publish.log" 2>&1) || { cat "$work/publish.log" >&2; exit 1; }
cp "$work/docker-compose.yaml" "$home/docker-compose.yaml"

# The tag: this checkout's commit, so a deploy of the same commit reuses its images.
tag=$(git -C "$repo" rev-parse --short HEAD 2> /dev/null || date +%Y%m%d%H%M%S)
# With changes not committed, the commit doesn't say what's being built: build afresh.
[[ -z $(git -C "$repo" status --porcelain 2> /dev/null) ]] || tag=$tag-$(date +%H%M%S)

# Every key the compose file wants is in the published .env; each gets a value here.
new_env=$work/env
: > "$new_env"
missing=()
for key in $(grep -o '^[A-Z0-9_]*=' "$work/.env" | tr -d =); do
  case $key in
    *_IMAGE)
      # WEBAPP_IMAGE -> the resource "webapp" -> its project, built below.
      value=tvtracker/$(echo "${key%_IMAGE}" | tr 'A-Z_' 'a-z-'):$tag ;;
    *_PORT)
      # The port .NET's container images listen on.
      value=8080 ;;
    # Written below, from the checked-in one.
    CADDY_BINDMOUNT_0) value=$home/Caddyfile ;;
    FLAGD_BINDMOUNT_0) value=$home/flags ;;
    KEYCLOAK_BINDMOUNT_0) value=$home/keycloak ;;
    # The sign-in pages' theme, straight from the checkout.
    KEYCLOAK_BINDMOUNT_1) value=$apphost/Themes ;;
    BACKUP_BINDMOUNT_0) value=$apphost/Deploy/backup.sh ;;
    BACKUP_BINDMOUNT_1 | OFFSITE_BINDMOUNT_1) value=$home/backups ;;
    OFFSITE_BINDMOUNT_0) value=$apphost/Deploy/offsite.sh ;;
    OFFSITE_BINDMOUNT_2) value=$home/flags ;;
    OFFSITE_BINDMOUNT_3) value=$env_file ;;
    # A mount this script doesn't know is a mistake here, not a setting to leave empty.
    *_BINDMOUNT_*) echo "The compose file has a mount this script doesn't know: $key." >&2; exit 1 ;;
    # Backups: how long they're kept, and the hour (UTC) the daily one is made.
    BACKUP_KEEP_DAYS) value=$(current "$key"); value=${value:-14} ;;
    BACKUP_HOUR_UTC) value=$(current "$key"); value=${value:-3} ;;
    PUBLIC_HOST | OPERATOR_NAME | CONTACT_EMAIL)
      value=$(current "$key")
      [[ -n $value ]] || missing+=("$key") ;;
    # Who sells plans: stripe unless the deployment says polar (README, Payments).
    PAYMENT_PROVIDER) value=$(current "$key"); value=${value:-stripe} ;;
    # Phone push: the hub is called tvtracker unless the deployment names another (README, Releasing the Android app).
    PUSH_HUB_NAME) value=$(current "$key"); value=${value:-tvtracker} ;;
    # The Android app this site's links open in (README, Releasing the Android app).
    ANDROID_APP_PACKAGE) value=$(current "$key"); value=${value:-com.tvtracker.mobile} ;;
    # Browser push: the key alerts are signed with, 32 random bytes as base64url. Kept, since a new one ends every
    # browser's push until its member turns it on again.
    WEBPUSH_PRIVATE_KEY)
      value=$(current "$key")
      [[ -n $value ]] || value=$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '=\n') ;;
    API_HOST | APP_ADMIN_EMAIL | STRIPE_* | POLAR_* | TVDB_* | JUSTWATCH_* | TMDB_* | GIPHY_* | EMAIL_* | PUSH_HUB_CONNECTION_STRING | ANDROID_APP_CERTIFICATES | GOOGLE_* | SMTP_* | OFFSITE_* | OPERATOR_ADDRESS | COMPANY_NUMBER | GOVERNING_LAW)
      # Optional: empty until there's an account. Without Stripe's, turn the `payments` flag off (README, Deploying).
      value=$(current "$key") ;;
    *)
      # Every other parameter is a secret this deployment makes up once and keeps.
      value=$(current "$key")
      [[ -n $value ]] || value=$(openssl rand -hex 24) ;;
  esac
  echo "$key=$value" >> "$new_env"
done
if (( ${#missing[@]} )); then
  echo "Set these and run again: ${missing[*]}" >&2
  exit 1
fi
# The deploy before this one, whose images are kept so that going back to it (deploying that commit again) builds
# nothing. It is the last one that started (DEPLOYED_TAG, written once `up` has succeeded), so a deploy that failed on
# the way doesn't count as one before, and neither does a deploy of the same commit again. A .env from before
# DEPLOYED_TAG was kept has the import tool's tag to go by.
was=$(grep '^DEPLOYED_TAG=' "$env_file" 2> /dev/null | cut -d= -f2 || true)
[[ -n $was ]] || was=$(grep '^IMPORT_CLI_IMAGE=' "$env_file" 2> /dev/null | sed 's/.*://' || true)
previous_tag=$(grep '^PREVIOUS_TAG=' "$env_file" 2> /dev/null | cut -d= -f2 || true)
[[ -z $was || $was == "$tag" ]] || previous_tag=$was
echo "PREVIOUS_TAG=$previous_tag" >> "$new_env"
# The import tool's image, for scripts/deploy-import.sh; not part of the compose file.
echo "IMPORT_CLI_IMAGE=tvtracker/import-cli:$tag" >> "$new_env"
# This script's own setting, likewise: the port a reverse proxy of your own sends the site to (empty for none).
proxy_port=$(current PROXY_PORT)
[[ -z $proxy_port || $proxy_port =~ ^[0-9]+$ ]] || { echo "PROXY_PORT is a port number, like 8088." >&2; exit 1; }
echo "PROXY_PORT=$proxy_port" >> "$new_env"
# Keys from an earlier deploy that this publish no longer asks for are kept, in case a later one does again.
grep -v -f <(sed 's/=.*/=/; s/^/^/' "$new_env") "$env_file" >> "$new_env" || true
cp "$new_env" "$env_file"

# The front door's routes: the site, with the gateway under /api, and the gateway's own host name when it has one.
# Written in place, so the file the running Caddy has open is the one that changes; it's told to re-read it below.
cat "$apphost/Deploy/Caddyfile" > "$home/Caddyfile"
[[ -z $(current API_HOST) ]] || cat "$apphost/Deploy/Caddyfile.apihost" >> "$home/Caddyfile"
if [[ -n $proxy_port ]]; then
  # Behind a reverse proxy of your own: it has ports 80 and 443 and the certificate, so this Caddy asks for none
  # (an http:// address), believes the proxy about who the visitor is, and is reachable from this machine only.
  # Strictly: the last address in X-Forwarded-For that isn't a proxy's, not the first, which a proxy that adds to the
  # header (nginx's $proxy_add_x_forwarded_for) passes on as the visitor sent it.
  routes=$(sed -E 's#^\{\$(PUBLIC_HOST|API_HOST)\} \{#http://{$\1} {#' "$home/Caddyfile")
  printf '{\n\tservers {\n\t\ttrusted_proxies static private_ranges\n\t\ttrusted_proxies_strict\n\t}\n}\n\n%s\n' "$routes" > "$home/Caddyfile"
  printf 'services:\n  caddy:\n    ports: !override\n      - "127.0.0.1:%s:80"\n' "$proxy_port" > "$home/docker-compose.override.yaml"
else
  rm -f "$home/docker-compose.override.yaml"
fi

# Feature flags: the checked-in defaults (replaced on every deploy), and the overrides the flags page writes (kept).
cp "$apphost/Flags/flagd.json" "$home/flags/flagd.json"
[[ -f $home/flags/overrides.json ]] || echo '{ "flags": {} }' > "$home/flags/overrides.json"
# Identity.API writes the overrides as its image's unprivileged user.
chmod -R a+rwX "$home/flags"

# Keycloak's realm, from the development one: without its demo and admin users (Identity.API creates the admin, with
# the password in .env) and without its client secrets (Identity.API sets them, from .env), and requiring HTTPS.
# Nobody can register at first: the admin's username would be anyone's to take until Identity.API has created the
# account and given it the admin role. It opens registration when it has (the attribute tells it this realm is waiting for that).
jq '.users |= map(select(.serviceAccountClientId)) | (.clients[] |= del(.secret)) | .sslRequired = "external" | .bruteForceProtected = true
    | .registrationAllowed = false | .attributes["tvtracker.registrationHeld"] = "true"' \
  "$apphost/Realms/tvtracker-realm.json" > "$home/keycloak/tvtracker-realm.json"
chmod -R a+rX "$home/keycloak"

echo "Building images ($tag)..."
# Builds a project as the image named, unless this commit's is there already.
build_image() {
  local name=$1 csproj=$2 image=$3
  if docker image inspect "$image" > /dev/null 2>&1; then
    echo "  $name: already built"
    return
  fi
  echo "  $name"
  dotnet publish "$csproj" -c Release -t:PublishContainer -p:ContainerRepository="${image%%:*}" -p:ContainerImageTag="${image##*:}" \
    --nologo -v quiet > "$work/build-$name.log" 2>&1 || { tail -30 "$work/build-$name.log" >&2; exit 1; }
}

# One image per service of ours in the compose file. The AppHost labels each with its project file (from the AppHost's
# folder); the compose file, read as `up` below reads it, gives the image each is to run. One line per service:
# name|image|project.
services=$(docker compose --project-name tvtracker --project-directory "$home" config --format json \
  | jq -r '.services | to_entries[] | select(.value.labels["tvtracker.project"]) | "\(.key)|\(.value.image // "")|\(.value.labels["tvtracker.project"])"')
[[ -n $services ]] || { echo "The compose file names no project to build." >&2; exit 1; }
while IFS='|' read -r resource image csproj; do
  [[ -n $image && -f $apphost/$csproj ]] || { echo "Can't build $resource: its image is '$image' and its project '$csproj'." >&2; exit 1; }
  build_image "$resource" "$apphost/$csproj" "$image"
done <<< "$services"
# Every image the publish asked for has to be one of those, or `up` would go looking for it on Docker Hub.
for key in $(grep -o '^[A-Z0-9_]*_IMAGE=' "$work/.env" | tr -d =); do
  cut -d'|' -f2 <<< "$services" | grep -qxF "$(current "$key")" \
    || { echo "Nothing builds $key ($(current "$key")): no service with a project has that image. Is $key also set in this shell?" >&2; exit 1; }
done
# And the import tool's, which isn't a service: scripts/deploy-import.sh runs it on demand.
build_image import-cli "$repo/src/Tools/Catalog.ImportCli/Catalog.ImportCli.csproj" "$(current IMPORT_CLI_IMAGE)"

# Tracking and Ratings became part of Catalog, and Notifications part of Social; each brings the old service's rows
# into its own database as it starts. The old ones stop first, so nothing is written to their databases behind that
# copy. None is in the compose file any more, so they are found by their labels; on a deployment that never had
# them, or has already lost them, there is nothing.
for merged in $merged_services; do
  old=${merged%%:*} into=${merged##*:}
  while read -r container; do
    [[ -n $container ]] || continue
    echo "Stopping $old-api, which is now part of $into-api..."
    docker stop "$container" > /dev/null
  done < <(docker ps -q --filter label=com.docker.compose.project=tvtracker --filter "label=com.docker.compose.service=$old-api" || true)
done

echo "Starting..."
docker compose --project-name tvtracker --project-directory "$home" up -d --remove-orphans
# Started: this is now the deploy the next one keeps the images of.
sed -i '/^DEPLOYED_TAG=/d' "$env_file"
echo "DEPLOYED_TAG=$tag" >> "$env_file"
# A Caddy that was already running keeps the routes it started with until told otherwise.
docker compose --project-name tvtracker --project-directory "$home" exec -T caddy caddy reload --config /etc/caddy/Caddyfile \
  > /dev/null 2>&1 || true

# The database has to accept the password every service was just given. It takes POSTGRES_PASSWORD only when its
# volume is first made, so a .env made afresh beside an older volume (a deleted .env, a deploy into another folder)
# leaves Keycloak and every service refused, which is far from obvious in their logs.
for _ in $(seq 30); do
  docker compose --project-name tvtracker --project-directory "$home" exec -T postgres pg_isready -q > /dev/null 2>&1 && break
  sleep 2
done
if ! tried=$(docker compose --project-name tvtracker --project-directory "$home" exec -T postgres \
    sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -d postgres -Atc "select 1"' 2>&1) \
    && [[ $tried == *"password authentication failed"* ]]; then
  cat >&2 <<EOF

The database doesn't accept the password in $env_file: its volume was made with another one, by an earlier deployment
whose .env this isn't. Keycloak and every service will fail with "password authentication failed" until that's put right.
  - If you still have that deployment's .env, put its POSTGRES_PASSWORD line in $env_file and run this again; or
  - scripts/deploy-db-password.sh $home     sets the database's password to this .env's, keeping the data; or
  - docker compose -p tvtracker --project-directory $home down -v     starts empty, deleting everything it holds.
EOF
  exit 1
fi

# The Research service is gone (--remove-orphans above stops its container), and its database held members' ids and
# names: it goes too. Nothing is dropped, or said, where there isn't one.
if docker compose --project-name tvtracker --project-directory "$home" exec -T postgres \
    sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -d postgres -Atc "select 1 from pg_database where datname = '"'"'researchdb'"'"'"' 2> /dev/null \
    | grep -x 1 > /dev/null; then
  echo "Dropping researchdb, the removed Research service's database..."
  docker compose --project-name tvtracker --project-directory "$home" exec -T postgres \
    sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -d postgres -c "drop database if exists researchdb with (force)"' \
    || echo "Couldn't drop researchdb; the next deploy tries again." >&2
fi

# Recommendations became part of Analytics. Its database held one thing nothing else has: the shows members said they
# aren't interested in. Those go to Analytics' database once Analytics.API has made their table there (it does as it
# starts), and then the old database goes. Everything else in it was a copy, or is worked out again. If the move
# doesn't happen, the old database is kept and the next deploy tries again.
pg() {
  docker compose --project-name tvtracker --project-directory "$home" exec -T postgres \
    sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -v ON_ERROR_STOP=1 "$@"' psql "$@"
}
if pg -d postgres -Atc "select 1 from pg_database where datname = 'recommendationsdb'" 2> /dev/null | grep -x 1 > /dev/null; then
  echo "Moving members' dismissed shows from recommendationsdb to analyticsdb..."
  moved=
  for _ in $(seq 60); do
    if pg -d analyticsdb -Atc "select to_regclass('public.recommendation_dismissals') is not null" 2> /dev/null | grep -x t > /dev/null; then
      # Through a table of its own, so a deploy run twice (or a show dismissed again since) adds nothing twice.
      # Analytics.API is up by now and may have stored a list that picks one of these shows: the show leaves the
      # list, and the member's list is due to be worked out again (the mark is MarkRecommendationsDueAsync's, in
      # Analytics.Data/Recommender.cs: keep the two alike).
      if pg -d recommendationsdb -c 'copy (select "UserId", "ShowId", "DismissedAtUtc" from dismissals) to stdout' \
          | pg -d analyticsdb -q \
              -c 'create temp table moved (like recommendation_dismissals)' \
              -c 'copy moved ("UserId", "ShowId", "DismissedAtUtc") from stdin' \
              -c 'insert into recommendation_dismissals select * from moved on conflict do nothing' \
              -c 'delete from user_recommendations r using moved m where r."UserId" = m."UserId" and r."ShowId" = m."ShowId"' \
              -c 'insert into recommendations_due ("UserId", "MarkedAtUtc", "Version") select distinct "UserId", now(), 0 from moved on conflict ("UserId") do update set "Version" = recommendations_due."Version" + 1'; then
        moved=yes
      fi
      break
    fi
    sleep 5
  done
  if [[ -n $moved ]]; then
    echo "Dropping recommendationsdb, the database of the service that is now part of Analytics..."
    pg -d postgres -c "drop database if exists recommendationsdb with (force)" > /dev/null \
      || echo "Couldn't drop recommendationsdb; the next deploy tries again." >&2
  else
    echo "Couldn't move the dismissed shows (is analytics-api up?); recommendationsdb is kept, and the next deploy tries again." >&2
  fi
fi

# Tracking and Ratings became part of Catalog, and Notifications part of Social. The service that took one in copies
# members' rows out of its database as it starts, before it answers anything (Catalog.Data's and Social.Data's
# MergedDatabases.cs), and records each database it has brought across in its moved_databases, in the same
# transaction as the rows. An old database goes once that record is there, and not before: if the service isn't up,
# or the copy failed, the database is kept and the next deploy looks again.
for merged in $merged_services; do
  old=${merged%%:*}db into=${merged##*:}
  if pg -d postgres -Atc "select 1 from pg_database where datname = '$old'" 2> /dev/null | grep -x 1 > /dev/null; then
    echo "Waiting for $into-api to bring $old's rows into ${into}db..."
    rows=
    for _ in $(seq 60); do
      rows=$(pg -d "${into}db" -Atc "select \"Rows\" from moved_databases where \"Name\" = '$old'" 2> /dev/null || true)
      [[ -n $rows ]] && break
      sleep 5
    done
    if [[ -n $rows ]]; then
      echo "Dropping $old: its $rows rows are in ${into}db now."
      pg -d postgres -c "drop database if exists $old with (force)" > /dev/null \
        || echo "Couldn't drop $old; the next deploy tries again." >&2
    else
      echo "$into-api hasn't brought $old across after five minutes (docker compose -p tvtracker logs $into-api); $old is kept, and the next deploy looks again." >&2
    fi
  fi
done

# Payments and affiliates became Financials', which copied their rows into its own database; the old tables stayed behind
# in Identity's and Catalog's, unread, holding members' ids and payments that deleting an account doesn't reach. They go
# now, one old database at a time, after a backup of everything (kept as long as any other; README, Backups). First it
# has to be shown that they were copied, which not every deployment did: the copy took all of a database's in one
# transaction and kept their ids, so one old id among Financials' rows proves it. Rows alone would not: Financials makes
# its own. Where there is no old id to look for, a table Financials has nothing in is reason enough to keep them.
drop_moved_tables() { # the old database, its old tables with ids to look for, "--", and the others
  local db=$1 table old new found here="" missing="" copied="" by_id=yes
  shift
  for table in "$@"; do
    [[ $table != -- ]] || { by_id=; continue; }
    [[ $(pg -d "$db" -Atc "select to_regclass('public.$table') is not null" 2> /dev/null) == t ]] || continue
    here+="${here:+, }$table"
    # Not counted is not known: it stays.
    old=$(pg -d "$db" -Atc "select count(*) from $table" 2> /dev/null || echo unknown)
    [[ $old != 0 ]] || continue
    if [[ -n $by_id ]]; then
      found=$(pg -d "$db" -c "copy (select \"Id\"::text from $table) to stdout" 2> /dev/null \
        | pg -d financialsdb -qAt -c 'create temp table old_ids (id text)' -c 'copy old_ids from stdin' \
            -c "select count(*) from $table n join old_ids o on o.id = n.\"Id\"::text" 2> /dev/null || echo 0)
      if [[ $found =~ ^[0-9]+$ ]] && (( found > 0 )); then copied=yes; else missing+="${missing:+, }$table ($old rows)"; fi
    else
      new=$(pg -d financialsdb -Atc "select count(*) from $table" 2> /dev/null || echo 0)
      [[ $old != unknown && $new != 0 ]] || missing+="${missing:+, }$table ($old rows)"
    fi
  done
  # Copied: what is missing has been deleted since. The tables without ids came in the same transaction.
  [[ -z $copied ]] || missing=
  [[ -n $here ]] || return 0
  if [[ -n $missing ]]; then
    echo "Kept $db's old payment or affiliate tables: financialsdb has none of what is in $missing. If they were never copied, see README, Upgrading a deployment from before the move; if what was in them has been deleted since, drop them by hand: $here." >&2
    return 0
  fi
  if [[ -z ${backed_up:-} ]]; then
    echo "Backing up before old tables are dropped..."
    docker compose --project-name tvtracker --project-directory "$home" run --rm --no-deps -T --entrypoint bash backup /backup.sh once < /dev/null \
      || { echo "The backup failed, so $db's old tables ($here) are kept; the next deploy tries again." >&2; return 0; }
    backed_up=yes
  fi
  echo "Dropping $db's old tables, which are Financials' now: $here."
  pg -d "$db" -c "drop table $here" > /dev/null || echo "Couldn't drop them; the next deploy tries again." >&2
}
drop_moved_tables identitydb payment_receipts subscriptions checkout_sessions -- payment_settings processed_payment_events
drop_moved_tables catalogdb affiliate_conversions outbound_clicks -- affiliate_programs

# Nobody can sign in until Identity.API has set Keycloak up (its realm's secrets, then the admin account), which
# takes a minute or so after it starts: wait for it, so "Deployed" means it works. A deploy that left Identity.API
# running finds it long done; its log's line saying so may be gone by then, so one up for ten minutes isn't waited on.
identity=$(docker compose --project-name tvtracker --project-directory "$home" ps -q identity-api 2> /dev/null | head -1 || true)
started=$(docker inspect -f '{{.State.StartedAt}}' "$identity" 2> /dev/null || true)
if [[ -n $started ]] && (( $(date +%s) - $(date -d "$started" +%s) < 600 )); then
  echo "Waiting for sign-in to be ready..."
  ready=
  for _ in $(seq 60); do
    # Not grep -q: it stops reading at the first match, which ends docker's side of the pipe with an error, and
    # under pipefail that reads as "not found" once the log is longer than a pipe holds.
    # Since this start only: a restarted container keeps the log of its earlier runs.
    if docker logs --since "$started" "$identity" 2>&1 | grep "is ready in Keycloak" > /dev/null; then
      ready=yes
      break
    fi
    sleep 5
  done
  [[ -n $ready ]] || echo "Sign-in isn't ready after five minutes: docker compose -p tvtracker logs identity-api keycloak" >&2
fi

# Every deploy builds its own images (tvtracker/<service>:<commit>), and the ones before it stay on the disk until
# they are taken off: the earlier deploys' go now, but for the one before this (PREVIOUS_TAG), and their layers with
# them. Only ours, and only those no container uses (docker refuses the rest, which is left at that): other images
# on this machine aren't touched, untagged ones included.
echo "Removing images of earlier deploys..."
before=$(df --output=avail -B1 /var/lib/docker 2> /dev/null | tail -1 || true)
while read -r old; do
  [[ -z $old || $old == *":$tag" || ( -n $previous_tag && $old == *":$previous_tag" ) ]] || docker image rm "$old" > /dev/null 2>&1 || true
done < <(docker image ls --format '{{.Repository}}:{{.Tag}}' 'tvtracker/*' 2> /dev/null || true)
after=$(df --output=avail -B1 /var/lib/docker 2> /dev/null | tail -1 || true)
if [[ $before =~ ^[0-9]+$ && $after =~ ^[0-9]+$ ]] && (( after > before )); then
  echo "  freed $(numfmt --to=iec $((after - before)))"
fi

echo
echo "Deployed to $home. The site: https://$(current PUBLIC_HOST)"
[[ -z $proxy_port ]] || echo "Behind your reverse proxy: have it send $(current PUBLIC_HOST) to http://127.0.0.1:$proxy_port, keeping the Host header."
gateway=https://$(current PUBLIC_HOST)/api
[[ -z $(current API_HOST) ]] || gateway="$gateway and https://$(current API_HOST)"
echo "The mobile gateway: $gateway"
echo "The admin signs in as 'admin' with this deployment's own password: grep APP_ADMIN_PASSWORD $env_file"
[[ -n $(current APP_ADMIN_EMAIL) ]] || echo "The admin has no real email address, so gets no mail: set APP_ADMIN_EMAIL in $env_file and run this again."
echo "The development logins (demo / demo, admin / admin) don't exist here; anyone else registers from the sign-in page."
echo "To fill the catalog in bulk: scripts/deploy-import.sh top 500 (README, Deploying)."
if [[ -n $(current OFFSITE_BUCKET) ]]; then
  echo "Backups: daily, in $home/backups, and copied encrypted to $(current OFFSITE_BUCKET). Keep OFFSITE_PASSPHRASE somewhere else too."
else
  echo "Backups: daily, in $home/backups ONLY. Set OFFSITE_* in $env_file to copy them off this machine (README, Deploying)."
fi
echo "Logs, traces and metrics: ssh -L 18888:localhost:18888 <this machine>, then http://localhost:18888"
