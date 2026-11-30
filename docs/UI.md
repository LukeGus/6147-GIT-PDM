# UI guide

How the portal and the SOLIDWORKS add-in look and talk. Both follow this page. If something is not covered here, pick the plainest option and add it here.

## 1. Feel
- Calm and plain, like a well made tool. Think GitHub or Linear, not a marketing site.
- Flat surfaces and thin borders. No gradients, glows, glass, blur, big shadows, emoji, illustrations, decorative shapes, hero sections or animated flourishes.
- One accent color: Tonkabots yellow. Everything else is warm grey.
- Dark mode is the default. Light mode is there for bright shops and people who like it.
- Every screen has one obvious main action. A new student should know what to do on day one.

## 2. Tokens
All values live in one file: `portal/web/src/styles/tokens.css`. The add-in (G7) copies the same values into one XAML resource file. No one-off colors, sizes or spacing anywhere else.

### Colors
Greys are tinted slightly warm, toward the yellow. Contrast is the WCAG ratio, checked with a script on 2026-11-22. Body text needs 4.5, large text, icons and borders of inputs need 3.

| Token | Dark | Light | Used for | Contrast (dark / light) |
|---|---|---|---|---|
| `--bg` | `#1A1917` | `#F7F6F2` | Page behind everything | |
| `--surface` | `#22211E` | `#FFFFFF` | Cards, tables, top bar, dialogs | |
| `--raised` | `#2B2A26` | `#F0EEE8` | Hover rows, selected rows, code blocks | |
| `--border` | `#3A3934` | `#DEDBD2` | Lines between things (not inputs) | |
| `--border-strong` | `#76746C` | `#8E8B82` | Input and button borders | 3.44 / 3.41 on surface |
| `--text` | `#EEEDE8` | `#212122` | Body text | 13.73 / 16.09 on surface |
| `--muted` | `#A3A19A` | `#62605A` | Labels, times, help text | 6.23 / 6.29 on surface |
| `--accent` | `#FFD105` | `#FFD105` | Fills only: main buttons, active tab bar, focus ring (dark), status marks | 11.02 on dark surface |
| `--on-accent` | `#212122` | `#212122` | Text and icons on a yellow fill | 11.01 |
| `--accent-hover` | `#E8BD00` | `#E8BD00` | Main button hover | |
| `--link` | `#FFD105` | `#8A6500` | Links and the "yours" status icon | 11.02 / 5.33 |
| `--focus` | `#FFD105` | `#A57A00` | Focus ring, 2px | 11.02 / 3.90 |
| `--danger` | `#F2716B` | `#C2261F` | Errors, destructive buttons, "checked out by someone else" | 5.64 / 5.85 |
| `--success` | `#5CC97B` | `#1E7A3A` | Released, made, saved | 7.74 / 5.38 |
| `--warning` | `#F59E4C` | `#B05A00` | Out of date, revising, old check outs | 7.57 / 4.87 |
| `--info` | `#6AA8F0` | `#1F5FB8` | Modified, notes | 6.50 / 6.20 |

Rules:
- Yellow is a fill, never body text on a light background. In light mode links use `--link` (dark amber).
- Text on yellow is always `--on-accent`.
- Status colors never stand alone: always with an icon and a word.

### Spacing
4px grid. Only these: `--s1` 4px, `--s2` 8px, `--s3` 12px, `--s4` 16px, `--s5` 24px, `--s6` 32px.

### Radius
One value: `--radius` 6px. Round things (avatars, the status dot) use 50%.

### Type
- Sans: Inter (variable), falling back to the system font. Mono: JetBrains Mono. Both are served by the portal itself, no font CDN (the server has no internet).
- Five sizes only: `--t1` 12px (small labels), `--t2` 14px (body, tables), `--t3` 16px (inputs on phones, section titles), `--t4` 20px (page titles), `--t5` 24px (a part number shown big).
- Weights: 400 normal, 600 for titles and buttons. Nothing else.
- Part numbers are always in mono (`<PartNumber>` in the portal) so they line up and scan.

### Size and touch
- Buttons, inputs and rows you can tap are at least 36px high on a mouse and 44px on a touch screen.
- Content is at most 1200px wide on big screens. Tables scroll sideways inside their card on phones, the page never does.

## 3. Icons
- Lucide only (`lucide-react` in the portal, the same SVG paths in the add-in).
- 16px, stroke 1.75, `currentColor`. 20px only in the top bar on phones.
- Every icon has a text label next to it or a tooltip (`title` and `aria-label`). Icon only buttons always have both.

## 4. Status
The same icon, color and words in the portal and the add-in.

| Status | Icon (Lucide) | Color | Words |
|---|---|---|---|
| Checked out by you | `pencil` | `--link` | "Checked out by you" |
| Checked out by someone else | `lock` | `--danger` | "Cayden has this checked out" |
| Out of date (add-in) | `cloud-download` | `--warning` | "Newer version on the server" |
| Modified (add-in) | `file-pen` | `--info` | "Changed, not checked in" |
| Work in progress | `circle-dashed` | `--muted` | "Work in progress" |
| Released | `badge-check` | `--success` | "Released, rev B" |
| Revising | `rotate-ccw` | `--warning` | "Being revised by Cayden" |
| Deleted | `trash-2` | `--muted` | "Deleted" |
| Made (shop) | `check` | `--success` | "Made" |

## 5. Components
Built once in `portal/web/src/ui/` and reused. Do not make a new kind of button or table on a page.

| Component | Notes |
|---|---|
| Button | Kinds: `primary` (yellow fill, one per screen), `secondary` (border), `ghost` (no border, for toolbars), `danger` (red border, red fill only in a confirm dialog). Says exactly what it does: "Check in 3 files", "Get part number", "Break check out". Never "Submit", "OK" or "Yes". |
| Input, Select | Label above, help or error text below. 16px text on phones so iOS does not zoom. |
| Table | Header row in `--muted` `--t1`, rows with a bottom border, hover `--raised`. Whole row is a link when it opens something. |
| Badge, StatusBadge | Small, `--t1`, icon plus word. |
| Tabs | Underline style, active tab has a 2px yellow bar. Arrow keys move between tabs. |
| Dialog | Title, plain text, buttons on the right: cancel first, action last. Esc and the X close it. Focus goes in and comes back. |
| Toast | Bottom right (bottom on phones), 5 seconds, can be closed. For "Saved" and errors from a background action. |
| EmptyState | Icon, one line saying why it is empty, one line saying what to do. |
| Skeleton | Grey blocks the shape of the content while loading. Never a blank page, never a spinner on its own for a whole page. |
| PartNumber | Mono, with a copy button where it helps. |
| Time | Plain words ("3 hours ago", "since Tuesday"), the full date in a tooltip. |
| DropZone | Dashed box with one line on what to drop and a "Pick files" button. The file input stays real for keyboards. Border turns yellow while files are over it. |
| Menu | One "More" button for the less used actions of a screen. Items are buttons with an icon and words, danger items are red. Arrow keys move, Esc and a click outside close it. |

## 6. Words
- Short, friendly, plain. Write like you are telling a teammate.
- Say "check out" and "check in". Never "lock", "commit", "push", "repo", "LFS" or "merge" in text students see. Admin pages may say "Git" when they must.
- Who, what and when: "Cayden has this checked out since Tuesday", "Sam released rev B 2 hours ago".
- Errors say what happened and what to do: "Could not reach the server. Check your internet connection, then try again."
- Destructive actions confirm in a dialog that names the thing: "Break Cayden's check out of 6147-27-DT-0104 Bracket? Cayden loses changes they have not checked in."
- No em dashes or en dashes. Use a period, a comma or "to" ("A to Z").
- Numbers: "3 files", not "3 file(s)".

## 6b. Layout
- Top bar: logo, search, messages (bell with a count), a small Downloads button for the add-in, the theme switch, who you are and Sign out.
- Left sidebar on wide screens, grouped: **My work** (Home, Check in with your check out count, New file), **Vault** (Browse, Search, Done, Materials), **Team** (Who has what, Activity, Deleted, Admin for admins). On phones the sidebar is the menu under the top bar.
- Browse opens on the season's Robot subsystems as tiles, then the other folders. Folder pages have the whole vault as a tree on the left and a List or Grid switch. List is the default.
- A file page has one main action for the state the file is in: **Check out** when it is free, **Check in** when you have it, **Ask to check in** when someone else has it. The rest is under **More**.

## 7. Behaviour
- Keyboard: `/` jumps to search, `Esc` closes search, menus and dialogs, Enter opens the selected result, arrow keys move in lists and tabs. Focus is always visible.
- Lists always have an empty state and a loading skeleton.
- Live: the portal listens for server events and updates lists without a reload.
- Speed: every page is usable in under 1 second on the tailnet. The 3D viewer loads only on the file page.
- Respect "reduce motion": no transitions longer than 150ms, none at all with reduced motion.

## 8. Add-in (the 6147 tab in SOLIDWORKS)
The same tokens, icons, status table and words as the portal, made to sit next to SOLIDWORKS's own panels.
- Tokens: `addin/Pdm.AddIn/Ui/Theme.cs` holds the same values as `tokens.css` (same names). Styles are in `Theme.xaml`, the layout in `Pane.xaml`. No other colors anywhere.
- Light or dark follows SOLIDWORKS's own theme: Light and Medium light get the light tokens, Medium and Dark get the dark ones. It changes live when the student changes the SOLIDWORKS theme.
- Font: Segoe UI at 12 px, the size SOLIDWORKS uses for its panels (Inter is not installed on team PCs). Part numbers use Cascadia Mono or Consolas. Titles 14 px.
- Compact sizes: tree rows 24 px, buttons and inputs 28 px. SOLIDWORKS is used with a mouse, and its own rows are this size.
- Icons: Lucide paths from the same pinned `lucide-react`, made by `addin/Pdm.AddIn/Icons/make-icons.mjs` into `Icons.g.cs`. 16 px, stroke 1.75.
- Tab icon: the team logo (`portal/web/public/logo.png`).
- One primary (yellow) button per screen: Sign in, Set up vault, Create, Check in N files, or the action in a question.
- Progress shows in place under the toolbar with words ("Downloading 12 of 40 files"); the pane never freezes.
- Messages show under the toolbar with an icon and a colored border: success closes after 5 seconds, errors and warnings stay until closed. A warning can carry its fix as a button ("Get latest").
- Questions asked while the student works in a model (Check out?, a part from outside the vault) use a small plain window with cancel first and the action last. Questions asked in the pane (include children, undo check out) show inside the pane.

### Status in the add-in
Section 4 applies. The add-in also shows:

| Status | Icon (Lucide) | Color | Words |
|---|---|---|---|
| Up to date | `circle-dashed` | `--muted` | "Up to date" |
| New file | `file-plus` | `--info` | "New, not checked in" |
| Checked out by you and changed | `pencil` | `--link` | "Checked out by you, changed" |
| Waiting to check in (offline) | `clock` | `--info` | "Waiting to check in" |
| Not downloaded (folder not picked) | `cloud` | `--muted` | "Not downloaded" |
| Deleted on the server | `trash-2` | `--muted` | "Deleted on the server" |

Files, Library and Done use a tab row. The Files tab has New file, Check in and search. Selected file actions sit with file details. Get latest, Downloads, Deleted files and Sign out sit with connection status. The file tree shows seasons, short subsystem labels, and names. Parts keep their numbers in Details.

Folders show a plain folder icon, or the icon of the most important status inside them (checked out by you, waiting, new, changed, newer version), with a tooltip that counts the files to look at.

Screenshots (`docs/screenshots/g7`, made from the real pane with sample files): [main dark](screenshots/g7/main-dark.png), [main light](screenshots/g7/main-light.png), [progress](screenshots/g7/progress-dark.png), [check in](screenshots/g7/checkin-dark.png), [check in light](screenshots/g7/checkin-light.png), [released](screenshots/g7/released-light.png), [sign in](screenshots/g7/signin-dark.png), [setup](screenshots/g7/setup-dark.png), [setup progress](screenshots/g7/setup-progress-dark.png).
