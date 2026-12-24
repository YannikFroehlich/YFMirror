# YFMirror

<img src="app/data/scrcpy.png" width="128" height="128" alt="YFMirror" align="right" />

YFMirror mirrors Android devices on the computer, connected via USB or Wi-Fi,
and controls them with keyboard and mouse. On Windows, it comes with a graphical
interface (in German), so no command line is necessary.

It is a fork of [scrcpy] 5.1 by Genymobile and Romain Vimont. The mirroring
itself is their work; YFMirror adds the interface and some features to the
client. It is not an official scrcpy release: please report problems with
YFMirror [here][issues], not to the scrcpy project.

[scrcpy]: https://github.com/Genymobile/scrcpy
[issues]: https://github.com/YannikFroehlich/YFMirror/issues

![YFMirror, devices page](assets/yfmirror-devices.png)


## Differences from scrcpy

Interface (Windows):
 - device list with one-click mirroring, updated automatically; shows battery,
   Android version and resolution
 - drop files on a device: APK files are installed, all others are copied to the
   `Download` folder (existing files are kept)
 - connection via Wi-Fi: switch a USB device with one click, enter an address,
   pair with a code (Android 11+, connects automatically afterwards) or search
   the network
 - recently used Wi-Fi devices are connected again at the start and after a
   dropout; a device disconnected by hand stays disconnected
 - settings for display, quality, audio and comfort, for all devices or per
   device (the same profile applies via USB and via Wi-Fi)
 - start single Android apps in their own window, pin favorites per device (also
   in the tray menu), create Windows shortcuts for them (desktop or start menu)
 - camera mirroring (Android 12+)
 - record while mirroring (MKV or MP4) and take screenshots with one click
 - system tray, automatic mirroring when a USB or Wi-Fi device is connected
 - log of the scrcpy output for troubleshooting
 - updates from within the app, verified with SHA-256

Client (all platforms):
 - `--render-fit=cover` fills the window without black bars
 - zoom with <kbd>Ctrl</kbd>+_mouse wheel_ at the mouse position, move the
   visible part with <kbd>Alt</kbd>+_left-click and drag_

All other scrcpy features and [command line options](#user-documentation) are
available as usual.


## Prerequisites

The Android device requires at least API 21 (Android 5.0).

[Audio forwarding](doc/audio.md) is supported for API >= 30 (Android 11+).

Make sure you [enabled USB debugging][enable-adb] on your device(s).

[enable-adb]: https://developer.android.com/studio/debug/dev-options#enable

On some devices (especially Xiaomi), you might get the following error:

```
Injecting input events requires the caller (or the source of the instrumentation, if any) to have the INJECT_EVENTS permission.
```

In that case, you need to enable [an additional option][control] `USB debugging
(Security Settings)` (this is an item different from `USB debugging`) to control
it using a keyboard and mouse. Rebooting the device is necessary once this
option is set.

[control]: https://github.com/Genymobile/scrcpy/issues/70#issuecomment-373286323

Note that USB debugging is not required in [OTG mode](doc/otg.md).


## Get the app

Download the [latest release][releases]:

 - `YFMirror-win64-Setup.exe`: installer for Windows (64-bit), without
   administrator rights
 - `YFMirror-win64-….zip`, `YFMirror-win32-….zip`: portable versions, extract
   and start `YFMirror.exe`
 - `YFMirror-linux-x86_64-….tar.gz`: client for the command line, without the
   graphical interface

`SHA256SUMS.txt` contains the checksums.

[releases]: https://github.com/YannikFroehlich/YFMirror/releases/latest


## Must-know tips

 - [_Right-click_](doc/mouse.md#mouse-bindings) triggers `BACK`
 - [_Middle-click_](doc/mouse.md#mouse-bindings) triggers `HOME`
 - <kbd>Alt</kbd>+<kbd>f</kbd> toggles [fullscreen](doc/window.md#fullscreen)
 - <kbd>Alt</kbd>+<kbd>0</kbd> resets the zoom
 - [Reducing the resolution](doc/video.md#size) may greatly improve performance
 - There are many other [shortcuts](doc/shortcuts.md)


## User documentation

The following pages come from scrcpy. They describe the client (`scrcpy.exe`),
which can also be used directly from the command line:

 - [Connection](doc/connection.md)
 - [Video](doc/video.md)
 - [Audio](doc/audio.md)
 - [Control](doc/control.md)
 - [Keyboard](doc/keyboard.md)
 - [Mouse](doc/mouse.md)
 - [Gamepad](doc/gamepad.md)
 - [Device](doc/device.md)
 - [Window](doc/window.md)
 - [Recording](doc/recording.md)
 - [Virtual display](doc/virtual-display.md)
 - [Tunnels](doc/tunnels.md)
 - [OTG](doc/otg.md)
 - [Camera](doc/camera.md)
 - [Video4Linux](doc/v4l2.md)
 - [Shortcuts](doc/shortcuts.md)
 - [FAQ](FAQ.md)


## Development

| Part                     | Location                | Tests
| ------------------------ | ----------------------- | ----------------------------
| Interface (C#, WinForms) | `app/data/yfmirror`     | `release/test_gui.ps1` (Windows), `release/test_gui.sh` (Mono)
| Client (C, SDL3)         | `app/src`               | `release/test_client.sh`
| Server (Java)            | `server`                | `release/test_server.sh`

The interface must compile both with the C# 5 compiler of the .NET Framework and
with Mono, which builds the releases. Pushing a tag `v*` builds and publishes a
release.

See also the scrcpy pages about [building](doc/build.md) and
[developing](doc/develop.md).


## License

YFMirror is distributed under the same license as scrcpy.

    Copyright (C) 2018 Genymobile
    Copyright (C) 2018-2026 Romain Vimont

    Licensed under the Apache License, Version 2.0 (the "License");
    you may not use this file except in compliance with the License.
    You may obtain a copy of the License at

        http://www.apache.org/licenses/LICENSE-2.0

    Unless required by applicable law or agreed to in writing, software
    distributed under the License is distributed on an "AS IS" BASIS,
    WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
    See the License for the specific language governing permissions and
    limitations under the License.
