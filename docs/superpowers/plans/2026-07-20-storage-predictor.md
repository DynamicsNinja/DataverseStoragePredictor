# Dataverse Storage Predictor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** XrmToolBox tool that shows per-table Dataverse storage (licensing API) vs. record counts, derives bytes/record, and predicts storage for user-entered projected record counts.

**Architecture:** Classic (non-SDK) .NET Framework 4.8 WinForms XrmToolBox plugin. Pure helper classes (`Models/`, `Services/`) do math, licensing API calls (MSAL auth), and Dataverse record counts; `MyPluginControl` wires them into a single `DataGridView` with an editable "Projected records" column and a totals strip.

**Tech Stack:** .NET Framework 4.8 (C# 7.3 — no C# 8+ syntax), packages.config NuGet, Newtonsoft.Json (already installed), Microsoft.Identity.Client (MSAL, to install), Dataverse SDK (`RetrieveTotalRecordCountRequest`), XrmToolBox Extensibility.

## Global Constraints

- Spec: `docs/superpowers/specs/2026-07-20-storage-predictor-design.md`
- Target: `TargetFrameworkVersion v4.8`, old-style csproj — every new `.cs` file MUST be added as a `<Compile Include=...>` item in `DataverseStoragePredictor\DataverseStoragePredictor.csproj`.
- C# 7.3 max (no switch expressions, no `??=`, no using declarations, no async streams).
- Licensing endpoint (tenant/environment from `ConnectionDetail`, never hardcoded): `https://licensing.powerplatform.microsoft.com/v2.0/tenants/{tenantId}/entitlements/Database/environments/{environmentId}/resources?skip={n}&filter=contains(resourceId,%27%27)&orderby=consumed%20desc`
- MSAL scope `https://licensing.powerplatform.microsoft.com/.default`; primary client `065d9450-1e87-434e-ac2f-69af271549ed`, fallback `04b07795-8ddb-461a-bbee-02f9e1bf7b46`; authority `https://login.microsoftonline.com/{tenantId}`; redirect `http://localhost`.
- Build: `& "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe" DataverseStoragePredictor.sln /p:Configuration=Debug /v:m` (run from repo root `C:\Users\ificko\source\repos\DataverseStoragePredictor`). Expected: `Build succeeded. 0 Error(s)`.
- NuGet: `& "$env:LOCALAPPDATA\Microsoft\PowerAppsCLI\nuget.exe"` (restore/install), packages folder is `packages\` at repo root.
- No unit test project (per spec) — each task verifies via build; final task verifies manually in XrmToolBox.
- Commit after every task (repo initialized in Task 1).

---

### Task 1: Repo init, MSAL package, plugin metadata

**Files:**
- Modify: `DataverseStoragePredictor\packages.config`
- Modify: `DataverseStoragePredictor\DataverseStoragePredictor.csproj` (references section, near the existing Newtonsoft reference at ~line 108)
- Modify: `DataverseStoragePredictor\MyPlugin.cs:14-23`
- Create: `.gitignore`

**Interfaces:**
- Produces: MSAL (`Microsoft.Identity.Client`) referenced and restorable; git repo with baseline commit.

- [ ] **Step 1: Initialize git repo with .gitignore**

Create `.gitignore` at repo root:

```
bin/
obj/
packages/
*.user
.vs/
```

```powershell
git init; git add -A; git commit -m "chore: baseline XrmToolBox template + specs"
```

- [ ] **Step 2: Install MSAL package**

```powershell
& "$env:LOCALAPPDATA\Microsoft\PowerAppsCLI\nuget.exe" install Microsoft.Identity.Client -Version 4.66.2 -OutputDirectory packages
```

Expected: installs `Microsoft.Identity.Client.4.66.2` and dependency `Microsoft.IdentityModel.Abstractions` (note the exact Abstractions version it picks — use it in Step 3; 6.35.0 assumed below).

- [ ] **Step 3: Register packages in packages.config**

Add inside `<packages>` (alphabetical position irrelevant):

```xml
  <package id="Microsoft.Identity.Client" version="4.66.2" targetFramework="net48" />
  <package id="Microsoft.IdentityModel.Abstractions" version="6.35.0" targetFramework="net48" />
```

- [ ] **Step 4: Add assembly references to csproj**

In `DataverseStoragePredictor.csproj`, next to the Newtonsoft `<Reference>` (~line 108), add:

```xml
    <Reference Include="Microsoft.Identity.Client, Version=4.66.2.0, Culture=neutral, PublicKeyToken=0a613f4dd989e8ae, processorArchitecture=MSIL">
      <HintPath>..\packages\Microsoft.Identity.Client.4.66.2\lib\net462\Microsoft.Identity.Client.dll</HintPath>
    </Reference>
    <Reference Include="Microsoft.IdentityModel.Abstractions, Version=6.35.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35, processorArchitecture=MSIL">
      <HintPath>..\packages\Microsoft.IdentityModel.Abstractions.6.35.0\lib\net461\Microsoft.IdentityModel.Abstractions.dll</HintPath>
    </Reference>
```

(If the installed Abstractions version differs, adjust version + path; verify the DLL exists at the HintPath before building.)

- [ ] **Step 5: Update plugin metadata**

In `MyPlugin.cs` replace the two metadata lines:

```csharp
        ExportMetadata("Name", "Dataverse Storage Predictor"),
        ExportMetadata("Description", "Predicts Dataverse database storage from record counts: combines per-table consumed storage (Power Platform licensing API) with live record counts to compute bytes/record and project future storage."),
```

- [ ] **Step 6: Restore + build**

```powershell
& "$env:LOCALAPPDATA\Microsoft\PowerAppsCLI\nuget.exe" restore DataverseStoragePredictor.sln
& "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe" DataverseStoragePredictor.sln /p:Configuration=Debug /v:m
```

Expected: `Build succeeded. 0 Error(s)`.

- [ ] **Step 7: Commit**

```powershell
git add -A; git commit -m "feat: add MSAL package and plugin metadata"
```

---

### Task 2: Row model + storage math

**Files:**
- Create: `DataverseStoragePredictor\Models\StorageMath.cs`
- Create: `DataverseStoragePredictor\Models\TableStorageRow.cs`
- Modify: `DataverseStoragePredictor.csproj` — add `<Compile Include="Models\StorageMath.cs" />` and `<Compile Include="Models\TableStorageRow.cs" />` to the ItemGroup containing `<Compile Include="MyPlugin.cs" />`

**Interfaces:**
- Produces:
  - `static double? StorageMath.BytesPerRecord(double consumedBytes, long? recordCount)`
  - `static double? StorageMath.PredictedBytes(long? projectedRecords, double? bytesPerRecord)`
  - `static string StorageMath.FormatSize(double? bytes)` → `"1.23 GB"` / `"12.34 MB"` / `"1.21 KB"` / `"512 B"` / `""` for null
  - `class TableStorageRow { string TableName; long? RecordCount; double ConsumedBytes; long? ProjectedRecords; double? BytesPerRecord {get;} double? PredictedBytes {get;} }`

- [ ] **Step 1: Write StorageMath.cs**

```csharp
namespace DataverseStoragePredictor.Models
{
    public static class StorageMath
    {
        public static double? BytesPerRecord(double consumedBytes, long? recordCount)
        {
            if (recordCount == null || recordCount.Value <= 0) return null;
            return consumedBytes / recordCount.Value;
        }

        public static double? PredictedBytes(long? projectedRecords, double? bytesPerRecord)
        {
            if (projectedRecords == null || bytesPerRecord == null) return null;
            return projectedRecords.Value * bytesPerRecord.Value;
        }

        public static string FormatSize(double? bytes)
        {
            if (bytes == null) return "";
            double b = bytes.Value;
            if (b >= 1073741824d) return (b / 1073741824d).ToString("N2") + " GB";
            if (b >= 1048576d) return (b / 1048576d).ToString("N2") + " MB";
            if (b >= 1024d) return (b / 1024d).ToString("N2") + " KB";
            return b.ToString("N0") + " B";
        }
    }
}
```

- [ ] **Step 2: Write TableStorageRow.cs**

```csharp
namespace DataverseStoragePredictor.Models
{
    public class TableStorageRow
    {
        public string TableName { get; set; }
        public long? RecordCount { get; set; }
        public double ConsumedBytes { get; set; }
        public long? ProjectedRecords { get; set; }

        public double? BytesPerRecord
        {
            get { return StorageMath.BytesPerRecord(ConsumedBytes, RecordCount); }
        }

        public double? PredictedBytes
        {
            get { return StorageMath.PredictedBytes(ProjectedRecords, BytesPerRecord); }
        }
    }
}
```

- [ ] **Step 3: Add both files to csproj Compile ItemGroup, build (expect 0 errors), commit**

```powershell
git add -A; git commit -m "feat: storage math and row model"
```

---

### Task 3: Licensing API client + MSAL token provider

**Files:**
- Create: `DataverseStoragePredictor\Services\LicensingTokenProvider.cs`
- Create: `DataverseStoragePredictor\Services\LicensingApiClient.cs`
- Modify: `DataverseStoragePredictor.csproj` — add both as `<Compile Include=...>`

**Interfaces:**
- Consumes: nothing from earlier tasks.
- Produces:
  - `class LicensingTokenProvider { string GetToken(System.Guid tenantId); void Reset(); }` (blocking; runs MSAL silent→interactive; throws `System.Exception` with readable message on failure)
  - `class LicensingResource { string ResourceId; double ConsumedBytes; }`
  - `class LicensingApiClient { System.Collections.Generic.List<LicensingResource> GetDatabaseResources(string accessToken, System.Guid tenantId, string environmentId); }` (throws `System.UnauthorizedAccessException` on HTTP 401, `System.Exception` with status + body snippet otherwise)

- [ ] **Step 1: Write LicensingTokenProvider.cs**

```csharp
using Microsoft.Identity.Client;
using System;
using System.Linq;

namespace DataverseStoragePredictor.Services
{
    public class LicensingTokenProvider
    {
        private const string PrimaryClientId = "065d9450-1e87-434e-ac2f-69af271549ed";
        private const string FallbackClientId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";
        private static readonly string[] Scopes = { "https://licensing.powerplatform.microsoft.com/.default" };

        private IPublicClientApplication _app;
        private string _clientIdInUse;

        public string GetToken(Guid tenantId)
        {
            try
            {
                return Acquire(PrimaryClientId, tenantId);
            }
            catch (MsalException) when (_clientIdInUse == PrimaryClientId)
            {
                _app = null;
                return Acquire(FallbackClientId, tenantId);
            }
        }

        public void Reset()
        {
            _app = null;
        }

        private string Acquire(string clientId, Guid tenantId)
        {
            if (_app == null || _clientIdInUse != clientId)
            {
                _app = PublicClientApplicationBuilder.Create(clientId)
                    .WithAuthority("https://login.microsoftonline.com/" + tenantId)
                    .WithRedirectUri("http://localhost")
                    .Build();
                _clientIdInUse = clientId;
            }

            var account = _app.GetAccountsAsync().GetAwaiter().GetResult().FirstOrDefault();
            if (account != null)
            {
                try
                {
                    return _app.AcquireTokenSilent(Scopes, account)
                        .ExecuteAsync().GetAwaiter().GetResult().AccessToken;
                }
                catch (MsalUiRequiredException)
                {
                    // fall through to interactive
                }
            }

            return _app.AcquireTokenInteractive(Scopes)
                .ExecuteAsync().GetAwaiter().GetResult().AccessToken;
        }
    }
}
```

- [ ] **Step 2: Write LicensingApiClient.cs**

```csharp
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace DataverseStoragePredictor.Services
{
    public class LicensingResource
    {
        public string ResourceId { get; set; }
        public double ConsumedBytes { get; set; }
    }

    public class LicensingApiClient
    {
        private const int PageSize = 100;
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            return new HttpClient();
        }

        public List<LicensingResource> GetDatabaseResources(string accessToken, Guid tenantId, string environmentId)
        {
            var all = new List<LicensingResource>();
            int skip = 0;

            while (true)
            {
                var url = string.Format(
                    "https://licensing.powerplatform.microsoft.com/v2.0/tenants/{0}/entitlements/Database/environments/{1}/resources?skip={2}&filter=contains(resourceId,%27%27)&orderby=consumed%20desc",
                    tenantId, environmentId, skip);

                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                var response = Http.SendAsync(request).GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new UnauthorizedAccessException("Licensing API returned 401 Unauthorized.");
                }
                if (!response.IsSuccessStatusCode)
                {
                    var snippet = body != null && body.Length > 300 ? body.Substring(0, 300) : body;
                    throw new Exception(string.Format("Licensing API error {0} ({1}): {2}",
                        (int)response.StatusCode, response.ReasonPhrase, snippet));
                }

                var page = ParsePage(body);
                all.AddRange(page);

                if (page.Count < PageSize) break;
                skip += page.Count;
            }

            return all;
        }

        private static List<LicensingResource> ParsePage(string json)
        {
            var result = new List<LicensingResource>();
            var token = JToken.Parse(json);
            var items = token as JArray ?? token["value"] as JArray;
            if (items == null) return result;

            foreach (var item in items)
            {
                var resourceId = (string)item["resourceId"];
                if (string.IsNullOrEmpty(resourceId)) continue;
                var consumed = item["consumed"];
                result.Add(new LicensingResource
                {
                    ResourceId = resourceId,
                    ConsumedBytes = consumed == null ? 0d : (double)consumed
                });
            }
            return result;
        }
    }
}
```

Note: `consumed` is assumed to be bytes. Final manual verification (Task 6) compares one table against the PPAC capacity page; if the magnitude is off by 2^20, change `ConsumedBytes = ... * 1048576d` in `ParsePage` (single location).

- [ ] **Step 3: Add both files to csproj, build (expect 0 errors), commit**

```powershell
git add -A; git commit -m "feat: licensing API client with MSAL auth"
```

---

### Task 4: Dataverse record count service

**Files:**
- Create: `DataverseStoragePredictor\Services\RecordCountService.cs`
- Modify: `DataverseStoragePredictor.csproj` — add `<Compile Include="Services\RecordCountService.cs" />`

**Interfaces:**
- Consumes: nothing from earlier tasks.
- Produces: `class RecordCountService { System.Collections.Generic.Dictionary<string, long> GetRecordCounts(Microsoft.Xrm.Sdk.IOrganizationService service, System.Collections.Generic.IEnumerable<string> logicalNames); }` — keys are lowercase logical names; tables that don't exist in metadata are silently absent from the result.

- [ ] **Step 1: Write RecordCountService.cs**

```csharp
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DataverseStoragePredictor.Services
{
    public class RecordCountService
    {
        private const int BatchSize = 100;

        public Dictionary<string, long> GetRecordCounts(IOrganizationService service, IEnumerable<string> logicalNames)
        {
            var metadataRequest = new RetrieveAllEntitiesRequest
            {
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = false
            };
            var metadataResponse = (RetrieveAllEntitiesResponse)service.Execute(metadataRequest);
            var validNames = new HashSet<string>(
                metadataResponse.EntityMetadata.Select(m => m.LogicalName),
                StringComparer.OrdinalIgnoreCase);

            var wanted = logicalNames
                .Where(n => !string.IsNullOrEmpty(n) && validNames.Contains(n))
                .Select(n => n.ToLowerInvariant())
                .Distinct()
                .ToList();

            var counts = new Dictionary<string, long>();
            for (int i = 0; i < wanted.Count; i += BatchSize)
            {
                var batch = wanted.Skip(i).Take(BatchSize).ToArray();
                var request = new RetrieveTotalRecordCountRequest { EntityNames = batch };
                var response = (RetrieveTotalRecordCountResponse)service.Execute(request);
                foreach (var kvp in response.EntityRecordCountCollection)
                {
                    counts[kvp.Key.ToLowerInvariant()] = kvp.Value;
                }
            }
            return counts;
        }
    }
}
```

- [ ] **Step 2: Add file to csproj, build (expect 0 errors), commit**

```powershell
git add -A; git commit -m "feat: batched record count service"
```

---

### Task 5: UI — grid, toolbar, load flow, prediction, CSV export

**Files:**
- Modify: `DataverseStoragePredictor\MyPluginControl.designer.cs` (full `InitializeComponent` replacement)
- Modify: `DataverseStoragePredictor\MyPluginControl.cs` (full replacement)

**Interfaces:**
- Consumes: `LicensingTokenProvider`, `LicensingApiClient`, `RecordCountService`, `TableStorageRow`, `StorageMath` (exact signatures from Tasks 2-4).
- Produces: complete working tool.

- [ ] **Step 1: Replace designer file**

`MyPluginControl.designer.cs` — replace `InitializeComponent` body and field declarations (keep namespace, class shell, `Dispose`):

```csharp
        private void InitializeComponent()
        {
            this.toolStripMenu = new System.Windows.Forms.ToolStrip();
            this.tsbClose = new System.Windows.Forms.ToolStripButton();
            this.tssSeparator1 = new System.Windows.Forms.ToolStripSeparator();
            this.tsbLoad = new System.Windows.Forms.ToolStripButton();
            this.tsbExport = new System.Windows.Forms.ToolStripButton();
            this.gridTables = new System.Windows.Forms.DataGridView();
            this.statusStrip = new System.Windows.Forms.StatusStrip();
            this.lblTotals = new System.Windows.Forms.ToolStripStatusLabel();
            this.toolStripMenu.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.gridTables)).BeginInit();
            this.statusStrip.SuspendLayout();
            this.SuspendLayout();
            //
            // toolStripMenu
            //
            this.toolStripMenu.ImageScalingSize = new System.Drawing.Size(24, 24);
            this.toolStripMenu.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
                this.tsbClose,
                this.tssSeparator1,
                this.tsbLoad,
                this.tsbExport});
            this.toolStripMenu.Location = new System.Drawing.Point(0, 0);
            this.toolStripMenu.Name = "toolStripMenu";
            this.toolStripMenu.Size = new System.Drawing.Size(839, 31);
            this.toolStripMenu.TabIndex = 4;
            //
            // tsbClose
            //
            this.tsbClose.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Text;
            this.tsbClose.Name = "tsbClose";
            this.tsbClose.Text = "Close this tool";
            this.tsbClose.Click += new System.EventHandler(this.tsbClose_Click);
            //
            // tssSeparator1
            //
            this.tssSeparator1.Name = "tssSeparator1";
            //
            // tsbLoad
            //
            this.tsbLoad.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Text;
            this.tsbLoad.Name = "tsbLoad";
            this.tsbLoad.Text = "Load Data";
            this.tsbLoad.Click += new System.EventHandler(this.tsbLoad_Click);
            //
            // tsbExport
            //
            this.tsbExport.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Text;
            this.tsbExport.Name = "tsbExport";
            this.tsbExport.Text = "Export CSV";
            this.tsbExport.Click += new System.EventHandler(this.tsbExport_Click);
            //
            // gridTables
            //
            this.gridTables.AllowUserToAddRows = false;
            this.gridTables.AllowUserToDeleteRows = false;
            this.gridTables.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.gridTables.Dock = System.Windows.Forms.DockStyle.Fill;
            this.gridTables.Name = "gridTables";
            this.gridTables.CellValueChanged += new System.Windows.Forms.DataGridViewCellEventHandler(this.gridTables_CellValueChanged);
            this.gridTables.CellValidating += new System.Windows.Forms.DataGridViewCellValidatingEventHandler(this.gridTables_CellValidating);
            //
            // statusStrip
            //
            this.statusStrip.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
                this.lblTotals});
            this.statusStrip.Name = "statusStrip";
            //
            // lblTotals
            //
            this.lblTotals.Name = "lblTotals";
            this.lblTotals.Text = "Load data to see totals";
            //
            // MyPluginControl
            //
            this.AutoScaleDimensions = new System.Drawing.SizeF(9F, 20F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.Controls.Add(this.gridTables);
            this.Controls.Add(this.statusStrip);
            this.Controls.Add(this.toolStripMenu);
            this.Name = "MyPluginControl";
            this.Size = new System.Drawing.Size(839, 462);
            this.Load += new System.EventHandler(this.MyPluginControl_Load);
            this.toolStripMenu.ResumeLayout(false);
            this.toolStripMenu.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.gridTables)).EndInit();
            this.statusStrip.ResumeLayout(false);
            this.statusStrip.PerformLayout();
            this.ResumeLayout(false);
            this.PerformLayout();
        }

        private System.Windows.Forms.ToolStrip toolStripMenu;
        private System.Windows.Forms.ToolStripButton tsbClose;
        private System.Windows.Forms.ToolStripSeparator tssSeparator1;
        private System.Windows.Forms.ToolStripButton tsbLoad;
        private System.Windows.Forms.ToolStripButton tsbExport;
        private System.Windows.Forms.DataGridView gridTables;
        private System.Windows.Forms.StatusStrip statusStrip;
        private System.Windows.Forms.ToolStripStatusLabel lblTotals;
```

Important: remove the `ComponentResourceManager` line (no longer needed; avoids resx dependency). Keep `Dispose` as-is. Note `Controls.Add` order — grid added first so Fill dock respects toolbar/status strip.

- [ ] **Step 2: Replace MyPluginControl.cs**

```csharp
using McTools.Xrm.Connection;
using DataverseStoragePredictor.Models;
using DataverseStoragePredictor.Services;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using XrmToolBox.Extensibility;

namespace DataverseStoragePredictor
{
    public partial class MyPluginControl : PluginControlBase
    {
        private Settings mySettings;
        private readonly LicensingTokenProvider _tokenProvider = new LicensingTokenProvider();
        private readonly LicensingApiClient _licensingClient = new LicensingApiClient();
        private readonly RecordCountService _recordCountService = new RecordCountService();
        private List<TableStorageRow> _rows = new List<TableStorageRow>();

        private const int ColTable = 0;
        private const int ColRecords = 1;
        private const int ColConsumed = 2;
        private const int ColBytesPerRecord = 3;
        private const int ColProjected = 4;
        private const int ColPredicted = 5;

        public MyPluginControl()
        {
            InitializeComponent();
            SetupGridColumns();
        }

        private void SetupGridColumns()
        {
            gridTables.Columns.Clear();
            gridTables.Columns.Add(NewTextColumn("Table", 220, true));
            gridTables.Columns.Add(NewTextColumn("Records", 110, true));
            gridTables.Columns.Add(NewTextColumn("Consumed", 110, true));
            gridTables.Columns.Add(NewTextColumn("Bytes/record", 110, true));
            var projected = NewTextColumn("Projected records", 130, false);
            projected.ReadOnly = false;
            gridTables.Columns.Add(projected);
            gridTables.Columns.Add(NewTextColumn("Predicted size", 120, true));
        }

        private static DataGridViewTextBoxColumn NewTextColumn(string header, int width, bool readOnly)
        {
            return new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.Automatic
            };
        }

        private void MyPluginControl_Load(object sender, EventArgs e)
        {
            if (!SettingsManager.Instance.TryLoad(GetType(), out mySettings))
            {
                mySettings = new Settings();
                LogWarning("Settings not found => a new settings file has been created!");
            }
        }

        private void tsbClose_Click(object sender, EventArgs e)
        {
            CloseTool();
        }

        private void tsbLoad_Click(object sender, EventArgs e)
        {
            ExecuteMethod(LoadData);
        }

        private void LoadData()
        {
            var detail = ConnectionDetail;
            if (detail == null || detail.TenantId == Guid.Empty || string.IsNullOrEmpty(detail.EnvironmentId))
            {
                MessageBox.Show(
                    "Tenant Id / Environment Id are not available on this connection. " +
                    "Reconnect using a modern (OAuth) connection so XrmToolBox can resolve them.",
                    "Missing connection info", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var tenantId = detail.TenantId;
            var environmentId = detail.EnvironmentId;

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Signing in and loading storage data...",
                Work = (worker, args) =>
                {
                    var token = _tokenProvider.GetToken(tenantId);
                    List<LicensingResource> resources;
                    try
                    {
                        resources = _licensingClient.GetDatabaseResources(token, tenantId, environmentId);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        _tokenProvider.Reset();
                        token = _tokenProvider.GetToken(tenantId);
                        resources = _licensingClient.GetDatabaseResources(token, tenantId, environmentId);
                    }

                    worker.ReportProgress(50, "Counting records...");
                    var counts = _recordCountService.GetRecordCounts(
                        Service, resources.Select(r => r.ResourceId));

                    var rows = new List<TableStorageRow>();
                    foreach (var resource in resources)
                    {
                        long count;
                        var hasCount = counts.TryGetValue(resource.ResourceId.ToLowerInvariant(), out count);
                        rows.Add(new TableStorageRow
                        {
                            TableName = resource.ResourceId,
                            ConsumedBytes = resource.ConsumedBytes,
                            RecordCount = hasCount ? (long?)count : null
                        });
                    }
                    args.Result = rows;
                },
                ProgressChanged = e2 => SetWorkingMessage(e2.UserState as string ?? "Working..."),
                PostWorkCallBack = (args) =>
                {
                    if (args.Error != null)
                    {
                        LogError(args.Error.ToString());
                        MessageBox.Show(args.Error.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    _rows = (List<TableStorageRow>)args.Result;
                    RenderRows();
                }
            });
        }

        private void RenderRows()
        {
            gridTables.CellValueChanged -= gridTables_CellValueChanged;
            gridTables.Rows.Clear();
            foreach (var row in _rows)
            {
                var index = gridTables.Rows.Add(
                    row.TableName,
                    row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "",
                    StorageMath.FormatSize(row.ConsumedBytes),
                    row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("N0") : "",
                    row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString("N0") : "",
                    StorageMath.FormatSize(row.PredictedBytes));
                gridTables.Rows[index].Tag = row;
            }
            gridTables.CellValueChanged += gridTables_CellValueChanged;
            UpdateTotals();
        }

        private void gridTables_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (e.ColumnIndex != ColProjected) return;
            var text = Convert.ToString(e.FormattedValue).Replace(",", "").Trim();
            if (text.Length == 0) return;
            long value;
            if (!long.TryParse(text, out value) || value < 0)
            {
                MessageBox.Show("Projected records must be a non-negative whole number.",
                    "Invalid value", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        }

        private void gridTables_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != ColProjected) return;
            var gridRow = gridTables.Rows[e.RowIndex];
            var row = gridRow.Tag as TableStorageRow;
            if (row == null) return;

            var text = Convert.ToString(gridRow.Cells[ColProjected].Value ?? "").Replace(",", "").Trim();
            long value;
            row.ProjectedRecords = long.TryParse(text, out value) ? (long?)value : null;

            gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
            UpdateTotals();
        }

        private void UpdateTotals()
        {
            double currentTotal = _rows.Sum(r => r.ConsumedBytes);
            double predictedTotal = _rows.Sum(r => r.PredictedBytes ?? r.ConsumedBytes);
            double delta = predictedTotal - currentTotal;
            lblTotals.Text = string.Format("Current: {0}   |   Predicted: {1}   |   Delta: {2}{3}",
                StorageMath.FormatSize(currentTotal),
                StorageMath.FormatSize(predictedTotal),
                delta >= 0 ? "+" : "-",
                StorageMath.FormatSize(Math.Abs(delta)));
        }

        private void tsbExport_Click(object sender, EventArgs e)
        {
            if (_rows.Count == 0)
            {
                MessageBox.Show("Nothing to export. Load data first.", "Export CSV",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv",
                FileName = "dataverse-storage-prediction.csv"
            })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine("Table,Records,ConsumedBytes,BytesPerRecord,ProjectedRecords,PredictedBytes");
                foreach (var row in _rows)
                {
                    sb.AppendLine(string.Join(",",
                        row.TableName,
                        row.RecordCount.HasValue ? row.RecordCount.Value.ToString(CultureInfo.InvariantCulture) : "",
                        row.ConsumedBytes.ToString("F0", CultureInfo.InvariantCulture),
                        row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                        row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString(CultureInfo.InvariantCulture) : "",
                        row.PredictedBytes.HasValue ? row.PredictedBytes.Value.ToString("F0", CultureInfo.InvariantCulture) : ""));
                }
                File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
                MessageBox.Show("Exported to " + dialog.FileName, "Export CSV",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void MyPluginControl_OnCloseTool(object sender, EventArgs e)
        {
            SettingsManager.Instance.Save(GetType(), mySettings);
        }

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);
            if (mySettings != null && detail != null)
            {
                mySettings.LastUsedOrganizationWebappUrl = detail.WebApplicationUrl;
                LogInfo("Connection has changed to: {0}", detail.WebApplicationUrl);
            }
        }
    }
}
```

Notes for implementer:
- If `MyPluginControl.resx` removal of `ComponentResourceManager` causes a build warning/error about resources, the resx can stay in the project — it just won't be used.
- If `ConnectionDetail.TenantId` doesn't exist on the installed `MscrmTools.Xrm.Connection` version, check available properties with the object browser; `EnvironmentId` and `TenantId` exist on 1.2025.x.

- [ ] **Step 3: Build (expect 0 errors), commit**

```powershell
git add -A; git commit -m "feat: storage predictor UI with what-if prediction and CSV export"
```

---

### Task 6: Deploy to XrmToolBox + manual verification

**Files:** none created (verification only).

- [ ] **Step 1: Copy build output to XrmToolBox plugins folder**

```powershell
Copy-Item "DataverseStoragePredictor\bin\Debug\DataverseStoragePredictor.dll" "$env:APPDATA\MscrmTools\XrmToolBox\Plugins\" -Force
Copy-Item "DataverseStoragePredictor\bin\Debug\Microsoft.Identity.Client.dll" "$env:APPDATA\MscrmTools\XrmToolBox\Plugins\" -Force
Copy-Item "DataverseStoragePredictor\bin\Debug\Microsoft.IdentityModel.Abstractions.dll" "$env:APPDATA\MscrmTools\XrmToolBox\Plugins\" -Force
```

(If the Plugins folder path differs, locate it via XrmToolBox → Settings → Paths.)

- [ ] **Step 2: Manual verification checklist (user runs XrmToolBox)**

1. Open XrmToolBox, connect to the target environment, open "Dataverse Storage Predictor".
2. Click **Load Data** → browser sign-in appears (first time) → grid fills with tables ordered by consumed desc.
3. Sanity-check one large table's Consumed value against PPAC capacity page. If off by ~1,048,576×, apply the MB→bytes factor noted in Task 3 and rebuild.
4. Verify Records column matches expectation for a known table.
5. Type a projected count into a row → Predicted size and totals strip update.
6. Enter junk (`abc`, `-5`) into Projected → validation blocks it.
7. Export CSV → file opens with all columns.
8. Disconnect/reconnect and reload to confirm tenant/environment detection.

- [ ] **Step 3: Fix anything found, final commit**

```powershell
git add -A; git commit -m "chore: verified tool against live environment"
```
