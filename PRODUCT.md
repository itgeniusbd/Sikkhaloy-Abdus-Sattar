# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users
School office staff using a Windows PC on the same LAN as a ZKTeco attendance device. Confirmed in this session after the first interview answer was incomplete: office staff, keep standalone device pull, IP 192.168.0.201, port 4370, Comm Key 2015, local save.

The first interview round selected "different users or constraints" with no typed detail. The follow-up confirmed school office staff and the device settings above.

## Product Purpose
StandaloneZkAttendance lets a school office pull হাজিরা punches from the ZKTeco device, see them, search them, and keep them on the PC after restart. Success is a staff member connecting, reading today's punches, and exporting or finding a person without a web login.

## Positioning
A standalone LAN attendance client. It talks to the device with the ZKTeco SDK. It does not use sikkhaloy.com, Attendance_API, or a school login.

## Operating Context
Windows desktop, school office, same LAN as the device at 192.168.0.201. First run may need a one-time ZKTeco SDK install with Administrator permission. Cloud build machines cannot reach the device.

## Capabilities and Constraints
- Connect with editable Device IP, Port, and Comm Key. Defaults: 192.168.0.201, 4370, 2015.
- Pull punches and show user id, name when the device has it, time, verify mode, in/out, work code.
- Save punches and settings locally under `%LocalAppData%\StandaloneZkAttendance\`.
- Bengali and English labels a school office can use.
- No dependency on sikkhaloy.com.

The impeccable platform field is `web` because this schema's allowed values are web / ios / android / adaptive. The shipping app is a Windows WinForms desktop program.

## Brand Commitments
Calm office look. Not a default gray form. Bengali and English. Product name in the UI: হাজিরা / ZKTeco Attendance.

## Evidence on Hand
Source: `StandaloneZkAttendance/`. Device IP, port, and Comm Key were confirmed by the user. Live punches from 192.168.0.201 have not been captured.

## Product Principles
- Office staff can see connection state without guessing.
- Device settings stay visible and editable.
- Today's punches are the default work surface.
- Errors say what failed and what to check.
- Local save is part of the job, not a hidden extra.

## Accessibility & Inclusion
Bilingual labels. Readable contrast for office lighting. Keyboard-reachable primary actions.
