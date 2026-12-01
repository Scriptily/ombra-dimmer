# Changelog

Ombra follows [semantic versioning](https://semver.org/). Each release's
section below is also its GitHub release notes.

## [Unreleased]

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
- Separate settings on battery, a gentle or quick fade, Dim now, and Pause for
  30 minutes, an hour, two hours or until you resume.
- Brightness always comes back: on lock, before sleep, on quit, at sign-out
  and shutdown. If Ombra is ended while a display is dimmed, the next start
  puts it back, and so does uninstalling.
- Handles unusual setups: mirrored displays, panels with coarse brightness
  steps, monitors that ignore brightness commands or stop answering (they get
  the overlay), and monitors switched on after Ombra started.
- Updates itself from GitHub releases, checking at startup and once a day.
