# AccessCity premium design system

Concrete tokens for **login and chrome** (tab bar, headers, sheets, empty states). Screens apply these; this file is the source of truth. Implementation lives in `AccessCity.App/constants/theme.ts`.

Premium here means **museum-quiet surfaces, one ink, one action**. It does **not** mean thin gray type, 11px captions, or faded placeholders. Blind and low-vision (BLV) readers get 48px targets, 17px body, and WCAG AA+ contrast on cream paper.

---

## Five references (2025–2026)

1. [Apple Human Interface Guidelines — Color](https://developer.apple.com/design/human-interface-guidelines/color) — one semantic accent, Liquid Glass on chrome only, contrast that survives Increase Contrast.
2. [Meet Liquid Glass (WWDC25)](https://developer.apple.com/videos/play/wwdc2025/219/) — iOS 26: glass for navigation, content stays opaque, Reduce Transparency / Reduce Motion honoured.
3. [Geist (Vercel)](https://vercel.com/geist/introduction) — near-white canvas, `#171717` ink CTA, 4px grid, shadow-as-hairline, 120–180ms motion.
4. [Linear](https://linear.app) — one accent, luminance stacking instead of drop shadows, type that never shouts (weight ~510–600).
5. [Things 3 (Cultured Code)](https://culturedcode.com/things/) — cream/cool paper, 95% neutral UI, empty states that are a sentence, not an illustration.

Also read (same grammar, not in the five): [Stripe](https://stripe.com), [Apple.com](https://www.apple.com), [Arc / Dia](https://browsercompany.substack.com/p/the-strategy-behind-dias-design), [Notion](https://www.notion.com), [Raycast](https://www.raycast.com).

---

## What those products actually do

| Source | Type | Spacing | Radius | Shadow | Color | Motion | Empty |
| --- | --- | --- | --- | --- | --- | --- | --- |
| **Linear** | Inter, 16/24 body, display tracking −0.02em, weights 400–600 (signature ~510) | 4px grid | 4–16px; sharp on data, round on floats | Almost none; 1px `rgba(white,0.08)` hairline; lift via background step | Near-black canvas in product; **one** indigo `#5E6AD2` | 150–200ms, ease-out | One line + one action |
| **Stripe** | Söhne, light 300–400, H1 32/1.2 | 4px (`4,8,12,16,24,32,48,64`) | 4–6px controls, 16px cards | Layered, blue-gray, low alpha (`0 3px 6px rgba(23,23,23,0.06)`) | White `#fff`, navy ink `#061b31`, one indigo CTA | 150ms `cubic-bezier(0.215, 0.61, 0.355, 1)` | Form-first; no mascot |
| **Apple.com** | SF Pro Display / Text, **body 17px / 1.47**, H 40/600, tracking tight | 8pt grid, huge tile padding | 0 on full-bleed tiles; **pill** on every CTA | **One** photo shadow; UI has none | White / parchment `#F5F5F7` / near-black `#1D1D1F`; **one** Action Blue `#0066CC` | Almost still; section = color change | Product is the image |
| **iOS 26 / HIG** | SF, Large Title 34, Title 28, Body 17, Footnote 13, Caption 12; **never** ultralight | 8pt, 44pt tap (we use **48**) | Concentric: `outer = inner + padding`; glass squircles on chrome | Glass refraction, not drop shadows | Semantic system colors; glass is **chrome only** | Springs; Reduce Motion flattens | System empty: title + button |
| **Arc / Dia** | Inter chrome; squircle 12–16px | Air, sidebar-first | 8 / 12 / 16 / pill | Soft `0 8px 32px rgba(0,0,0,0.08)` | Warm paper `#FDF3EC`, ink `#1A1A1F`, one coral | Fluid bars; **one** way to do a task | Familiar, not novel chrome |
| **Things 3** | System SF, 95% black/white/gray | 8–16px rows | ~18px Mac-window | Hairline `rgba(0,0,0,0.08)` | Cool paper `#F5F5F7`, ink `#1D1D1F`, **one** cobalt | Unfold, keep place | “Today is empty.” — no art |
| **Vercel / Geist** | Geist 400/500/600, copy 16, label 14, **no 11px UI** | 4px, section 64–192 | 6px in-app, 12px menus, 16px modal | `0 0 0 1px rgba(0,0,0,0.08)` + `0 2px 2px rgba(0,0,0,0.04)` | `#FFFFFF` / `#FAFAFA` / ink `#171717` | 120 / 180 / 280ms; `cubic-bezier(0.16, 1, 0.3, 1)` | Blank page + one CTA |
| **Notion** | Notion Sans / Inter, body 16/1.55, hero tracking −2px | 8 / 16 / 24 / 40 | 8px buttons, 16–24px cards | Soft, rare | White `#fff`, warm gray `#F6F5F4`, warm ink `#37352F`, one purple | Quiet | Empty page is the invitation |
| **Raycast** | Inter + `ss03`, 13–14px rows | 4px dense | 6–10px | **Zero** drop shadows; `#242728` hairline | Near-black product; one highlight | Instant palette | Hint text, not illustration |

**Shared 2025–2026 rule:** near-white (or parchment) floor, **one** ink, **one** accent used for meaning, type weights capped at 600, elevation from surface steps and 1px hairlines, motion under 200ms unless a sheet is moving. Decorative gradients, clipart, and rainbow chips are what these products stopped doing.

---

## AccessCity thesis

AccessCity is a **paper instrument**, not a travel brochure.

- **Floor:** warm cream paper (Things parchment + Arc warmth), never pure `#FFFFFF` and never a sky gradient.
- **Ink:** one warm black for type, icons, and the **only** filled CTA.
- **Accent:** one forest green, used for *accessible / go / success* meaning — never as a second CTA color, never as a fill behind a skyline.
- **Chrome:** floating, hairlined, slightly translucent paper (iOS 26 glass *idea*, opaque enough for BLV). Content under it stays solid cream.
- **Login:** name, two fields, one black button, one text link. No social-button row as the hero, no gradient pill, no city clipart.

---

## Tokens

Values below are canonical. `AppTheme` in `theme.ts` matches them.

### Color (hex)

Chrome uses **paper, ink, hairline**. Accent is semantic. Map tints exist so existing screens do not crash; **do not put them on login or tab chrome**.

| Token | Hex | Role | Contrast on paper `#F8F4EA` |
| --- | --- | --- | --- |
| `background` (paper) | `#F8F4EA` | Screen floor, login, tab root | — |
| `surface` | `#FFFDF8` | Cards, sheets, inputs | — |
| `surfaceSubtle` | `#F3EEE2` | Inset wells, icon wells | — |
| `surfaceMuted` | `#E9E2D4` | Disabled fills, chips | — |
| `border` | `#E6DCCE` | 1px hairline | ~1.2:1 (structure, not text) |
| `borderStrong` | `#C9BDAA` | Focused input, selected chip outline | ~1.6:1 |
| `text` / `ink` / `primary` | `#171510` | Body, titles, **the** CTA fill | **16.6:1 AAA** |
| `primaryDark` | `#0C0B09` | Pressed CTA | 18+:1 |
| `primarySoft` | `#EFE9DC` | Selected row wash | — |
| `primaryMuted` | `#C9BDAA` | Unused / decorative only | — |
| `textMuted` | `#4F4A42` | Subtitles, helper, tab labels | **8.0:1 AAA** |
| `textSubtle` | `#5A554C` | Placeholders, tertiary (still readable) | **6.7:1 AA+** |
| `textInverse` | `#FFFFFF` | Label on ink CTA | **18.2:1** on ink |
| `accent` | `#276338` | Accessible / success / “go” meaning | **6.5:1 AA** |
| `accentSoft` | `#E4F0E6` | Success wash | accent on it 6.1:1 |
| `warning` | `#8A5418` | Delay, caution **with a label** | **5.7:1 AA** |
| `warningSoft` | `#F8ECD8` | Warning wash | — |
| `danger` | `#A23A22` | Hazard, error **with a label** | **6.0:1 AA** |
| `dangerSoft` | `#F8E4DC` | Error wash | — |
| `success` | `#276338` | Same as accent (one chromatic) | 6.5:1 |
| `successSoft` | `#E4F0E6` | Same as accentSoft | — |
| `focusRing` | `rgba(23, 21, 16, 0.28)` | 3px ring outside controls | — |
| `overlay` | `rgba(23, 21, 16, 0.40)` | Modal dim | — |
| `shadow` | `#171510` | Shadow pigment (low opacity) | — |
| `chromeFill` | `rgba(255, 253, 248, 0.96)` | Tab bar / floating chrome | — |
| `chromeBorder` | `rgba(23, 21, 16, 0.10)` | Tab bar hairline | — |

**Map-only leftovers** (not chrome): `sky` `#D7E2E0`, `skySoft` `#F3F0E8`, `peach` `#C4A48C`, `peachSoft` `#F3EBE3`, `field` `#7A8B62`, `fieldSoft` `#EEF0E4`, `lake` `#E6EEE9`, `lavender` `#E4DFD8`, `butter` `#E8DDB8`. Do not use these on login.

### Type scale (px)

System sans only (SF on Apple, Roboto on Android, `system-ui` on web). **No Georgia display.** Weights stop at **600** (Linear/Vercel/Apple marketing). Body is **17px** (Apple), not 15.

| Token | Size | Line | Weight | Tracking | Use |
| --- | --- | --- | --- | --- | --- |
| `displayTitle` | 34 | 40 | 600 | −0.4 | Login / screen hero |
| `screenTitle` | 28 | 34 | 600 | −0.3 | Page titles |
| `headline` | 22 | 28 | 600 | −0.2 | Card heroes |
| `sectionTitle` | 18 | 24 | 600 | 0 | Section, empty title |
| `cardTitle` | 17 | 24 | 600 | 0 | List row title |
| `body` | 17 | 26 | 400 | 0 | Reading, subtitles |
| `button` | 17 | 22 | 600 | 0 | CTA label |
| `meta` | 14 | 20 | 500 | 0 | Secondary lines |
| `label` | 13 | 18 | 600 | 0.2 | Tab labels, field labels |
| `caption` | 13 | 18 | 500 | 0 | Smallest allowed UI text |

**Floor: 13px.** Apple Caption 2 is 11pt; we do not ship it. Compact tab labels stay on `label` (13), never 10px.

### Spacing (px)

4px base (Linear, Stripe, Geist). 8pt rhythm (HIG).

| Token | px | Use |
| --- | --- | --- |
| `xs` | 4 | Icon gap, hairline inset |
| `sm` | 8 | Tight stack, chip pad |
| `md` | 12 | Control inner, row gap |
| `lg` | 16 | Form gutter, card pad |
| `xl` | 24 | Login horizontal pad, section gap |
| `xxl` | 32 | Header → form |
| `xxxl` | 48 | Page sections, login footer |

### Radius (px)

Things/Arc squircles, not Stripe 4px developer-tool corners — but tighter than the old 22px bubbles. iOS 26 **concentricity:** `outerRadius = innerRadius + padding`.

| Token | px | Use |
| --- | --- | --- |
| `sm` | 8 | Chips, nested wells |
| `md` | 12 | Inputs, buttons, icon buttons |
| `lg` | 16 | Cards, sheets |
| `xl` | 20 | Floating chrome, login card if any |
| `pill` | 999 | Tab bar shell, selected tab |

Example: input `radius.md` 12 inside a card padded 16 → card `radius.lg` 16 is slightly tight; prefer card **20** (`xl`) so corners stay concentric: `12 + 8` padding, or `12 + 16 − 8` optical. Practical rule: **card = control + 8**.

### Layout (px)

| Token | px | Use |
| --- | --- | --- |
| `minTouchTarget` | **48** | Every tap target (HIG is 44; we stay above) |
| `controlHeight` | 48 | Icon buttons, back, text buttons |
| `inputHeight` | 52 | Text fields (≥48, 16px type, no iOS zoom) |
| `ctaHeight` | 52 | Primary login / save |
| `focusRingWidth` | 3 | Outside the control |
| `hairline` | 1 | Borders |
| `maxFormWidth` | 520 | Login column |
| `mobileFrameWidth` | 430 | Phone chrome |
| `maxContentWidth` | 1040 | Wide map shell |
| `adminContentWidth` | 1180 | Ops |

### Shadow

Premium 2026 products barely use them. We keep **two** lifts plus a hairline border — no colored CTA glow, no 30px marketing umbra.

| Token | Spec | Use |
| --- | --- | --- |
| Hairline | `1px solid #E6DCCE` (not a shadow) | Inputs, cards, tab bar |
| `shadow.card` | `0 8px 20px rgba(23,21,16,0.04)` | Resting cards |
| `shadow.floating` | `0 12px 28px rgba(23,21,16,0.08)` | Tab bar, sheets, login CTA **optional** — prefer none on the CTA |

Do **not** tint shadows with primary green or black at 0.25 opacity.

### Motion

| Token | Value | Use |
| --- | --- | --- |
| `durationFast` | 120ms | Hover, press, focus |
| `duration` | 180ms | Crossfade, tab, validation |
| `durationSlow` | 280ms | Sheet present |
| `easing` | `cubic-bezier(0.16, 1, 0.3, 1)` | Default (Geist ease-2) |
| `easingStandard` | `cubic-bezier(0.4, 0, 0.2, 1)` | Opacity only |
| `spring` | damping 18, stiffness 220 | iOS-like present (Reanimated) |

Honour **Reduce Motion**: replace springs with 180ms opacity. No infinite pulse, no parallax on login, no 800ms header slide.

### Empty states

Pattern from Things + Linear + Geist:

1. **No illustration.** No skyline PNG, no walking-together stock, no dashed map doodle.
2. **Title** = `sectionTitle` + `text` — one factual line (“No routes yet”).
3. **Body** = `body` + `textMuted` — one sentence of what to do.
4. **One** ink CTA, 48× min, `ctaHeight` 52. Optional text button under it, not a second fill.
5. Max width 360px, centered in the content column, not a full-bleed hero.

Copy voice: observational (“Today is empty.”), not cheerleading (“Let’s get exploring! 🚶”).

---

## Login

Keep **cream paper**. One **black** CTA. No clutter.

| Element | Spec |
| --- | --- |
| Canvas | `background` `#F8F4EA`, no gradient, no photo |
| Back | 48×48, `radius.md`, `surfaceSubtle`, ink chevron |
| Title | `displayTitle` “Welcome back” |
| Subtitle | `body` + `textMuted` — one line |
| Fields | `inputHeight` 52, `radius.md`, `surface`, 1px `border`, 17px body; placeholder `textSubtle` (still 6.7:1) |
| Primary | Flat `primary` fill, white `button` type, `ctaHeight` 52, `radius.md`. **No LinearGradient.** |
| Secondary | Text link in `text` 600, not a second fill |
| Social | Do not lead with three brand tiles. If OAuth stays, one “Continue with Apple” text button under the divider — not a logo row |
| Art | **No skyline, no city PNG, no CtrlV collage** |

---

## Chrome (tab bar, headers, sheets)

| Element | Spec |
| --- | --- |
| Tab shell | Pill, `chromeFill`, 1px `chromeBorder`, `shadow.floating`, `minHeight` 52, horizontal inset 16 |
| Tab item | Column, **48** min height, label `type.label` (13/18/600) — **not 10px** |
| Selected | Ink well 32×32, inverse icon; unselected `textMuted` |
| Headers | Type + optional one meta line. No `ScenicHeader` artwork keys (`city`, `walk`, …) |
| Sheets | `surface`, `radius.xl` 20 on top, hairline, `shadow.floating` |
| Glass | Translucency **only** on floating chrome, ≥0.96 opacity so BLV contrast holds. Content layer stays opaque paper. |

---

## Do

- Use cream paper `#F8F4EA` and ink `#171510` as the entire brand.
- Put **one** filled button on a view; make it ink.
- Set every control to **≥48px**.
- Set body to **17px / 26** and labels to **13px** on `textMuted` or darker.
- Separate layers with **1px hairlines** and a 4–8% luminance step (`paper` → `surface`).
- Animate 120–180ms; honour Reduce Motion.
- Write empty states as a title + one action.
- Keep accent `#276338` for accessible/success meaning (and pair with a word or icon).
- Draw focus as a **3px** ink ring (`focusRing`).

## Don’t

- Don’t use 11px / 12px gray captions, 10px tab labels, or `#9B9284`-class placeholders (those fail AA on cream).
- Don’t treat premium as low contrast. Muted text is still **≥4.5:1** (ours is ≥6.7:1).
- Don’t ship a second filled color (teal, peach, sky) as a CTA.
- Don’t gradient the login button. Don’t drop a 0.25 black glow under it.
- Don’t put skyline / walking-together / SaaS-dashboard clipart in chrome or auth.
- Don’t mix five radii and five shadows on one screen.
- Don’t use font-weight 700–800 for titles.
- Don’t put Liquid Glass on list rows, map cards, or the login form.
- Don’t pulse, bounce, or parallax the auth header.
- Don’t communicate hazard vs accessible by color alone.

---

## Files

| File | Role |
| --- | --- |
| `docs/DESIGN_PREMIUM.md` | This spec |
| `AccessCity.App/constants/theme.ts` | Tokens (`AppTheme`) |
| `AccessCity.App/constants/platformShadow.ts` | Native + web shadow helper (unchanged API) |

Screens (`login.tsx`, tab bar, map, assist, …) consume `AppTheme`. Restyling those files is a separate pass; until then they inherit these colors, type, radii, and shadows automatically.
