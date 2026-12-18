# AgriSage Backend

ASP.NET Core (.NET 10) backend for AgriSage. Architecture and rules: `AGENTS.md`, `docs/reference/`.

## Prerequisites

- .NET 10 SDK (pinned in `global.json`)

## Structure

```text
AgriSage.sln
src/
├── AgriSage.Api             → HTTP boundary (Program.cs, auth, Swagger)
├── AgriSage.Application     → use cases, DTOs, validators, abstractions
├── AgriSage.Domain          → entities, invariants
└── AgriSage.Infrastructure  → EF Core/PostgreSQL, JWT, providers
tests/
├── AgriSage.UnitTests
└── AgriSage.IntegrationTests
```

NuGet versions are managed centrally in `Directory.Packages.props`; `PackageReference` items in `.csproj` files have no `Version`.

## Configuration & secrets

`appsettings*.json` contain only non-secret values. Never commit secrets
(`CommittedConfigurationTests` fails if a password, connection string or signing key is committed).

| Key | Required | Development (User Secrets) | Other environments (env var) |
|---|---|---|---|
| `Jwt:SigningKey` (≥ 32 chars) | Yes — app fails on start without it | `dotnet user-secrets set "Jwt:SigningKey" "<key>" --project src/AgriSage.Api` | `Jwt__SigningKey` |
| `Database:Password` | Yes, to reach the database | `dotnet user-secrets set "Database:Password" "<password>" --project src/AgriSage.Api` | `Database__Password` |

#### Alternative in Development: a local settings file

Instead of the commands above you can keep the same secrets in one file that is yours alone:

```bash
copy src\AgriSage.Api\appsettings.Local.example.json src\AgriSage.Api\appsettings.Local.json   # then fill in the values
```

`appsettings.Local.json` is **gitignored**, excluded from the build output and publish folder, and read only when
`ASPNETCORE_ENVIRONMENT=Development`; there it overrides User Secrets and environment variables. It uses the same keys
(`Database:Password`, `Jwt:SigningKey`, `Storage:SecretKey`). Never copy these values into a committed `appsettings*.json`,
a chat, or an AI agent prompt; servers use environment variables only.

### Database (Supabase PostgreSQL)

The non-secret connection settings are committed per environment in the `Database` section
(`src/AgriSage.Api/appsettings.Development.json` → Supabase project `agrisage-dev`, Singapore):

```json
"Database": {
  "Host": "aws-0-ap-southeast-1.pooler.supabase.com",
  "Port": 5432,
  "Database": "postgres",
  "Username": "postgres.<project-ref>",
  "SslMode": "Require"
}
```

Infrastructure builds the Npgsql connection string from this section plus the secret `Database:Password`
(`DatabaseOptions`). A developer only runs, once:

```bash
dotnet user-secrets set "Database:Password" "<password>" --project src/AgriSage.Api
```

Other environments override any key with environment variables (`Database__Host`, `Database__Password`, …).

The committed default is the Supabase **Session Pooler** (port 5432, IPv4-compatible; the username is
`postgres.<project-ref>`). The **Direct connection** host (`db.<project-ref>.supabase.co`) is IPv6-only; a
developer on an IPv6 network may override `Database:Host` / `Database:Username` in their own User Secrets —
do not commit personal overrides.

### Redis catalog cache (Upstash)

The backend optionally uses TLS Redis for category lists/trees, brand lists, active
ingredient lists, units, the internal product list and product metadata/packagings.
It also caches disease content, the advisory problem catalog and nonchemical care
guidance. Public category/brand lookups use it. Product detail store activation and
sellability, public product prices, inventory, accounts, permissions and transaction
data continue to read the database. Authentication/authorization are unchanged;
advisory problem reads still resolve the current Farmer before accessing shared DTOs.
Advice recommendations still calculate current prices/stock and save their sessions.

Save `Redis:Url` in .NET User Secrets for development, or set `Redis__Url` / `REDIS_URL`
on the server. Use `rediss://default:<password>@<host>:6379`; never commit the URL.
The provided local Upstash credential is stored in User Secrets only.

Nonsecret options are `Redis:KeyPrefix`, `TtlSeconds` (default 120, bounded 10–600)
and `TimeoutMilliseconds` (default 1500). Development/production have separate key
prefixes; give each database/deployment a unique prefix when sharing Redis.

Reads use JSON DTOs with keys that include every filter, pagination and response type.
Catalog writes through EF invalidate the shared generation after commit, including
category reorder, deletion, logo/image updates, packaging and ingredient-link changes,
and disease/treatment changes. A read already in flight can only
populate its old generation. Explicit transactions bypass shared cache and rollback
does not invalidate. Missing Redis or a Redis outage falls back to the database;
invalidation failures bypass local cache until the old TTL elapses. Changes made
directly in SQL or outside this backend become visible when the TTL expires.

To verify the real configured connection without changing business rows:

```powershell
dotnet run --project tools/CatalogMaintenance -- verify-cache
```

Client configuration follows [StackExchange.Redis documentation](https://seredis.dev/Configuration.html).

### EF Core migrations

The EF CLI is pinned as a local tool (`dotnet-tools.json` at the repository root, same version as EF Core):

```bash
dotnet tool restore
dotnet ef migrations list --project src/AgriSage.Infrastructure --startup-project src/AgriSage.Api
```

Apply pending migrations to the configured database (explicit, reviewed step — never on app startup):

```bash
dotnet ef database update --project src/AgriSage.Infrastructure --startup-project src/AgriSage.Api
```

Tests against the real development database are opt-in and always roll back their transaction:

```bash
# PowerShell: $env:AGRISAGE_DB_TESTS = "1"      bash: export AGRISAGE_DB_TESTS=1
dotnet test tests/AgriSage.IntegrationTests --filter "FullyQualifiedName~RealDatabaseTests"
```

Migrations live in `src/AgriSage.Infrastructure/Persistence/Migrations` and are the schema source of truth.
Review every generated migration before applying it (coding rules #53–#54); applying to Supabase is a
separate, explicitly approved step.

### Reference seed (explicit command)

`--seed` creates only 5 roles, 9 units, 5 rice disease classes and one configured store, then exits
without starting HTTP. It does not run on ordinary application startup or apply any migration.
The command uses the existing `Database` settings and `Database:Password` secret; it prints added
row counts or safe error messages, never credentials or a connection string. Exit code is 0 on
success and 1 on failure/cancellation.

`Seed:Store` in `appsettings.Development.json` currently contains team-approved **temporary dev data**:
`AGRISAGE-DEV`, `AgriSage Dev Store`, `Dev address - to be replaced`, `Can Tho`; optional fields are null.
Replace these values with approved operational information before production. Missing fields,
`<ĐIỀN>` placeholders and values exceeding database column lengths are rejected before connecting.

**Running this command against `agrisage-dev` is still pending separate explicit approval.** After
approval, from the repository root with the Development secrets configured:

```bash
dotnet run --project src/AgriSage.Api --launch-profile https -- --seed
```

All four groups share one transaction and one `SaveChangesAsync`. Existing natural codes are
checked including soft-deleted rows: existing live records are preserved; a matching soft-deleted
record causes an error and rollback, never automatic restoration. A different ACTIVE store also
causes an error. A second successful invocation reports zero added rows. Changing Store configuration
does not update an existing store.

Offline tests keep `AGRISAGE_DB_TESTS` unset or set to `0`. To run the seed tests on PostgreSQL
after approval for rollback-only tests:

```powershell
$env:AGRISAGE_DB_TESTS = "1"
dotnet test tests/AgriSage.IntegrationTests --filter "FullyQualifiedName~ReferenceSeedDatabaseTests"
Remove-Item Env:AGRISAGE_DB_TESTS
```

These tests reuse `RealDb.Session` and its outer transaction; the seeder creates a savepoint instead
of a nested transaction and never commits that outer transaction. They are serialized against other
test collections because reference codes are fixed. Every session rolls back, including a test that
injects a failure after `SaveChangesAsync` to prove all four groups are reverted. On an empty database
the tests use rollback-only Store fixtures; after reference seed they reuse the existing Store inside
the rolled-back session, so they do not introduce a second operational store.

## Demo data (optional script)

`--seed` creates reference data only, so a fresh database has no products, prices or stock. To give the front end and
testers something to work with, run the demo script against a **running** API as an Admin:

```powershell
dotnet run scripts/SeedDemoData.cs -- --base-url http://localhost:5206 --accounts-file <path outside the repo>
```

It goes through the public API (never straight into the database), so stock appears only through confirmed goods
receipts and every business rule applies. Every code starts with `DEMO-`; running it again keeps what exists.
It creates 3 categories, 2 suppliers, 8 products (with packagings), 1 ACTIVE walk-in price list, confirmed goods
receipts (15 lots with different expiry dates, so FEFO is visible; one undated product; one product with low stock
and one without a price, to try the error cases) and 3 staff accounts (`demo.owner@`, `demo.sales@`,
`demo.delivery@example.com`). Their random passwords are written only to `--accounts-file` (keep it out of git) and
never printed. The Admin login is taken from `AGRISAGE_ADMIN_IDENTIFIER` / `AGRISAGE_ADMIN_PASSWORD`, else from
`AdminBootstrap` in `appsettings.Local.json`, else a prompt. An existing ACTIVE walk-in price list of someone else is
never replaced (the demo list then stays DRAFT).

To add more demo data, add a product (or a lot) to the `specs` list at the top of the script and run it again: only what
is missing is created, and a lot is received (in a new receipt `DEMO-HD-nnn`) only when the product has no lot with that
number yet. Existing products are not modified; change them through the API. The database is shared: tell the team
before running it, and never run it twice at the same time.

## Authentication

JWT access token only (no refresh token yet). Farmers self-register; staff accounts are created later by Admin.

| Endpoint | Auth | Purpose |
|---|---|---|
| `POST /api/auth/register` | anonymous, rate limited | Register a Farmer (phone or email + password); returns a token |
| `POST /api/auth/login` | anonymous, rate limited | Login by phone or email; returns a token |
| `GET /api/auth/me` | Bearer token | Current account |

- Phone numbers are Vietnamese mobiles, stored as `0xxxxxxxxx` (`+84…`, `84…`, spaces, dots and dashes are accepted).
  Emails are stored lower-case. Password: 8–128 characters.
- Token claims: `sub` = user id, `role` = `FARMER` / `STORE_OWNER` / `SALES_STAFF` / `DELIVERY_STAFF` / `ADMIN`.
  Lifetime = `Jwt:AccessTokenMinutes` (60).
- Rate limit: 10 requests/minute per client IP on register and login (429 beyond that).
- Phone numbers are **not verified yet** (`phone_verified = false`, no OTP); the store confirms customers.
  Not implemented: refresh tokens, password reset, account lockout after failed attempts, OTP.

### Staff management (Admin / Store Owner)

Staff = Store Owner, Sales Staff, Delivery Staff of the single active store (the `StoreMember` is created
automatically). Role gate: `ADMIN` or `STORE_OWNER`; Application enforces who may manage whom.

| Endpoint | Purpose |
|---|---|
| `POST /api/staff` | Create a staff account (role `STORE_OWNER` / `SALES_STAFF` / `DELIVERY_STAFF`, initial password chosen by the creator) |
| `GET /api/staff` | List (paged); filters `role`, `status`, `search` |
| `GET /api/staff/{id}` · `PUT /api/staff/{id}` | Details / update name, contact, employee code, join date |
| `POST /api/staff/{id}/lock` · `/unlock` | Lock / unlock the account (takes effect immediately) |
| `POST /api/staff/{id}/reset-password` | Set a new password for a staff member |
| `DELETE /api/staff/{id}` | Leave the store and lock the account (the user row is kept) |
| `POST /api/auth/change-password` | Any signed-in user changes their own password |

- Admin manages all three staff roles. A Store Owner manages Sales and Delivery staff only (never another Store Owner
  or an Admin). Admin accounts are not staff: they only come from `--create-admin`.
- A locked, left or deleted account is rejected on its next request even if its token has not expired.
- Not implemented: forced password change on first login, email/phone verification, password reset by email/SMS.

### Catalog (categories, brands, products)

Staff-facing (Bearer token): **read** = Admin, Store Owner, Sales, Delivery; **write** = Admin, Store Owner.

| Endpoints | Purpose |
|---|---|
| `api/categories` (+ `/tree`, `/{id}/activate`, `/deactivate`) | Categories with parent/child tree; a blank `code` on create is made from the name (`Phân bón` → `PHAN-BON`, `-2` when taken) |
| `api/brands`, `api/active-ingredients` | Brands and active ingredients; a brand's blank `code` is made from its name too |
| `api/units` | Units (nine seeded; Admin / Store Owner add more with `POST`, the code is made from the name) |
| `api/products` (+ `/{id}/status`, `/{id}/packagings`, `/{id}/ingredients`) | Products with packagings (exactly one base packaging, conversion 1) and ingredients |
| `api/store-products` (+ `/mark-sellable`, `/mark-not-sellable`, `/activate`, `/deactivate`) | Products offered by the active store |

Public catalog for farmers and visitors, **no sign-in**, rate limited (120 requests/minute per IP):
`GET /api/catalog/categories`, `/brands`, `/products` (filters `categoryId` incl. sub-categories, `brandId`, `search`),
`/products/{id}` (id = store-product id). Only ACTIVE, sellable products are listed; no stock, cost or internal data;
prices arrive with the price lists. Image fields take absolute `https` URLs (upload to Supabase Storage comes later).

### Image upload (Supabase Storage)

Admin and Store Owner upload product/brand images; the returned URL is then saved through the catalog API
(`imageUrl` / `logoUrl`).

| Endpoint | Purpose |
|---|---|
| `POST /api/files/product-images` | `multipart/form-data`, one field `file` (JPEG, PNG or WebP, max 3 MB) → `201 { url, storageKey, sizeBytes }` |
| `DELETE /api/files/product-images?key=<storageKey>` | Delete an image uploaded earlier |

- The file type is decided from the file content (not the name or Content-Type); the object name is generated by the
  server (`yyyy/MM/<guid>.<ext>`). Only keys produced by an upload can be deleted. Rate limit: 30 uploads/minute per IP.
- Setup: create a **public** bucket named `product-images` in Supabase (Storage → New bucket). The project URL and
  bucket are committed in `appsettings.Development.json` (`Storage:Url`, `Storage:Bucket`); the secret key is **not**:

```bash
dotnet user-secrets set "Storage:SecretKey" "<sb_secret_… key>" --project src/AgriSage.Api   # env: Storage__SecretKey
```

- The secret key is server-side only (it bypasses all access rules): never put it in a client, a commit or a chat.
- **Delivery photos** (proof of delivery, incident evidence): `POST /api/files/delivery-proofs` (every staff role, max 5 MB,
  same type rules) and `DELETE /api/files/delivery-proofs?key=…` (Admin/Store Owner only). They use a second **public**
  bucket named `delivery-proofs` (`Storage:DeliveryProofBucket`): create it in Supabase like the first one. Only the URL is
  saved by the delivery use cases, never the file.
- A missing or wrong configuration makes uploads answer `503`; nothing else in the API is affected.
- Optional real test against Supabase (uploads a 1x1 image, reads it, deletes it):
  `AGRISAGE_STORAGE_TESTS=1 dotnet test tests/AgriSage.IntegrationTests --filter "FullyQualifiedName~RealStorageTests"`.

### Suppliers, goods receiving and stock

Roles: Admin, Store Owner and Sales draft and **confirm** receipts and read stock; only Admin and Store Owner
change lot status; suppliers are managed by Admin/Store Owner (Sales read only). Delivery staff and farmers: no access.

| Endpoint | Purpose |
|---|---|
| `GET/POST /api/suppliers`, `GET/PUT/DELETE /api/suppliers/{id}`, `POST …/activate`, `…/deactivate` | Suppliers (unique code per store; delete only if never used) |
| `GET/POST /api/goods-receipts`, `GET/PUT /api/goods-receipts/{id}` | Receipts (numbers `GR-yyyyMMdd-NNNN`); edit while DRAFT |
| `POST /{id}/items`, `PUT/DELETE /{id}/items/{itemId}` | Receipt lines (purchase packaging, lot, expiry, unit cost ≤ 2 decimals) |
| `POST /{id}/cancel`, `DELETE /{id}` | Cancel with reason / soft delete a DRAFT |
| `POST /{id}/confirm` | Create or find lots, add stock at weighted average cost, post STOCK_IN |
| `GET /api/inventory/lots`, `/lots/{id}` | Stock per lot: on hand, reserved, available, average cost, expiry |
| `POST /api/inventory/lots/{id}/status` | Admin/Owner: ACTIVE / QUARANTINED / BLOCKED / EXPIRED |
| `GET /api/inventory/stock-movements`, `/{id}` | Stock movement ledger |

A confirmed receipt cannot be edited or deleted; reversal and Excel import are later tasks.

### Online orders, payOS and deliveries (flow L2)

Contract: `docs/reference/api-flows/FLOW_2_ONLINE_ORDER_DELIVERY.md`. Farmer routes (`/api/me/...`) take the Farmer from the token.

| Endpoints | Who | Purpose |
|---|---|---|
| `GET/PUT /api/me/profile`, `/api/me/addresses` (+ `/{id}`, `/{id}/set-default`) | Farmer | Profile and up to 10 addresses (first = default) |
| `GET /api/customers/{farmerProfileId}/addresses` | Operate | A customer's addresses |
| `/api/me/cart` (+ `/items`, `/items/{itemId}`) | Farmer | Cart; prices recalculated on every read |
| `POST/GET /api/me/orders`, `GET /{id}`, `POST /{id}/cancel` | Farmer | Checkout from the cart, own orders, cancel while PENDING_CONFIRMATION |
| `POST /api/me/payments/payos`, `POST /api/me/payments/{id}/cancel` | Farmer | payOS link for own order / debt, cancel own pending link |
| `POST /api/payments/payos`, `POST /api/payments/{id}/sync` | Operate (sync: also Farmer, own) | Staff payOS link, status query |
| `POST /api/payments/payos/webhook` | anonymous | payOS webhook (signature verified, idempotent) |
| `/api/deliveries` (+ `/{id}/assign`, `/items/{itemId}/lots`, `/dispatch`, `/cancel`), `GET /api/orders/{id}/deliveries` | Read / Operate | Delivery notes; DELIVERY_STAFF see only theirs |
| `/api/deliveries/{id}/attempts` (+ `/complete`, `/cancel`), `/api/deliveries/{id}/incidents` (+ `/resolve`) | Assigned delivery staff / Operate | Trips, proof of delivery, incidents |
| `GET /api/me/orders/{id}/deliveries` · `GET /api/reports/deliveries` | Farmer · Manage | Delivery tracking · delivery report |

payOS setup (official SDK `payOS` 2.1.0, used only in `Infrastructure/Payments/PayOsPaymentGateway`):

```bash
dotnet user-secrets set "PayOS:ClientId" "<client id>" --project src/AgriSage.Api        # env: PayOS__ClientId
dotnet user-secrets set "PayOS:ApiKey" "<api key>" --project src/AgriSage.Api            # env: PayOS__ApiKey
dotnet user-secrets set "PayOS:ChecksumKey" "<checksum key>" --project src/AgriSage.Api  # env: PayOS__ChecksumKey
```

- `PayOS:ReturnUrl`, `PayOS:CancelUrl` (where the buyer's browser goes back to; the client only reads `orderCode` and asks the
  API) and `PayOS:LinkExpiryMinutes` (30) are not secret and are committed in `appsettings.Development.json`.
- Register the webhook URL `https://<public host>/api/payments/payos/webhook` once in the payOS dashboard. In development the
  API needs a public HTTPS tunnel (ngrok, cloudflared). payOS calls it with a test payload; the endpoint answers 200.
- A missing configuration makes only the payOS endpoints answer `503`. payOS amounts are whole VND (a fraction is paid in cash).
- Proof photos of deliveries go to the public bucket `delivery-proofs` (see Image upload); attempts and incidents accept only
  URLs of that bucket, and a photo they use can no longer be deleted.

### First Admin

Needs the reference seed first (the `ADMIN` role). Password only from User Secrets / environment, never appsettings:

```bash
dotnet user-secrets set "AdminBootstrap:Email" "admin@example.com" --project src/AgriSage.Api
dotnet user-secrets set "AdminBootstrap:Password" "<password>" --project src/AgriSage.Api
# optional: AdminBootstrap:FullName (default "Administrator"), AdminBootstrap:PhoneNumber
dotnet run --project src/AgriSage.Api -- --create-admin
```

The command creates the Admin and exits (no HTTP). It is idempotent: if an Admin already exists nothing changes.
`--seed` and `--create-admin` can be combined (seed runs first).

## Run

```bash
dotnet restore
dotnet build
dotnet test
dotnet run --project src/AgriSage.Api --launch-profile https   # Swagger: /swagger (Development only)
```
