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

- MSAL.NET (`Microsoft.Identity.Client`), interactive browser login.
- Scope: `https://licensing.powerplatform.microsoft.com/.default`.
- Client ID: `065d9450-1e87-434e-ac2f-69af271549ed` (first-party Power Platform admin client observed in a real token), public-client flow with `http://localhost` redirect. If that client refuses interactive redemption, fall back to the well-known Azure CLI public client `04b07795-8ddb-461a-bbee-02f9e1bf7b46`.
- Authority: `https://login.microsoftonline.com/{tenantId}`.
- In-memory token cache; silent acquisition first, interactive on failure. On 401 from the API, clear cache and prompt sign-in again.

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
