---
name: হাজিরা — ZKTeco Attendance
description: Calm office register for a standalone WinForms attendance client.
colors:
  primary: "#1B5C48"
  forest-deep: "#124032"
  forest-tint: "#D6E6DE"
  paper: "#E8EEEC"
  surface: "#F8FBFA"
  ink: "#162420"
  ink-soft: "#2E443E"
  line: "#BCCCC6"
  header-ink: "#ECF4F0"
  row-alt: "#F0F6F3"
  selection: "#C4DCD2"
  connected: "#166E4E"
  connecting: "#8A6212"
  connecting-wash: "#F4E8CC"
  disconnected: "#5C4E34"
  disconnected-wash: "#ECE6D8"
  error: "#8C2424"
  error-wash: "#F6E4E2"
typography:
  headline:
    fontFamily: "Nirmala UI, Nirmala Text, Noto Sans Bengali, Vrinda, sans-serif"
    fontSize: "16pt"
    fontWeight: 700
  title:
    fontFamily: "Nirmala UI, Nirmala Text, Noto Sans Bengali, Vrinda, sans-serif"
    fontSize: "10pt"
    fontWeight: 700
  body:
    fontFamily: "Nirmala UI, Nirmala Text, Noto Sans Bengali, Vrinda, sans-serif"
    fontSize: "10pt"
    fontWeight: 400
  label:
    fontFamily: "Nirmala UI, Nirmala Text, Noto Sans Bengali, Vrinda, sans-serif"
    fontSize: "9pt"
    fontWeight: 400
rounded:
  none: "0px"
  pill: "14px"
spacing:
  caption-gap: "4px"
  inset: "20px"
  group-gap: "12px"
  button-pad-x: "12px"
  cell-pad-x: "8px"
  field-height: "28px"
  button-height: "32px"
  pill-height: "28px"
  header-row: "64px"
  settings-row: "88px"
  work-row: "72px"
  footer-row: "40px"
  grid-header: "36px"
  grid-row: "32px"
  error-banner: "44px"
components:
  button-primary:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.header-ink}"
    typography: "{typography.title}"
    rounded: "{rounded.none}"
    padding: "0 12px"
    height: "{spacing.button-height}"
  button-primary-hover:
    backgroundColor: "{colors.forest-deep}"
    textColor: "{colors.header-ink}"
  button-secondary:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    typography: "{typography.title}"
    rounded: "{rounded.none}"
    padding: "0 12px"
    height: "{spacing.button-height}"
  button-secondary-hover:
    backgroundColor: "{colors.forest-tint}"
    textColor: "{colors.ink}"
  field:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    typography: "{typography.body}"
    rounded: "{rounded.none}"
    height: "{spacing.field-height}"
  caption:
    textColor: "{colors.ink-soft}"
    typography: "{typography.label}"
  status-pill-connected:
    backgroundColor: "{colors.forest-tint}"
    textColor: "{colors.connected}"
    typography: "{typography.title}"
    rounded: "{rounded.pill}"
    height: "{spacing.pill-height}"
    width: "320px"
  status-pill-connecting:
    backgroundColor: "{colors.connecting-wash}"
    textColor: "{colors.connecting}"
    typography: "{typography.title}"
    rounded: "{rounded.pill}"
    height: "{spacing.pill-height}"
  status-pill-disconnected:
    backgroundColor: "{colors.disconnected-wash}"
    textColor: "{colors.disconnected}"
    typography: "{typography.title}"
    rounded: "{rounded.pill}"
    height: "{spacing.pill-height}"
  status-pill-error:
    backgroundColor: "{colors.error-wash}"
    textColor: "{colors.error}"
    typography: "{typography.title}"
    rounded: "{rounded.pill}"
    height: "{spacing.pill-height}"
  grid-header:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.header-ink}"
    typography: "{typography.title}"
    height: "{spacing.grid-header}"
    padding: "0 8px"
  grid-row:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    typography: "{typography.body}"
    height: "{spacing.grid-row}"
    padding: "0 8px"
  grid-row-alt:
    backgroundColor: "{colors.row-alt}"
    textColor: "{colors.ink}"
  grid-row-selected:
    backgroundColor: "{colors.selection}"
    textColor: "{colors.ink}"
  header-bar:
    backgroundColor: "{colors.forest-deep}"
    textColor: "{colors.header-ink}"
    height: "{spacing.header-row}"
    padding: "12px 20px"
  error-banner:
    backgroundColor: "{colors.error-wash}"
    textColor: "{colors.error}"
    typography: "{typography.body}"
    height: "{spacing.error-banner}"
    padding: "6px 12px"
---

# Design System: হাজিরা — ZKTeco Attendance

## Overview

**Creative North Star: "The Office Attendance Register"**

This is a Windows WinForms operate surface for school office staff. The window reads as a paper register: connection state in the header, device settings on a raised strip, then today's punches. Density stays office-tight. Controls are labeled in Bengali and English. The look is calm and flat, with one forest accent for the primary action, the selected date filter, and the table header.

The shipping code is `StandaloneZkAttendance/Ui/OfficeTheme.cs`, `StandaloneZkAttendance/Ui/StatusPill.cs`, and `StandaloneZkAttendance/MainForm.cs`. Tokens below are the `Color.FromArgb` and font values those files actually apply. There is no web stylesheet in this world.

**Key Characteristics:**
- Cool paper ground with deep ink text and one forest accent
- Nirmala UI at 16pt / 10pt / 9pt
- Flat panels, square fields and buttons, one pill-shaped status control
- Bilingual captions on every field and action
- Empty and error copy sit in the punch-table area

## Colors

Cool green-gray office paper, deep ink, and a single forest family, with amber and red reserved for connection and failure.

### Primary
- **Forest** (#1B5C48): Primary buttons, the selected Today / All dates filter, and DataGridView column headers. Hover and press go to Forest Deep.
- **Forest Deep** (#124032): Header bar fill and primary-button hover/press.
- **Forest Tint** (#D6E6DE): Header subtitle, secondary-button hover/press, and the connected status-pill fill.

### Neutral
- **Cool Paper** (#E8EEEC): Form, root, work bar, and grid-host ground.
- **Office Surface** (#F8FBFA): Settings bar, footer, fields, secondary buttons, grid body, and empty-state fill.
- **Deep Ink** (#162420): Body text, field text, and secondary-button labels.
- **Soft Ink** (#2E443E): Captions, device info, empty-state copy, and footer.
- **Hairline** (#BCCCC6): Field borders, secondary-button borders, and grid lines.
- **Header Ink** (#ECF4F0): Title and labels on Forest and Forest Deep.
- **Alt Row** (#F0F6F3): Alternating grid rows.
- **Selection Wash** (#C4DCD2): Selected grid row.

### Status
- **Connected Green** (#166E4E): Connected pill text and 8px status dot.
- **Connecting Amber** (#8A6212): Connecting pill text and dot.
- **Connecting Wash** (#F4E8CC): Connecting pill fill. Defined on the pill, not in `OfficeTheme`.
- **Disconnected Brown** (#5C4E34): Disconnected pill text and dot.
- **Disconnected Wash** (#ECE6D8): Disconnected pill fill. Defined on the pill, not in `OfficeTheme`.
- **Error Red** (#8C2424): Error pill text, error banner text, and empty-state error copy.
- **Error Wash** (#F6E4E2): Error pill fill and error banner fill.

### Named Rules
**The One Forest Rule.** Forest is the only action accent. Amber and red appear only as connection or error state.

**The Status Wash Rule.** Pill fills stay pale; pill text and the 8px dot carry the state color.

## Typography

**Display Font:** Nirmala UI (with Nirmala Text, Noto Sans Bengali, Vrinda, then GenericSansSerif)
**Body Font:** Nirmala UI (same fallback stack)
**Label Font:** Nirmala UI (same fallback stack)

**Character:** One Bengali-capable UI face at four roles. Weight and size do the hierarchy; there is no second family.

### Hierarchy
- **Headline** (Bold, 16pt): Window title হাজিরা on the header bar.
- **Title** (Bold, 10pt): Buttons, status pill, and grid column headers.
- **Body** (Regular, 10pt): Form default, fields, grid cells, empty-state copy, and error banner.
- **Label** (Regular, 9pt): Field captions, header subtitle, device info, and footer.

### Named Rules
**The Nirmala Rule.** Every control uses the OfficeTheme font stack. Do not introduce a second UI family.

**The Bilingual Label Rule.** Field captions and action labels carry Bengali and English together, as the built window does.

## Layout

The window is a five-row `TableLayoutPanel`: header 64px, settings 88px, work 72px, punch table fill, footer 40px. Default size is 1360×760; minimum is 1320×680. Horizontal inset is 20px on header, settings, work, grid host, and footer.

Settings and work rows are non-wrapping `FlowLayoutPanel`s. Field groups are 56px tall with a 9pt caption at y=0 and a 28px field at y=20, 12px between groups. Buttons are 32px tall with 12px horizontal padding. Header padding is 20×12; settings 20×12; work 20×10×20×8; grid host 20×0×20×8; footer label inset 20×10.

The punch table fills the remaining height. Grid header is 36px; rows are 32px; cell padding is 8px horizontal. The status pill is 28px tall and 320px wide in the header, anchored top-right with a 20px inset.

There are no breakpoints. The window is a fixed desktop register that grows with the form.

## Elevation & Depth

The system is flat. No control sets a shadow. Depth comes from tonal bands: Forest Deep header, Office Surface settings and footer, Cool Paper work bar and grid-host margins, Office Surface table.

### Named Rules
**The Flat-By-Default Rule.** Surfaces stay flat at rest and in hover. State is shown with fill, border, and the status pill, not with lift.

## Shapes

Fields, buttons, panels, and the grid are square. `BorderStyle.FixedSingle` on fields and a 1px Hairline border on secondary buttons are the only strokes. The status pill is the exception: a 14px corner radius on a 28px-tall control, which reads as a capsule, plus an 8px filled status dot.

### Named Rules
**The Square Office Rule.** Interactive chrome stays square. Only the status pill uses a radius.

## Components

Office controls are flat, labeled, and compact. Hover darkens or tints; there is no motion curve in the build.

### Buttons
- **Shape:** Square (0px), 32px tall, auto width, 12px horizontal padding, Bold 10pt, hand cursor.
- **Primary:** Forest fill, Header Ink label, no border. Hover and press Forest Deep. Used for সংযোগ / Connect. The selected date filter uses the same fill.
- **Secondary:** Office Surface fill, Deep Ink label, 1px Hairline border. Hover and press Forest Tint. Used for Disconnect, download, export, and the unselected date filter.
- **Disabled:** WinForms default disabled chrome; the theme does not restyle it.

### Inputs / Fields
- **Style:** 28px tall, Office Surface fill, Deep Ink text, Regular 10pt, `FixedSingle` border, square.
- **Caption:** Soft Ink, Regular 9pt, 4px below the caption before the field.
- **Focus:** Native WinForms focus; no custom glow.
- **Locked:** IP, Port, and Comm Key disable while connected.

### Status Pill
- **Style:** 28×320 capsule, 14px radius, Bold 10pt, 8px dot at x=10, caption from x=24 with end ellipsis.
- **Connected:** Forest Tint fill, Connected Green text and dot.
- **Connecting:** Connecting Wash fill, Connecting Amber text and dot.
- **Disconnected:** Disconnected Wash fill, Disconnected Brown text and dot.
- **Error:** Error Wash fill, Error Red text and dot.

### Punch Table
- **Header:** Forest fill, Header Ink, Bold 10pt, 36px, 8px horizontal padding, no header border.
- **Rows:** Office Surface / Alt Row, Deep Ink, Regular 10pt, 32px, horizontal grid lines in Hairline, no row headers, no outer border.
- **Selection:** Selection Wash fill, Deep Ink text, full row.
- **Empty:** Centered Body copy on Office Surface. Soft Ink for ordinary empty; Error Red when the empty area is carrying an error.

### Error Banner
- **Style:** 44px bar, Error Wash fill, Error Red Body text, 12×6 padding, docked to the bottom of the grid host when rows are already visible. When the table is empty, the same message replaces the empty-state copy.

### Header and Footer
- **Header:** Forest Deep, 64px. Headline হাজিরা in Header Ink; subtitle “ZKTeco Attendance · স্কুল অফিস” in Forest Tint Label; status pill on the right.
- **Footer:** Office Surface, 40px, Soft Ink Label, left aligned.

## Do's and Don'ts

### Do:
- **Do** take colors from `OfficeTheme` and the two pill washes in `StatusPill`.
- **Do** set Nirmala UI (or the documented fallback stack) on every control.
- **Do** label every field and action in Bengali and English.
- **Do** keep the header Forest Deep, settings and footer on Office Surface, and the work ground on Cool Paper.
- **Do** use Forest for the primary action, the selected date filter, and table headers.
- **Do** show connection state in the header pill with wash fill, state-colored text, and the 8px dot.
- **Do** keep fields 28px, buttons 32px, grid rows 32px, and the page inset 20px.

### Don't:
- **Don't** ship a default gray WinForms toolbar or unlabeled fields.
- **Don't** add drop shadows, decorative cards, or a second action accent.
- **Don't** round buttons, fields, or panels; radius belongs to the status pill.
- **Don't** use amber or red as a button fill; those hues are status only.
- **Don't** invent a web CSS theme for this desktop window; the source of truth is the WinForms theme code.
