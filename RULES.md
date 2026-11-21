# RULES — BGL Freight & Fuel (business + engineering)

Change-control rules. Kuch locked hain (engine/tolerance), kuch user directives hain — dono todna mana hai.

## A. Calculation (LOCKED)

1. **Sirf FreightCalculator engine** — har freight/diesel calculation `Services/Calculation/FreightCalculator.cs` se; koi dobara formula likhna nahi (user directive).
2. **50% pass-through** — HSD change ka 50% freight par (locked business rule).
3. **Audit tolerance ±0.50 percentage-points** (BUSINESS_RULES §8, `FreightCalculator.AuditTolerancePercentagePoints`).
4. **ROUND_HALF_UP** — Decimal string round-trip parity Python engine se (`RoundHalfUp`).
5. **Total Freight = Market + Retail** (workbook M column).
6. **BASIS PENDING = koi calculation nahi** — basis confirm na ho to expected invent NAHI hota (`CalculateExpectedFreight` null basis → BASIS PENDING).
7. **Audit sign convention:** Difference = Expected − Actual; positive = shortfall (RED), negative = excess (GREEN).

## B. Rates data (append-only + soft-delete)

8. **freight_rates append-only:** har rate = nayi row (version, created_at); edit = version+1 + audit_log; delete = **soft-delete** (`deleted_at`), kabhi physical delete nahi.
9. **Duplicate effective-date friendly-reject:** us date par pehle se rate ho to add reject, Edit use karne ka message.
10. **Freight Rates list ordering:** date desc (naya UPAR, purana NEECHE) — backdated entry apni date ki position par aati hai (design, bug nahi).
11. **Edit rows ka Id DB se aana chahiye** — `FreightAuditItem.Id` → `FreightHistoryRowVm.Id` (Id=0 rehta to duplicate-check apni hi row count karta tha — bug 69b9d08 me fix).

## C. Dashboard recommendation (2026-11-22 se LIVE)

12. **Live baselines:** latest freight (DB) + `EffectiveRateOn(latest freight date)` = base HSD → `new CalculationSettings` → engine. Frozen `ApprovedDefaults` (Market 3,128 / Total 3,703 / HSD base 403.32 — 14-Sep) sirf fallback.
13. Dashboard "LATEST FREIGHT" = DB latest (deleted_at IS NULL, date DESC LIMIT 1).

## D. Freight Impact report

14. **Zero-ton din bhi report me** (user directive 2026-11-22, tonnage OPTIONAL): Build month-start se last-HSD-date tak missing din pad karta hai (Tons/Trips/Amounts 0, din ka HSD-based rate + ApplicableRate dikhta hai). Totals untouched.
15. **Freight column zero-ton par 0 NAHI** — `ApplicableRate` (freight_rates covering total) dikhta hai: e.g. Nov 1–8 = 3,703, 9–16 = 3,604, 17+ = 3,544 (424869e).
16. **Period Summary sirf Tons>0 din par** — har rate-change ki apni row; zero-din periods nahi banate (a95959b rule, padding ke sath bhi intact).
17. **Split (Market/Retail) sirf deterministic ho to** — recorded period components se; warna honest "—" (koi invent nahi).
18. **`ToDictionary(day-number)` mana hai** — GroupBy dedupe use karo (06-Nov "duplicate key 1" CRITICAL crash, 0c11200 me fix).

## E. PSO auto-sync

19. **Append-only + sanity:** naya HSD rate ho to add; backdated/mismatch skip; **±15% sanity + far-future reject** (security ec954e4).
20. **Sync sirf app chalne par** (startup+15s, har 2h). PSO archive rozana ~6 AM publish karta hai — app khuli ho to timer/SYNC NOW pakar leta hai.
21. **SYNC NOW** button = `PsoSyncService.SyncNowAsync()` — SemaphoreSlim se timer-sync se race-safe; wahi singleton instance (same-instance DI registration).
22. PSO **HI-CETANE DIESEL** = app ka HSD. Source: `psopk.com/fuel-prices/pol/archives`.

## F. Data privacy & repos

23. **Live DB / logs / business files code repo me KABHI nahi** — DB backups sirf `BGL-DB-Backups` repos (private) me.
24. **Har commit ke baad dono remotes push:** `origin` (GitHub) + `gitlab` (GitLab mirror).
25. `bin/`, `obj/`, `*.zip`, `*.bak` repo se bahar (gitignore).

## G. UI

26. **UI language ENGLISH** (user directive 2026-11-05; labels/messages English me).
27. **Save ke baad list/report refresh foran** — busy-guard (`if (IsBusy) return;`) refresh ko block na kare (SaveFormAsync `IsBusy=false` pehle; FreightImpact InitializeAsync har menu-open par rebuild — `_initialized` one-time flag mana hai).
28. Cross-check popups (delete waghera) bilingual confirm — Yes ke baghair action nahi.

## H. Process

29. Build se pehle app band (exe lock MSB3027). Test 135/135 green phir hi commit.
30. Naye bare features se pehle design explain + user approval ("explain before build").
31. Excel COM se workbook likhte waqt **Excel serial int** (datetime −5h TZ shift bug).
32. CVE-2025-6965 (NuGet packages): upgrade HOLD — koi patched version available nahi; SECURITY_NOTES.md me detail.
