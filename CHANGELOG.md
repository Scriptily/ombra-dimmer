# Changelog

Versions are MAJOR.MINOR.PATCH. The first number changes only for a big
overhaul, the second whenever a feature is added or removed, and the third
grows by the number of fixes and changes in a release (three fixes after 1.4.0
make 1.4.3). Each release's section below is also its GitHub release notes.

## [1.0.0] - 2026-12-01

### Added

- The first version. Ombra dims each display after a while without activity,
  and further after a longer while, then brings it back as soon as you return.
- Laptop panels and DDC/CI monitors have their brightness turned down; TVs and
  other displays get a dark overlay. Each display can also use the overlay by
  choice.
- Each display wakes on its own activity: the pointer on it, or typing into a
  window on it.
- A display stays awake while a video or a game plays on it. A paused video
  dims, so a still frame doesn't sit on the screen; "Anything full screen"
  keeps those awake too.
- Each display has its own switch, so any of them can be left alone.
- Separate settings on battery, a gentle or quick fade, Dim now, and Pause for
  30 minutes, an hour, two hours or until you resume.
- Brightness always comes back: on lock, before sleep, on quit, at sign-out
  and shutdown. If Ombra is ended while a display is dimmed, the next start
  puts it back, and so does uninstalling.
- Handles unusual setups: mirrored displays, panels with coarse brightness
  steps, monitors that ignore brightness commands or stop answering (they get
  the overlay), and monitors switched on after Ombra started.
- Updates itself from GitHub releases, checking at startup and once a day.
- A setup wizard installs, updates, repairs or removes Ombra. Before
  installing, it shows each display it found and how it will dim it.
- The window and the wizard draw their title bar in the same frosted glass as
  the rest of the window, which looks the same in a normal or maximized window.
- The log starts each run with the computer's details (Windows, model,
  processor, graphics, screens, power), so a bug report has what it needs.

### VirusTotal

1 of 68 security vendors flagged `OmbraSetup.exe` on 2026-12-01. [Full report](https://www.virustotal.com/gui/file/fc6b7849a92383866ddc26c510deb685a91e0e538a1b3711ecaf2b234277e1f8)

- Bkav: W32.Malware.D7F86D3A

The setup isn't code-signed yet, and a new unsigned program often trips a few engines' heuristics. The source and the build are public, and the SHA-256 in the release notes is the file this report covers.
