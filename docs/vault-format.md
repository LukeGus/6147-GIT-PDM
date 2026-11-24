# Vault format

What is inside the vault repo `frc6147/vault` besides CAD files, and the rules the add-in and portal follow when they read it. The seed lives in `vault-seed/content` and is pushed by `vault-seed/push-seed.sh`.

## Files at the top

| File | What |
|---|---|
| `.gitattributes` | Which files Git LFS stores and locks |
| `.gitignore` | SOLIDWORKS temp files Git never picks up |
| `README.txt` | One line for anyone who opens the folder |
| `.pdm/settings.json` | Team rules: subsystems, numbers, properties, lists, revisions |
| `.pdm/schema/settings.schema.json` | JSON Schema for `settings.json` |
| `.pdm/schema/meta.schema.json` | JSON Schema for meta files |
| `.pdm/meta/` | One meta file per CAD file (the data card in plain text) |

Every folder has a one-line `README.txt`, because Git does not keep empty folders.

## .gitattributes

Each CAD and export type is stored in LFS, never merged and lockable:

```
*.[sS][lL][dD][pP][rR][tT] filter=lfs diff=lfs merge=lfs -text lockable
```

Types: sldprt, sldasm, slddrw, slddrt, drwdot, prtdot, asmdot, sldmat, sldbomtbt, sldlfp, step, stp, iges, igs, x_t, x_b, stl, 3mf, dxf, dwg, pdf, png, jpg, glb, zip.

- Each letter is written as `[xX]`, so `Bracket.SLDPRT` and `bracket.sldprt` both match. Git patterns are case sensitive on the server, Windows file names are not.
- `lockable` makes Git LFS keep the file read-only until you hold its lock.
- `* text=auto` lets Git handle line endings for text files.
- `.pdm/**/*.json text eol=lf` keeps settings, schemas and meta files as plain text with LF line endings, the same on every PC and the server.

A new type means a new line in the same style, pushed by an admin. Files already in the vault are not converted by that; ask first.

### Read-only after a fresh clone

git-lfs only makes a file read-only when it changes between two commits. A new clone's first checkout has no "before" commit, so nothing is made read-only. Run this once after the clone (the add-in's setup does it):

```
git lfs post-checkout 0000000000000000000000000000000000000000 HEAD 1
```

After that the files stay read-only through `git lfs pull`, Get latest, lock and unlock. Tested in `vault-seed/test-vault.sh`.

## .gitignore

`~$*` (SOLIDWORKS lock files), `*.swbak`, `*.bak`, `Thumbs.db`, `desktop.ini`.

## Folders

```
Library\
  Hardware\  Electronics\
2027\
  Field\
  Robot\
    000 Robot\  DT Drivetrain\  IN Intake\
  Offseason\
```

One shared `Library` for parts every season uses, and one folder per season. The season folder name comes from `SEASON` in config. Subsystem folders are placeholders until G10. No Templates, Prototypes, Archive, COTS or KoP folder for now. G10 adds Templates and G11 can add COTS and KoP. The server hook still treats `Archive/` as read-only if it is ever added.

The first G4 push used an older layout (`00 Templates`, `01 Library`, `02 Field and KoP`, `2027 Robot`, `Prototypes`, `Offseason`, `Archive`). `vault-seed/migrate-per-year.sh` moved the vault to this one. It only removes the old README.txt files and stops if anything else is in those folders.

## .pdm/settings.json

Read by the add-in and the portal. Checked against `settings.schema.json`.

| Key | Type | What |
|---|---|---|
| `$schema` | text | `schema/settings.schema.json`, so editors can check the file |
| `schemaVersion` | number | Format version, now `1` |
| `team` | number | `6147` |
| `season` | number | `2027` |
| `swVersion` | number | The team's SOLIDWORKS major version (`2026`). The add-in warns when a file was saved in a newer one. |
| `subsystems` | list | `{ code, name, folder }`. Code is two capital letters. Folder is a vault path with `/`. |
| `numbering.format` | text | `{team}-{yy}-{sub}-{seq4}`, gives `6147-27-DT-0104` |
| `numbering.assemblyStep` | number | Assemblies take the next free multiple of this (`100` gives 0100, 0200) |
| `numbering.fileName` | text | `{number} {description}`, gives `6147-27-DT-0104 Bracket.SLDPRT` |
| `numbering.reserveDays` | number | A number goes back if no file uses it after this many days (`7`) |
| `properties` | list | The data card fields, see below |
| `lists` | object | Allowed values: `Process`, `Material`, `Vendor` (more lists may be added) |
| `revisions` | object | `scheme: "letters"`, `first: "A"`, `skip: [I, O, Q, S, X, Z]` |

### Properties

Each entry:

| Key | Values | What |
|---|---|---|
| `name` | text | SOLIDWORKS custom property name, for example `Vendor PN` |
| `type` | `text`, `list`, `number` | How the data card shows it |
| `list` | list name | Only for `type: list`, must be a key in `lists` |
| `level` | `file`, `configuration` | File level property or per configuration |
| `appliesTo` | `part`, `assembly`, `drawing` | Which kinds of file have it |
| `filledBy` | `user`, `addin` | `addin` means the add-in fills it (Number, Designer, Subsystem, Revision, State) |
| `requiredAtCheckIn` | true or false | Check in is blocked while it is empty |
| `requiredAtRelease` | true or false | Release is blocked while it is empty |
| `requiredForReleaseProcess` | Process name, optional | Release needs this field for each configuration that uses this process |

The data card has Number, Description, Material, Designer, Subsystem, Process, Vendor, Vendor PN, Finish, Revision, State and Notes.
Vendor and Vendor PN are required at release when the process is COTS.

### Revisions

Letters from `first`, skipping the ones in `skip`: A, B, C, D, E, F, G, H, J, K, L, M, N, P, R, T, U, V, W, Y. After Y comes AA, AB, and so on with the same skips.

### Checks the schema cannot do

The add-in and portal also check these, and so does `vault-seed/test-seed.sh`:
- Subsystem codes, subsystem folders and property names are unique (property names ignoring case).
- Every `list` named by a property exists in `lists`.
- `revisions.first` is not in `revisions.skip`.
- Every subsystem folder exists in the vault.

## .pdm/meta files

One JSON file per part, assembly and drawing, at `.pdm/meta/<vault path>.json`. Written by the add-in at every check-in, never by hand. Checked against `meta.schema.json`.

Example: `.pdm/meta/2027/Robot/DT Drivetrain/6147-27-DT-0104 Bracket.SLDPRT.json`

```json
{
  "schemaVersion": 1,
  "path": "2027/Robot/DT Drivetrain/6147-27-DT-0104 Bracket.SLDPRT",
  "number": "6147-27-DT-0104",
  "kind": "part",
  "swVersion": 2026,
  "properties": { "Number": "6147-27-DT-0104", "Description": "Bracket", "Designer": "Cayden" },
  "configurations": [
    { "name": "Default", "properties": { "Material": "6061-T6", "Process": "CNC router" }, "mass": 0.084, "material": "6061-T6" }
  ],
  "references": [],
  "mass": 0.084,
  "material": "6061-T6"
}
```

| Key | Type | What |
|---|---|---|
| `schemaVersion` | number | `1` |
| `path` | text | The CAD file's vault path with `/`. Must match where the meta file is. |
| `number` | text or null | Part number, `null` if it has none yet |
| `kind` | `part`, `assembly`, `drawing` | Must match the extension (`.sldprt`, `.sldasm`, `.slddrw`, any case) |
| `swVersion` | number | SOLIDWORKS major version it was last saved in |
| `properties` | object | File level properties, name to text value |
| `configurations` | list | `{ name, properties, mass?, material? }`. Empty for drawings. |
| `references` | list | `{ path, configuration?, quantity? }`. Children of an assembly with quantity, or the model a drawing shows (no quantity). |
| `mass` | number | Kilograms, when known |
| `material` | text | When known |

Property values are always text, the way SOLIDWORKS stores them. The property's `type` in settings says how to check it.

## Schemas

- JSON Schema draft 2020-12. `$id`s are `urn:frc6147:pdm:settings:1` and `urn:frc6147:pdm:meta:1`.
- Unknown keys are refused. A new key means a new `schemaVersion` and a new schema in the same change.
- The add-in and portal validate with JsonSchema.Net (G5, G7). `vault-seed/test-seed.sh` uses ajv-cli with `--strict=true --strict-required=false` (that lint refuses `required` inside `if`, `then` and `not`, which the spec allows).
- Good and bad examples for tests are in `vault-seed/tests/`.

## Changing the seed

- Edit files in `vault-seed/content`. `@SEASON@` in folder names and text becomes `SEASON` from config. `team`, `season` and `numbering.format` in settings come from `TEAM_NUMBER`, `SEASON` and `PART_NUMBER_FORMAT`.
- Run `bash vault-seed/test-seed.sh`, then `bash vault-seed/push-seed.sh`.
- `push-seed.sh` only adds files the vault does not have. It never changes or deletes a file that is there, and lists files that differ from the seed.
- To push a changed seed file on purpose: `bash vault-seed/push-seed.sh --replace "README.txt" ".gitattributes"`. Only the named seed files change.
- To remove a folder from the vault: delete it from `vault-seed/content`, then `bash vault-seed/remove-folders.sh "Library/COTS"`. It only removes folders that hold nothing but README.txt files.
- README.txt lines are short plain sentences with no commas (`test-seed.sh` checks).
