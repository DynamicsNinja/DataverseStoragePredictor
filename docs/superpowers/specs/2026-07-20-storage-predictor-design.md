# Dataverse Storage Predictor — Design

**Date:** 2026-07-20
**Type:** XrmToolBox tool (WinForms, .NET Framework, existing template project `DataverseStoragePredictor`)

## Purpose

Show, per Dataverse table, actual database storage consumed vs. total record count, derive bytes-per-record, and let the user enter what-if projected record counts to predict future database storage.

## Data sources

1. **Consumed storage per table** — Power Platform licensing API:
   `GET https://licensing.powerplatform.microsoft.com/v2.0/tenants/{tenantId}/entitlements/Database/environments/{environmentId}/resources?skip={n}&filter=contains(resourceId,'')&orderby=consumed desc`
   - `tenantId` and `environmentId` are taken from the XrmToolBox `ConnectionDetail` (`TenantId`, `EnvironmentId`) — never hardcoded.
   - Paged via `skip`; stop when a page returns fewer rows than the page size (or zero rows).
   - Response rows: `resourceId` (table logical name), `consumed` (bytes).
2. **Record count per table** — Dataverse `RetrieveTotalRecordCountRequest` against the existing XrmToolBox `Service`, batched in groups (the request accepts multiple logical names per call). Snapshot counts (up to ~24h stale) are acceptable.

## Authentication (licensing API)

- User pastes a bearer token captured from PPAC browser dev tools (Capacity page → Network → request to `licensing.powerplatform.microsoft.com` → Authorization header). A dialog prompts for it on first load; "Bearer " prefix and surrounding quotes are stripped automatically.
- Token is held in memory only for the session. On 401/403 from the API the stored token is cleared and the user is told to reload with a fresh one.
- MSAL interactive login was implemented and abandoned: the licensing API (resource `1c2909a7-6432-4263-a70d-929a3c1f9ee5`) only issues/accepts tokens for preauthorized first-party apps (PPAC `065d9450-...`, which allows no native redirect URIs). Verified empirically 2026-07-20: Azure CLI client token → HTTP 403; Dataverse sample client token → HTTP 403; PowerApps client → AADSTS65002 at sign-in; PPAC client → AADSTS50011 (redirect mismatch).

## Computation

- `bytesPerRecord = consumed / recordCount` (blank / not computed when recordCount is 0 or unknown).
- `predictedBytes = projectedRecords × bytesPerRecord` per row.
- Totals: current total = Σ consumed; predicted total = Σ (predictedBytes where projected entered, else consumed); delta shown.
- Sizes displayed in MB with GB for totals; raw bytes kept internally.
- Size math lives in a plain (UI-free) class `StorageMath` / row model `TableStorageRow` so it is unit-testable.

## UI

Single `DataGridView` in `MyPluginControl`:

| Column | Source | Editable |
|---|---|---|
| Table | resourceId | no |
| Records | RetrieveTotalRecordCount | no |
| Consumed | licensing API | no |
| Bytes/record | computed | no |
| Projected records | user input | yes |
| Predicted size | computed | no |

- Toolbar: Load Data (triggers sign-in if needed), Export CSV, Close.
- Totals strip: current total GB, predicted total GB, delta.
- Columns sortable; loading runs in `WorkAsync` with progress message.
- Plugin metadata (name "Dataverse Storage Predictor", description) updated in `MyPlugin.cs`.

## Error handling

- Licensing API 401 → clear token cache, re-prompt sign-in once; other HTTP errors → message box with status + body snippet, logged via `LogError`.
- Tables returned by the licensing API with no matching record count (metadata rows, inaccessible tables) → shown with Records blank and no bytes/record.
- `ConnectionDetail` missing `EnvironmentId`/`TenantId` → clear error message telling the user to reconnect with a modern connection.
- Non-numeric / negative projected input rejected in cell validation.

## Testing

- Manual verification against a live environment via XrmToolBox.
- `StorageMath` computations are plain C# and unit-testable if a test project is added later (not in initial scope).

## Out of scope

- Growth-rate / time-based projection (may be added later).
- File and Log capacity (Database entitlement only).
- Persisting projections between sessions.
