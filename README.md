# MercuryModder
Lets you mod your fridge in a much easier way.

This tool works with the assumption that you have two copies of your game - a clean one and a "dirty" (modded one). It uses the clean copy as a template to produce files which are then written over the "dirty" version.
You probably want to check out [the guide](./GUIDE.md) for basic usage with custom charts. Other parts are not really documented (aside from whatever information shows up under `--help`) but you can contact me on discord if you encounter any issues with those.

Big thanks to everyone in that one Discord server for all the help when writing and debugging this and numerous other things.

# Yosh fork — all fixes done (2026-12-31)

This fork contains every fix from the MercuryModder audit rounds,
checked against the git log rather than the old bundle README.

- Upstream base: `szymex73/MercuryModder` at `eb9e915`
  ("feat: rework how folders are handled").
- Fork HEAD checked: `yoshakami/MercuryModder` at `4ff9410`
  ("bingo unlock").
- Fix commits on top of upstream:
  - `a514474` — "bouquet of fixes" (all-fixes bundle + export-everything)
  - `daaa7b6` — "round 2 patch fix"
  - `4ff9410` — "bingo unlock"
- Size versus upstream, excluding README and the `.patch` files kept in
  the repo root: 20 source files plus `.gitignore`, +2307/-737 lines.
- The fixes are already in this fork's source. Do not apply
  `mercurymodder-all-fixes.patch`, `Export everything fix.patch`, or
  `Export round 2 fix.patch` again on top of it; those files are kept
  as the record of how the changes arrived.


## Behaviour changes to know before running it

- Delete the old `custom_tracks` export folder before re-exporting, or
  every song can look like a slug collision with its previous export.
- Re-export to get correct dates. Old exports carry the old
  timezone-offset date bug.
- Genre indexes 7 and 8 are real folders now: `Invalid7` and
  `Invalid8`. Export, check and modify all know them, so songs whose
  `ScoreGenre` is 7 are no longer silently ignored on re-import.
  `prepare` creates `Invalid7`.
- A song with only some difficulties exports the difficulties that
  exist instead of losing the whole song. Only a song with no chart
  files at all is skipped. Modify fills missing Normal/Hard/Expert
  gaps with dummy charts; a missing Inferno stays hidden.
- A chart whose audio cue is missing from the cue sheet no longer
  loses the song. Export warns, naming the cue, keeps the
  charts/metadata/jacket, and leaves `track.wav` for you to supply.
- Unlock tags are raw integers in `extra.toml`, not the `SongTag`
  enum. Builds contain tag values the enum does not declare (for
  example 40022 and 40025), and serializing those as enum values used
  to lose the song.
- Validation happens in a first pass before writing. Duplicate IDs,
  missing required difficulty entries, unknown recommend paths, an
  unpatchable `DefaultEngine.ini`, corrupt jackets and zero songs are
  reported together before pass 2 writes anything.
- `DefaultEngine.ini` patching expects the pristine patterns
  (`MaxBinds=31`, `NumBinders=16`, `NumLoaders=16`) and errors if they
  are absent, including on an already-patched ini.
- AudioSwap never deletes user `.hca` files.
- Jackets are resized to 256x256 in modify; Texture2D writing enforces
  exactly 256x256.
- Difficulty range is 0 to 15.96 inclusive. Values from 14.67 to
  14.96 warn because they crash without a modded exe; values from
  15.67 to 15.96 warn because they display badly without one.
- BPM stays a string, and double-digit difficulties stay plain floats
  in export metadata and modify tables, with no truncation.

## Song folder names (slugs) and full-width characters

When exporting, each song's folder name (its "slug") is derived from the song title. Characters that are illegal in Windows file names are not dropped or replaced with `_`; they are converted to their full-width equivalents, so the title stays readable and different titles keep different folders:

| In title | In folder name |
|---|---|
| `<` | `＜` |
| `>` | `＞` |
| `:` | `：` |
| `"` | `＂` |
| `/` | `／` |
| `\` | `＼` |
| `\|` | `｜` |
| `?` | `？` |
| `*` | `＊` |

Spaces become `_`. So a song titled e.g. `A/B: C?` exports into a folder named `A／B：_C？` — those are full-width characters, not the ASCII ones, even though they look similar.

Please don't rename these folders to "fix" the characters, and be careful when typing or copy-pasting paths in a terminal: the folder name is how the song is identified in `song_ids.toml`, so renaming it (or replacing a full-width character with its ASCII lookalike) makes the tool treat it as a different song. If you do rename a song folder on purpose, update its key in `song_ids.toml` to match.

Duplicate titles no longer collide: a taken slug gets `_<id>` appended,
so both songs export and neither overwrites the other's `song_ids.toml`
entry. An empty slug falls back to the song ID instead of writing into
the genre root.

## Initial fixes

1. Export LINQ `Append()` results were discarded, losing Inferno and
   unlock tags. Difficulties are assigned properly, tags are added,
   and all 10 tag slots are kept.
2. Warning-only songs are no longer silently skipped by modify.
   Missing Normal/Hard/Expert charts use dummy level 0.1 so the song
   can launch, jackets auto-resize to 256x256, and an empty designer
   warns but still adds the song.
3. Per-difficulty audio is validated: unknown track files error
   clearly, referenced cues must exist, and `track-inferno.wav` is
   accepted for Inferno-only folders. One shared `track.wav` can serve
   every difficulty, with per-difficulty files overriding it.
4. An existing output AWB is an error up front instead of silent
   truncation/corruption on re-run; output is created with
   `CreateNew`. The same exists-guard covers voiceadd's
   `MER_VOICE_MOD.awb`.
5. Song IDs are all assigned first, in deterministic sorted discovery
   order, and `song_ids.toml` is saved once immediately after
   assignment, so a later failure does not lose the assignments.
6. Export preflight checks the `.mer` files exist before writing,
   skips untouched songs with a clear message, and fixes jacket
   truncation.
7. Windows-illegal slug characters map to full-width lookalikes (see
   the table above); control characters become `_`, and reserved
   Windows names get a trailing `_`.
8. Missing unlock rows skip that song instead of throwing, Inferno-only
   export runs inside try/catch, and IDs are saved in the catch blocks.
9. Waveform extension data is written as `WaveformExtensionDataTable`,
   not `WaveformExtensionData`, so the edits are no longer discarded.
10. Multi-track cues index `tracksBuf[i]` / `tracksBuf[i+1]` instead of
    always reporting the first track, so the headphone track no longer
    exports the speaker waveform.
11. `--offline` is passed through and indexes `GENRES_OFFLINE`, not the
    online `GENRES` list.

## Audit items 15-28, per Yosh's decisions

15. Duplicate IDs: first pass before writing anything; duplicate ID in
    `song_ids.toml` errors naming the ID number and both keys. Also
    collisions with existing MPT UniqueIDs, negative/out-of-range IDs
    (valid 1-99999), and duplicate inferno IDs (07001 vs 7001).
16. Dates: `DateHelper` now uses YYYYMMDDHH in UTC (was
    timezone-offset hours), long signatures, and invalid/sentinel
    values (e.g. 9999123123) become null instead of throwing.
17. Export/import EVERYTHING: `extra.toml` now carries copyright,
    hashtag, per-diff movie assets, purchase/WP cost/vip/gain/adapt
    times, name+explanation tags (base + inferno), collaboration,
    training level, ~~fridge~~ point cost, version_no, recommend,
    work_buffer, score_genre (raw), clear_norma_* per diff, and all 11
    culture flags; `meta.toml` carries genre, respected on import.
    Plus a `raw_fields.toml` sidecar per song listing EVERY property
    of the MPT/UMT/UIT rows. Any "bingo" field lands there and is
    logged; `raw_fields.toml` is informational, and import uses the
    typed `extra.toml` fields.
18. Export per-diff audio: one shared cue across Normal/Hard/Expert
    becomes `track.wav`; otherwise `track-normal.wav`,
    `track-hard.wav` and `track-expert.wav` are written per
    difficulty. Inferno gets `track-inferno.wav` whenever the other
    files would not provide its cue. Inferno is never exported
    without an audio file when its cue can be found.
19. Difficulty 0-15.96 inclusive allowed, all difficulties including
    Inferno; outside/NaN/Infinity is a problem. Warnings only for
    14.67-14.96 (crashes without modded exe) and 15.67-15.96 (janked
    without). Missing Normal/Hard/Expert dummy level is 0.1; Inferno
    dummy level 0 hides the Inferno.
20. First pass validates all toml/game assets — duplicates, missing
    difficulty in `[[difficulties]]`, unknown recommend paths, ini
    patchability, zero songs — and throws one list before pass 2
    writes anything. Empty string instead of null throughout
    MPT/UMT/UIT. Case-insensitive difficulty names; a missing designer
    keeps the chart designer.
21. Discovery prints `ignored <path>: <reason>` instead of silently
    ignoring folders not under a genre/Inferno, unknown `.mer` names,
    and unknown `.sat` difficulties. Case-insensitive genre/Inferno
    matching; song folders may contain subfolders; duplicate chart
    slots (`normal.mer` + `0.mer`, duplicate `.sat` difficulty) are an
    error; `meta.toml` is honoured for `.sat`; preview falls back to
    the chart.
22. One bad folder: all first-pass errors are collected and thrown
    before writing, so good songs are not silently half-injected.
    Zero songs is an error. `--insert-first` preserves ID order.
    Corrupt jacket is a problem, not a NullReferenceException. Jacket
    resized to 256x256 in modify.
23. `DefaultEngine.ini`: error on startup if the `MaxBinds=31` /
    `NumBinders=16` / `NumLoaders=16` patterns are absent.
24. AudioSwap NEVER deletes `.hca` files anymore. Cue Length is
    updated, real channels/sampleRate are used, track count is
    preserved, and an existing `MER_BGM_V74.awb` is an error up front.
25. TableDiff/Patch: enum-byte and Name/Enum via EnumValue, removed
    fields reported, unsupported fields warned and listed, unknown
    TOML keys error naming the key, numeric casts range-checked,
    AssignArray index fixed, path separator fixed, patch order
    delete -> insert -> patch so moved rows work. Struct/object fields
    remain unsupported but warned; row reordering is not expressible.
26. ACB: only output-neutral/locale fixes — ordinal cue-name sort
    (matches CRI bytewise; can differ from fr-FR order), duplicate
    cue/AWB checks, dictionaries updated after adds, checked ID
    narrowing, clear named errors instead of NullReferenceException,
    NumSlots from the imported ACB. Left exactly as-is: the 0x40C
    offset, 172-byte work buffer and 20-byte prefix, because changing
    them would change the output ACB.
27. Texture2D: exactly 256x256 enforced, CopyTo result checked, reader
    size validation, and the uasset+uexp pair written via temp files
    then moved, so a failure does not leave a half-written pair.
28. AudioHelper's inverted `File.Exists` fixed. HcaTrack duration from
    NumSamples, checked casts. UAssetExtensions invariant culture and
    TryGetValue returning false on unconvertible values. FString
    UTF-16 negative sizes handled. DiVEwall: display-only 2-decimal
    difficulties (13.75 stays) and TSV escaping; version/verAdded from
    `--version`/extra instead of hardcoded. RecommendStore missing key
    is empty. IDStore sorted save plus duplicate detection.
    `--print-modified`: no leading slash, jacket `.uexp` listed.

## Export-everything round (from the 351-song export log)

The first full export log had 35 errors: 18 slug collisions, 11 missing
`.mer` files and 6 NullReferenceExceptions in audio extraction. Fixes:

- Slug collisions: duplicate titles get `_<id>` appended and empty
  slugs fall back to the song ID (see the slug section above).
- Missing chart files: export the difficulties that exist; modify
  fills the gaps with dummies and a missing Inferno stays hidden.
- Missing audio cues: cue/track/bank/entry lookups are null-checked.
  Unresolvable audio warns and keeps the charts/metadata/jacket
  instead of losing the song.
- Genre 7: `Invalid7`/`Invalid8` added to export, check and modify, so
  all 351 songs exported under genre 7 are found again on re-import
  instead of being silently ignored.

## Round 2 (35 errors down to 11, then zero)

- Unlock tags stored as raw `int[]` instead of the `SongTag` enum, so
  undeclared values such as 40022 and 40025 serialize instead of
  losing the song.
- Partial export refined: present difficulties are tracked explicitly,
  audio is taken from whichever difficulties exist, and only a song
  with no chart files at all is skipped untouched.
- Missing cues return null with a warning naming the cue
  (`empty.ogg` and the 6269/6270/6274/6275/6278/6279 group), and the
  song still exports without `track.wav`.
- Audio extraction uses `ReadExactly`, so a short `Stream.Read` cannot
  silently produce a truncated WAV.

## Bingo unlock (`4ff9410`)

- Fixed the extra closing parenthesis left in the ten
  `MusicTagForUnlock0`-`MusicTagForUnlock9` entries in modify after
  the tags-as-ints change, so the unlock tags write correctly.
- This is about the unlock tag fields. A literal "bingo" row field, if
  a build has one, is still captured in `raw_fields.toml` and logged,
  with no typed import field yet.

## Intentionally untouched / still open

- AudioHelper `MemoryStream.GetBuffer()` zero-padding is UNTOUCHED per
  Yosh's decision, even though converted audio can carry trailing
  zero bytes.
- Audit item 10 (export/check swallowing failures and exiting 0) was
  not changed in these rounds.
- Audit item 13 (loop flag versus HCA loop data) is untouched.
- ACB magic constants (0x40C offset, 172-byte work buffer, 20-byte
  prefix) are left exactly as upstream wrote them.
- TableDiff/Patch struct/object fields remain unsupported, but are
  warned and listed instead of silently dropped; row reordering is
  not expressible.
- Whether an already-patched `DefaultEngine.ini` (41/19) should really
  be an error is still an open question; currently it errors and
  expects pristine suggest data.
- `raw_fields.toml` is informational. Whether to keep the sidecar or
  fold bingo/unknown fields into typed fields is open until a real row
  containing them is seen.
- 17 exported songs (6268-6283 plus 4027) still need `track.wav`
  supplied by hand before check/modify can pass for them.
