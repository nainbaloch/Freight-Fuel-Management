# BGL Freight & Fuel Monitoring System — WPF (.NET 8)

Publisher: Bridgeline Global Logistics Pvt Ltd
Architecture: MVVM (CommunityToolkit.Mvvm) + Generic Host DI + SQLite-ready

## Step Roadmap

| Step | Scope | Status |
|------|-------|--------|
| 1 | Project setup, folder structure, MVVM + DI, error logging shell, 10-menu navigation | ✅ DONE (build-verified) |
| 2a | SQLite foundation: migration runner + initial schema (freight_rates, hsd_rates, daily_impact, app_settings, audit_log) + sync-ready common columns | ✅ DONE (10/10 tests — rollback-safe, idempotent, business-key unique index) |
| 2b | Workbook importer: read-only ClosedXML import (Freight/HSD/Daily Impact), source_sheet+source_row traceability, idempotent upserts, DUPLICATE SOURCE / INVALID DATE / TOTAL MISMATCH / NON-NUMERIC flags, import_runs audit, reconciliation report | ✅ DONE (24/24 tests incl. real-workbook validation — 180 rows, 7 conflicts flagged, source SHA256 unchanged) |
| 3 | Calculator port: `Services/Calculation/FreightCalculator` — recommendation engine (Decimal ROUND_HALF_UP parity) + 6-step expected freight (BASIS PENDING, audit status ±0.50pp) + golden-value tests vs Python reference | ✅ DONE (59/59 tests — 4 recommendation + 2 expected-freight golden sets Python-matched) |
| 4 | Async UI: LoadingOverlay control, AsyncRelayCommand + Task.Run patterns, **Dashboard menu functional** (DB stats + workbook import with progress, freeze-free), page navigation wiring | ✅ DONE (65/65 tests — 6 dashboard VM tests; heavy ops UI thread se door verified) |
| 5 | PDF (daywise/email) + Excel export, Save As / visible Reports folder | ⬜ Next |
| 5a | **Freight Impact menu** — Excel import (Truck #, Qty, TLA DateTime, Freight), data checks, daywise report (combined ya Market/Retail split) with PDF-style live preview, Print + Save as PDF (A4/A3 landscape). Expected freight = approved engine + database daily HSD | ✅ code ready — build + test aap ke PC par pending |
| 6 | Advanced safeguards, error handling hardening | ⬜ |

## How to Run

```
dotnet build BGLFreightFuel.sln
dotnet run --project src/BGLFreightFuel
dotnet test
```

Note: `nuget.config` is project-local (nuget.org source) — machine-level NuGet source configure kiye baghair bhi restore chalega.

## Structure

```
src/BGLFreightFuel/
├── App.xaml(.cs)        — Generic Host bootstrap, DI, global exception handlers
├── appsettings.json     — application settings
├── Models/              — domain + config models (Freight/HSD models Step 2-3 me)
├── ViewModels/          — MVVM view models
├── Views/               — WPF windows/pages
├── Services/            — error logging + future services (DB, reports, sync)
├── Reports/             — runtime report output folder (Step 5)
└── Themes/              — brand colors + control styles
tests/BGLFreightFuel.Tests/ — xunit + FluentAssertions
```

## Business Rules (verified via audit — Step 3 me implement honge)

- Market recommendation: `ROUND(CurrentMarket 3128 × (1 + 50% × (Diesel − 403.32)/403.32), 0)`
- Retail recommendation: `ROUND(Original 500 × (1 + 50% × (Diesel − 255.14)/255.14), 0)` (cumulative)
- Actual implemented freight recommendation se auto-overwrite NAHI hogi.
- Pre-implementation audit report: `../Pre_Implementation_Audit/PRE_IMPLEMENTATION_AUDIT_REPORT.md`
