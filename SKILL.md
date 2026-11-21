# SKILL — BGL Freight & Fuel Monitoring System

Working knowledge for developing/maintaining this software. Read with `RULES.md` and `EXE_MAPPING.md`.

## What it is

Windows desktop app (WPF, .NET 8, MVVM) for Bridgeline Global Logistics Pvt Ltd —
cement transport freight & diesel rate control: rate management, PSO price auto-sync,
actual-vs-expected freight audits, daywise reports with print/PDF.

## Stack

- **UI:** WPF (XAML + MVVM, CommunityToolkit.Mvvm), 12-menu sidebar, LoadingOverlay pattern
- **Data:** SQLite single-file via Microsoft.Data.Sqlite (no ORM) — see `EXE_MAPPING.md` for path/tables
- **Engine:** `Services/Calculation/FreightCalculator.cs` — C# port of the approved Python engine
  (Decimal ROUND_HALF_UP parity). ALL freight math goes through this engine only.
- **Background:** `PsoSyncService` (IHostedService) — startup+15s, then every 2h, PSO archive scrape → append-only DB write
- **Excel:** ClosedXML (read-only imports; workbook never modified by app)

## Build / Run / Test

```cmd
dotnet build BGLFreightFuel.sln          :: app chal rahi ho to pehle band karo (MSB3027 exe lock)
dotnet test  BGLFreightFuel.sln          :: 135 tests — sab green hona chahiye
```

- **Exe (user isi se chalata hai):** `src/BGLFreightFuel/bin/Debug/net8.0-windows/BGLFreightFuel.exe`
  — Desktop shortcut `BGL Freight & Fuel.lnk` isi ko point karta hai. Build isko hi update karta hai.
- **Window title (UIA/automation):** exact `"BGL Freight & Fuel Monitoring System"`
- **Single instance:** Mutex `BGLFreightFuel_SingleInstance` — doosri copy startup par khud band ho jati hai
- App band karne ke liye: `taskkill /IM BGLFreightFuel.exe /F` (build se pehle zaroori)

## Live data (repo me KABHI nahi jata)

- **DB:** `%LOCALAPPDATA%\BGLFreightFuel\data\bgl.sqlite3` (+ `-wal`/`-shm`) — SQLite
- **Log:** `src/BGLFreightFuel/bin/Debug/net8.0-windows/Logs/error_log.txt` (ErrorLogService; fallback %LOCALAPPDATA%)
- **DB backups:** `Desktop\BGL Freight & Fuel\DB_Backups\` — git repo (GitHub `nainbaloch/BGL-DB-Backups` + GitLab `truenain/BGL-DB-Backups`)
- Purana underscore folder `%LOCALAPPDATA%\BGL_Freight_Fuel\` = stale (Nov-1 copy) — confuse mat hona

## Repos (dono push karna har commit ke sath)

```cmd
git push origin full-software    :: GitHub  nainbaloch/Freight-Fuel-Management
git push gitlab  full-software   :: GitLab  truenain/Freight-Fuel-Management
```

Branch: `full-software` (main = purani initial upload). GitLab remote HTTPS+glab token (SSH publickey fail).

## Menus (12) — kis file me hai

| # | Menu | Page | ViewModel | Notes |
|---|------|------|-----------|-------|
| 1 | Dashboard | DashboardPage | DashboardViewModel | KPI cards + Freight Recommendation panel (LIVE DB baselines) + `⟳ PSO SYNC NOW` button |
| 2 | Calculator | Calculator* | Calculator* | append-only save → freight+HSD rows, audit_log |
| 3 | Freight Rates | FreightHistoryPage | FreightHistoryViewModel (HistoryViewModels.cs) | Add/Edit/Delete; rows `Id` DB se aata hai (Edit bug fix 69b9d08) |
| 4 | Fuel / Diesel | HsdHistoryPage | HsdHistoryViewModel (HistoryViewModels.cs) | HSD history + manual add |
| 5 | Freight Recommendation | RevisionReviewPage | RevisionReviewViewModel | trail/baseline (live chain) |
| 6 | Daily Impact | DailyImpactPage (Tab1 sheet + Tab2 audit) | DailyImpactViewModel / DateWiseImpactViewModel | DailyImpactReader |
| 7 | Freight Impact | FreightImpactPage | FreightImpactViewModel | Excel import + manual tonnage + PDF-style report/print |
| 8 | Reports | (4-part template) | — | approved templates engine-verified |
| 9 | Email | placeholder | — | blueprint = 28-Oct workbook Email sheet |
| 10 | Automation | placeholder | — | System Doctor design proposed (green light pending) |
| 11 | Settings | placeholder | — | — |
| 12 | Backup | placeholder | — | DB backup abhi manual/DB_Backups repo se |

## Verification workflow (har change ke baad)

1. `dotnet test` — 135/135
2. App launch → menu kholo → **screenshot verify** (PowerShell PrintWindow + UIA; exact window title; comtypes system-py me NAHI hai — PS UIA use karo)
3. DB cross-check: `py -I script.py` (script FILE banao — CMD inline quoting toot jata hai)
4. Commit + push **dono** remotes

## Known traps

- PSO rozana ~**6 AM** publish karta hai — app band ho to kuch sync nahi hoga (sync sirf app chalne par)
- Excel COM datetime **−5h TZ shift** — workbook likhte waqt Excel serial int use karo
- `ToDictionary(d.Date.Day)` style keys — duplicate day-number par crash; GroupBy dedupe pattern use karo
- Zero-ton days: report me dikhte hain (tonnage optional), Period Summary me Tons>0 filter (RULES.md §12-13)
