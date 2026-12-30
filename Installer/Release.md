# Releasing Dactyl

`dev` is the default development branch. `release` is the only distribution branch. Pushes and pull requests run the Windows checks with read-only repository access. They create no tags, drafts or downloadable packages. Prepare releases from a clean checkout using PowerShell 7.4 or later, GitHub CLI and WinGet.

## Prepare the candidate

1. Update `Version` and `BuildNumber` in `Source/Dactyl.csproj` once for the application revision. Use the exact three-part version as the Git tag, for example `2.0.0`. Add English notes in `Installer/ReleaseNotes/X.Y.Z.md`.
2. Run the application tests and build the installer and archive locally with `./Installer/Build.ps1`. Run `Installer/Test-Setup.ps1` only on a disposable Windows machine.
3. Push `dev`. Check the Windows job for that commit. Promote it to `release` by fast-forward only. Stop if the branches diverge. Check the resulting commit and the Windows job for `release`. If a push has no check run, use `gh workflow run release.yml --ref dev` or `gh workflow run release.yml --ref release` with no version. Check the run SHA before proceeding.

```powershell
git fetch origin
git switch release
git merge --ff-only origin/dev
git push origin release
```

## Stage and verify

Use the version from the project. Run the following commands from the repository root, waiting for the workflow to finish before verification.

```powershell
$version = '2.0.0'
gh workflow run release.yml --ref release -f "version=$version"
# After the draft job succeeds
./Installer/Release.ps1 -Action Verify -Version $version
```

The manual job checks the branch, commit, project version and release notes. It builds and tests the Windows x64 application, the installer in three modes and the portable ZIP. GitHub Actions attests the installer, ZIP and `SHA256.txt`. The workflow creates a draft targeting the exact commit, with the tag pending publication. It refuses an existing release or tag. If staging stops after draft creation, inspect the draft before taking any further action. Never overwrite or publish a partial upload.

`Verify` downloads all three files to a fresh folder under `release/`, checks the GitHub asset digests and the two package checksums, verifies provenance against the workflow, branch and commit, then generates WinGet manifests from the downloaded installer and runs `winget validate`. Keep these files together. Independently review the release notes, target, files and supported hardware before approval. An attestation does not provide a Windows Authenticode signature.

## Publish after approval

Only after explicit approval, run the following from `release` with the same version.

```powershell
./Installer/Release.ps1 -Action Publish -Version $version
./Installer/Release.ps1 -Action CheckPublic -Version $version
```

`Publish` repeats draft verification, checks for changes, then publishes that draft as Latest without rebuilding. With immutable releases enabled, the tag and files become locked at publication. Correct a faulty public build with a new version.

`CheckPublic` reads back the tag commit, downloads the files over public HTTPS without credentials, verifies the release attestation when available and checks each file again. If the public URL is still propagating, retry `CheckPublic` only.

## WinGet

After publication, run `gh workflow run winget.yml --ref dev` while the project version on `dev` matches the published version at the tip of `release`. The manual workflow uses a disposable Windows runner. It runs `CheckPublic` from `release`, requires an immutable release and verifies each public download. It generates the candidate manifests with the current generator from `dev`. WinGet installs and removes both scopes. Separate setup checks cover repeat installation, portable files and shortcut selection. The workflow does not publish or submit anything.

Use `./Installer/New-WinGetManifest.ps1 -Artifacts <verified-artifacts-directory>` from `dev` for the same candidate manifests. Validate the final set locally and review the [user-scope runtime prerequisite](../README.md#installation). Repeat the installation checks if the installer manifest changes.

The generator combines the [six catalog translations](WinGet/) with the common package metadata. Check the version file, installer file and six locale files together. The catalog lists CTravkin as publisher and Constantine Travkin as author. Keep the Windows publisher in `AppsAndFeaturesEntries` consistent with the installer. Guide links use the `release` branch.

Keep the .NET package dependency under the machine installer. WinGet applies an explicit scope to package dependencies too. The user installer lists the machine-wide runtime as an external prerequisite so an existing runtime installed outside WinGet also works.

After separate approval, submit only `manifests/c/CTravkin/Dactyl/X.Y.Z/` to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) in a pull request using GitHub CLI. Watch validation and review, then check `winget show --id CTravkin.Dactyl --exact --source winget` after catalog ingestion.
