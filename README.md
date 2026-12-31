# EF Core 10 financial-report benchmark

[Pouria Jamali](https://github.com/pouriajamali) · [MIT](LICENSE) · [Source and checksum for v0.2.0](https://github.com/pouriajamali/efcore-report-benchmark/releases/tag/v0.2.0) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

What changes when a report selects the same number of customers but each customer has
900 times as many sales? This lab helps .NET developers compare actual SQL Server plans
and client latency before changing how EF Core translates an ID list.

```mermaid
flowchart TD
  A[1 million synthetic sales] --> B[100 large customers × 9,000 sales]
  A --> C[10,000 small customers × 10 sales]
  B --> D[Select 1, 5 or 50 IDs from one group]
  C --> D
  D --> E[Scalar parameters]
  D --> F[One JSON parameter]
  D --> G[SQL constants]
  E --> H[Check every customer count and exact amount]
  F --> H
  G --> H
  H --> I[Compare latency distributions and actual plans]
```

## Quickstart for v0.2.0

Use Windows, PowerShell 7, a .NET 10 SDK, SQL Server 2019 LocalDB (15.x) with
`SqlLocalDB.exe` on PATH and Python 3.10+ for verification. Extract the source ZIP
to a short, writable local path. From its root, run

```powershell
./run-skew.ps1
```

The script restores the [locked dependencies](Benchmark/packages.lock.json), builds
Release and prints a run directory. Copy that path into the following command.

```powershell
python -B scripts/verify_skew.py "<run-directory>"
```

The verifier prints a CSV comparison to stdout and a pass message to stderr.
Both commands exit zero on success. A failed build, query or validation returns a
nonzero status. The verifier checks saved results without starting SQL Server.
For a local package mirror, add `-Feed 'D:/packages'` to the runner. This disables
the online NuGet audit for that restore. Use `-Dotnet` and `-LocalDb` for explicit executable paths.
On long Windows paths, use `-Packages` with a short, dedicated package directory to
avoid MSBuild assembly path warnings.

The runner creates a new per-user LocalDB instance with a random name. It stops
and removes that instance registration after the run. The dedicated database files,
`skew.json` and 18 actual `.sqlplan` files stay under `.work/<run-id>/`.
Allow room for packages and at least 256 MB of database files per run.
No existing database, server address or credentials are required.

## Reading the comparison

[Seed](Skew/seed.sql) · [EF query and plan capture](Skew/Program.cs) · [Independent verifier](scripts/verify_skew.py)

The query groups paid sales by customer and returns a count and an integer sum in minor units.
The first IDs in each band form fixed lists. Each small customer contributes 9 paid rows
and each large customer contributes 8,100. With 50 IDs that means **450 versus 405,000**
paid rows, yet both reports return 50 groups. Customer volume and list length are separate inputs.

The harness checks all 10,100 seeded customers. It compares every warmup, timed result and
diagnostic rerun with a per-customer C# calculation. The Python verifier reconstructs counts,
sums and ordered result fingerprints from sale numbers. It checks every sample, recomputes
the four distribution statistics and reads the saved actual plan XML.

- `Samples` holds each elapsed time in milliseconds, round, iteration, group count, paid count,
  exact total and result digest. Three rounds each have three untimed warmups and ten timed
  executions per case. Order is shuffled within each iteration with seed 8471.
- `Summary` separates volume, list size and translation. Each of the 18 distributions
  has 30 observations. The median averages the middle pair and p95 is the 29th sorted value.
- `Plans` records the Sales access operator, estimated rows **per execution**, actual
  execution count, actual rows **across executions**, operator counts and parameter count.
  A repeated seek can return more rows in total than its per-execution estimate.
  Compare `ActualRows / Executions` with the estimate. Rows at that operator can exceed
  the final paid count when a filter occurs later in the plan.

The database uses compatibility level 150, MAXDOP 1, a covering index on
`(CustomerId, Paid) INCLUDE (AmountMinor)` and full-scan statistics.
Each round clears only this test database's procedure cache. Case-specific SQL tags
isolate the two bands. One client runs requests sequentially on an open connection.
Timing includes EF execution, local transport and materialization. Validation and plan
capture run outside the timer. Each plan comes from one additional execution using
the same EF command after the last round. These observations do not measure plan
reuse across bands or service latency under concurrent traffic.

## Example observations on a shared Windows host

The following local run used .NET SDK 10.0.403, EF Core 10.0.14 and LocalDB 15.00.2000.
Each cell shows **median / p95 client milliseconds**, with 30 samples per cell.
Concurrent host activity affected these results. Use them to read the output and rerun
on an idle machine before deciding which translation to use.

| Customers | IDs | MultipleParameters | Parameter (JSON) | Constant |
|---|---:|---:|---:|---:|
| Small | 1 | 84.91 / 251.99 | 49.21 / 234.29 | 54.31 / 472.65 |
| Large | 1 | 49.82 / 333.74 | 58.83 / 167.74 | 65.83 / 240.87 |
| Small | 5 | 57.98 / 196.53 | 47.05 / 194.80 | 67.23 / 345.99 |
| Large | 5 | 128.17 / 240.24 | 122.38 / 265.94 | 107.72 / 291.40 |
| Small | 50 | 58.30 / 409.47 | 79.41 / 418.77 | 53.91 / 192.65 |
| Large | 50 | 745.93 / 1010.07 | 669.23 / 1013.71 | 587.76 / 943.31 |

All 18 plans used an index seek. For 50 IDs the scalar plan had 50 constant scans
and a nested loop. The JSON plan read a table-valued function. Both executed the seek
50 times. The constants plan executed the seek once. For JSON, the seek estimate
was 89.24 rows per execution in both bands, compared with 9 and 8,100 actual rows
per execution. The three methods still returned identical per-customer results,
including totals of 139,215,150 and 199,769,385,000 minor units for the two 50-ID lists.

## Upgrade from v0.1.0

Run the new script alongside the original lab. It uses a separate project, schema,
instance and output directory. No migration or replacement of the recorded files is needed.
The original hot/cold comparison used a different distribution, different list sizes
and a separate follow-up for a query-level override. Keep those measurements separate.

## Archived v0.1.0 experiment

[Source and measurement download](https://github.com/pouriajamali/efcore-report-benchmark/releases/tag/v0.1.0)

![Query-scoped design](figures/article-cover-v2.png)

A reproducible SQL Server experiment with synthetic transactions: the same report, data and
covering index, under three collection-translation modes in EF Core 10.0.14.

This is a comparison within EF10. It is not an EF8-versus-EF10 upgrade benchmark,
production workload, cloud-capacity test, or universal recommendation.

### Original report

Filter successful transactions by selected merchant IDs, then return each merchant's
transaction count and exact amount total. Amounts use integer minor units.
The source is in `Benchmark/Program.cs`; deterministic data is in `seed.sql`.

1,000,000 transactions / 10,000 merchants. IDs 1–1,000 have 80% of rows; the remaining
9,000 have 20%. Both bands are tested with 5, 50 and 500 selected merchants. Every result
is validated against independently generated integer aggregates. Actual stored rows
are streamed and SHA256-checked against the independent generator.

### Recorded measurements

500 low-volume merchants; median client milliseconds:

| Collection translation | Same list, warm | Fresh lists, compile-inclusive |
|---|---:|---:|
| MultipleParameters | 7.72 | 7.41 |
| Parameter / JSON | 2.40 | 2.50 |
| Constant | 2.38 | 15.58 |

The fixed-list phase has 60 timed observations per case/mode, spread across three
rounds with five untimed warmups each. The fresh-list phase has 15 per case/mode.
Mode order is randomized and balanced. One client; no concurrent requests.

`results/samples.csv` contains 1,350 primary timed observations, across all six cases
and three modes. `results/summary.json` includes medians and nearest-rank p95.
All 450 matching-input triplets have identical counts, totals and result hashes.

The separate scoped check retains the context's MultipleParameters setting and uses
`EF.Parameter(ids)` in just the report predicate. It records 30 warmed observations
per variant, with medians of 8.54 ms for the original and 2.88 ms for the override. All result fingerprints match.
These follow-up numbers are a separate phase, not replacements for the table above.

The high-volume 500 case has a smaller difference of 41.36 ms for scalar parameters versus 36.15 ms for JSON.
All cases are retained; the low-volume example is not a general speedup claim.

### Original environment and counters

- .NET/EF Core 10.0.14; SDK 10.0.403; SQL Server 2019 LocalDB 15.0.4382.1.
- Compatibility 150; MAXDOP 1; fixed covering index `(MerchantId,Status) INCLUDE(AmountMinor)`.
- FULLSCAN statistics after seeding; statistics unchanged throughout the experiment.
- Database-scoped procedure cache cleared between rounds; buffer pool stays warm.
- Client elapsed covers execution/materialization, with validation and export outside timing.
- SQL CPU/logical reads use timed DMV deltas after subtracting warmups. CPU precision is
  approximately milliseconds per execution. Compilation time was not isolated.
- 18 actual execution plans were captured separately after timing. Their instrumentation
  overhead is excluded from the latency observations and reported timed DMV counters.
- SQL-text shape counts are not plan-cache memory or cache-bloat measurements.

### Reproduce the original experiment on Windows

Install a .NET 10 SDK and SQL Server 2019 LocalDB. No cloud account or SQL credentials
are required. This lab creates only its dedicated per-user LocalDB instance/database.
The runner stops that dedicated instance and retains data files after completion.

```powershell
./run-local.ps1 -Dotnet 'C:/path/to/dotnet.exe'
```

The locked restore and Release build must pass before measurement. An existing result
folder is archived before a new run. The complete one-million-row expected dataset SHA256 is:

`8d98e4e43596fd0ab4fd2f2de5fa57b941bb72081ec53a96ebdd810ebbda2207`

For analysis and figures, with Python 3.12:

```powershell
python -m pip install --target .work/plot-packages -r requirements-plot.txt
$env:PYTHONPATH = (Join-Path $PWD '.work/plot-packages')
python analyze.py
python design_publication.py
```

The summary calculations use Python's standard library; Matplotlib renders graphics.
Segoe UI/Consolas, supplied by Windows, are used for the editorial design assets.
Timings will vary with hardware, data/cache state and SQL Server version. Original
source/build hashes are provenance for the recorded run, not a timing guarantee.

Primary reference: [EF Core 10 collection translation](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/breaking-changes#parameterized-collections-now-use-multiple-parameters-by-default).

## License

The original lab source, synthetic measurements and diagrams are provided under MIT.
Referenced NuGet packages retain their own licenses. No employer code or data is included.

## Verify the archived evidence

`python scripts/verify_evidence.py` independently recalculates every recorded summary,
checks matching outputs and raw-counter deltas, and verifies the file/source manifest.
The Linux workflow in this repository with Actions disabled defines the locked restore, C# build and verifier steps.
It does **not** run LocalDB or produce new SQL timing observations. The recorded SQL
experiment and separate query-scoped check were executed on the documented Windows host.

Useful entry points: [report and harness](Benchmark/Program.cs),
[raw observations](results/samples.csv), [complete summary](results/summary.csv),
[actual plans](results/plans), and [seed](seed.sql).

GitHub Actions is disabled. Workflow links describe earlier runs or configuration. Use the local checks above for this revision.
