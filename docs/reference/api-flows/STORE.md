# Store information (2026-12-07 user-requested extension)

The system operates one active Store (never hard-code its id). Until now its details (name, address, phone, email,
tax code) could only be changed in the database. This extension lets the Store Owner and the Admin read and update them
in the web app: "Thông tin cửa hàng" inside Settings for the Store Owner (editable) and Sales Staff (read only), and a page
of its own in the Admin menu. The details are printed on every new sales invoice.

## Routes

| Method | Route | Permission | Body / result |
|---|---|---|---|
| GET | /api/store | STORE.READ | `StoreResponse` of the active store |
| PUT | /api/store | STORE.UPDATE | `StoreRequest`; replaces the editable fields; returns `StoreResponse` |

No create or delete route: the store row is created by the seeder and `code` / `status` are not editable here.

`StoreRequest`: `name` (required, ≤ 200), `addressLine` (required, ≤ 500), `province` (required, ≤ 150), `ward?` (≤ 150),
`district?` (≤ 150), `phoneNumber?` (≤ 20; digits, spaces, `+ - . ( )`, at least 8 digits), `email?` (valid address, ≤ 255,
stored lower-case), `taxCode?` (digits and `-` only, 10–14 characters). Blank optional fields are stored as null.

`StoreResponse`: `id`, `code`, `name`, `addressLine`, `ward`, `district`, `province`, `phoneNumber`, `email`, `taxCode`,
`status`, `updatedAt`.

Errors: 400 validation (RFC 7807 with the field errors), 401, 403 (role or permission), 422 `No active store is configured`.

## Rules

- Roles: read — Admin, Store Owner, Sales Staff; update — Admin and Store Owner only.
- `STORE.READ` is delegable; `STORE.UPDATE` is **not** delegable (the details are printed on invoices).
- An update writes one audit row `STORE_UPDATED` (entity `STORE`) with the old and new values in the same transaction.
- A saved sales invoice keeps the store details it was issued with (`snapshot_json`); an update only affects invoices
  issued afterwards.
- Promotions, several stores and a store logo are out of scope.

## Database

No table change. Migration `StoreInformationPermissions` inserts the two rows into `permissions` and their role defaults
into `role_permissions` (`STORE.READ`: ADMIN, STORE_OWNER, SALES_STAFF; `STORE.UPDATE`: ADMIN, STORE_OWNER). Existing role
decisions are kept; re-running is harmless. Down removes the grants first. One migration at a time: announce it to the
lead before applying it to a shared database.

## Tests

`StoreRequestValidatorTests` (unit: required fields, optional-field formats, column lengths), `StoreHttpTests`
(authentication, role, validation, Swagger), `StoreDatabaseTests` (real PostgreSQL, rolled back: read, update, audit row,
blank fields, no signed-in user), `StoreInformationPermissionsMigrationTests` (catalog defaults, reviewed Up/Down, real
PostgreSQL role defaults), the new migration in the reviewed list of `InitialCreateMigrationTests`, and
`scripts/test-store-settings.mjs` in Management-Webs (faked-API browser test: Store Owner, Sales Staff, no permission,
load failure, Admin page).

`StoreDatabaseTests` update the active store row inside a transaction that is always rolled back. Until the migration is
applied to a database, tests that seed the whole permission catalog (`ReferenceSeedDatabaseTests`) fail on that database
with a foreign-key error on `role_permissions`: apply the migration there first.
