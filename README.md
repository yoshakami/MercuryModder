# MercuryModder
Lets you mod your fridge in a much easier way.

This tool works with the assumption that you have two copies of your game - a clean one and a "dirty" (modded one). It uses the clean copy as a template to produce files which are then written over the "dirty" version.
You probably want to check out [the guide](./GUIDE.md) for basic usage with custom charts. Other parts are not really documented (aside from whatever information shows up under `--help`) but you can contact me on discord if you encounter any issues with those.

Big thanks to everyone in that one Discord server for all the help when writing and debugging this and numerous other things.

# MercuryModder — all fixes bundle (2026-12-30)

One combined patch against `szymex73/MercuryModder` HEAD `eb9e915`
("feat: rework how folders are handled"). It merges all 12 previously
sent fixes (export LINQ Append, warnings-skip, per-diff audio,
awb-exists, persist-ids, export preflight, fullwidth slug, README slug
note, export inferno try/catch, waveform-ext name, trackids,
offline-genre) — several of those patch files had corrupt hunk counts,
so their changes were re-implemented directly in source — plus audit
items 15-28 below. 21 files, ~+2288/-734 lines.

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

## Audit items 15-28, per Yosh's decisions
15. Duplicate IDs: first pass before writing anything; duplicate ID in
    song_ids.toml errors naming the ID number and both keys. Also
    collisions with existing MPT UniqueIDs, negative/out-of-range IDs
    (valid 1-99999), duplicate inferno IDs (07001 vs 7001).
16. Dates: DateHelper now YYYYMMDDHH in UTC (was timezone-offset
    hours), long signatures, invalid/sentinel values (e.g. 9999123123)
    -> null instead of throwing. NOTE: old exported dates shift by
    the old offset bug; re-export to get correct dates.
17. Export/import EVERYTHING: extra.toml now carries copyright,
    hashtag, per-diff movie assets, purchase/WP cost/vip/gain/adapt
    times/name+explanation tags (base + inferno), collaboration,
    training level, ~~fridge~~ point cost, version_no, recommend,
    work_buffer, score_genre (raw), clear_norma_* per diff, all 11
    culture flags; meta.toml carries genre (respected on import).
    Plus a `raw_fields.toml` sidecar per song listing EVERY property
    of the MPT/UMT/UIT rows (this is where any "bingo" field lands —
    no bingo field exists in the code; if a row has one it's captured
    there and logged). raw_fields.toml is informational; import uses
    the typed extra.toml fields.
18. Export per-diff audio hole — DECISION: N=H=E cue -> track.wav;
    otherwise track-normal/hard/expert.wav each; inferno gets
    track-inferno.wav whenever the other files wouldn't provide its
    cue (always in per-diff mode; in single mode iff cue differs).
    Inferno-only compares against the expert cue (modify's fallback).
    Inferno is never left without audio.
19. Difficulty 0-15.96 inclusive allowed (all diffs incl. inferno);
    outside/NaN/Infinity = problem. Warnings only 14.67-14.96
    (crashes without modded exe) and 15.67-15.96 (janked without).
    Missing N/H/E dummy level 0.1; inferno dummy level 0 hides.
20. First pass validates all toml/game assets (duplicates, missing
    difficulty in [[difficulties]] = crash before writing, unknown
    recommend paths, ini patchability, zero songs) and throws one
    list before pass 2 writes anything. Empty string instead of null
    throughout MPT/UMT/UIT. Case-insensitive difficulty names;
    missing designer keeps chart designer.
21. Discovery: "ignored <path>: <reason>" messages (DECISION: message,
    not silent, not fatal) for folders not under a genre/Inferno,
    unknown .mer names, unknown .sat difficulty. Case-insensitive
    genre/Inferno matching; song folders may contain subfolders;
    duplicate chart slots (normal.mer+0.mer, duplicate .sat diff) =
    error; meta.toml honoured for .sat; preview falls back to chart.
22. One bad folder: all first-pass errors collected and thrown before
    writing (good songs not silently half-injected). Zero songs =
    error. --insert-first preserves ID order. Corrupt jacket =
    problem, not NRE. Jacket resized to 256x256 in modify.
23. DefaultEngine.ini: error on startup if MaxBinds=31 /
    NumBinders=16 / NumLoaders=16 patterns absent (already-patched
    41/19 also errors — pristine suggest data expected).
24. AudioSwap NEVER deletes .hca files anymore. Also cue Length
    updated, real channels/sampleRate, track count preserved,
    MER_BGM_V74.awb exists = error up front + CreateNew. Same
    exists-guard for voiceadd MER_VOICE_MOD.awb.
25. TableDiff/Patch: enum-byte + Name/Enum via EnumValue, removed
    fields reported, unsupported fields warned+listed, unknown TOML
    keys error naming the key, numeric casts range-checked,
    AssignArray index fixed, path separator fixed, patch order
    delete->insert->patch (moved rows work). Remainder: struct/object
    fields still unsupported (warned); row reordering not expressible.
26. ACB: only output-neutral/locale fixes — ordinal cue-name sort
    (matches CRI bytewise; can differ from fr-FR order), duplicate
    cue/AWB checks, dictionaries updated after adds, checked id
    narrowing, clear named errors instead of NRE, NumSlots from
    imported ACB. Left exactly as-is: 0x40C offset, 172-byte work
    buffer, 20-byte prefix (changing them would change output ACB).
    Audit 13 (loop flag semantics) untouched.
27. Texture2D: exactly 256x256 enforced (no mip assumption confirmed),
    CopyTo result checked, reader size validation, uasset+uexp
    written via temp files then moved. 512 jackets are resized to
    256 by modify before this.
28. AudioHelper inverted File.Exists fixed; GetBuffer zero-padding
    UNTOUCHED per Yosh. HcaTrack duration from NumSamples, checked
    casts. UAssetExtensions invariant culture + TryGetValue false on
    unconvertible. FString UTF-16 negative sizes. DiVEwall:
    display-only 2-decimal difficulties (13.75 stays) + TSV escaping;
    version/verAdded from --version/extra instead of hardcoded.
    RecommendStore missing key = empty. IDStore sorted save +
    duplicate detection. --print-modified: no leading slash, jacket
    .uexp listed. BPM stays a string; double-digit difficulties are
    plain floats in export meta and modify tables (no truncation).

## Questions / confirm on first build
- Tomlet deserializing byte/uint/ulong/long extra fields.
- Entry.ClearThreshold assignable (set 0f on dummies).
- SKBitmap.Resize + SKSamplingOptions API shape in your SkiaSharp.
- Whether already-patched ini (41/19) should really be an error (23).
- raw_fields.toml sidecar: keep, or fold bingo/unknowns into typed
  fields once we see a real row containing them?
