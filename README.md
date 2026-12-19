<p align="center">
  <img src="assets/ombra.png" alt="" width="88">
</p>

<h1 align="center">Ombra</h1>

<p align="center">Dims your displays when you step away, and brings them back the moment you return.</p>

<p align="center">
  <a href="https://github.com/Scriptily/ombra-dimmer/releases/latest"><b>Download</b></a> ·
  <a href="PRIVACY.md">Privacy</a> ·
  <a href="CODE_SIGNING_POLICY.md">Code signing policy</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <img src="assets/readme/home.png" alt="Ombra's window: a laptop screen still lit and counting down, the monitor next to it already dimmed" width="760">
</p>

Ombra works with laptop screens, monitors and TVs, and each one dims on its
own: the display you aren't using goes dark while you keep working on the
other, or they all stay awake until you stop, if you prefer. Laptop panels and
monitors that support DDC/CI have their brightness turned down. A TV, or
anything else without a brightness control, gets a dark overlay instead. On a
laptop, you can choose a different brightness and different dimming for when
it's on battery. Ombra sits in the tray in a few megabytes of memory, and it
leaves a display alone while a game or video plays on it.

## Install

Download `OmbraSetup.exe` from the
[latest release](https://github.com/Scriptily/ombra-dimmer/releases/latest)
and run it. It installs for your account only, without administrator rights,
and updates itself from the releases here, with a notification when it has.
The setup isn't code-signed, so Windows may stop it the first time: choose
**More info**, then **Run anyway**.
GitHub Actions builds every release from this source, and each release's notes
link a [VirusTotal](https://www.virustotal.com/) scan of the setup.

Found a bug, or want something changed?
[Open an issue](https://github.com/Scriptily/ombra-dimmer/issues/new/choose).

## Build it yourself

You need Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download),
and Visual Studio's C++ build tools for the native build:

```powershell
dotnet run -c Release --project tests\Ombra.Tests.csproj   # the tests
.\build.ps1                                                # dist\OmbraSetup.exe
```

## License

GPL-3.0. See [LICENSE](LICENSE).
