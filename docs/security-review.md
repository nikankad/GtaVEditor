# Security review

Reviewed `main` at commit `94e786b` (October 2026) by reading the source and the GitHub Actions workflows.
Nothing was built or run for this review.

## Summary

No critical or high-severity issues. No secrets are committed, the workflows take no untrusted input, and a save
file cannot run code or make the editor write anywhere other than the file the user chose.
Three issues are worth fixing.

## Status (December 2026)

- **Crafted save crash:** fixed in code. Garage and hangar slots are checked for size and field types when the save
  loads, the vehicle look refuses a struct that is cut short, and the app reports unexpected errors instead of closing.
  Regression checks cover the look bounds and the integer-type test.
- **Release checksum:** fixed. The release job writes `SHA256SUMS.txt` and attaches it next to the EXE.
- **Release approval:** partly fixed. The release job now runs in a `release` environment. The rest needs the
  repository owner, in Settings: add a required reviewer to that environment and limit it to `main`, move
  `GTAV_SAVE_KEY` from the repository secrets into the environment, and protect `main`. Code signing is still open.
- Also checked and found not exploitable: the stat-table scan stays linear (a strictly ascending run can hold a given
  hash only once), backup restore only reads from the backups folder and never writes into it, and the key import reads
  at most 32 bytes.

## Findings

### Medium: releases publish automatically with no approval step (partly fixed)

Every push to `main` builds and publishes a public release, and the EXE is not code-signed. A merged pull request
reaches users within minutes, and the secrets the release job uses are repository-level, so any workflow run by
someone with write access can read them.

Recommended, in the repository settings:

- Move the release job's secrets into a `release` environment that requires a reviewer, and add
  `environment: release` to the job in `.github/workflows/release.yml`.
- Protect `main` so changes need a pull request and passing CI.
- Consider code signing, so users can tell an official build from a modified one.

### Low: releases no longer include a checksum (fixed)

CI writes `SHA256SUMS.txt`, but the release workflow does not attach it. Without code signing, a published checksum
is the only way users can check that their download matches the build.

Recommended: compute the SHA-256 in the release job and attach `SHA256SUMS.txt` next to the EXE.

### Low: a crafted save can crash the app (fixed)

A modified save file can make the editor close when it is opened. This is a crash only: the code is managed .NET,
so an out-of-range read raises an exception rather than corrupting memory.

- `Features/VehicleLook.cs` reads fixed offsets of the vehicle look struct (`ModsCount`, `KitAt`) without checking
  them against the end of the save data.
- `Features/Garages.cs` (`GarageSlot`) does the same for the number plate (`PlateAt`).
- These throw `ArgumentOutOfRangeException`. `EditorPage` catches only `SaveFormatException`, and the app has no
  global exception handler.

Recommended: check those offsets in `GarageSlot.HasLayout` and the `VehicleLook` constructor, and add an
`Application.DispatcherUnhandledException` handler that reports the error instead of closing the app.

## Already in good shape

- **Workflows:** actions are pinned to commit SHAs, default permissions are read-only, checkout does not keep
  credentials, and NuGet restore runs in locked mode. Pull request CI runs without secrets.
- **Save parsing:** the PSO schema and tables are bounds-checked, the node tree is capped and pointer cycles are
  detected, and save files are size-limited before they are read.
- **Saving:** writes go to a uniquely named temporary file that replaces the save only once it is complete, and the
  previous file is backed up first.
- **Links:** the About window opens only `https` links.
