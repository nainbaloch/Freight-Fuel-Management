# Security Notes — BGL Freight & Fuel Monitoring System

## 2026-11-06 — SQLitePCLRaw.lib.e_sqlite3 2.1.6 (High) — upgrade ON HOLD

- **Advisory:** GHSA-2m69-gcr7-jv3q (CVE-2025-6965) — <https://github.com/advisories/GHSA-2m69-gcr7-jv3q>
- **Status:** `dotnet list package --vulnerable --include-transitive` par is repo ke `Microsoft.Data.Sqlite 8.0.11` ke andar bundled `SQLitePCLRaw.lib.e_sqlite3 2.1.6` (transitive) flagged hai (High severity).
- **Patch situation:** is advisory ke liye ab tak **koi patched NuGet version publish nahi hua** — koi upgrade available nahi jis par move kiya ja sake.
- **Decision (owner, 2026-11-06):** koi package upgrade NAHI karna. Ye note rakha gaya hai taake jab fixed version publish ho to review ki jaye.
- **Exposure:** desktop WPF app; SQLite file local device par hai (`%LOCALAPPDATA%\BGLFreightFuel\data\bgl.sqlite3`), koi network-facing SQL surface nahi.
- **Review trigger:** jab GHSA-2m69-gcr7-jv3q me fixed version list ho, ya Microsoft.Data.Sqlite ka naya patch release ho.

## Security fixes applied (same day)

- FIX 1: PSO rate sanity (>15% jump / far-future reject + audit_log ERROR) — `PsoRateWriter.cs`
- FIX 2: CSV formula-injection guard (text cells) — `DateWiseImpactViewModel.cs`
- FIX 3: Host single-start after migrations — `App.xaml.cs`
- FIX 4: PSO download 5MB cap + 2s regex timeouts — `PsoScraper.cs`
- FIX 5: Safe table-name whitelist — `DashboardReader.cs`
