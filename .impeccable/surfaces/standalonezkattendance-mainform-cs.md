---
version: 1
slug: "standalonezkattendance-mainform-cs"
primary_target: "StandaloneZkAttendance/MainForm.cs"
related_targets: []
---

# StandaloneZkAttendance main window

Mode: Operate. School office staff connect to the ZKTeco device and read punches.

## Direction contract

THESIS: The window is an office attendance register: connection state first, then device settings, then today's punches. It refuses a default gray WinForms toolbar of unlabeled fields.

OWN-WORLD: Cool paper ground, deep ink text, one forest accent for the primary action and connected state. Nirmala UI throughout. Flat office panels, no decorative cards.

STORY: Staff see whether the device is connected, confirm IP / port / Comm Key, pull or watch punches, search, and export.

FIRST VIEWPORT: Top bar with হাজিরা and a status pill. Below it a settings row: Device IP, Port, Comm Key, Connect, Disconnect. Then a work row: search, Today / All dates, Download today, Download all, Export. The punch table fills the rest. Empty and error states sit in that table area.

FORM: Brief-pinned calm office look. Operate product UI. Code-led. No concept-seed: the brief already pinned the office register.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance.
