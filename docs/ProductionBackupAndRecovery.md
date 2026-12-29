# Production Backup and Recovery

A recoverable Finance App installation needs both of these items:

1. The persistent data directory, normally `~/Library/Application Support/FinanceApp/data`.
2. The exact `ENCRYPTION_KEY` stored in the persistent `production.env` file.

The data directory contains SQLite, its journal files, and ASP.NET cookie-protection keys.
Plaid access tokens in SQLite are encrypted, but the database still contains sensitive
financial data. Keep the database backup and encryption-key backup under separate access
controls.

For a one-time migration from this project's older Docker named-volume deployment, use
`./scripts/docker-production.sh migrate-volume EXISTING_VOLUME_NAME` as described in the
README. It copies the old data without deleting the source volume.

## Important warnings

- Never generate a new encryption key during a deployment or restore. Losing it makes the saved Plaid connections unreadable.
- Stop the API before copying SQLite so the database and any journal files form a consistent set.
- Do not commit the environment file, database, or backups to Git.
- The app now uses a host directory rather than a Docker named volume. Docker commands such as `down -v` do not delete it; remove it manually only when you intentionally want to erase all finance data.

## Back up on macOS

Choose an encrypted backup location outside the application directory, then stop the API
briefly and archive the complete data directory:

```bash
app_home="$HOME/Library/Application Support/FinanceApp"
backup_root="$HOME/FinanceApp Backups"
backup_stamp="$(date -u +%Y%m%dT%H%M%SZ)"
backup_dir="$backup_root/$backup_stamp"

mkdir -p "$backup_dir"
chmod 700 "$backup_dir"

./scripts/docker-production.sh stop api
tar -czf "$backup_dir/finance-data.tar.gz" -C "$app_home/data" .
backup_status=$?
./scripts/docker-production.sh start api
test "$backup_status" -eq 0 || exit "$backup_status"

shasum -a 256 "$backup_dir/finance-data.tar.gz" > "$backup_dir/finance-data.tar.gz.sha256"
chmod 600 "$backup_dir"/*
```

If `FINANCE_APP_HOME`, `FINANCE_ENV_FILE`, or `FINANCE_DATA_DIR` is customized, use the
corresponding actual data path instead. Create a backup daily and before app, Docker
Desktop, or macOS upgrades. Keep at least one encrypted copy off the Mac.

Store the exact `ENCRYPTION_KEY` in a password manager and keep a second encrypted offline
recovery copy. Also record the Plaid client ID, Production secret, registered redirect URI,
and backup location. Restrict the working configuration file:

```bash
chmod 600 "$HOME/Library/Application Support/FinanceApp/production.env"
```

## Verify a backup

```bash
backup_dir="$HOME/FinanceApp Backups/TIMESTAMP"
shasum -a 256 -c "$backup_dir/finance-data.tar.gz.sha256"
tar -tzf "$backup_dir/finance-data.tar.gz"
```

The checksum should report `OK`, and the archive should include `finance.db`. A periodic
test restore is still the best proof that a backup is usable.

## Restore on a Mac

Restoring replaces the current database. Stop the entire application and confirm the
source and destination paths before proceeding.

1. Run `./scripts/docker-production.sh init` on a new installation.
2. Put the original `ENCRYPTION_KEY` and current Plaid credentials in the generated persistent `production.env`.
3. Verify the archive checksum as shown above.
4. Move the current data directory aside, then extract the archive.

```bash
app_home="$HOME/Library/Application Support/FinanceApp"
backup_dir="$HOME/FinanceApp Backups/TIMESTAMP"
restore_safety_copy="$app_home/data.before-restore-$(date -u +%Y%m%dT%H%M%SZ)"

./scripts/docker-production.sh down
mv "$app_home/data" "$restore_safety_copy"
mkdir -p "$app_home/data"
tar -xzf "$backup_dir/finance-data.tar.gz" -C "$app_home/data"

./scripts/docker-production.sh up -d --build
./scripts/docker-production.sh logs --tail=100 api
```

Sign in and verify that accounts, transactions, categories, and bank connections are
present before running a new bank sync. Keep the safety copy until the restore has been
fully validated.
