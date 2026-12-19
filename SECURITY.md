# Security

## Reporting a problem

Please report security problems privately, through GitHub's
[private vulnerability reporting](https://github.com/Scriptily/ombra-dimmer/security/advisories/new),
not in a public issue. Include what you found, how to reproduce it, and the
version you tested (General -> About).

Only the latest release gets fixes.

## What Ombra does that matters for security

- It runs as your user, never as administrator, and installs into your own
  profile.
- It installs no input hooks. It reads Windows' last-input time and the pointer
  position, and registers for raw keyboard input only to learn that a key was
  pressed. It never reads which key.
- Its settings and state files are encrypted with Windows' data protection
  (DPAPI) for your account. That keeps them from other accounts, other PCs and
  backups. A program running as you could still read them.
- Updates come only from this repository's releases. A download runs only if
  its SHA-256 matches both the release notes and GitHub's own digest for the
  file.
