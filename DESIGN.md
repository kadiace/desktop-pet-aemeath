# Aemeath Companion Design System

## 1. Atmosphere & Identity

Aemeath is a warm pixel-art desktop ghost: playful and expressive without
looking like a generic game launcher. Its signature is a deep-plum desktop
overlay framed by sakura-pink pixels and sparse digital-cyan glints. Settings
remain calm, readable, and native to Windows while previews preserve the crisp
sprite language.

## 2. Color

`UI/PixelPalette.cs` is the executable source of truth. New WPF surfaces use
its frozen brushes rather than declaring local colors.

| Role | Token | Value | Usage |
| --- | --- | --- | --- |
| Ink / outline | `OutlineDark` | `#241928` | Pixel outlines, deepest surface |
| Surface / base | `BasePlum` | `#231829` | Overlay and header background |
| Surface / panel | `PanelPlum` | `#312138` | Cards, buttons, bubbles |
| Surface / track | `TrackPlum` | `#3E2A45` | Recessed controls and disabled fills |
| Border / default | `PlumBorder` | `#684858` | Neutral pixel edges and dividers |
| Accent / strong | `BerryRose` | `#A04068` | Selected fills and active controls |
| Accent / mid | `PinkMid` | `#E888A8` | Progress and secondary emphasis |
| Accent / primary | `SakuraPink` | `#F0A0B8` | Labels and active affordances |
| Text / warm | `BlushLight` | `#FFD0E0` | Secondary text and highlights |
| Text / primary | `CreamWhite` | `#FFF4F6` | Primary text on plum surfaces |
| Text / muted | `Lavender` | `#B0B0D8` | Metadata and quiet labels |
| Accent / digital | `GhostCyan` | `#88E8E8` | Live state and focus affordances |
| Accent / glint | `CyanGlint` | `#D0FFFF` | Hover/focus glints only |

System settings pages use `SystemColors` for their primary background and text,
especially in High Contrast. PixelPalette colors are reserved for branded
headers, previews, and state accents. Selection uses a tonal fill plus a check
or explicit label, never an accent-only side border.

## 3. Typography

### Font stack

- Primary: bundled Pretendard, falling back to Segoe UI.
- Mono: not used in the current product surface.

### Scale

| Level | Size | Weight | Usage |
| --- | --- | --- | --- |
| Window title | 18 DIP | Bold | Settings and major headings |
| Section title | 14 DIP | Bold | Group headings |
| Body | 14 DIP | Normal | Controls and descriptions |
| Body large | 18 DIP | Normal | Large-text preference |
| Compact label | 10-12 DIP | Medium/Bold | Overlay labels and metadata |

Body text is never rendered below 14 DIP in the settings window. Existing
compact overlay labels remain an intentional pixel-art exception.

## 4. Spacing & Layout

All spacing derives from a 4 DIP unit.

| Token | Value | Usage |
| --- | --- | --- |
| `space-1` | 4 DIP | Icon/label and compact row gaps |
| `space-2` | 8 DIP | Control spacing and compact padding |
| `space-3` | 12 DIP | Settings panel inset |
| `space-4` | 16 DIP | Group separation |
| `space-5` | 20 DIP | Window header horizontal inset |
| `space-6` | 24 DIP | Major section break |

The personal-settings window is a 640 by 680 DIP maximum desktop sheet,
clamped to the work area. The outer tabs own horizontal navigation; each page
owns its vertical scroll. Character settings use a keyed subpanel selector so
only one dense collection or preference group is presented at a time.

## 5. Components

### Personal settings shell

- **Structure**: branded header, native `TabControl`, one vertical
  `ScrollViewer` per page.
- **States**: native default, hover, pressed, focus, disabled.
- **Accessibility**: standard WPF controls, logical tab order, Escape closes;
  High Contrast switches to system colors.
- **Layout**: shell with one scroll owner per tab.

### Character section selector

- **Structure**: labelled `ComboBox` controlling one keyed content panel.
- **States**: native default, hover, open, selected, focus, disabled.
- **Accessibility**: an explicit automation name describes the selected
  settings group; keyboard arrows switch groups.
- **Motion**: no decorative transition; content swaps immediately to preserve
  keyboard focus predictability.
- **Layout**: stack followed by a single content host.

### Character action row

- **Structure**: standard Buttons for pet, wave, summon, and play.
- **States**: default, hover, pressed, focus, disabled; the companion and
  dialogue provide the visible success state.
- **Accessibility**: action-specific automation names; Enter and Space work
  through the native button contract.
- **Motion**: same-frame WPF press feedback, then one companion reaction.
- **Layout**: wrapping horizontal cluster.

### Labeled preference control

- **Structure**: title, optional value text, control, plain-language hint.
- **Variants**: slider, check box, text input, choice.
- **States**: default, focus, disabled, validation error.
- **Accessibility**: label and automation name repeat the preference purpose;
  values are announced by the native control.
- **Layout**: vertical stack with `space-2` gaps and `space-4` separation.

### Pose thumbnail

- **Structure**: native Button containing a nearest-neighbor first-frame image
  and pose name, plus a separate favourite CheckBox.
- **States**: default, hover, pressed, focus, selected, favourite, unavailable.
- **Accessibility**: pose name and source pack are included in the automation
  name; favourite is a separately reachable control.
- **Motion**: no autoplay in the gallery. Activation explicitly restarts the
  chosen pose.
- **Layout**: wrapping thumbnail grid; favourites sort first.

### Character dialogue bubble

- **Structure**: non-activating click-through window with plum panel, blush
  pixel frame, and wrapped Pretendard text.
- **States**: hidden, visible, expiring; music UI suppresses it to avoid overlap.
- **Accessibility**: dialogue is also reflected by the settings action label;
  the overlay never steals focus.
- **Motion**: short opacity fade only; reduced-motion uses the same static
  placement without positional motion.
- **Layout**: auto placement above the companion with a side fallback.

## 6. Motion & Interaction

| Type | Duration | Usage |
| --- | --- | --- |
| Micro | 100-150 ms | Native button/toggle acknowledgement |
| Standard | 200-250 ms | Dialogue opacity enter/exit |
| Character reaction | 1.6-2.4 s | Explicit pet/wave/play pose |

- Spatial character movement remains interruptible and is governed by the
  controller tick, never queued WPF animations.
- Continuous sliders track input directly. Save/apply happens in the same
  interaction without a success toast.
- Every automatic greeting changes dialogue only. It never changes a PLATFORM
  pose, starts a drag, or overrides music/user mode choices.
- Reduced motion removes decorative transform motion but keeps state text and
  opacity feedback.

## 7. Depth & Surface

The strategy is mixed but constrained by surface type:

- Desktop overlays use stepped pixel borders and tonal plum layers, with no
  generic rounded-card shadow.
- Native settings content uses system elevation and control chrome.
- Branded settings headers and previews use square corners and one-pixel/DIP
  plum, blush, and rose layers.
- No coloured accent side border marks selection or focus.

## 8. Accessibility Constraints & Accepted Debt

### Constraints

- Target WCAG 2.2 AA contrast where WPF/system rendering permits.
- Every settings control is keyboard reachable and has a descriptive
  `AutomationProperties.Name` when visible text is insufficient.
- High Contrast uses system background/text and native controls.
- Large-text mode raises settings body text from 14 to 18 DIP without clipping.
- User packs never execute code and never load remote resources; only bounded,
  validated local JSON and GIF entries are accepted.
- Long nicknames, pack names, and pose names wrap or trim without horizontal
  scrolling of primary settings content.

### Accepted debt

| Item | Location | Why accepted | Owner / Exit |
| --- | --- | --- | --- |
| Custom-rendered music transport controls have no automation peers | Existing music bubble and mini player | Pre-existing surface outside this character-settings scope | Add dedicated WPF automation peers in a player accessibility task |
