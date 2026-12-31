# SQLite Recovery Drill v0.1.0-preview.3

This source preview adds `recovery-points <new-directory>`. It generates two
healthy synthetic snapshots at different capture times and a deliberately
damaged control with the latest timestamp. It checks file health first and then
compares the IDs from each passing trial against a separate synthetic reference
ledger.

| Capture (UTC) | Profile | Missing jobs | Missing batches | Decision |
| --- | --- | ---: | ---: | --- |
| 09:00 older | pass | 3 | 2 | eligible |
| 09:15 newer | pass | 1 | 1 | selected |
| 09:17 corrupt-newest | integrity failure | unmeasured | unmeasured | rejected |

The reference is a 09:20 inventory of five job IDs and three batch IDs. The
created snapshots use SQL fixtures separate from that inventory. The damaged
control begins with the same records as the newer candidate. Its corruption
occurs in the fixture generator after closing the SQLite connection.

## Upgrade from preview.2

Obtain the preview.3 source archive and SHA256 file from the
[release page](https://github.com/pouriajamali/sqlite-recovery-drill/releases/tag/v0.1.0-preview.3)
and check the archive against the named entry. See [provenance](../PROVENANCE.md)
for verification and the preview.2 binary archive instructions.

Install .NET SDK 10.0.404 or a later patch in that SDK feature band. From the
extracted source root, run:

```sh
dotnet restore src/RecoveryDrill --locked-mode
dotnet run --project src/RecoveryDrill -c Release --no-restore -- recovery-points "recovery point output"
```

The output directory must be new. To work offline, use `--source <local-feed>`
on the restore step with a feed that contains the locked dependencies. Existing
`demo` and `check` workflows, their exit codes, and the
`recovery-drill-report-v1` schema continue to work. The preview.2 executable
does not include the new command.

## Read the report

`recovery-summary.json` uses `recovery-points-report-v1`. Read `complete` and
`selectedCandidate` first. Each candidate shows its capture time, profile
outcome, integrity status and source SHA256. For a passing candidate, `jobs`
and `batches` list present, missing and unexpected IDs with counts. A failed
or incomplete health check leaves both fields null. The per-candidate
`*-health/summary.json` and `report.html` files show the profile checks.

Eligible candidates pass the profile and have no IDs outside the reference.
The drill minimizes missing jobs, then missing batches, and prefers the later
capture on ties. Exit 0 means the comparison completed and selected a point.
Exit 1 covers an incomplete comparison, no eligible point or an operational
error. The damaged control is a completed rejection with profile exit 2.

The result measures absent IDs against one synthetic reference. It makes no
claim about recovered row contents, a production recovery point objective, or
the current state or original completeness of a database. General freshness
and external completeness remain `NOT_CHECKED`. The command only creates
local demo fixtures and reports. It does not restore data.
