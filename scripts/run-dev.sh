#!/bin/zsh

set -euo pipefail

script_dir="${0:A:h}"
project_dir="${script_dir:h}"
env_file="${project_dir}/dev.env"

if [[ ! -f "${env_file}" ]]; then
  print -u2 "Missing dev.env. Copy dev.env.example to dev.env and add your Sandbox credentials."
  exit 1
fi

set -a
source "${env_file}"
set +a

if [[ "${PLAID_ENVIRONMENT:-}" != "sandbox" ]]; then
  print -u2 "dev.env must set PLAID_ENVIRONMENT=sandbox."
  exit 1
fi

export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS=http://localhost:5000
export Plaid__ClientId="${PLAID_CLIENT_ID:-}"
export Plaid__Secret="${PLAID_SECRET:-}"
export Plaid__Environment="${PLAID_ENVIRONMENT}"
export Plaid__RedirectUri="${PLAID_REDIRECT_URI:-http://localhost:5173/transactions}"
export Encryption__Key="${ENCRYPTION_KEY:-}"

api_pid=""
web_pid=""

cleanup() {
  [[ -n "${api_pid}" ]] && kill "${api_pid}" 2>/dev/null || true
  [[ -n "${web_pid}" ]] && kill "${web_pid}" 2>/dev/null || true
}

trap cleanup EXIT INT TERM

dotnet run --project "${project_dir}/src/FinanceApp.Api" &
api_pid=$!

(
  cd "${project_dir}/src/FinanceApp.Web"
  npm run dev
) &
web_pid=$!

wait "${api_pid}" "${web_pid}"
