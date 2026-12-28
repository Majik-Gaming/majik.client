# Releasing

Cutting a release. Only `tools/release/publish-release.ps1` publishes ([`CLAUDE.md`](../../CLAUDE.md)).

The Windows export and weekly alpha builds stamp the client and engine assemblies with their Git
revisions. An ordinary local build omits the stamp. Set `MajikStampCommit=true` to reproduce a
commit-stamped build locally.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- Bump `application/file_version` and `product_version` in `game/export_presets.cfg`, export with
  `tools/export-windows.ps1`, zip with `tools/release/pack-zip.ps1 -Version <v>` (README.txt, LICENSE,
  NOTICE, Majik.exe, Majik.pck and the data folder; no card images), then publish only with
  `tools/release/publish-release.ps1` (`-DryRun` runs the zip and notes checks without `gh`).
  The export and zip checks both require `Majik.Core.dll`, `Majik.Core.Api.dll`, `Majik.Bot.dll` and
  `Majik.DefinitionPack.dll` in the Windows data folder.
- A release with Epic lobbies: `export-windows.ps1 -Eos` (the single place a release gets
  `EOSSDK-Win64-Shipping.dll`; it needs `EOS_SDK_DIR` and `EOS_CREDENTIALS` set to the RELEASE
  credentials file, never the dev one). `pack-zip.ps1` then adds `EPIC-TERMS.txt` and `PRIVACY.txt`
  (from `release/`; legal text, approved by the owner 2026-12-04: any change to either text needs the
  owner's review, and PRIVACY.txt must stay true of the code, so change it with the feature it describes) and the SDK's
  `ThirdPartyNotices` as `ThirdPartyNotices/EOS/`. `tools/release/Test-ReleaseZip.ps1` (run by
  `publish-release.ps1`) refuses a zip with the DLL but without any of those, and any zip containing
  an `eos-*.json` or `EosCredentials*` file. It also refuses a zip whose `NOTICE` lacks MTGJSON's MIT notice. Checks: `tools/release/tests/Test-ReleaseZip.Tests.ps1`;
  `tools/release/tests/Check-NoCredentials.ps1 -Zip <zip> -Log <log>` confirms no credential value is
  in a zip or log (it prints file names only). Never commit SDK files or credentials.
- Every release carries the trademark notice (owner rule, 2026-12-04), both in `README.txt` inside the
  zip and on the GitHub release page: "Magic: The Gathering is a trademark of Wizards of the Coast.
  Majik is not affiliated with, endorsed by or sponsored by Wizards of the Coast." The script refuses
  a zip whose README.txt lacks it, adds it to the notes if missing, and checks the published zip is
  byte-for-byte the tested one.
