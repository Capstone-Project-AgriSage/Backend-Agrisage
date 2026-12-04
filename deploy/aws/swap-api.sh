#!/usr/bin/env bash
# Swap the agrisage-api container to a new image with the same run settings; roll back if it is not healthy.
# Usage (as root): swap-api.sh <new-image>
set -u
NEW="$1"
exec 9>/opt/agrisage/api-deploy.lock
flock -n 9 || { echo "LOCKED: another deploy holds api-deploy.lock"; exit 1; }
docker image inspect "$NEW" >/dev/null || { echo "NO IMAGE $NEW"; exit 1; }
OLD_IMG=$(docker inspect agrisage-api --format '{{.Config.Image}}')
echo "old=$OLD_IMG new=$NEW"
docker rm -f agrisage-api-prev >/dev/null 2>&1
docker rename agrisage-api agrisage-api-prev
docker stop agrisage-api-prev >/dev/null
echo "stopped old at $(date -u +%T)"
docker run -d --name agrisage-api --network agrisage --network-alias api --restart unless-stopped \
  --memory 1200m --cpus 1.5 --log-opt max-size=10m --log-opt max-file=3 \
  --health-cmd 'curl --fail --silent http://localhost:8080/health || exit 1' \
  --health-interval 30s --health-timeout 5s --health-start-period 30s --health-retries 3 \
  --env-file /opt/agrisage/runtime.env "$NEW" >/dev/null || STATUS=failed
for i in $(seq 1 40); do
  STATUS=$(docker inspect agrisage-api --format '{{.State.Health.Status}}' 2>/dev/null || echo missing)
  [ "$STATUS" = healthy ] && break
  [ "$STATUS" = unhealthy ] && break
  [ "$(docker inspect agrisage-api --format '{{.State.Running}}' 2>/dev/null)" = true ] || { STATUS=exited; break; }
  sleep 5
done
echo "new status=$STATUS at $(date -u +%T)"
if [ "$STATUS" != healthy ]; then
  echo "--- new container log (tail) ---"; docker logs --tail 40 agrisage-api 2>&1 | cut -c1-300
  docker rm -f agrisage-api >/dev/null 2>&1
  docker rename agrisage-api-prev agrisage-api && docker start agrisage-api >/dev/null
  echo "ROLLED_BACK to $OLD_IMG"; exit 2
fi
echo "SWAPPED: agrisage-api-prev ($OLD_IMG) kept stopped for rollback"
