# Privacy policy

Ombra has no account, no telemetry and no analytics. It sends nothing about
you anywhere.

## What stays on your PC

Everything Ombra keeps is in `%LOCALAPPDATA%\Ombra`. All of it except the logs is
encrypted with Windows' data protection for your account, so a copy can't be
read on another account or PC, and a file changed outside Ombra is set aside
rather than trusted. The logs stay readable, so you can attach them to a bug
report.

| File | What's in it |
|---|---|
| `ombra.config.json` | your settings, and for each display its name and how to dim it |
| `ombra.log` | what Ombra did (displays found, when they dimmed and woke, your settings when they change, when the charger or energy saver switched), and at the top of each run what the computer is: Windows version, maker and model, processor, memory, graphics, drives, screens and power. It leaves out your Windows account's folder and the computer's name. It's there for a bug report you choose to send |
| `restore.json` | while a display is dimmed through its own brightness control, and for two minutes after: the level to put back |
| `last-run-version.txt` | the version that last ran, to tell you when Ombra has updated |
| `setup.log` | what the setup installed or removed, and when |

To tell which display you're using, Ombra reads how long ago there was any
input, where the pointer is, and which display holds the focused window. For
the keyboard it learns only that a key was pressed, never which one. None of
this is stored or sent.

## What it sends, and where

| Service | When | What it sends | Turn it off |
|---|---|---|---|
| [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement) | when Ombra starts, once a day, every hour while GitHub can't be reached, when you press Check now, and when its setup finds Ombra already installed | a request for this project's list of releases, and the download of a newer setup; nothing about you | General -> Update automatically |

## Changes Ombra makes to Windows

- It changes the brightness of the displays it dims, and always puts it back:
  on wake, when you lock the PC, before sleep, when you quit, and when Windows
  signs out or shuts down.
- On a laptop, it sets the screen to the brightness you chose for plugged in or
  on battery when it starts and when you plug in or unplug (Settings -> Dimming).
  Windows saves a brightness for each too, and Ombra sets those to what the
  screen should show.
- It starts with Windows through a sign-in task for your account, or a Run
  entry where the task can't be made (General -> Start with Windows).
- Its setup adds a Start menu shortcut and an entry in Installed apps.
  Uninstalling removes all of it and puts back any brightness left down.

## Questions

[Open an issue](https://github.com/Scriptily/ombra-dimmer/issues), or a
[private security report](https://github.com/Scriptily/ombra-dimmer/security/advisories/new)
for anything sensitive.
