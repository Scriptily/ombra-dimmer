# Code signing policy

`OmbraSetup.exe` isn't code-signed yet. Windows may warn that it comes from an
unknown publisher; choose **More info**, then **Run anyway**.

## How releases are made

GitHub Actions builds every release from the public source at a tagged commit
(`.github/workflows/release.yml`), never on a personal PC. The run attests the
build (a GitHub artifact attestation) and scans the setup on VirusTotal. The
scan's link and findings go into the release notes, along with the file's
SHA-256. Check a download with:

```powershell
gh attestation verify OmbraSetup.exe --repo Scriptily/ombra-dimmer
```

## Roles

| Role | Who |
|---|---|
| Committers and reviewers | Scriptily |
| Approvers (releases) | Scriptily |

## Privacy

See [PRIVACY.md](PRIVACY.md).
