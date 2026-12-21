# AShare Design System (`DESIGN.md`)

## 1. Visual World & Anti-AI-Slop Rules (`Operate` Mode)
- **Single clear hierarchy:** No neon gradients, glassmorphism blur gimmickry, floating blobs, multi-accent rainbows, or redundant icon-badge clutter.
- **Native respect:** Windows uses crisp WPF surfaces with native focus/hover/disabled states and keyboard navigation; Android uses Material 3 (`AShareTheme`) with edge-to-edge insets and `dynamic` / calm neutral surfaces.
- **Progressive disclosure:** Primary home screen shows only connection status, mode choice (**Second Screen** / **Control Phone**), and connect actions. Advanced settings (`Theme`, `Frame rate`, `Audio`, `Wireless debugging`, `Repair driver`) live inside **Settings** or collapsed expanders.

## 2. 60 : 30 : 10 Color Palette (4 Themes)
- **60% Background Canvas** (calm neutral):
  - Light: `#F4F7F7`
  - Dark: `#111616`
  - AMOLED black: `#000000`
- **30% Surface / Cards / Panels**:
  - Light: `#FFFFFF` (secondary `#EAF1F0`, border `#D3E0DF`)
  - Dark: `#1A2121` (secondary `#232C2C`, border `#2E3A3A`)
  - AMOLED black: `#0B0E0E` (secondary `#141919`, border `#222929`)
- **10% Accent (Teal — primary buttons, active states, live indicators ONLY)**:
  - Light: `#0D7A75` (on-accent `#FFFFFF`, hover `#0A6460`)
  - Dark / AMOLED: `#3FD0C7` (on-accent `#052A28`, hover `#5EE0D8`)
- **Semantic Text & Status**:
  - Light text: primary `#0F2D2C`, muted `#4A6261`
  - Dark / AMOLED text: primary `#E9F0F0`, muted `#9BB0AF`
  - Warning (e.g. public Wi-Fi): `#FFF8E7` / `#6E4B00` (Light), `#2A2210` / `#F2CE7A` (Dark/AMOLED)
  - Error: `#B3261E` (Light), `#F2B8B5` (Dark/AMOLED)

## 3. Golden Ratio ($\varphi \approx 1.618$) Typography & Spacing
- **Type Scale (Single clean sans family — Segoe UI Variable / system sans):**
  - Caption / Hint: `12` (`dp`/`sp` ~ `12`)
  - Body / Controls: `13`–`14`
  - Card Title: `21` (`13 × 1.618 ≈ 21`) on hero headers or `16`–`18` compact card subheaders
  - App Title: `34` (`21 × 1.618 ≈ 34`)
- **Spacing Rhythm:** `5 / 8 / 13 / 21 / 34` (`dp`/`px`) across margins, card padding (`21`), gaps (`13`), and compact element gaps (`8`).
- **Two-column / asymmetric balance (Golden Ratio):** Where a card pairs visual + controls (e.g., QR code + pairing info), reserve ~`38.2%` for the QR visual and ~`61.8%` for pairing details/actions.
