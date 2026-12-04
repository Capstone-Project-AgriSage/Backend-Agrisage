# Automatic deployment of the API to AWS

The API runs on one EC2 host in Singapore (`https://agrisage-api.56-10-168-188.sslip.io`, Amazon Linux 2023,
Docker, Caddy in front). The web apps are not here: Vercel deploys them from their own repositories.

## How a change reaches the host

```text
push / merge to main
  → CI (.github/workflows/ci.yml): build, offline tests, tests on a throwaway PostgreSQL
  → Publish API image (.github/workflows/publish-api-image.yml), only when CI passed:
       ghcr.io/capstone-project-agrisage/backend-agrisage:<short sha>  and  :main
  → on the host, agrisage-auto-deploy.timer runs deploy/aws/auto-deploy.sh every 2 minutes:
       pulls :main → checks migrations → swap-api.sh (rolls back by itself if the new container is not healthy)
```

The host pulls; GitHub never connects to it. No SSH key, server address or cloud credential is stored in GitHub, and
port 22 stays limited to the team's IP addresses.

From merge to the new API answering: about 10–15 minutes (CI) + 3–5 minutes (image) + up to 2 minutes (timer)
+ about 30 seconds while the container is swapped (requests fail during those seconds).

## Migrations are never applied by the deployment

Before swapping, the script compares the migrations compiled into the new image with `__EFMigrationsHistory` of the
database. If the database lacks one, nothing is deployed and the log says which migration is missing:

```text
c49a415: waiting, the database lacks migration(s): 20261210090000_Example
```

Apply the reviewed migration to the shared database as usual (announce it to the lead first). The next check, at most
2 minutes later, deploys the image. Deploying before the migration would run new code on an old schema.

## Logs, pause, manual deploy, rollback

All commands on the host (`ssh -i ~/.ssh/agrisage_aws_ed25519 ec2-user@56.10.168.188`).

| Task | Command |
|---|---|
| What the deployment did | `journalctl -u agrisage-auto-deploy --since today` |
| Running version | `sudo docker inspect agrisage-api --format '{{.Config.Image}}'` |
| Pause automatic deploys (e.g. during the defense) | `sudo systemctl stop agrisage-auto-deploy.timer` |
| Resume | `sudo systemctl start agrisage-auto-deploy.timer` |
| Deploy now instead of waiting | `sudo systemctl start agrisage-auto-deploy.service` |
| Deploy one exact commit | `sudo docker pull ghcr.io/capstone-project-agrisage/backend-agrisage:<short sha>` then `sudo docker tag` it as `agrisage-api:<short sha>` and `sudo /opt/agrisage/swap-api.sh agrisage-api:<short sha>` |
| Roll back to the previous container | `sudo docker rm -f agrisage-api && sudo docker rename agrisage-api-prev agrisage-api && sudo docker start agrisage-api` |

An image that was rolled back is written to `/opt/agrisage/auto-deploy.failed` and is not tried again; the next
commit on main produces a new image. After a manual rollback, stop the timer first, or it deploys `:main` again.

## Host files

| File | From |
|---|---|
| `/opt/agrisage/runtime.env` | secrets and settings of the API (root, mode 600), never in git |
| `/opt/agrisage/swap-api.sh` | `deploy/aws/swap-api.sh` |
| `/opt/agrisage/auto-deploy.sh` | `deploy/aws/auto-deploy.sh` |
| `/etc/systemd/system/agrisage-auto-deploy.{service,timer}` | `deploy/aws/` |

Install or update the scripts on a host:

```bash
scp -i ~/.ssh/agrisage_aws_ed25519 deploy/aws/* ec2-user@56.10.168.188:/tmp/
ssh -i ~/.ssh/agrisage_aws_ed25519 ec2-user@56.10.168.188 '
  sudo install -m 750 /tmp/auto-deploy.sh /tmp/swap-api.sh /opt/agrisage/ &&
  sudo install -m 644 /tmp/agrisage-auto-deploy.service /tmp/agrisage-auto-deploy.timer /etc/systemd/system/ &&
  sudo systemctl daemon-reload && sudo systemctl enable --now agrisage-auto-deploy.timer'
```

The package `backend-agrisage` must be public (GitHub → organization → Packages → backend-agrisage → Package
settings → Change visibility), because the host pulls without a token. The image holds only the compiled code of this
public repository; every secret comes from `runtime.env` at run time.
