# Finances — Personal Finance App

Full-stack personal finance and budgeting application. The ASP.NET Core API provides single-admin authentication, encrypted Plaid Item storage, Sandbox and Link onboarding, account retrieval, connection removal, cursor-based transaction synchronization, category/review metadata, and SQLite persistence. The React application adds grouped account/net-worth overviews, responsive summaries, confidence-aware transaction categorization, monthly goals, income planning, charts, and a five-bucket budget.

**Using real bank accounts on your Mac?** Start with [Mac setup, Plaid access and daily commands](#run-persistently-on-a-macbook). The local development instructions below use Sandbox.

## Architecture

The backend is split into straightforward layers:

- `Controllers/` — HTTP endpoints and current-user scoping
- `Services/` — Plaid HTTP client, connection orchestration, encryption, and transaction synchronization
- `Data/` — EF Core context, development-user seed, and migrations
- `Models/` — database entities and relationships
- `DTOs/` — request/response contracts; sensitive entity fields never appear in API responses
- `Configuration/` — strongly typed Plaid and encryption settings
- `Middleware/` — centralized, safe RFC 7807 ProblemDetails responses

Every protected request is scoped through `ICurrentUserService`. `AuthenticatedCurrentUserService` resolves the signed-in admin from a server-issued HTTP-only cookie; controllers never accept a user ID from the client. `BankConnection` represents one Plaid Item and can own many accounts.

Access tokens are encrypted with AES-256-GCM using a configuration-supplied key. Transaction synchronization collects all Plaid pages before starting one EF transaction. Transaction changes and the final cursor therefore commit atomically. Removed rows are archived with `IsRemoved`/`RemovedAt`, and Plaid updates never replace `UserCategoryId`, `IsReviewed`, or `Notes`.

The frontend lives in `src/FinanceApp.Web`. Backend behavior is isolated behind typed API modules. Transaction categories and their budget-bucket mappings are persisted by the API. Budget goals and monthly income overrides remain browser-local.

## Technology

- .NET 10 / C# / ASP.NET Core controllers
- EF Core 10 with SQLite
- Typed `HttpClient` for the Plaid REST API
- Swashbuckle Swagger UI in Development only
- xUnit v3 tests using in-memory SQLite and mocked Plaid behavior
- Multi-stage Docker image running as the built-in non-root .NET user
- React 19, Vite, strict TypeScript, Material UI, MUI X Data Grid, Recharts, and SCSS
- React Plaid Link for institution authentication
- Vitest, Testing Library, and Playwright desktop/mobile coverage
- Node 22 Alpine and Nginx Alpine multi-stage frontend image

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Node.js 22 for local frontend development
- A [Plaid developer account](https://dashboard.plaid.com/signup) with Sandbox credentials
- Optional: Docker and Docker Compose
- Optional: `sqlite3` for inspecting the database

## Local setup

Restore tools/packages and create a 32-byte encryption key:

```bash
dotnet tool restore
dotnet restore FinanceApp.slnx
openssl rand -base64 32
```

Store development secrets outside source control:

```bash
dotnet user-secrets --project src/FinanceApp.Api set "Plaid:ClientId" "YOUR_CLIENT_ID"
dotnet user-secrets --project src/FinanceApp.Api set "Plaid:Secret" "YOUR_SANDBOX_SECRET"
dotnet user-secrets --project src/FinanceApp.Api set "Plaid:Environment" "sandbox"
# Optional Sandbox redirect for local development.
dotnet user-secrets --project src/FinanceApp.Api set "Plaid:RedirectUri" "http://localhost:5173/transactions"
dotnet user-secrets --project src/FinanceApp.Api set "Encryption:Key" "BASE64_KEY_FROM_OPENSSL"
```

The same values can be supplied with .NET environment-variable names:

```text
Plaid__ClientId
Plaid__Secret
Plaid__Environment=sandbox
Plaid__RedirectUri=http://localhost:5173/transactions
Plaid__Products__0=transactions
Plaid__CountryCodes__0=US
Encryption__Key
ConnectionStrings__FinanceDatabase=Data Source=storage/finance.db
```

Do not reuse the example/test encryption key from tests. Back up the real key: losing it makes stored access tokens unrecoverable. Changing it requires a deliberate token re-encryption procedure, which Phase 1 does not implement.

## Database migrations

The app calls `MigrateAsync` at startup; it does not use `EnsureCreated`. To manage migrations explicitly:

```bash
# Apply migrations
dotnet ef database update --project src/FinanceApp.Api --startup-project src/FinanceApp.Api

# Add a migration after changing the model
dotnet ef migrations add MigrationName \
  --project src/FinanceApp.Api \
  --startup-project src/FinanceApp.Api \
  --output-dir Data/Migrations

# Reset the local development database (destructive)
rm -f src/FinanceApp.Api/storage/finance.db src/FinanceApp.Api/storage/finance.db-shm src/FinanceApp.Api/storage/finance.db-wal
dotnet ef database update --project src/FinanceApp.Api --startup-project src/FinanceApp.Api
```

The initial migration seeds `developer@financeapp.local`; the authentication migration marks it as the single admin. On first launch, the web app asks the admin to set a password before exposing financial data.

## Single-admin authentication

The application intentionally has no registration or password-change endpoint. On the first visit, the seeded admin sets a password of at least 12 characters. The API stores only a salted PBKDF2-SHA256 hash and starts an HTTP-only, same-site browser session. Sign-in expires after 10 minutes of inactivity or an API restart. Closing a tab alone does not sign you out.

To authorize a password reset, update the database directly while the API is stopped:

```bash
sqlite3 src/FinanceApp.Api/storage/finance.db \
  "UPDATE Users SET PasswordHash = NULL, PasswordSetAt = NULL WHERE IsAdmin = 1;"
```

Restart the API on a trusted/local network and immediately complete the one-time setup screen again. Resetting these fields temporarily re-enables initial setup, so do not leave an internet-accessible instance running in that state. The admin email/display name can also be changed directly in the `Users` table. There is deliberately no API route for changing the password after initial setup.

## Run locally

Copy the local-development template once and add your Plaid Sandbox credentials and encryption key:

```bash
cp dev.env.example dev.env
```

Then start both the API and frontend from the repository root:

```bash
(cd src/FinanceApp.Web && npm install)
./scripts/run-dev.sh
```

The application is at `http://localhost:5173`, the API is at `http://localhost:5000`, and Swagger is at `http://localhost:5000/swagger`. `run-dev.sh` loads `dev.env`, forces ASP.NET Core Development mode, and refuses to start unless Plaid is set to Sandbox.

### Complete Sandbox flow

1. Call `POST /api/plaid/sandbox/connect` with `ins_109508` (Plaid's First Platypus Bank Sandbox institution).
2. Copy the returned `bankConnectionId`.
3. Call `GET /api/accounts`.
4. Call `POST /api/connections/{bankConnectionId}/sync`. Connection creation already performs the required first sync; calling it again retrieves any history Plaid prepared asynchronously.
5. Call `GET /api/transactions`.
6. Call `PATCH /api/transactions/{id}` with review metadata.
7. Query transactions again, for example with `isReviewed=true`.
8. To disconnect the Item, call `DELETE /api/connections/{bankConnectionId}`. This calls Plaid `/item/remove` before deleting local accounts and transactions.

The Sandbox shortcut returns 404 unless both `ASPNETCORE_ENVIRONMENT=Development` and `Plaid:Environment=sandbox`. It cannot be used in Production.

Equivalent curl commands (replace IDs and port):

```bash
BASE_URL=http://localhost:5000

curl -X POST "$BASE_URL/api/plaid/sandbox/connect" \
  -H 'Content-Type: application/json' \
  -d '{"institutionId":"ins_109508"}'

curl "$BASE_URL/api/accounts"
curl -X POST "$BASE_URL/api/connections/CONNECTION_ID/sync"
curl "$BASE_URL/api/transactions?page=1&pageSize=50&pending=false"

curl -X PATCH "$BASE_URL/api/transactions/TRANSACTION_ID" \
  -H 'Content-Type: application/json' \
  -d '{"isReviewed":true,"notes":"Reviewed in Swagger"}'

curl -X DELETE "$BASE_URL/api/connections/CONNECTION_ID"
```

For a Link-created public token, use:

```bash
curl -X POST "$BASE_URL/api/plaid/link-token"
curl -X POST "$BASE_URL/api/plaid/exchange-token" \
  -H 'Content-Type: application/json' \
  -d '{"publicToken":"public-sandbox-..."}'
```

No endpoint returns the Plaid access token or encrypted token value.

## Querying and editing transactions

`GET /api/transactions` accepts `accountId`, `startDate`, `endDate`, `categoryId`, `isReviewed`, `pending`, `page`, and `pageSize` (maximum 200). Archived Plaid removals are excluded. `PATCH /api/transactions/{transactionId}` accepts `userCategoryId`, category-review `isReviewed`, independent workflow status `isResolved`, and `notes`; amount and Plaid identifiers cannot be changed.

`GET /api/categories` returns real transaction categories such as Groceries, Housing, Dining, and Income. `PATCH /api/categories/{categoryId}` changes the category's `budgetBucket`; a null bucket excludes it from spending. Assigning `userCategoryId` corrects a transaction without changing Plaid-owned fields. Accepting Plaid sets `isReviewed=true` while leaving `userCategoryId` null. Plaid `INCOME` and `TRANSFER_IN` transactions default to the Income category and feed monthly income.

## Inspecting SQLite

With the default local configuration:

```bash
sqlite3 src/FinanceApp.Api/storage/finance.db
```

Useful read-only commands:

```sql
.tables
.schema Transactions
SELECT Id, InstitutionName, Status, LastSuccessfulSyncAt FROM BankConnections;
SELECT Date, Name, Amount, Pending, IsReviewed, IsRemoved FROM Transactions ORDER BY Date DESC LIMIT 25;
```

The `AccessToken` column contains authenticated ciphertext, not plaintext. Treat the database and encryption key as secrets anyway.

## Tests

```bash
dotnet test FinanceApp.slnx
cd src/FinanceApp.Web
npm run typecheck
npm run lint
npm run test
npm run build
npm run test:e2e
```

The test suite requires no Plaid credentials and covers safe public-token exchange errors, connection/account persistence and removal, token encryption, initial and incremental sync, income categorization, pagination, added/modified/removed records, pending-to-posted replacement, user-metadata preservation, cursor persistence, rollback, mutation-during-pagination restart, and duplicate prevention.

## Run persistently on a MacBook

Start Docker Desktop and run the following commands from the repository root. Docker
builds the API and web app. The Mac only needs Docker Desktop and the included zsh wrapper.

### Get Plaid access for your own accounts

1. Sign in to the [Plaid Dashboard](https://dashboard.plaid.com/) and verify your email. Check the team's current access before applying. If eligible, the [Trial plan](https://dashboard.plaid.com/trial-plan) supports real data and up to 10 Production Items over the life of the plan. Removing a connection does not restore a slot.
2. If you see only paid plans, review Pay As You Go pricing before submitting. Select **Transactions** only. The app also reads cached balances through `/accounts/get`.
3. Describe the actual use case, such as a private, single-user app that connects your own accounts through Plaid Link to categorize transactions and track spending. Complete Plaid's verification and agreements. For paid plans, check the Dashboard for any registration steps required by your banks.
4. Once approved, open **API Keys** and copy the team's client ID and **Production** secret into the file below.

Under [Plaid's per-Item subscription pricing](https://plaid.com/docs/account/billing/), one bank login can cover multiple accounts. At a quoted rate of $0.30 per Item per month, three billable Items cost $0.90 per month for Transactions. Check your team's rate. Stopping Docker or deleting local files leaves the subscription active. Removing a connection in this app calls Plaid's `/item/remove` and **deletes its local accounts and transactions**.

### Set up production.env once

If you already have a Docker named volume, [migrate it before the first launch](#migrating-an-existing-docker-volume). For a new installation, run:

```bash
./scripts/docker-production.sh init
open -e "$HOME/Library/Application Support/FinanceApp/production.env"
```

The wrapper copies an existing repository-root `production.env` if present, otherwise it uses [production.env.example](production.env.example). If initialization reports that the file exists, open that file directly. The default locations are:

- `~/Library/Application Support/FinanceApp/production.env` for credentials and the encryption key
- `~/Library/Application Support/FinanceApp/data/` for SQLite and ASP.NET cookie-protection keys

For a fresh install, run `openssl rand -base64 32` once in Terminal and paste the result into `ENCRYPTION_KEY`. **For an existing database, reuse its original key.** Replace the three placeholders below with your values. Save as plain text, one assignment per line, with no spaces around `=`. The wrapper loads the file as zsh code, so use only trusted settings.

```dotenv
PLAID_CLIENT_ID=YOUR_PLAID_CLIENT_ID
PLAID_SECRET=YOUR_PRODUCTION_SECRET
PLAID_ENVIRONMENT=production
PLAID_REDIRECT_URI=
ENCRYPTION_KEY=YOUR_BASE64_KEY
FINANCE_BIND_ADDRESS=127.0.0.1
FINANCE_PORT=8080
FINANCE_DATA_DIR=
USE_NPM_PROXY=false
NPM_NETWORK=nginx-proxy-manager_default
```

Leave the redirect blank for [desktop Plaid Link](https://plaid.com/docs/link/oauth/) and allow sign-in pop-ups. The default browser connection uses HTTP on your Mac's loopback interface. The API uses HTTPS to contact Plaid. The encryption key protects saved Plaid access tokens in SQLite. Treat the database itself as sensitive because transaction records are readable. Keep the bind address on loopback for personal use.

### Start and connect a bank

If you're upgrading a running installation with the old `frontend` service, stop it with
`./scripts/docker-production.sh down` from the old checkout before switching versions.
If you already switched, use `./scripts/docker-production.sh up -d --build --remove-orphans`
once after checking that the old frontend is the only obsolete service in this Compose project.
The gateway now serves the React files and forwards API requests.

For a fresh install, run:

```bash
./scripts/docker-production.sh up -d --build
```

Open [localhost:8080](http://localhost:8080), set the initial admin password (at least 12 characters), and select **Connect a bank**. Complete the bank's sign-in and consent screens. New links request six calendar months of history, subject to bank availability. The API checks again after 5–10 minutes and then hourly while running. **Sync all** also works on demand. Older transactions stay in the database as time passes.

### Daily commands

| Task | Run from the project folder |
| --- | --- |
| Stop for the day | `./scripts/docker-production.sh stop` |
| Resume after stopping | `./scripts/docker-production.sh start` |
| Restart existing containers | `./scripts/docker-production.sh restart` |
| Apply edits to production.env or bring the app back after down | `./scripts/docker-production.sh up -d` |
| Rebuild after code changes | `./scripts/docker-production.sh up -d --build` |
| Check services | `./scripts/docker-production.sh ps -a` |
| Follow logs (Ctrl+C exits the log view) | `./scripts/docker-production.sh logs --tail=50 -f api gateway` |
| Remove this deployment's containers and network | `./scripts/docker-production.sh down` |

In `ps -a`, expect `gateway` and `api` to be running. The one-time `data-permissions` container should exit with code 0.

Stops, restarts, rebuilds and `down` preserve the host data directory. Keep the same directory and encryption key to reuse your Plaid connections. If the app unexpectedly asks for first-time setup, check the data path and old volume before linking again. If a bank revokes access, it may require fresh authorization. Budget goals and income overrides live in your browser, so use the same browser profile and URL.

The wrapper refuses relative data paths, non-Production Plaid mode, and missing encryption
keys. You can override the default locations with `FINANCE_APP_HOME` or `FINANCE_ENV_FILE`.
Set `FINANCE_DATA_DIR` in the environment file only when the database needs to live in a
different absolute host directory.

### Optional HTTPS reverse proxy

If you supply a Production redirect URI, register the exact HTTPS URL with Plaid.
If Nginx Proxy Manager serves that URI, set `USE_NPM_PROXY=true` and `NPM_NETWORK` in the persistent
`production.env`. The gateway then also joins that external network with hostname
`finances-mrk-2-gateway` on port `80`; the localhost port remains available for diagnostics.
The API stays on the private application network.

See [Production backup and recovery](docs/ProductionBackupAndRecovery.md) before upgrading
the Mac or moving the installation. Back up the data directory with the API stopped and
save the original encryption key separately. Record browser-local budgets and income
overrides separately if moving browser profiles.

### Migrating an existing Docker volume

If an earlier version already has Plaid connections in its `finance-data` named volume,
stop the old API before copying SQLite. Run `init` only if the Mac configuration is missing.
Confirm the original encryption key is in the persistent file before starting the new deployment:

```bash
./scripts/docker-production.sh init
docker volume ls --filter label=com.docker.compose.volume=finance-data
./scripts/docker-production.sh migrate-volume EXISTING_VOLUME_NAME
```

The migration refuses a non-empty destination and leaves the old Docker volume unchanged.
Use the same `ENCRYPTION_KEY` from the old `production.env`; the copied access tokens cannot
be decrypted with a new key.

## Plaid behavior and Phase 1 limitations

- [Plaid sets the history limit at initialization](https://plaid.com/docs/api/products/transactions/). Existing connections keep receiving new updates. Increasing their initial history requires removing and linking again. **Back up first.** Disconnecting deletes local transactions, including notes and corrections, and revokes access. Linking again cannot guarantee that every old record will return.
- Pagination restarts from the saved/original cursor on `TRANSACTIONS_SYNC_MUTATION_DURING_PAGINATION`, and local changes are saved only after all pages arrive. See the [Transactions API](https://plaid.com/docs/api/products/transactions/).
- `refresh-accounts` uses free `/accounts/get`, whose balances are cached as of Plaid's last Item update. Real-time `/accounts/balance/get` may have separate product access and usage billing, so Phase 1 does not call it. See the [Accounts API](https://plaid.com/docs/api/accounts/).
- `ins_109508` is a Sandbox-only test institution and does not imply that a similarly named production institution will work. See [Plaid Sandbox institutions](https://plaid.com/docs/sandbox/institutions/).
- Transaction amounts preserve Plaid's sign convention. The API does not infer income from sign.
- `DELETE /api/connections/{id}` calls Plaid `/item/remove`, which invalidates the access token and ends applicable subscription billing, then permanently deletes that connection's local accounts and transactions. Some OAuth institutions may still display the old permission in their own permission manager.
- Hourly polling runs in the API. Webhooks, key rotation and production re-authentication through Link are not implemented.

## Frontend and future clients

The React client requests `POST /api/plaid/link-token`, launches Plaid Link, and sends the resulting public token to `POST /api/plaid/exchange-token`. It consumes only API DTOs; Plaid secrets and access tokens remain server-side. Webhook-triggered refresh notifications, durable server-side budget preferences, multi-user identity, and mobile deep-link/OAuth handling remain future work.
