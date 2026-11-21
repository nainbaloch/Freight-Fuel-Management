# EXE MAPPING — BGL Freight & Fuel Monitoring System

EXE se DB/code tak poori naksha. Version reference: commit `424869e` (2026-11-22).

## 1. EXE & runtime paths

| Cheez | Path |
|---|---|
| **EXE (user isi se chalata hai)** | `C:\Users\BGL Test T1\Downloads\BGL_Freight_Fuel_New_Integrated_App\BGL_Freight_Fuel_WPF\src\BGLFreightFuel\bin\Debug\net8.0-windows\BGLFreightFuel.exe` |
| Desktop shortcut | `Desktop\BGL Freight & Fuel.lnk` → upar wala EXE |
| Window title (automation) | `BGL Freight & Fuel Monitoring System` (exact) |
| Single-instance mutex | `BGLFreightFuel_SingleInstance` |
| Error log | `...\bin\Debug\net8.0-windows\Logs\error_log.txt` |
| **Live DB** | `C:\Users\BGL Test T1\AppData\Local\BGLFreightFuel\data\bgl.sqlite3` (+ `-wal`, `-shm`) |
| DB backup (in-app purana) | `...\data\bgl_backup_before_rate_fix_2026-11-01.sqlite3` |
| DB backups (git repo) | `Desktop\BGL Freight & Fuel\DB_Backups\` → GitHub `nainbaloch/BGL-DB-Backups` + GitLab `truenain/BGL-DB-Backups` |
| Stale DB (use NAHI hoti) | `%LOCALAPPDATA%\BGL_Freight_Fuel\bgl.sqlite3` (underscore wala folder, Nov-1) |
| Legacy Excel | `%LOCALAPPDATA%\BGL_Freight_Fuel\BGL_Original.xlsx` (import source, live DB nahi) |

## 2. Menu → code → DB mapping

| Menu | Page (.xaml) | ViewModel | Services | DB tables |
|---|---|---|---|---|
| Dashboard | `Views/Pages/DashboardPage.xaml` | `DashboardViewModel` | `DashboardReader`, `FreightCalculator`, `PsoSyncService` (SYNC NOW), `WorkbookImporter` | freight_rates, hsd_rates, daily_impact, app_settings (heartbeat) |
| Calculator | Calculator page/VM | Calculator VM | `CalculatorEntryWriter`, `FreightCalculator` | freight_rates, hsd_rates, audit_log |
| Freight Rates | `FreightHistoryPage` | `FreightHistoryViewModel` (`ViewModels/HistoryViewModels.cs`) | `FreightAuditReader`, `CalculatorEntryWriter` (Add/Update/DeleteFreight) | freight_rates (soft-delete), audit_log |
| Fuel / Diesel | HsdHistoryPage | `HsdHistoryViewModel` (HistoryViewModels.cs) | `FreightAuditReader`, `CalculatorEntryWriter.AddManualHsd` | hsd_rates |
| Freight Recommendation | `RevisionReviewPage` | `RevisionReviewViewModel` | `FreightAuditReader` (trail/baseline) | freight_rates, hsd_rates |
| Daily Impact | `DailyImpactPage` (Tab1 sheet + Tab2 audit) | `DailyImpactViewModel`, `DateWiseImpactViewModel`, `DailyImpactExcelViewModel` | `DailyImpactReader`, print services | daily_impact, hsd_rates |
| Freight Impact | `FreightImpactPage` | `FreightImpactViewModel` | `FreightImpactService` (Build/Save/Update/Delete, EraRate, ApplicableRate, zero-day pad), `FreightImpactPrintService` (PDF-style FlowDocument) | freight_impact_days, freight_rates, hsd_rates (daily_impact via DailyImpactReader) |
| Reports | 4-part template | — | engine-verified templates | — |
| Email / Automation / Settings / Backup | placeholders | — | — | — |

## 3. DB tables → kya rakhti hain

| Table | Columns (aham) | Kis se likhti hai |
|---|---|---|
| `freight_rates` | effective_date, total_freight, new_market, new_retail, remarks, hsd_basis_status (BASIS PENDING/CONFIRMED), source_sheet (Manual/PSO/Calculator/import), deleted_at, version | Freight Rates menu, Calculator save, workbook import, (17-Nov entry script se — same conventions) |
| `hsd_rates` | start_date, end_date, old_rate, new_rate, inc, pct, source_url (PSO archive), data_flag, deleted_at | PSO auto-sync (append-only), Fuel menu manual add |
| `daily_impact` | rozana rows (13-col workbook sheet jaisa) | workbook import + PSO sync auto-extend |
| `freight_impact_days` | entry_date, tons, trips, deleted_at, version | Freight Impact "ADD TONNAGE" + Excel manual import |
| `audit_log` | har action (add/edit/delete/sync) | app-wide |
| `import_runs` | status, started_at, finished_at | workbook import |
| `app_settings` | pso_last_sync_at, pso_last_sync_result (heartbeat) | PsoSyncService |
| `schema_version` | M001–M005 migrations | startup migrations |

## 4. Data flow (rates kahan se aate hain)

```
PSO archive (rozana ~6 AM) ──► PsoSyncService (app khuli ho: startup+15s / 2h / SYNC NOW)
                                   │ append-only + sanity (±15%, far-future reject)
                                   ▼
        hsd_rates ◄── Fuel menu manual add ──► Daily Impact / Freight Impact expected
                                                      │
User (Freight Rates menu) ──► freight_rates ─────────┤
Workbook import (Dashboard) ─► freight_rates +       ├── FreightCalculator engine (50% pass-through)
                               daily_impact          ▼
                                        Expected freight vs Actual → reports/print
```

- **Actual freight** = Excel ka Freight column YA `freight_rates` ka us din ka covering total (era: 3,703 → 3,604 @09-Nov → 3,544 @17-Nov)
- **Expected freight** = engine: base rates × (1 + ΔHSD × 50%) — `FreightCalculator` se hi
- **Dashboard recommendation** = latest actual (17-Nov 3,544) + us din ki effective HSD (358) baseline par aaj ki HSD (21-Nov 357) ka asar → 3,539

## 5. Build & deploy

```cmd
taskkill /IM BGLFreightFuel.exe /F      :: exe lock hatwao
dotnet build BGLFreightFuel.sln          :: ye hi bin\Debug exe update karta hai (shortcut wahi)
dotnet test  BGLFreightFuel.sln          :: 135 tests
```

Publish (kabhi chahiye ho): `dotnet publish src/BGLFreightFuel -c Release -r win-x64 --self-contained`
— lekin user ka routine Debug-build exe hi hai; Release publish sirf tab jab user kahe.

## 6. Purane EXEs (inse confuse mat hona)

| Path | Status |
|---|---|
| `BGL_Freight_Fuel_New_Integrated_App\BGL_Freight_Fuel.exe` + `_internal\` | PURANA Python onedir build (Oct-22) |
| `BGL_App_Source\dist\BGL_Freight_Fuel.exe` | PURANA Python onefile (chupke se exit hota hai) |
| `Desktop\BGL_Freight_Fuel_Desktop_EXE_Builder_Updated (1)\...\dist\` | PURANA builder (settings.json isko point karti thi) |
| **`BGL_Freight_Fuel_WPF\src\...\bin\Debug\net8.0-windows\BGLFreightFuel.exe`** | **CURRENT (WPF .NET 8)** |
