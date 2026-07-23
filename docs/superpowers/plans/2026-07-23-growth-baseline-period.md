# Growth Baseline Period Selection Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a "Growth since:" toolbar dropdown that lets the user pick which recorded snapshot is the baseline for measured growth, restricted to stored snapshot dates.

**Architecture:** Split the existing compare-and-save method `ApplyGrowthFromSnapshots` into a pure recompute (`ApplyMeasuredGrowth`) and a save (`SaveSnapshot`). A `ToolStripComboBox` lists usable snapshots (at least 6 hours old, newest first) with "Auto (latest usable)" as the default; changing it recomputes growth in memory with no reload. The HTML report states the baseline date used.

**Tech Stack:** C# 5 (.NET Framework 4.8, old-style csproj), WinForms, XrmToolBox plugin. No test project exists; per the spec, verification is a successful build plus manual checks. There is NO nullable reference types support and NO string interpolation newer than C# 5 idioms in parts of this codebase; match the existing style (explicit types, `string.Format`, `out` variables declared before use where the file does so).

## Global Constraints

- Spec: `docs/superpowers/specs/2026-07-23-growth-baseline-period-design.md`
- Minimum snapshot age for a usable baseline: 6 hours (`TimeSpan.FromHours(6)`), same constant as today.
- Minimum elapsed time to compute growth: 0.2 days (existing guard, keep).
- Month normalization constant: `30.4375` days (existing).
- Selection is session only; resets to Auto on every load.
- Build command (PowerShell, from repo root; packages are already restored in `packages\`):
  ```powershell
  $msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
  & $msbuild DataverseStoragePredictor.sln /p:Configuration=Debug /v:m
  ```
  Expected: `Build succeeded. 0 Error(s)`.
- Do not use em dashes in any user-visible strings.

---

### Task 1: SnapshotStore.ListUsable

**Files:**
- Modify: `DataverseStoragePredictor\Services\SnapshotStore.cs`

**Interfaces:**
- Consumes: existing `LoadAll(string environmentId)`.
- Produces: `public List<StorageSnapshot> ListUsable(string environmentId, TimeSpan minAge)` returning snapshots at least `minAge` old, newest first. `GetLatest` becomes a thin wrapper over it. Task 3 calls `ListUsable`; Tasks 2 and 3 keep calling `GetLatest` unchanged.

- [ ] **Step 1: Add ListUsable and simplify GetLatest**

Replace the whole `GetLatest` method (lines 63 to 73) with:

```csharp
        /// <summary>All snapshots at least <paramref name="minAge"/> old, newest first.</summary>
        public List<StorageSnapshot> ListUsable(string environmentId, TimeSpan minAge)
        {
            return LoadAll(environmentId)
                .Where(s => DateTime.UtcNow - s.TakenUtc >= minAge)
                .OrderByDescending(s => s.TakenUtc)
                .ToList();
        }

        /// <summary>Most recent snapshot at least <paramref name="minAge"/> old — a same-session
        /// reload shouldn't produce meaningless near-zero-interval growth rates.</summary>
        public StorageSnapshot GetLatest(string environmentId, TimeSpan minAge)
        {
            return ListUsable(environmentId, minAge).FirstOrDefault();
        }
```

(`System.Linq` is already imported in this file.)

- [ ] **Step 2: Build**

Run the build command from Global Constraints. Expected: `Build succeeded. 0 Error(s)`.

- [ ] **Step 3: Commit**

```powershell
git add DataverseStoragePredictor/Services/SnapshotStore.cs
git commit -m "feat: SnapshotStore.ListUsable returns usable baselines newest first"
```

---

### Task 2: Split growth computation from snapshot saving

**Files:**
- Modify: `DataverseStoragePredictor\MyPluginControl.cs` (fields near line 68, drain-complete block near line 1282, method `ApplyGrowthFromSnapshots` near line 1323)

**Interfaces:**
- Consumes: `SnapshotStore.GetLatest(string, TimeSpan)`, existing `RowKey(TableStorageRow)`, `UpdateGridCells(TableStorageRow)`, `LogWarning(string)`, fields `_rows`, `_environmentId`, `_snapshotStore`, `_growthApplied`.
- Produces:
  - `private void ApplyMeasuredGrowth(StorageSnapshot baseline)` — recomputes `MonthlyGrowthBytes` / `MonthlyGrowthRecords` for every row against `baseline` (null or unusable baseline clears them), refreshes grid cells, and sets `_baselineUtc`.
  - `private void SaveSnapshot()` — appends the current load as the newest snapshot.
  - `private DateTime? _baselineUtc` — UTC timestamp of the baseline actually applied, null when none. Task 4 reads it; Task 3 calls `ApplyMeasuredGrowth`.
  - The drain-complete block calls `PopulateGrowthPicker()`, which does not exist until Task 3; in THIS task insert the call commented out with a `Task 3` note removed in Task 3. (Keeps this task buildable on its own.)

- [ ] **Step 1: Add the baseline timestamp field**

After line 68 (`private bool _growthApplied;`) add:

```csharp
        private DateTime? _baselineUtc;
```

- [ ] **Step 2: Replace ApplyGrowthFromSnapshots with the two split methods**

Replace the entire method `ApplyGrowthFromSnapshots` (lines 1321 to 1367, including its XML doc comment) with:

```csharp
        /// <summary>Recomputes the measured "Growth / month" values for every row against the
        /// given baseline snapshot. A null or too-recent baseline clears the values.</summary>
        private void ApplyMeasuredGrowth(StorageSnapshot baseline)
        {
            _baselineUtc = null;
            var prevByKey = new Dictionary<string, TableSnapshotRow>(StringComparer.OrdinalIgnoreCase);
            double days = 0;
            if (baseline != null && baseline.Rows != null)
            {
                days = (DateTime.UtcNow - baseline.TakenUtc).TotalDays;
                if (days > 0.2)
                {
                    foreach (var prev in baseline.Rows) prevByKey[prev.Key] = prev;
                    _baselineUtc = baseline.TakenUtc;
                }
            }

            const double DaysPerMonth = 30.4375;
            foreach (var row in _rows)
            {
                TableSnapshotRow prev;
                if (prevByKey.TryGetValue(RowKey(row), out prev))
                {
                    row.MonthlyGrowthBytes = (row.ConsumedBytes - prev.Bytes) / days * DaysPerMonth;
                    row.MonthlyGrowthRecords = row.RecordCount.HasValue && prev.Records.HasValue
                        ? (row.RecordCount.Value - prev.Records.Value) / days * DaysPerMonth
                        : (double?)null;
                }
                else
                {
                    row.MonthlyGrowthBytes = null;
                    row.MonthlyGrowthRecords = null;
                }
                UpdateGridCells(row);
            }
        }

        /// <summary>Stores the current load as the newest snapshot for this environment.</summary>
        private void SaveSnapshot()
        {
            _snapshotStore.Append(_environmentId, new StorageSnapshot
            {
                TakenUtc = DateTime.UtcNow,
                Rows = _rows.Select(r => new TableSnapshotRow
                {
                    Key = RowKey(r),
                    Records = r.RecordCount,
                    Bytes = r.ConsumedBytes
                }).ToList()
            });
        }
```

- [ ] **Step 3: Update the drain-complete caller**

In the drain-complete block, replace (near line 1282):

```csharp
                if (!_growthApplied)
                {
                    _growthApplied = true;
                    ApplyGrowthFromSnapshots();
                }
```

with:

```csharp
                if (!_growthApplied)
                {
                    _growthApplied = true;
                    try
                    {
                        if (!string.IsNullOrEmpty(_environmentId) && _rows.Count > 0)
                        {
                            ApplyMeasuredGrowth(_snapshotStore.GetLatest(_environmentId, TimeSpan.FromHours(6)));
                            SaveSnapshot();
                            // PopulateGrowthPicker();  // enabled in Task 3
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarning("Snapshot compare/save failed: " + ex.Message);
                    }
                }
```

Note the order is compute first, save second, so the just-taken snapshot never becomes its own baseline. This matches the old behavior.

- [ ] **Step 4: Build**

Run the build command from Global Constraints. Expected: `Build succeeded. 0 Error(s)`.

- [ ] **Step 5: Commit**

```powershell
git add DataverseStoragePredictor/MyPluginControl.cs
git commit -m "refactor: split measured-growth recompute from snapshot saving"
```

---

### Task 3: "Growth since:" toolbar dropdown

**Files:**
- Modify: `DataverseStoragePredictor\MyPluginControl.cs` (fields near line 54, toolbar construction near lines 244 to 280, load-reset block near line 1095, drain-complete block from Task 2)

**Interfaces:**
- Consumes: `SnapshotStore.ListUsable(string, TimeSpan)` (Task 1), `SnapshotStore.GetLatest(string, TimeSpan)`, `ApplyMeasuredGrowth(StorageSnapshot)` (Task 2), fields `_environmentId`, `_growthApplied`, `_snapshotStore`.
- Produces: `private void PopulateGrowthPicker()` and fields `_growthPicker`, `_usableSnapshots`, `_populatingGrowthPicker`. Nothing later depends on these beyond this task.

- [ ] **Step 1: Add fields**

After line 54 (`private ToolStripComboBox _categoryPicker;`) add:

```csharp
        private ToolStripComboBox _growthPicker;
        private List<StorageSnapshot> _usableSnapshots = new List<StorageSnapshot>();
        private bool _populatingGrowthPicker;
```

(`DataverseStoragePredictor.Services` and `System.Collections.Generic` are already imported; `StorageSnapshot` lives in the Services namespace.)

- [ ] **Step 2: Create the dropdown in the toolbar**

Directly after the `_categoryPicker.SelectedIndexChanged += ...;` statement (ends near line 259), add:

```csharp
            // Baseline snapshot for measured growth.
            _growthPicker = new ToolStripComboBox("tscGrowthSince")
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                AutoSize = false,
                Width = 150,
                Enabled = false,
                ToolTipText = "Baseline snapshot used to measure growth. Only recorded snapshot dates are offered."
            };
            _growthPicker.Items.Add("Auto (latest usable)");
            _growthPicker.SelectedIndex = 0;
            _growthPicker.SelectedIndexChanged += (s, e) => OnGrowthBaselineChanged();
```

Then replace the three insert lines (near lines 277 to 280):

```csharp
            var afterPredict = toolStripMenu.Items.IndexOf(_btnPredict) + 1;
            toolStripMenu.Items.Insert(afterPredict, btnReport);
            toolStripMenu.Items.Insert(afterPredict, _btnTop);
            toolStripMenu.Items.Insert(afterPredict, _categoryPicker);
```

with:

```csharp
            var afterPredict = toolStripMenu.Items.IndexOf(_btnPredict) + 1;
            toolStripMenu.Items.Insert(afterPredict, btnReport);
            toolStripMenu.Items.Insert(afterPredict, _btnTop);
            toolStripMenu.Items.Insert(afterPredict, _growthPicker);
            toolStripMenu.Items.Insert(afterPredict, new ToolStripLabel("Growth since:"));
            toolStripMenu.Items.Insert(afterPredict, _categoryPicker);
```

Resulting toolbar order: category picker, "Growth since:" label, growth picker, Top 10, Report.

- [ ] **Step 3: Add the populate and change-handler methods**

Directly after the `SaveSnapshot` method added in Task 2, add:

```csharp
        /// <summary>Fills the "Growth since:" dropdown with usable snapshot dates
        /// (at least 6 hours old, newest first) and resets it to Auto.</summary>
        private void PopulateGrowthPicker()
        {
            _populatingGrowthPicker = true;
            try
            {
                _usableSnapshots = _snapshotStore.ListUsable(_environmentId, TimeSpan.FromHours(6));
                _growthPicker.Items.Clear();
                _growthPicker.Items.Add("Auto (latest usable)");
                foreach (var snap in _usableSnapshots)
                {
                    _growthPicker.Items.Add(snap.TakenUtc.ToLocalTime().ToString("g"));
                }
                _growthPicker.SelectedIndex = 0;
                _growthPicker.Enabled = _usableSnapshots.Count > 0;
            }
            finally
            {
                _populatingGrowthPicker = false;
            }
        }

        private void OnGrowthBaselineChanged()
        {
            if (_populatingGrowthPicker || !_growthApplied) return;
            var idx = _growthPicker.SelectedIndex;
            var baseline = idx <= 0
                ? _snapshotStore.GetLatest(_environmentId, TimeSpan.FromHours(6))
                : (idx - 1 < _usableSnapshots.Count ? _usableSnapshots[idx - 1] : null);
            try
            {
                ApplyMeasuredGrowth(baseline);
            }
            catch (Exception ex)
            {
                LogWarning("Growth recompute failed: " + ex.Message);
            }
        }
```

- [ ] **Step 4: Enable the call in the drain-complete block**

In the block from Task 2 Step 3, replace:

```csharp
                            // PopulateGrowthPicker();  // enabled in Task 3
```

with:

```csharp
                            PopulateGrowthPicker();
```

- [ ] **Step 5: Reset the picker when a load starts**

Near line 1095, directly after `_growthApplied = false;`, add:

```csharp
            if (_growthPicker != null)
            {
                _populatingGrowthPicker = true;
                _growthPicker.SelectedIndex = 0;
                _growthPicker.Enabled = false;
                _populatingGrowthPicker = false;
            }
```

- [ ] **Step 6: Build**

Run the build command from Global Constraints. Expected: `Build succeeded. 0 Error(s)`.

- [ ] **Step 7: Commit**

```powershell
git add DataverseStoragePredictor/MyPluginControl.cs
git commit -m "feat: Growth since dropdown selects the measured-growth baseline snapshot"
```

---

### Task 4: Baseline date in the HTML report

**Files:**
- Modify: `DataverseStoragePredictor\Services\ReportGenerator.cs` (`CapacityReportData` near line 10, `AppendOutlook` near line 186)
- Modify: `DataverseStoragePredictor\MyPluginControl.cs` (`new CapacityReportData` initializer near line 453)

**Interfaces:**
- Consumes: `_baselineUtc` from Task 2.
- Produces: `public DateTime? GrowthBaselineUtc { get; set; }` on `CapacityReportData`.

- [ ] **Step 1: Add the property**

In `CapacityReportData`, after `public List<CapacityEntitlement> Capacity { get; set; }`, add:

```csharp
        public DateTime? GrowthBaselineUtc { get; set; }
```

(`using System;` is already present in the file; if not, add it.)

- [ ] **Step 2: Mention the baseline in AppendOutlook**

Replace (near line 194):

```csharp
            sb.Append("<p>Measured growth from stored snapshots: <strong>+")
              .Append(StorageMath.FormatSize(monthlyGrowth)).Append(" / month</strong>.</p>");
```

with:

```csharp
            sb.Append("<p>Measured growth from stored snapshots");
            if (data.GrowthBaselineUtc.HasValue)
            {
                sb.Append(" (baseline ")
                  .Append(H(data.GrowthBaselineUtc.Value.ToLocalTime().ToString("g")))
                  .Append(")");
            }
            sb.Append(": <strong>+")
              .Append(StorageMath.FormatSize(monthlyGrowth)).Append(" / month</strong>.</p>");
```

(`H(string)` is the existing HTML-escape helper in this file.)

- [ ] **Step 3: Pass the value from the plugin control**

In the `new CapacityReportData { ... }` initializer near line 453, after `Capacity = ...` (or as the last property), add:

```csharp
                GrowthBaselineUtc = _baselineUtc,
```

- [ ] **Step 4: Build**

Run the build command from Global Constraints. Expected: `Build succeeded. 0 Error(s)`.

- [ ] **Step 5: Commit**

```powershell
git add DataverseStoragePredictor/Services/ReportGenerator.cs DataverseStoragePredictor/MyPluginControl.cs
git commit -m "feat: capacity report states the growth baseline snapshot date"
```

---

### Task 5: Manual verification

**Files:** none (verification only)

- [ ] **Step 1: Verify in XrmToolBox against a live environment**

Copy `DataverseStoragePredictor\bin\Debug\Fic.XTB.DataverseStoragePredictor.dll` into the XrmToolBox Plugins folder (remove any older `DataverseStoragePredictor.dll` first), start XrmToolBox, connect, open the tool, and check:

1. Before loading: the "Growth since:" dropdown shows "Auto (latest usable)" and is disabled.
2. After a load with existing snapshot history: the dropdown is enabled and lists snapshot dates newest first; none is younger than 6 hours.
3. Picking a date instantly changes the "Growth / month" column with no reload (watch the status strip: no loading state).
4. Picking a date, then Auto, returns to the same values as the initial load.
5. With a chosen baseline, open the growth wizard: measured prefills reflect the chosen baseline.
6. Generate a report: the "Database outlook (measured growth)" section shows "(baseline <date>)".
7. Reload data: the dropdown resets to Auto and repopulates (the previous load's snapshot will not appear yet because it is younger than 6 hours).
8. On an environment with no snapshots: dropdown stays disabled with only Auto, growth column blank.

- [ ] **Step 2: Report results to the user, including anything that failed**
