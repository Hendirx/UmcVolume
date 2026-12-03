# UmcVolume

A small Windows tray tool that makes the **Windows master volume usable on audio interfaces
whose driver volume control is broken**. It was written for the Behringer UMC202HD, but it
works with any output device.

> Not affiliated with or endorsed by Behringer / Music Tribe. "UMC" is used only to describe
> the hardware this was written for.

## The problem

Some USB interface drivers (the UMC series with Behringer's driver, among others) tell
Windows they have **hardware volume**. Windows then stops turning the sound down itself and
hands the slider's dB value to the device. On these devices the hardware only responds at
the very bottom of the range: on a UMC202HD, 2–6 % gets a bit quieter and 6–100 % all sound
the same.

Windows sends a perfectly normal curve (−127 dB … 0 dB). The device ignores most of it.
Per-app sliders in the Volume Mixer still work because Windows always does those in software.

**You have this problem if** the master slider does almost nothing above the first few
percent, but per-app volumes in *Settings → System → Sound → Volume mixer* work fine.

## What UmcVolume does

- Holds the device's own volume at 100 % (0 dB).
- Applies your master volume **in software** to every app's audio session, on a curve that
  is even in loudness: `dB = −50 × (1 − slider)`. So 100 % = 0 dB, 50 % = −25 dB,
  10 % = −45 dB, 0 % = mute.
- **Volume keys** on your keyboard step it 2 % at a time and show a small on-screen bar.
- **Tray icon**: left-click for a slider (drag, click, mouse wheel, arrow keys,
  Page Up/Down). Right-click for the menu.
- **Windows volume flyout** still works: dragging it sets the level. It then jumps back to
  100 % about a second later. That's the device being held at 0 dB; the real level is in the
  tray tooltip and the on-screen bar.
- **Per-app levels** you set in the Volume Mixer are kept, relative to the master.
- **ASIO / exclusive-mode apps (DAWs) are untouched.** They bypass the Windows mixer.
- **Unplug / replug friendly:** it finds your interface by name whenever it's connected, even
  if Windows gives it a new ID or doesn't make it the default again, and takes over within
  about a second. While it's unplugged, it waits.
- The volume keys control it only while it's the default output. Otherwise they work
  normally on whatever device you're using.

## Install

Download `UmcVolume-x.y.z-setup.exe` from the Releases page and run it. It installs per-user,
so there's no admin prompt, and can start with Windows.

Windows SmartScreen may warn about an unsigned app: choose *More info → Run anyway*,
or build it yourself (below).

### Using it with an interface that isn't a UMC

By default it manages any output device whose name contains `UMC`. For anything else:

1. Make your interface the default output in Windows.
2. Right-click the tray icon → **Use current output device**.

The top line of the tray menu shows which device is being managed.

## Settings

Stored in `%APPDATA%\UmcVolume\state.txt` (tray → *Open settings file*). Edit it while the
app is closed:

| key | default | meaning |
|---|---|---|
| `rangeDb` | 50 | dB of attenuation across the slider. Larger means finer control near the top and quieter at the bottom. |
| `step` | 0.02 | how much one volume-key press changes the level |
| `device` | UMC | part of the output device's name to manage (or set it from the tray menu) |

## Known limits

- An app's Volume Mixer slider can't go above the master level, only below it.
- If UmcVolume is killed instead of closed with **Exit**, apps stay turned down and the
  device stays at 100 %. Starting it again picks up where it left off. *Exit* (and
  uninstalling) puts everything back.
- It swallows the volume keys only while the managed device is the default output.

## Troubleshooting

`%APPDATA%\UmcVolume\log.txt` records when it starts and exits, device connects and
disconnects, and any errors. Check it first if it ever stops managing your interface.

**Start with Windows** uses a per-user Task Scheduler task called `UmcVolume`, triggered
when you sign in. It needs no admin rights. Versions before 1.2 used the `HKCU\...\Run`
key, which Windows was seen skipping at sign-in without logging a reason; upgrading moves
you to the task automatically. If it doesn't start at sign-in, check that the task exists
(`schtasks /query /tn UmcVolume`) or toggle *Start with Windows* off and on in the tray menu.

## Build from source

No SDK needed. It uses the .NET Framework 4 C# compiler that ships with Windows.

```powershell
.\build.ps1              # bin\UmcVolume.exe
.\build.ps1 -Installer   # also dist\UmcVolume-x.y.z-setup.exe (needs Inno Setup 6)
```

`UmcVolume.exe --exit` asks a running copy to close cleanly. The installer and uninstaller
use this.

## How it works

It uses the Windows Core Audio APIs (`IAudioEndpointVolume`, `IAudioSessionManager2`,
`ISimpleAudioVolume`) on a 250 ms poll, plus a low-level keyboard hook for the volume keys.
Everything is in a single file: `UmcVolume.cs`.

## License

MIT
