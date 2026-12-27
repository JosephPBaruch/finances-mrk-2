# Production Backup and Recovery

This guide covers the two items required to recover a production Finance App deployment:

1. The Docker `finance-data` volume, which contains the SQLite database.
2. The exact `ENCRYPTION_KEY` used to encrypt stored Plaid access tokens.

Back up both items, but keep them under separate access controls. The database contains personal financial information even though Plaid access tokens are encrypted.

## Important warnings

- Never run `./scripts/docker-production.sh down -v` as part of a backup. The `-v` option deletes the application volume.
- Never generate a new encryption key during a deployment or restore. Changing or losing the key makes existing Plaid access tokens unreadable.
- Do not copy only `finance.db` while the API is writing to it. Stop the API first and archive the entire volume so any SQLite journal or WAL files remain with the database.
- Do not commit `production.env`, database archives, or encryption keys to Git.

## Recommended storage policy

- Create a backup daily and before application or host upgrades.
- Retain at least 7 daily, 4 weekly, and several monthly backups.
- Keep at least one encrypted copy off the Docker host.
- Store the encryption key in a password manager or secrets manager and keep a second encrypted offline recovery copy.
- Test a restore periodically. A backup is not proven until it has been restored successfully.

## Back up the Docker volume

Run these commands from the repository root while the production application is running.

First, choose an absolute directory on encrypted storage. Prefer a location outside the repository:

```bash
backup_root="/absolute/path/to/secure-finance-backups"
backup_stamp="$(date -u +%Y%m%dT%H%M%SZ)"
backup_dir="${backup_root}/${backup_stamp}"

mkdir -p "$backup_dir"
chmod 700 "$backup_dir"
```

Resolve the actual Docker volume name from the API container:

```bash
api_container="$(./scripts/docker-production.sh ps -aq api)"
finance_volume="$(docker inspect "$api_container" \
  --format '{{range .Mounts}}{{if eq .Destination "/data"}}{{.Name}}{{end}}{{end}}')"

test -n "$finance_volume" || {
  echo "Could not locate the finance-data volume"
  exit 1
}
```

Stop the API, archive the complete volume, and restart the API. The frontend may remain available during this short interval, but API requests will fail until the API restarts.

```bash
./scripts/docker-production.sh stop api

docker run --rm \
  -v "${finance_volume}:/data:ro" \
  -v "${backup_dir}:/backup" \
  alpine:3.22 \
  tar -czf /backup/finance-data.tar.gz -C /data .

backup_status=$?
./scripts/docker-production.sh start api
test "$backup_status" -eq 0 || exit "$backup_status"
```

Create a checksum and restrict access to the resulting files:

```bash
(
  cd "$backup_dir"
  shasum -a 256 finance-data.tar.gz > finance-data.tar.gz.sha256
)

chmod 600 "$backup_dir"/*
```

## Verify the backup

Replace the timestamp below with the backup directory that was created:

```bash
backup_dir="/absolute/path/to/secure-finance-backups/TIMESTAMP"

cd "$backup_dir"
shasum -a 256 -c finance-data.tar.gz.sha256
tar -tzf finance-data.tar.gz
```

The checksum should report `OK`, and the archive listing should include `finance.db`. Checksum verification detects archive damage or modification; it does not replace a test restore.

## Back up the encryption key

Store the exact `ENCRYPTION_KEY` value from `production.env` in a reputable password manager or secrets manager. Also store an encrypted offline recovery copy in a separate location.

The recovery record should include:

- `ENCRYPTION_KEY`
- Plaid client ID and Production secret
- Registered Plaid HTTPS redirect URI
- Key creation date or version
- The location of the database backups
- A link or copy of these recovery instructions

Protect the working environment file on the Docker host:

```bash
chmod 600 production.env
```

Avoid placing an unencrypted copy of `production.env` beside the database archive. Separating the key from the data reduces the impact of a stolen backup.

## Restore a backup

Restoring replaces the current production database. Confirm the archive path, create a fresh backup of the current volume if possible, and schedule downtime before proceeding.

### 1. Restore production secrets

Create `production.env` from the template and populate it with the original encryption key and current Plaid credentials:

```bash
cp production.env.example production.env
chmod 600 production.env
```

Do not generate a new `ENCRYPTION_KEY`. Retrieve the original value from the protected recovery record.

### 2. Resolve the destination volume

Create the Compose resources if they do not already exist, then resolve the volume name:

```bash
./scripts/docker-production.sh create

api_container="$(./scripts/docker-production.sh ps -aq api)"
finance_volume="$(docker inspect "$api_container" \
  --format '{{range .Mounts}}{{if eq .Destination "/data"}}{{.Name}}{{end}}{{end}}')"

test -n "$finance_volume" || {
  echo "Could not locate the finance-data volume"
  exit 1
}
```

### 3. Verify and restore the archive

Set the backup directory and verify its checksum before changing the destination volume:

```bash
backup_dir="/absolute/path/to/secure-finance-backups/TIMESTAMP"

(
  cd "$backup_dir"
  shasum -a 256 -c finance-data.tar.gz.sha256
)
```

Stop the application without deleting its volume:

```bash
./scripts/docker-production.sh down
```

The next command permanently replaces the contents of the selected volume. Recheck both `finance_volume` and `backup_dir` before running it.

```bash
echo "Destination volume: $finance_volume"
echo "Source backup: $backup_dir/finance-data.tar.gz"
```

After confirming those values, restore the archive and apply the ownership expected by the .NET container:

```bash
docker run --rm \
  -v "${finance_volume}:/data" \
  -v "${backup_dir}:/backup:ro" \
  alpine:3.22 \
  sh -ceu '
    find /data -mindepth 1 -maxdepth 1 -exec rm -rf -- {} +
    tar -xzf /backup/finance-data.tar.gz -C /data
    chown -R 1654:1654 /data
    chmod 770 /data
  '
```

### 4. Start and validate the application

```bash
./scripts/docker-production.sh up -d
./scripts/docker-production.sh ps
./scripts/docker-production.sh logs --tail=100 api
```

Sign in and verify that accounts, transactions, categories, and bank connections are present. Run a bank sync only after confirming that the restored data can be read successfully.

## References

- [Docker: Back up, restore, or migrate data volumes](https://docs.docker.com/engine/storage/volumes/#back-up-restore-or-migrate-data-volumes)
- [SQLite: Backup or restore while a transaction is active](https://www.sqlite.org/howtocorrupt.html#_backup_or_restore_while_a_transaction_is_active)
- [SQLite: Write-ahead logging](https://www.sqlite.org/wal.html)
