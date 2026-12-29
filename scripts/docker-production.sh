#!/bin/zsh

set -euo pipefail

script_dir="${0:A:h}"
project_dir="${script_dir:h}"
app_home="${FINANCE_APP_HOME:-${HOME}/Library/Application Support/FinanceApp}"
env_file="${FINANCE_ENV_FILE:-${app_home}/production.env}"
legacy_env_file="${project_dir}/production.env"

if [[ "${1:-}" == "init" ]]; then
  mkdir -p "${app_home}/data"
  mkdir -p "${env_file:h}"

  if [[ -e "${env_file}" ]]; then
    print -u2 "Configuration already exists at ${env_file}"
    exit 1
  fi

  if [[ -f "${legacy_env_file}" ]]; then
    cp "${legacy_env_file}" "${env_file}"
    print "Copied the existing production.env to ${env_file}"
  else
    cp "${project_dir}/production.env.example" "${env_file}"
    print "Created ${env_file} from the template"
  fi

  chmod 600 "${env_file}"
  print "Persistent app data will be stored in ${app_home}/data"
  print "Edit the configuration file, then run: ./scripts/docker-production.sh up -d --build"
  exit 0
fi

if [[ ! -f "${env_file}" ]]; then
  if [[ -f "${legacy_env_file}" ]]; then
    env_file="${legacy_env_file}"
    print -u2 "Warning: using ${legacy_env_file}. Run './scripts/docker-production.sh init' to keep secrets outside this checkout."
  else
    print -u2 "Missing ${env_file}. Run './scripts/docker-production.sh init', then add your Production credentials."
    exit 1
  fi
fi

# Ensure values already exported by the calling shell cannot override the persistent
# configuration, then load it so paths with spaces work consistently on macOS.
unset PLAID_CLIENT_ID PLAID_SECRET PLAID_ENVIRONMENT PLAID_REDIRECT_URI ENCRYPTION_KEY \
  FINANCE_BIND_ADDRESS FINANCE_PORT FINANCE_DATA_DIR USE_NPM_PROXY NPM_NETWORK 2>/dev/null || true
set -a
source "${env_file}"
set +a

if [[ "${PLAID_ENVIRONMENT:-}" != "production" ]]; then
  print -u2 "production.env must set PLAID_ENVIRONMENT=production."
  exit 1
fi

if [[ -z "${ENCRYPTION_KEY:-}" ]]; then
  print -u2 "production.env must set ENCRYPTION_KEY. Keep this exact key for the life of the deployment."
  exit 1
fi

data_dir="${FINANCE_DATA_DIR:-${app_home}/data}"
if [[ "${data_dir}" != /* ]]; then
  print -u2 "FINANCE_DATA_DIR must be an absolute path so deployments cannot silently select a different database."
  exit 1
fi
mkdir -p "${data_dir}"
export FINANCE_DATA_DIR="${data_dir}"

if [[ "${1:-}" == "migrate-volume" ]]; then
  legacy_volume="${2:-}"
  if [[ -z "${legacy_volume}" ]]; then
    print -u2 "Usage: ./scripts/docker-production.sh migrate-volume DOCKER_VOLUME_NAME"
    exit 1
  fi
  if ! docker volume inspect "${legacy_volume}" >/dev/null 2>&1; then
    print -u2 "Docker volume '${legacy_volume}' does not exist."
    exit 1
  fi
  if [[ -n "$(find "${data_dir}" -mindepth 1 -maxdepth 1 -print -quit)" ]]; then
    print -u2 "Refusing to migrate into non-empty directory: ${data_dir}"
    exit 1
  fi

  docker run --rm \
    -v "${legacy_volume}:/source:ro" \
    -v "${data_dir}:/destination" \
    alpine:3.22 \
    sh -ceu 'test -f /source/finance.db; cp -a /source/. /destination/'
  print "Copied ${legacy_volume} to ${data_dir}. The original volume was not changed."
  exit 0
fi

compose_files=(-f "${project_dir}/docker-compose.yml")
if [[ "${USE_NPM_PROXY:-false}" == "true" ]]; then
  compose_files+=(-f "${project_dir}/docker-compose.proxy.yml")
fi

exec docker compose \
  --project-directory "${project_dir}" \
  --env-file "${env_file}" \
  "${compose_files[@]}" \
  "$@"
