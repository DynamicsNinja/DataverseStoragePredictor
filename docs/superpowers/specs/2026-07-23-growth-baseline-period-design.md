# Growth Baseline Period Selection — Design

**Date:** 2026-07-23
**Type:** Feature for the existing XrmToolBox tool `DataverseStoragePredictor`

## Purpose

Let the user choose which recorded snapshot is used as the baseline for measured growth, instead of always comparing against the latest usable snapshot. Only dates that exist as recorded snapshots can be chosen.

## UI

A new toolbar dropdown labeled "Growth since:" placed next to the existing capacity category dropdown in `MyPluginControl`.

- First item: "Auto (latest usable)", selected by default. Keeps today's behavior.
- Below it: every recorded snapshot for the connected environment, newest first, displayed as local date and time (for example "21.7.2026 14:03").
- Snapshots taken less than 6 hours ago are excluded, matching the current auto rule, so a same-session reload cannot produce near-zero-interval growth rates.
- The dropdown is disabled until a load completes. It repopulates after every completed load and when the connection changes.
- The selection is session only. It resets to Auto when the tool opens and when a different environment is loaded.

## Behavior

`ApplyGrowthFromSnapshots` in `MyPluginControl` currently both computes measured growth and appends the new snapshot. It is split into two methods:

1. `SaveSnapshot()`: appends the current load as the newest snapshot, once per completed load. Unchanged logic.
2. `ApplyMeasuredGrowth(StorageSnapshot baseline)`: pure recompute. For every row, sets `MonthlyGrowthBytes` and `MonthlyGrowthRecords` from the difference between the current values and the baseline row, normalized to a month (30.4375 days), then refreshes the affected grid cells.

Selecting a dropdown item calls `ApplyMeasuredGrowth` with the chosen snapshot. This is instant: no reload, no API calls. Auto resolves to the latest snapshot at least 6 hours old, exactly as today.

Downstream consumers (growth wizard prefills, fastest-growing tables, HTML capacity report) already read `MonthlyGrowthBytes` / `MonthlyGrowthRecords` from the rows, so they automatically respect the chosen baseline. The HTML report's growth section states the baseline date used.

## Edge cases

- No usable snapshots: the dropdown contains only "Auto" and measured growth stays blank, as today.
- Table present now but missing from the chosen baseline snapshot: growth left blank for that row.
- Baseline snapshot with a null record count for a table: `MonthlyGrowthRecords` left blank, `MonthlyGrowthBytes` still computed.
- Elapsed time under 0.2 days between baseline and now: growth not computed (existing guard, kept).

## Out of scope

- Persisting the selection between sessions.
- Comparing two arbitrary snapshots with each other (baseline is always compared against the current load).
- Period presets such as "1 month back".

## Testing

Manual verification against a live environment via XrmToolBox. The recompute lives in a parameterized method with no hidden state, so it stays unit-testable if a test project is added later.
