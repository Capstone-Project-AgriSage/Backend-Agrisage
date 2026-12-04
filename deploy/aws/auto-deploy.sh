#!/usr/bin/env bash
# Pull-based deployment of the API on the AWS host (docs/deployment/AWS_AUTO_DEPLOY.md).
# Run as root by agrisage-auto-deploy.timer every 2 minutes. It
#   1. pulls ghcr.io/capstone-project-agrisage/backend-agrisage:main (published after CI passes on main);
#   2. stops if that image already runs, or was rolled back before;
#   3. waits (deploys nothing) while the image has EF migrations the database has not got yet: applying a migration
#      to the shared database stays a reviewed, approved step of the team;
#   4. otherwise swaps the container with swap-api.sh, which rolls back by itself when the new one is not healthy.
# Secrets stay in /opt/agrisage/runtime.env and are never printed.
set -uo pipefail

IMAGE=${AUTO_DEPLOY_IMAGE:-ghcr.io/capstone-project-agrisage/backend-agrisage:main}
DIR=/opt/agrisage
FAILED=$DIR/auto-deploy.failed      # image ids that were rolled back: wait for a newer image
NOTE=$DIR/auto-deploy.note          # last "cannot pull" / "waiting for migrations" message, so it is logged once
DRY=${AUTO_DEPLOY_DRY_RUN:-}         # 1 = check everything, swap nothing (also skips the pull when the image is local)

log() { echo "$(date -u +%FT%TZ) $*"; }
once() { [ "$(cat "$NOTE" 2>/dev/null)" = "$*" ] || { log "$*"; echo "$*" > "$NOTE"; }; }

exec 8>"$DIR/auto-deploy.lock"
flock -n 8 || exit 0

if ! docker pull -q "$IMAGE" >/dev/null 2>&1 && ! { [ -n "$DRY" ] && docker image inspect "$IMAGE" >/dev/null 2>&1; }; then
  once "cannot pull $IMAGE (not published yet, registry down, or the package is not public)"; exit 0
fi
NEW_ID=$(docker image inspect "$IMAGE" --format '{{.Id}}')
CUR_ID=$(docker inspect agrisage-api --format '{{.Image}}' 2>/dev/null || true)
[ "$NEW_ID" = "$CUR_ID" ] && exit 0
grep -qxF "$NEW_ID" "$FAILED" 2>/dev/null && exit 0

REV=$(docker image inspect "$IMAGE" --format '{{index .Config.Labels "org.opencontainers.image.revision"}}')
SHORT=${REV:0:7}
[ -n "$SHORT" ] || SHORT=${NEW_ID#sha256:}; SHORT=${SHORT:0:7}

# Migrations compiled into the new image vs. the ones applied to the database.
NEED=$(docker run --rm --entrypoint sh "$IMAGE" -c \
  "grep -aoE '20[0-9]{12}_[A-Za-z0-9]+' /app/AgriSage.Infrastructure.dll | sort -u")
HAVE=$(docker run --rm --env-file "$DIR/runtime.env" postgres:17-alpine sh -c '
  mode=$(echo "${Database__SslMode:-require}" | tr "A-Z" "a-z")
  PGPASSWORD="$Database__Password" PGCONNECT_TIMEOUT=15 psql -XAtq \
    "host=$Database__Host port=${Database__Port:-5432} dbname=$Database__Database user=$Database__Username sslmode=$mode" \
    -c "select \"MigrationId\" from \"__EFMigrationsHistory\" order by 1"' 2>/dev/null | sort -u)
if [ -z "$NEED" ] || [ -z "$HAVE" ]; then
  once "$SHORT: cannot compare migrations (image or database unreadable); not deploying"; exit 0
fi
MISSING=$(comm -23 <(echo "$NEED") <(echo "$HAVE") | tr '\n' ' ')
if [ -n "$MISSING" ]; then
  once "$SHORT: waiting, the database lacks migration(s): $MISSING"
  exit 0
fi
rm -f "$NOTE"
if [ -n "$DRY" ]; then log "$SHORT: dry run, would deploy (migrations: $(echo "$NEED" | wc -l) in image, all in the database)"; exit 0; fi

TAG="agrisage-api:$SHORT"
docker tag "$IMAGE" "$TAG"
log "$SHORT: deploying $TAG"
"$DIR/swap-api.sh" "$TAG"
rc=$?
if [ $rc -ne 0 ]; then
  echo "$NEW_ID" >> "$FAILED"
  log "$SHORT: swap failed (exit $rc); it will not be retried, push a fix"
  exit 0
fi
log "$SHORT: deployed"

# Keep only the running image and the rollback one (each is about 560 MB on a 20 GB disk).
KEEP=$(docker inspect agrisage-api agrisage-api-prev --format '{{.Image}}' 2>/dev/null)
docker images agrisage-api --format '{{.ID}} {{.Repository}}:{{.Tag}}' | while read -r id ref; do
  echo "$KEEP" | grep -q "${id}" || docker rmi "$ref" >/dev/null 2>&1 || true
done
docker image prune -f >/dev/null 2>&1 || true
