# Changelog

## 0.2.0 — Customer volume and execution plans

- Added a separate SQL Server 2019 LocalDB runner with a one-million-row synthetic dataset.
- Compare three EF Core 10 translations at fixed list sizes of 1, 5 and 50 customers.
- Verify exact per-customer totals, all 540 observations and 18 actual plans with a separate Python check.
- The 0.1.0 harness, lock file, recorded measurements, SQL plans and scoped override remain available.

## 0.1.0 — 9 November 2026

- Recorded synthetic financial-report comparison of three EF Core10.0.14 SQL Server
  collection translations, using one million deterministic transactions.
-1,350 primary timed observations,18 actual execution plans, generated SQL and raw counters.
-60 separate observations verify a report-level `EF.Parameter(ids)` override with the
  global context policy retained and exact matching result aggregates.
- Windows LocalDB reproduction runner, locked NuGet dependencies and evidence verifier.
- MIT license. SQL timing was measured locally; build/evidence CI does not remeasure it.
