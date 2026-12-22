# Standalone ZKTeco Attendance

Windows desktop app that pulls হাজিরা punches from a ZKTeco device on the local LAN. It does not use sikkhaloy.com, Attendance_API, or a school login.

Default device:

- Device IP: `192.168.0.201`
- Port: `4370`
- Comm Key: `0` (change this in the UI if the device uses another key)

## Requirements

- Windows PC on the same LAN as the device
- .NET Framework 4.7.2 or later
- Visual Studio 2022, or MSBuild, to build
- ZKTeco Standalone SDK (`zkemkeeper`), already in `AttendanceDevice/libs/`

The SDK is 32-bit COM. This project builds as x86.

## Build and run

1. Open `SIKKHALOY.sln` in Visual Studio 2022.
2. Set `StandaloneZkAttendance` as the startup project, or build only that project.
3. Run `StandaloneZkAttendance\bin\Debug\StandaloneZkAttendance.exe`.

From a Developer Command Prompt:

```
msbuild StandaloneZkAttendance\StandaloneZkAttendance.csproj /p:Configuration=Debug
StandaloneZkAttendance\bin\Debug\StandaloneZkAttendance.exe
```

On first run, allow the one-time SDK install (Administrator). Then:

1. Confirm Device IP, Port, and Comm Key.
2. Click **সংযোগ / Connect**.
3. Today's punches download automatically. Use **সব পাঞ্চ** for the full device log.
4. New punches also appear live while the app stays connected.

Saved files (survive restart):

- `%LocalAppData%\StandaloneZkAttendance\settings.json`
- `%LocalAppData%\StandaloneZkAttendance\punches.json`

## What still needs the real device

This app was not tested against `192.168.0.201`. Confirm on the school PC:

- The device Comm Key (factory default is often `0`; some installs use `2015` or `342015`)
- The serial number shown on the device
- That TCP port `4370` is open on the LAN
- That live events and log download both work with this firmware
