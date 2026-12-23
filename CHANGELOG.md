# Changelog

Version numbers are MAJOR.MINOR, with a third number only for fixes. The first
changes only for a big overhaul, the second whenever a feature is added or
removed. A release that only fixes and adjusts things raises the third by one:
1.4, then 1.4.1, then 1.4.2. The first release was named 1.0.0 and has been
renamed 1.0. Each release's section below is also its GitHub release notes.

## [1.3.1] - 2026-12-23

### Changed

- When Ombra can't reach GitHub to look for an update, it tries again an hour
  later instead of the next day.
- Monitors that mirror each other are dimmed with a dark overlay, unless they
  are all at the same brightness. Ombra used to read only the first one, so the
  others came back at its brightness.

### Fixed

- The tray icon could be missing after signing in, when the taskbar was too busy
  to take it. Ombra now keeps trying until it's there.
- A screen could go into sleep dimmed if the charger was plugged in or a key was
  pressed in the moment before the PC stopped.
- A screen stayed dark after sleep if its brightness couldn't be put back on the
  way in. Ombra sets it again when the PC wakes.
- One error while checking the displays stopped Ombra for good, and a dimmed
  screen stayed dimmed. It now carries on with the next check.
- If another program had the settings file open when Ombra started, your settings
  were replaced with the defaults. Ombra now waits for the file, and keeps the old
  one as `ombra.config.json.broken` if it can't be read.
- The laptop's brightness could no longer be changed after Windows' management
  service restarted. Ombra connects to it again.
- Settings are written all the way to the disk, so a crash or power cut right
  after a change doesn't lose them.
- An update whose download stalled was waited on forever, and no later update was
  found until Ombra restarted.
- When an update can't replace Ombra's files, the version you had starts again
  instead of staying closed (for updates from this version on).
- If the setup couldn't download the newest version, it could put an older one
  over yours. Its last page also said Ombra was installed when it wasn't.
- While the tray menu was open or the window was being moved, displays didn't dim
  or wake, and the window didn't redraw.
- A slider kept following the pointer after Alt+Tab or an administrator prompt
  interrupted a drag.
- Opening Ombra again while it's running brings its window to the front.
- With an accented letter in the Windows account's name, Ombra registered its
  sign-in task again at every start.
- The tray's "dims after" time is updated when you plug in or unplug.

### VirusTotal

1 of 70 security vendors flagged `OmbraSetup.exe` on 2026-12-23. [Full report](https://www.virustotal.com/gui/file/2dea6bafdd6bc34b2ba3a72c3836299da214a1bf639881bbc5ac20077009eb09)

- Bkav: W32.Malware.11116970

The setup isn't code-signed yet, and a new unsigned program often trips a few engines' heuristics. The source and the build are public, and the SHA-256 in the release notes is the file this report covers.

## [1.3] - 2026-12-19

### Added

- Settings -> Dimming has a brightness slider for a laptop's screen, one for
  plugged in and one for on battery. Ombra sets it when you plug in or unplug,
  and when it starts. An update keeps the brightness you have now; a new install
  starts at 80%.
- Your settings, and everything else Ombra keeps except its logs, are now
  encrypted on disk for your Windows account. Files from an older version are
  encrypted the first time this one starts. The logs stay readable for bug
  reports, and no longer include your Windows account's folder or your PC's name.

### Changed

- "Dim to 30%" now means 30% brightness. It used to mean 30% of the brightness
  the display had, so a screen at 80% went down to 24%. Your numbers stay the
  same, so displays may dim a little less than before. A display that's
  already darker than the level you chose stays as it is.
- The settings for plugged in and on battery are both on the Dimming page, one
  below the other, so there's no switching between them.
- "Dim further after" counts from the moment a display dims, so changing one
  wait never changes the other. Your settings are converted. Its last stop is
  Never, which replaces the on/off switch and is where it starts on a new
  install.
- Plugging in the charger wakes a dimmed laptop screen, even while you work on
  another display.
- "Each display on its own" is now "Keep all displays awake together", and
  works the other way around: off, a display you aren't using dims while you
  work on another. On, a video playing on one display keeps the others awake
  too.
- Dragging a dim level no longer dims your displays to show it. Preview, in
  Settings -> Displays, still does.
- Settings only shows what applies to your PC. One without a battery has no
  battery settings, and one with a single display has no settings about the
  others.
- Settings scrolls evenly on a screen next to a faster one. On a 120 Hz laptop
  beside a 144 Hz TV, frames came 7 and 13 ms apart by turns; they now come
  with each of the laptop's own refreshes. The setup wizard does the same.
- Without a graphics card to draw with (a virtual machine, a missing driver),
  each frame of Settings takes half to a quarter of the time, so scrolling is
  smoother there. Nothing looks different.
- The log now has your settings when they change, when the charger or energy
  saver switches, when a video holds a display awake, when a display is slow to
  answer, and how smoothly Settings drew. Lines are saved to disk right away, so
  they're still there if the whole PC crashes.
- Ombra draws its windows with version 3.9.0 of the Vortice graphics library.
  Nothing looks different.

### Removed

- The "Anything full screen" setting. "Videos and games" covers them in a
  window and full screen. A paused video no longer has a way to keep its
  display awake.

### Fixed

- If the PC crashed or lost power within seconds of a display waking up, the
  display could start up at its dimmed brightness and stay there. Windows
  hadn't saved the restored brightness yet, and Ombra had already forgotten
  it. Ombra now remembers it for two more minutes, and puts it back at the next
  start if Windows lost it.
- When energy saver lowered the brightness of a display that was already
  dimmed, Ombra took the lower level for your own choice and kept it. The
  display now stays dimmed and comes back to the brightness it had.
- On a screen that takes a moment to change brightness, as many laptops' do,
  Ombra could read the level partway and keep it. 80% slowly slipped to 79%, and
  moving the mouse just as a screen dimmed could leave it half dimmed.
- Unplugging a dimmed laptop could flash the plugged-in dim level before going to
  the brightness for battery, because Windows had saved it and put it back.
- Unplugging the charger could dim the screen right away, because the wait on
  battery is shorter and had already passed. The wait now starts over when you
  plug in or unplug.

### VirusTotal

No security vendor flagged `OmbraSetup.exe`: 0 of 69 on 2026-12-19. [Full report](https://www.virustotal.com/gui/file/4e745768e5e405971400030308e6e23c321110f477311de6590422b4c6a31605)

## [1.2] - 2026-12-14

### Added

- A Windows notification when Ombra has updated, whether it updated itself or
  you ran a newer setup. Select it to see what's new in that version.

### Fixed

- Windows Defender could flag Ombra as Behavior:Win32/Persistence.A!ml and
  remove it, as it did on one PC right after an update. Every time it started,
  Ombra registered its sign-in task again and kept a Run entry in the registry
  next to it, which is the kind of repeated startup writing that detection
  looks for. Ombra now registers the task once and leaves it alone. The Run
  entry is only used when the task can't be made, and an old one is removed.
  The first build of 1.2 still had the old behavior and was taken down after
  about 20 minutes. If Ombra updated to it in that time, download this setup
  and run it: the updater won't offer a version with the same number.
- The note under the displays in Settings sat as close to the next section's
  title as to its own card. Notes now sit just under their card, lined up with
  its text, with room before the next section.

### VirusTotal

No security vendor flagged `OmbraSetup.exe`: 0 of 69 on 2026-12-14. [Full report](https://www.virustotal.com/gui/file/69a253eb6b63c567901063e0ed25697516a85d1fb984fbb90fd90608734e91a3)

## [1.1] - 2026-12-12

### Changed

- A new icon: a crescent moon in amber, orange and rose on a dark tile, with a
  soft glow behind it. Ombra's old icon used the same teal and violet as
  Isola's, so the two looked alike side by side in the taskbar. At 32 px and
  under (the tray, title bars, a taskbar at 100%), the glow is left out,
  because at that size it washes over the thin crescent. The tray still shows
  the state: the same icon darker while a display is dimmed, and grey with two
  bars while paused.
- Version numbers drop the trailing ".0". The first release, 1.0.0, is now
  1.0, and a release with three fixes after 1.1 would be 1.1.3. Ombra and its
  setup show versions this way too.
- Esc closes Settings and the setup when you let go of the key, not when you
  press it. Closed on the press, the window was gone before the key came back
  up, and the release went to whatever was behind it, like a game or a
  full-screen video.

### Fixed

- The tray icon stays sharp after the screen's scale changes. Ombra loaded it
  at the size for the scale it started at, and after a change Windows
  stretched it. It now loads the size the current scale needs and swaps it
  when the scale changes.
- The title bar in Settings and the setup showed the icon's 256 px picture
  shrunk to 16 px. It now uses the picture made for its size, and the setup's
  taskbar button gets one at the screen's scale.

### VirusTotal

No security vendor flagged `OmbraSetup.exe`: 0 of 69 on 2026-12-12. [Full report](https://www.virustotal.com/gui/file/3950e9ef4f41b942490cf1ea5f5944cad9e65268b3105d5f9974addf91383bbe)

## [1.0] - 2026-12-01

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
