#!/bin/zsh

set -euo pipefail

script_dir="${0:A:h}"
project_dir="${script_dir:h}"
env_file="${project_dir}/production.env"

if [[ ! -f "${env_file}" ]]; then
  print -u2 "Missing production.env. Copy production.env.example to production.env and add your Production credentials."
  exit 1
fi

if ! grep -Eq '^PLAID_ENVIRONMENT=production$' "${env_file}"; then
  print -u2 "production.env must set PLAID_ENVIRONMENT=production."
  exit 1
fi

# Ensure values already exported by the calling shell cannot override production.env.
unset PLAID_CLIENT_ID PLAID_SECRET PLAID_ENVIRONMENT PLAID_REDIRECT_URI ENCRYPTION_KEY NPM_NETWORK 2>/dev/null || true

exec docker compose \
  --project-directory "${project_dir}" \
  --env-file "${env_file}" \
  -f "${project_dir}/docker-compose.yml" \
  "$@"
