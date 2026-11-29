# Device push: the third way attendance reaches the server

Status: implemented in Hybrid, **not tested with a real device** (see "What could not be verified").
Check tool: `Hybrid/Tools/DevicePushCheck` (78 checks, rolled back). SQL: `Hybrid/Database/Device_Push_Migration.sql` (preview only, `@Apply = 0`).

## 1. The three ways in

| Path | Who sends | Entry point | Decision + notice |
|---|---|---|---|
| Desktop | AttendanceDevice software at the school | Attendance_API (V2 path) | Attendance_API |
| Face | gate tablet kiosk, teacher phone | `api/face/...` | `FaceAttendanceService.ApplyAttendanceAsync` + `FaceAttendanceNotifier` |
| **Device push (new)** | the attendance device itself (ZKTeco ADMS "cloud server") | `/iclock/cdata` on SyncApi | **the same `ApplyAttendanceAsync` + `FaceAttendanceNotifier` as the face path** |

Only the way in differs. Schedule choice, entry / exit / late / late absent, off days and leave, the "first punch wins" rule, push first then SMS,
the SMS timeout window and once-per-day dedupe are the face path's code, not a copy. The face path is unchanged (`FaceStorageCheck`, `FaceSmsTimeoutCheck`,
`FaceNotifyCheck` still pass).

## 2. What V2 did (`F:\SIKKHALOY-V3\ZKTeco_Manager\ZKTeco.PushAPI`, read only)

* ASP.NET Web API 2 (.NET Framework), ZKTeco **PUSH / ADMS ("iclock")** protocol, routes `iclock/cdata` (GET handshake, POST data), `iclock/getrequest`,
  `iclock/devicecmd`, `iclock/ping`, plus helper routes (`sendcommand`, `configure-datetime`, `test-log`) and a device / dashboard / log viewer API.
* Handshake answered a `GET OPTION FROM: <SN>` text (Delay, ErrorDelay, TransFlag, TimeZone=6, Realtime, PushProtVer 3.1, ATTLOGStamp=0 ...).
* Device -> school: table `Device_Institution_Mapping (SchoolID, DeviceSerialNumber, IsActive, LastPushTime ...)`. No secret: the serial number was the only credential.
* ATTLOG body parsed per line by tab: `PIN, Time, Status, Verify, ...`; PIN -> `int` -> `Student.DeviceID` / `VW_Emp_Info.DeviceID` of the school.
  A real V2 log line: `1001<TAB>2025-12-10 17:10:56<TAB>0<TAB>1<TAB>0<TAB>0<TAB>0` (the test device ran on UTC, 6 hours behind the server).
* Time: a long list of date formats (including 12 hour AM/PM, dd-MM-yy) and **`DateTime.Now` when nothing parsed**; no time zone handling (docs told the
  school to set the device to GMT+6).
* Its own small decision copy (Pre / Late / Late Abs; exit only when the device key state was "out"; no multi-schedule rules, no notifier, no dedupe).
* Command queue: `Device_Commands` table existed, `getrequest` mostly answered `OK` (queued commands were not delivered); no heartbeat store beyond `LastPushTime`.
* Logged the first 500 characters of every body to files (personal data) and the server log showed `ForwardToSikkhaloyAPI ... NotFound`: the hand-over to
  the main API never worked. That is the part that "did not work".

Borrowed: the protocol shape and routes, the handshake option names, the PIN = device id mapping, the SN registry idea.
Not borrowed: the decision copy, `DateTime.Now` fallback, body logging, no-secret registry, file logs.

## 3. Existing device data in the repo

* `Student.DeviceID`, `Employee_Info.DeviceID` (int, unique per school; 0 overlaps between students and staff in the local database) = the device user number (PIN).
  `SchoolInfo.Device_SN` is the counter the desktop software uses to hand out new numbers.
* `Attendance_Record_Device` = raw log the desktop software uploads; `Device_Institution_Mapping` (V2) and `Device_Commands` exist but are **not used** here:
  the new path has its own registry because it needs a hashed secret, an offset and statistics, and must not disturb V2 / desktop rows.
* Rows written for a punch: `Attendance_Record` / `Employee_Attendance_Record` (`IsFromDevice = 1`), exactly like the face path.

## 4. Design

```mermaid
flowchart TD
    D[Attendance device<br/>ZKTeco ADMS push] -->|GET /iclock/cdata?SN| H[Handshake: option list<br/>attendance logs only]
    D -->|POST /iclock/cdata?SN&table=ATTLOG| G{Gate}
    G -->|HTTPS or AllowHttp| G2{Rate limit<br/>per IP, per device,<br/>failed attempts}
    G2 --> A{Registered SN?<br/>active? secret? IP list?}
    A -->|no| X[403, nothing stored]
    A -->|yes| P[Parse ATTLOG lines<br/>bad lines counted, never 'now']
    P --> L[(Hybrid_DevicePush_Log<br/>unique device+PIN+time)]
    L -->|already there| R[replay: ignored]
    L --> E{Evaluate}
    E -->|time in the future| F1[Future]
    E -->|older than BackfillDays| F2[TooOld]
    E -->|attendance switched off| F3[Disabled]
    E -->|PIN unknown| F4[Unmapped -> office list -> Reprocess]
    E -->|PIN = student or staff| S[ApplyAttendanceAsync<br/>FaceScheduleRules, row write]
    S -->|Applied + notice| N{waited more than 5 min?}
    N -->|no| FN[FaceAttendanceNotifier<br/>push first, SMS if no push,<br/>window + once per day]
    N -->|yes, and outside SMS window| NN[no push, no SMS]
    N -->|yes, inside window| FN
```

### Tables (new, preview-only script)

* `Hybrid_DevicePush_Device`: one row per registered device: `SerialNumber` (unique, one school), `SchoolID`, `Name`, `Location`, `IsActive`, `AuthMode`
  (0 secret required, 1 serial number only), `TokenHash` (SHA-256), `AllowedIps`, `ClockOffsetMin`, `AttStamp`, last seen / last push / counts / clock skew.
* `Hybrid_DevicePush_Log`: every readable punch exactly once: `Pin`, `DeviceTime` (as sent), `SchoolTime` (after the offset), key state, verify type,
  `Result` (Applied | Duplicate | Rejected | Unmapped | Disabled | TooOld | Future), `Reason`, person and attendance row. Unique on
  (`DeviceID`, `Pin`, `DeviceTime`) = replay / duplicate guard. No names, no photos, no fingerprints.
* (The name `Hybrid_Push_*` is taken by the push-notification feature, hence `Hybrid_DevicePush_*`.)

### Endpoints (SyncApi root, no login; the device is identified by SN + secret)

| Call | Meaning |
|---|---|
| `GET  /iclock/cdata?SN=` | handshake: `GET OPTION FROM:`, `ATTLOGStamp`, `TransFlag=TransData AttLog` (attendance logs only), `TimeZone=6`, `Realtime=1`, ... |
| `POST /iclock/cdata?SN=&table=ATTLOG&Stamp=` | the punches. Other tables (OPERLOG, USERINFO ...) are acknowledged and dropped unread (personal data). Reply `OK` |
| `GET  /iclock/getrequest?SN=` | command poll: `OK` (this server queues no device commands) |
| `POST /iclock/devicecmd?SN=` | command result: `OK` |
| `GET  /iclock/ping` | `OK` |
| the same four under `/dp/{secret}/iclock/...` | the secret as a path prefix (device server address `https://host/dp/SECRET`) |

Office page API: `api/devicepush/admin/{devices, devices/update, devices/{id}/token, devices/{id}/delete, unmapped, recent, reprocess}`; page route
`/attendance/device-push` (Admin, or a Sub-Admin granted the page).

### Security

* Identity: registered SN **and** (default) a per-device secret, 256 random bits, shown once, stored as SHA-256, compared in constant time. The secret comes
  as a path prefix (`/dp/{secret}/...`) or the header `X-Device-Token` (a reverse proxy can add it). Devices that can send neither can be switched to
  "serial number only" per device (explicit choice in the page, with a warning); an optional IP allow list narrows that.
* Device clock: a device sets its clock from the HTTP `Date` header (GMT) plus the handshake `TimeZone`. Without that line some firmware (iclock9000-G, pushver 2.4.1, no time zone menu) falls back to +8 and its clock jumps. The handshake therefore sends `TimeZone=` from `DevicePush:TimeZoneOffsetMinutes` (default 360 = UTC+6). ZKTeco push protocol (doc v3.7): -12 < value < 12 is whole hours, |value| > 60 is minutes (330 = +5:30), so a whole-hour zone is sent as hours (`6`) to every firmware; minutes only for odd zones on pushver 2.4.0+, or for all zones with `DevicePush:TimeZoneUnit = minutes` (fallback if a firmware ignores `6`). Per-device `ClockOffsetMin` (punch times) is a separate, unchanged setting.
* HTTPS: a request over plain HTTP gets 403 unless `DevicePush:AllowHttp = true` (or `TrustForwardedProto = true` and the proxy says https).
* Throttling (in memory, per server instance): per IP (default 600 / min), failed attempts per IP (30 / min, then 429 even for good devices), per device (180 / min).
* Limits: body 512 KB, 5000 lines per push (413 beyond). Every refusal looks the same (403, no hint whether the SN exists).
* Time: the device time is never trusted blindly: it is shifted by the device's clock offset to school time; more than 5 minutes ahead of the server = `Future`
  (not applied; fix the offset, then Reprocess); older than 14 days = `TooOld` (kept in the log only). An unreadable time is a bad line, never "now".
* Logs: counts only (device id, received, new, replays, applied, unmapped). No PIN, time, SN or secret. HTTP logging is switched off for `/dp` and `/iclock`
  (`DevicePushHttpLogGuard`), because the path carries the secret.

### Typing the device address: three ways (the device keypad is small)

| Way | Server address typed on the device | Secret | Notes |
|---|---|---|---|
| **Serial number only** (recommended, simplest) | `hybridapi.sikkhaloy.com` (the host only, nothing after it) | none | register with "Serial number only"; the device is recognised by its serial number; an allowed-address list adds safety |
| **Short device code** | `hybridapi.sikkhaloy.com/dp/AB7K9XQ2MN` | 10 symbols | register with "Secret key" + "Also make a short device code", or "New secret key + short code" on a device |
| Long secret | `hybridapi.sikkhaloy.com/dp/<43 characters>` | 43 characters | only for a device whose server field is long enough; always accepted |

Short device code (Device_Push_Migration.sql item 8: nullable column `Hybrid_DevicePush_Device.ShortCodeHash binary(32)`; without it the option is not offered and everything else works):

- 10 symbols from `23456789ABCDEFGHJKMNPQRSTUVWXYZ` (31 symbols: no 0, O, 1, I, L), upper or lower case (about 50 bits), drawn by the CSPRNG without modulo bias. A device keypad only needs letters, digits and `/`.
- Used as `/dp/{code}/iclock/*` (path prefix) or in the `X-Device-Token` header, in the same place as the long secret; **both forms are accepted for the same device**. The device is found by its serial number first, so the code only has to be unique per device.
- Stored as SHA-256 over `dpshort|SERIAL|CODE` (salted with the serial number); compared in constant time together with the long secret; never logged. It is shown once (with the full "address to type" and a copy button), like the long secret.
- "New secret key" always replaces the long secret **and** drops the short code; "New secret key + short code" makes a new pair. So regenerating invalidates the old short code at once.
- Wrong guesses count against the caller's address exactly like a wrong long secret (`DevicePush:FailedPerMinutePerIp`, default 30 a minute, then 429 for everything from that address). There is no per-device lockout (it would let anybody who knows a serial number lock the device out). An attacker needs a registered serial number and about 2^49 guesses; use "allowed addresses" on a device for more safety, or the long secret.
### How the device PIN becomes a person, and why a punch says "person not found"

1. PIN (int, no leading zeros) -> `Student.DeviceID` and `Employee_Info.DeviceID` of **the device's school** (no status / year filter at this step). Nobody -> `Unmapped / PinUnknown` ("ID not found": the ID is on the device but not in Hybrid; enter it as the person's Device ID, then Process). Two people -> `Rejected / Ambiguous`.
2. The person is then looked up for attendance: **student** = `Student.Status = 'Active'` and a `StudentsClass` row in the school's current education year (`FaceAttendanceService.CurrentYearAsync`: the year whose date range holds today, else `IsActive = 1`, else the legacy `Status = 'True'` one); **staff** = `Employee_Info.Job_Status = 'Active'`. Failing this used to be stored as the bare `Rejected / PersonNotFound`; it now stores the cause: `StuInactive`, `StuOtherYear` (class only in another session), `StuNoClass`, `EmpInactive`, `PersonGone`. Rows stored earlier are re-diagnosed when the list is shown; Process re-evaluates them.
3. The desktop software uploads `Student.DeviceID` / `VW_Emp_Info.DeviceID` of the `VW_Attendance_Users` list (Active student with a class in ANY year where `Education_Year.IsActive = 1`; Active staff) with `SSR_SetUserInfo(user.DeviceID)`. So the PIN is the same key, but that list is wider than step 2, and the desktop PC copy can be older than the server.

Read-only helper for the office: `Hybrid\Database\Diagnose_DevicePush_PersonNotFound.sql` (set the school and the IDs).

### The current year, and why the records page was empty while the display had students (school 1263)

* Until this change `CurrentYearAsync` took `Education_Year.Status = 'True'` FIRST. Nothing in Hybrid maintains that legacy flag, so a school that moved to the next session kept last year's flag (1263: 2025 = 'True', 2026 = 'False', `IsActive` 0 on both). Result: (a) students admitted this year (class row only in 2026: IDs 47-52) were refused; (b) students with a class row in both years were applied, but the record got last year's `EducationYearID` / `StudentClassID` / `ClassID`.
* The online display joins `StudentsClass` of the signed-in session by student (it never looks at `Attendance_Record.EducationYearID`), so it showed them. The records page filtered `Attendance_Record.EducationYearID = session` and INNER JOINed the record's own `StudentClassID` / `ClassID`, so it said "no record".
* Now: the current year is the one whose date range holds today (then `IsActive`, then `Status = 'True'`, then the newest started year); the records page lists every record of a student who has a class in the signed-in session (the record's own year is a second way in, so old rows of that year still show; class 0 = every class) and joins the class LEFT so a missing class row never hides a record; the staff records page matches an empty employee type. The SMS class / roll lookup uses the same year.
* Rows already stamped with last year: `Hybrid\Database\Repair_DevicePush_WrongYear.sql` (preview first, `@Apply = 1` to repair).
### Same behaviour on all paths

* Same person lookup the desktop uses (device id). A PIN shared by a student and a staff member is `Rejected / Ambiguous`, never guessed.
* Same student / employee flags the desktop and auto absent use: `Is_Student_Attendance_Enable`, `Is_Employee_Attendance_Enable` (off = `Disabled` / `StudentOff` or `EmployeeOff`, kept, applied by Reprocess when switched on).
* The desktop switch `Is_Device_Attendance_Enable` ("ডিভাইস থেকে হাজিরা" in the attendance settings) is about the **desktop software** and is NOT read by the push path. A school can keep desktop attendance off (the desktop software then only
  manages users / cards / fingerprints) and still take attendance from pushed punches. The push path has its own switch per device: `Hybrid_DevicePush_Device.TakeAttendance` (default 1; edit the device on the Device push page;
  Device_Push_Migration.sql item 7). Off = `Disabled` / `DeviceOff`, kept in the log. Switching it back on re-evaluates the kept punches at once (and the **Reprocess** button does the same, also for rows stored before this switch existed);
  old punches only become attendance (SMS timeout window rule, no SMS / push outside it). Until item 7 is run the column is missing and every device takes attendance.
* Deleting a device (owning school only) removes the device row and frees its serial number for any school; the raw log rows stay (they carry `SchoolID`; device ids are never reused). Another school that tries to register a taken SN
  gets a neutral "registered to another school, the previous school must delete it" message (never which school).
* Same notice: the outcome's `FaceEvent` goes to `FaceAttendanceNotifier`. A punch that **waited** in the device (more than 5 minutes, the face path's `LateArrivedAfter`)
  is announced only while the school's SMS timeout window (`FaceSmsWindow.IsWithin`) is still open (then no push and no SMS); a live punch behaves exactly like a face punch.
  Past-date punches therefore update attendance and never send anything.
* Offline backfill: a device that was offline sends its backlog in one go; every line is stored, applied in time order, today's lines are applied too, nothing is lost.
* Auto absent: a school with an active push device whose own `TakeAttendance` switch is on is served by auto absent (like a face school) **whatever the desktop
  "Device attendance" toggle says** (`Is_Device_Attendance_Enable` no longer gates auto absent; the student / employee toggles still do). Push punches are NOT desktop
  activity: neither the attendance rows the push path wrote (`Hybrid_DevicePush_Log.RecordID`) nor a taking device that pushed count, so in AUTO mode only a desktop-software /
  raw device-log punch of today (or a push device whose switch is OFF but still pushes: the desktop reads it) switches auto absent off for the day.

### Stored punches: delete and process (`api/devicepush/admin/log/*`)

The recent list and the "stuck punches" card (punches with no attendance record: Unmapped, Future, Disabled, TooOld, Rejected) let the office clean up. Every statement is limited to the session's `SchoolID`; Admin and Sub-Admin need the page's menu route (same check as the other office endpoints).

| Endpoint | What it does |
|---|---|
| `GET log/stuck` | counts of stuck punches by result, reason and device (a deleted device = no device row left) |
| `POST log/delete` | delete chosen `LogIds` of this school; applied / duplicate / record-linked rows are skipped unless `IncludeApplied` (then only that log line goes) |
| `POST log/purge` | delete the stuck punches of this school, optional filters result / reason / device / deleted devices only; a filter naming Applied or Duplicate is refused; never a row with a `RecordID` |
| `POST log/process` | process chosen `LogIds` of this school (same decision as a new push) |

Attendance records are never deleted by any of them. Process (and the bulk "Reprocess") now also covers punches of a **deleted device**: the log row carries the school, so the PIN is looked up in that school and the normal rules apply (student / employee switch, `BackfillDays`, future check, duplicate guard, SMS time window, push first then SMS). The device's own switch and clock offset are gone, so such a punch counts as "takes attendance" and its stored school time is used as it is. A punch of an existing device whose attendance switch is off is not processed (switch it on, or delete it); a too old punch is never processed (delete it). `Rejected` punches (e.g. off day) are evaluated again too.
### Office page (`/attendance/device-push`, EN / BN)

One view, no inner page scrollbars on a desktop (checked at 1366x768 and 1920x1080 with a few devices); on a phone it stacks and the page scrolls normally.

* **Top bar:** title with the connection summary ("2 of 2 connected"), the server address / port / HTTPS as small copy chips, and buttons: New device (opens a form popup), What to type on the device, Serial-only way, Short code way, Clock and time zone, Help. The long instruction texts live only in these popups (Esc, backdrop click or the close button closes; focus stays inside; full screen on a phone).
* **Middle:** one compact card per device (name, SN and place, connected / mode / unmapped / attendance-off pills, last contact, last push, today, total, clock-skew hint with a one-click offset, edit / new secret / delete). Many devices: the row scrolls sideways (arrows, drag, swipe).
* **Bottom:** the recent punches as a horizontal slider of photo cards like the attendance display: photo (or the default avatar), status badge, 12-hour time, name (or "ID n"), device and the reason, delete and process icon buttons with a confirmation on the card. Filter chips: All / Applied / Stuck / Deleted device, with counts; bulk process / delete of stuck punches and the unmapped PIN list open as popups.
* The secret and short code are still shown once (popup with copy) and are cleared from the page when the popup closes.

* **Device cards** are roomy (green icon, name, connected / active badges, SN and place, then four labelled values: last contact, last punch, today, total). Times are never cut off: values wrap instead of ending in "...". Edit / new secret / delete are full-size icon buttons.
* **Marquee:** while the punch cards are wider than the strip, the strip moves slowly (40 px/s) right-to-left (left-to-right in an RTL page) in a seamless loop: a copy of the cards (built by `devicepush.js` from the same markup, outside what Blazor renders) sits behind the real ones, and a click on a copy's button is forwarded to the real card. It stops for the mouse over the strip, touch, drag, keyboard focus, an open confirmation or popup, a hidden tab and the pause button next to the filters; with `prefers-reduced-motion` it is only a scrollable row. Arrows, drag, wheel and keys still work. A filter change restarts it at the first card; the 30-second refresh keeps the card at the left edge where it was (no jump). Cards carry `@key` = log id.

`DevicePushRecentDto` also carries `PersonType`, `PersonId`, `PersonName`, `PhotoPath`. They are read-only and worked out at request time with two batch queries (students: `Student`; staff: `VW_Emp_Info`, both `WHERE SchoolID = session school`), at most the 60 newest punches. Names are never written to `Hybrid_DevicePush_Log`. `PhotoPath` is `/api/public/website/{school}/students|teachers/{id}/photo` (the same public photo route the attendance display uses; the page prepends the API base address) and is empty for an unknown ID or a deleted person. A punch that stored no person (an ID nobody had at that moment) is matched by its ID against the school's Student / Employee Device IDs now, only when exactly one person has it. `DevicePushRecentPageDto.PeopleReady` is true on a server that does all this: an older SyncApi leaves it out, and the page then shows "Names and photos need the server (SyncApi) to be updated" instead of silently showing only "ID n".

**Attendance outcome on the punch cards.** The badge in the photo corner is no longer "applied": for a punch that became attendance it shows what the attendance is - Present (green `#00a12a`), Late (amber `#ff8800`), Late Absent (orange `#ff4f29`), Absent (red `#cc0000`) - the same four outcomes and colours as the attendance display and the Face kiosk (Pre = P, Late = L, Late Abs = LA, everything else = A). `DevicePushRecentDto` carries `Status` (`Pre` / `Late` / `Late Abs` / `Abs`), `ScheduleId`, `ScheduleName` and `IsExit`; the page DTO carries `StatusReady` (an older server leaves it out, so the page falls back to the old result badges and shows an update hint). They are read-only and worked out at request time by two batch queries: the log row's `RecordID` (+ `UserType`) points at the exact `Attendance_Record` (students) or `Employee_Attendance_Record` (staff) row, limited to the school, joined with `Attendance_Schedule` for the name. Using the record id (not the person and day) is what makes a day with two schedules right: each punch shows the schedule of its own record. The status is the record's value now, so a later manual edit shows too. `IsExit` = the push stored the reason `Exit` (the Face flow's word); an exit punch keeps the record status and gets a small blue "Exit" tag (the kiosk shows its Exit tag the same way). Punches that did not become attendance (waiting / PersonNotFound / DeviceOff / TooOld / ...) and Duplicate taps keep their own result badges; a punch whose record was deleted since has no status and shows the plain result.

Card footer: the name centred, below it the device on the left and `Schedule: "name"` (BN `শিডিউল: "নাম"`) on the right.

Filters (like the Face attendance page): a schedule drop-down (every schedule seen in the loaded punches) and four horizontal check boxes with counts - Pre. / Late / Abs. / Late Abs. (BN: প্রে. / লেট / এবস. / লেট এবস.). They filter the applied punches; the chips All / Stuck / Deleted devices stay (the old "Applied" chip is only shown while the server cannot send statuses). Punches that are not applied have no schedule, so they stay visible with the status boxes and are hidden only while a single schedule is picked on the "All" chip. Any change of the filters restarts the marquee from the first card.
**In / Out on the cards.** Each punch card shows two small labelled chips on the photo: In (BN ইন) bottom-left and Out (BN আউট) bottom-right, 12-hour AM/PM. They come from the same attendance record as the status (`DevicePushRecentDto.InTime` / `OutTime`, `TimeSpan?`, read by the same batch queries): In = `EntryTime`; Out = `ExitTime` only when the record is really exited (`Is_OUT = 1`, the Face rule), otherwise the chip shows "—". 00:00 is treated as "no time". The values are the record's state now, so one record shows the same In / Out on its entry and exit punches. When a card has no record times (an older server, or the record was deleted) it keeps the old single punch-time chip.

**One card per attendance record.** An entry and the exit punch of the same person and schedule write the same record (`RecordID`), and the first version of the today tab listed every applied punch, so after the exit punches each person was counted twice (21 present became 42 `Pre.`). `scope=today` now keeps only the LATEST applied punch of each `(UserType, RecordID)` of the day (`LogID = MAX` per record, done in the SQL so the 200-row cap counts records, not punches); the card shows the record's In / Out chips and carries the Exit tag when that latest punch is the exit. A person with two schedules the same day has two records, so two cards. The page also keeps the latest punch of each person + schedule itself, so an older server that sends every punch still gives one card each. The tab count and the Pre. / Late / Abs. / Late Abs. boxes count these cards, i.e. unique records. The device card's `Punches today` / `Total punches` (Bangla `আজকের পাঞ্চ` / `মোট পাঞ্চ`) are raw punch counts of the device log (every received line, including stuck and duplicate taps) and are not people counts. The un-scoped list is unchanged (every punch).

**Today also lists records without a punch.** The log only knows device punches, so an Absent student made by the auto-absent run or the manual attendance screen (no log row) was never on the slider (confirmed: a record the log does not point at is missing from every list). With `scope=today` the server now also adds today's `Attendance_Record` / `Employee_Attendance_Record` rows of the school that no log row points at (`NOT EXISTS` on `Hybrid_DevicePush_Log.RecordID` + `UserType`, so a punched record is never shown twice), status Pre / Late / Late Abs / Abs only (Leave and Bunk are not shown), absent / late-absent first, at most 150 per table, read only. They are cards with `NoPunch = true`, a negative `LogId`, no device (the page shows the source instead: `Source` = `auto` for a device row without an entry time, `manual` for `IsFromDevice = 0`, `face` for a Face record with an entry time), `In` / `Out` shown as a dash when there is no entry, the schedule label and the same name / photo lookup. They are merged by entry time and the ones without an entry time go last; the Abs. / Late Abs. boxes and the schedule list count them like any other card. An older server sends none of them (nothing changes); if the extra read fails, the punch cards are still sent and a warning is logged. Needs the SyncApi to be published.

**Tabs: today / stuck / deleted devices.** The slider shows only today's attendance (`scope=today`: `Result = Applied` and `SchoolTime` on today's school date; Duplicate taps are not shown) and has no delete button. Punches that are still waiting (the Stuck results: PersonNotFound / DeviceOff / TooOld / future / rejected) are on the second tab as a compact table (time, ID, name, device, reason in the page language, and per-row process + delete with an inline "sure?" confirm). A third tab appears while there are stuck punches of deleted devices. The bulk buttons live on those tabs (process all, delete all, delete those of deleted devices, grouped manager popup, unmapped IDs popup) and use the existing endpoints (`log/stuck`, `process`, `delete`, `purge`, `reprocess`). `GET api/devicepush/admin/recent` got an optional `scope` (`today` | `stuck`; anything else = the old list) and `take` is still capped at 200 per list. An older server ignores `scope`; the page filters the returned rows by result and date itself (so it still works, only the 200-row window is shared). On a desktop the stuck / deleted tab keeps the one-view page and only the table scrolls inside; the schedule drop-down, status boxes and the marquee exist only on the today tab.
## 5. Deploy and device setup

1. Run `Hybrid/Database/Device_Push_Migration.sql` (preview, then `@Apply = 1`) on EduHybrid, later on the live database. Optionally `Device_Push_Pages_Register.sql` for the menu.
2. Publish SyncApi + Web. Make SyncApi reachable from the school's network over HTTPS (a public name, a certificate). Optional config section `DevicePush`:
   `PublicUrl`, `AllowHttp`, `TrustForwardedProto`, `TimeZoneOffsetMinutes`, `TimeZoneUnit`, `MaxBodyBytes`, `MaxLinesPerPush`, `BackfillDays`, `FutureToleranceMinutes`, `IpPerMinute`, `DevicePerMinute`.
   Do not raise `Microsoft.AspNetCore` logging to Information in production unless you use the header mode.
3. In the page: register the device (serial number is on the device label / Menu > System Info). Copy the setup values.
4. On the device: Menu > Comm. > Cloud Server Setting (ADMS): server address and port from the page; HTTPS on if the model supports it; if the address field accepts
   a path, enter the URL with the secret. Otherwise choose "serial number only" for that device (and set the IP allow list if the school has a fixed address).
5. Give every student / teacher the device id that is enrolled on the device (Student / Employee "Device ID", as for the desktop software). Unknown ids appear in the
   unmapped list; fix the id, press Reprocess.
6. Device clock: set the time zone to the school's (GMT+6). If the device runs on UTC, enter the clock offset -360 in the page instead.

## 6. Risks

* A fixed-path device that cannot carry the secret is protected only by its serial number (+ optional IP list, HTTPS, throttling). A forged punch needs a valid SN **and** an enrolled PIN.
* Throttling is per server instance; several instances multiply the limits.
* One person using two devices, or a device and the tablet: the first punch of the schedule wins, later ones are `Duplicate` (same as face).
* Device without key state: entry / exit is decided by the schedule (like the face path), the device's in / out key is stored but ignored.
* The raw log grows by one row per punch (add PAGE compression later like `Face_Punch_Compress.sql` if needed; a retention job is not built).
* V2 PushAPI deployments keep working for schools whose devices still point at them; the same serial number must not be registered in both.

## 7. What could not be verified without a real device

* The exact handshake options each firmware accepts (`TransFlag`, `OPERLOGStamp=9999`, `ATTLOGStamp=None`, `Realtime`, `TransInterval`) and what the device does with them.
* The ATTLOG time format of every model / firmware (ISO `yyyy-MM-dd HH:mm:ss` is parsed, as in the V2 log; other formats are counted as bad lines, not guessed).
* Whether the device accepts a path prefix in its server address (token mode) and whether it does HTTPS with the school's certificate chain.
* Retry behaviour after a 403 / 429 / 500, and the stamp logic when the server answers `ATTLOGStamp=None` (the device may resend its whole history once; replay protection and `BackfillDays` bound the effect).
* Face / palm / card verify type codes beyond the stored value; live load with hundreds of devices.
* The office page was compiled (Web and Client build) and its layout measured in headless Edge with sample data (1366x768, 1920x1080, tablet and phone widths, EN and BN, every popup), but not yet opened in the real app or on a phone; its calls are the same ones `DevicePushCheck` exercises.
The simulated device client in `DevicePushCheck` speaks the protocol to the real controller, which proves the server side, not the device side.