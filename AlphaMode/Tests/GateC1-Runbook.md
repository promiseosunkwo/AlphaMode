# Gate C1 championship acceptance lab

C1 prepares a clone, test identities, a dedicated game, and an unpublished draft. Registration, publication, results, and confirmation belong to a later gate.

## Prepare a fresh run

Use the development workstation with SQL Server tools, .NET 8, Node, and Chrome. Keep the development application and SQL Server Agent stopped during capture. Keep Gate A evidence in the user-local temporary directory.

1. Run Tests/Invoke-GateC1Preparation.ps1. It verifies the source and migration sequence, takes a fresh copy-only checksum backup, and restores AlphaModeGateC_<RunId> with separate files. It writes a restore manifest after DBCC CHECKDB and the historical comparison pass.
2. Build the solution. Set ALPHAMODE_GATE_C1_MANIFEST to the emitted manifest for the provisioning command only, then run dotnet test AlphaMode.sln --no-build --filter FullyQualifiedName~GateC1Provisioning. Clear the variable afterward. This opt-in harness verifies the target, creates a clone-only Admin through Identity, calls the authorized game and tournament services, and provisions 40 Players through the actual registration form. It verifies the tournament is still a draft with no registrations or matches and stops the application.
3. Run Tests/Verify-GateC1Preparation.ps1 -Manifest <path>. Check the report for exact preservation of all original rows and the expected generated additions.
4. Run Tests/Invoke-GateC1BrowserCheck.ps1 -Manifest <path>. It starts the clone application on loopback with scoring disabled, checks anonymous and Player denial and interactive Admin dashboard rendering in Chrome, then stops the app. Repeat step 3 afterward.

Use a process-scoped script policy if required locally. Keep the backup and database files in SQL Server's access-controlled storage. Keep the run artifacts in the local user's temporary directory. RestoreManifest.json and Provisioned.json contain identifiers and the UTC windows. Credentials.dpapi contains generated credentials encrypted for the local Windows user. Keep decrypted credentials out of logs, reports, and Git. Treat a partially provisioned clone as incomplete and use a fresh clone for a retry.

## Later acceptance checklist

- Publish with the recorded UTC windows. Verify registration and check-in boundaries. Register and check in all 40 generated Players. Exercise withdrawal and missed check-in on a separate disposable branch to preserve the primary cohort.
- Lock explicitly after check-in closes. Verify draft privacy, publish qualification at or after start, and resolve eight played matches and 24 byes. Verify dispute blocking, corrections, 32 confirmed finalists with provenance, and no qualification Elo or career credit.
- Verify anonymous, Player, finalist, non-finalist, and Admin sessions. Pick the finalist and non-finalist from persisted outcomes. Test direct fixture links, dashboards, rankings, and public tournament and bracket reads.
- After separate scoring approval, verify five explicitly published rounds and up to 31 played matches. Use normal and penalty-decided scores. Test advancement, a permitted correction and replay, provisional champion and explicit confirmation. Compare original primary keys and checksums again.
