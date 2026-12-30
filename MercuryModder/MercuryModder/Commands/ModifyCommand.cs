using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using MercuryModder.Assets;
using MercuryModder.Helpers;
using SaturnData.Notation.Core;
using SaturnData.Notation.Serialization;
using SkiaSharp;
using SonicAudioLib.Archives;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Commands;

public class ModifyCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("modify", "Prepare assets to be replaced in game.")
        {
            new Option<DirectoryInfo>("--tracks") {
                Description = "Path to a directory with the custom tracks",
                Required = true,
            },
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Path to the game base directory (WindowsNoEditor)",
                Required = true
            },
            new Option<DirectoryInfo>("--output") {
                Description = "Where to output modified files",
                Required = true
            },
            new Option<bool>("--insert-first") {
                Description = "Whether to add the new tracks at the start of the list",
                Required = false
            },
            new Option<bool>("--print-modified") {
                Description = "Whether to print a list of files that will be modified",
                Required = false
            },
            new Option<int>("--start-id") {
                Description = "What ID to start counting from when adding tracks",
                DefaultValueFactory = _ => 7001,
                Required = false
            },
            new Option<bool>("--recommend") {
                Description = "Whether to mark all songs as recommended (including modified infernos)",
                Required = false
            },
            new Option<uint>("--version") {
                Description = "What game version to assign the songs to (defaults to Reverse)",
                DefaultValueFactory = _ => 5,
                Required = false
            },
            new Option<bool>("--offline") {
                Description = "Whether inject target is a Offline build (3.10.00)",
                Required = false
            },
        };

        cmd.SetAction(Command);

        return cmd;
    }

    // Used both as dir names and for genre indexing
    static string[] GENRES = new string[] { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC", "Invalid7", "Invalid8" };
    static string[] GENRES_OFFLINE = new string[] { "Anipop", "Touhou", "Variety", "Original", "TanoC" };

    const int MinSongId = 1;
    const int MaxSongId = 99999;

    public static void Command(ParseResult result)
    {
        DirectoryInfo trackDir = result.GetValue<DirectoryInfo>("--tracks");
        DirectoryInfo gameDir = result.GetValue<DirectoryInfo>("--gameDir");
        DirectoryInfo outputDir = result.GetValue<DirectoryInfo>("--output");
        bool insertFirst = result.GetValue<bool>("--insert-first");
        bool printModified = result.GetValue<bool>("--print-modified");
        int startId = result.GetValue<int>("--start-id");
        bool recommendAll = result.GetValue<bool>("--recommend");
        uint gameVersion = result.GetValue<uint>("--version");
        bool offline = result.GetValue<bool>("--offline");

        // ----------------------------------------------------------------
        // First pass: validate everything before writing anything.
        // All problems are collected and reported together; if there is
        // any problem the run aborts without writing output (warnings
        // are printed and do not stop a song from being included).
        // ----------------------------------------------------------------
        var firstPassErrors = new List<string>();

        // A pre-existing AWB means the output is not clean; re-running
        // into it would corrupt the archive. Error up front.
        var awbOutPath = $"{outputDir}/Mercury/Content/Sound/Bgm/MER_BGM_V73.awb";
        if (File.Exists(awbOutPath))
        {
            throw new Exception(
                $"{awbOutPath} already exists -- the output isn't clean. " +
                "Delete the previous output (or point --output somewhere empty) and run again.");
        }

        if (startId < MinSongId || startId > MaxSongId)
            firstPassErrors.Add($"--start-id {startId} is outside the valid ID range {MinSongId}-{MaxSongId}");

        var files = new List<String>();
        var musicTablePath = $"{gameDir}/Mercury/Content/Table/MusicParameterTable.uasset";
        if (!File.Exists(musicTablePath)) throw new Exception($"{musicTablePath} could not be accessed!");
        var musicTableAsset = new UAsset(musicTablePath, true, EngineVersion.VER_UE4_19);
        var musicParameterTable = musicTableAsset["MusicParameterTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/MusicParameterTable.uasset");
        files.Add("Mercury/Content/Table/MusicParameterTable.uexp");

        var unlockTablePath = $"{gameDir}/Mercury/Content/Table/UnlockMusicTable.uasset";
        if (!File.Exists(unlockTablePath)) throw new Exception($"{unlockTablePath} could not be accessed!");
        var unlockTableAsset = new UAsset(unlockTablePath, true, EngineVersion.VER_UE4_19);
        var unlockTable = unlockTableAsset["UnlockMusicTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/UnlockMusicTable.uasset");
        files.Add("Mercury/Content/Table/UnlockMusicTable.uexp");

        var infUnlockTablePath = $"{gameDir}/Mercury/Content/Table/UnlockInfernoTable.uasset";
        if (!File.Exists(infUnlockTablePath)) throw new Exception($"{infUnlockTablePath} could not be accessed!");
        var infUnlockTableAsset = new UAsset(infUnlockTablePath, true, EngineVersion.VER_UE4_19);
        var infUnlockTable = infUnlockTableAsset["UnlockInfernoTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/UnlockInfernoTable.uasset");
        files.Add("Mercury/Content/Table/UnlockInfernoTable.uexp");

        var trackData = musicParameterTable.Table.Data;
        var unlockData = unlockTable.Table.Data;
        var infUnlockData = infUnlockTable.Table.Data;

        // IDs already present in the game table.
        var existingIds = new HashSet<int>();
        foreach (var row in trackData)
        {
            int existingId;
            try
            {
                existingId = (int)row.GetValue<uint>("UniqueID");
            }
            catch (Exception)
            {
                if (!int.TryParse(row.Name.ToString(), out existingId)) continue;
            }
            existingIds.Add(existingId);
        }

        // DefaultEngine.ini must actually be patchable: every expected
        // pattern has to be present and changed by its replacement.
        // (An already-patched ini, e.g. MaxBinds=41, is an error too:
        // point --gameDir at a pristine build.)
        var defaultEnginePath = $"{gameDir}/Mercury/Config/DefaultEngine.ini";
        if (!File.Exists(defaultEnginePath)) throw new Exception($"{defaultEnginePath} could not be accessed!");
        var patchedEngineIni = File.ReadAllText(defaultEnginePath);
        foreach (var (pattern, replacement) in new[]
        {
            ("MaxBinds=31", "MaxBinds=41"),
            ("NumBinders=16", "NumBinders=19"),
            ("NumLoaders=16", "NumLoaders=19"),
        })
        {
            if (!patchedEngineIni.Contains(pattern))
            {
                firstPassErrors.Add(
                    $"{defaultEnginePath}: expected \"{pattern}\" not found, ini cannot be patched " +
                    $"(already-patched or unexpected build? refusing to continue)");
            }
            else
            {
                var replaced = patchedEngineIni.Replace(pattern, replacement);
                if (replaced == patchedEngineIni)
                    firstPassErrors.Add($"{defaultEnginePath}: replacing \"{pattern}\" with \"{replacement}\" changed nothing");
                patchedEngineIni = replaced;
            }
        }

        // ---- Discovery -------------------------------------------------
        // A song folder is a direct child of a genre / Inferno folder
        // (matched case-insensitively); it may contain subfolders.
        // Sorted so first-time ID assignment is deterministic.
        var allDirs = trackDir.EnumerateDirectories("*", SearchOption.AllDirectories)
            .OrderBy(d => d.FullName, StringComparer.Ordinal)
            .ToList();
        var candidateDirs = new List<(DirectoryInfo Dir, string Parent)>();
        foreach (var dir in allDirs)
        {
            var parent = Song.CanonicalParentName(dir.Parent?.Name);
            // The genre/Inferno folder itself is not a song.
            if (dir.Parent != null && Path.GetFullPath(dir.Parent.FullName) == Path.GetFullPath(trackDir.FullName) &&
                Song.CanonicalParentName(dir.Name) != null)
                continue;
            if (parent != null) candidateDirs.Add((dir, parent));
        }
        // A candidate nested inside another candidate (e.g.
        // Genre/Song/Inferno/7001) is part of that song folder, not a
        // song of its own.
        var topCandidates = new List<(DirectoryInfo Dir, string Parent)>();
        foreach (var candidate in candidateDirs)
        {
            var full = Path.GetFullPath(candidate.Dir.FullName);
            bool nested = candidateDirs.Any(other =>
                Path.GetFullPath(other.Dir.FullName) != full &&
                full.StartsWith(Path.GetFullPath(other.Dir.FullName) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            if (nested) Console.WriteLine($"ignored {candidate.Dir.FullName}: inside another song folder");
            else topCandidates.Add(candidate);
        }
        candidateDirs = topCandidates;
        var candidatePaths = candidateDirs.Select(c => Path.GetFullPath(c.Dir.FullName)).ToList();
        foreach (var dir in allDirs)
        {
            if (dir.EnumerateDirectories().Any()) continue; // only report leaf dirs
            var full = Path.GetFullPath(dir.FullName);
            if (candidatePaths.Contains(full)) continue;
            if (candidatePaths.Any(c => full.StartsWith(c + Path.DirectorySeparatorChar, StringComparison.Ordinal))) continue;
            if (Song.CanonicalParentName(dir.Name) != null &&
                dir.Parent != null && Path.GetFullPath(dir.Parent.FullName) == Path.GetFullPath(trackDir.FullName))
                continue; // an empty genre/Inferno folder
            Console.WriteLine($"ignored {dir.FullName}: not directly under a genre or Inferno folder");
        }

        // Duplicate relative paths (e.g. Vocaloid/Song and vocaloid/song).
        var seenRelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, parent) in candidateDirs)
        {
            var relPath = $"{parent}/{dir.Name}";
            if (seenRelPaths.TryGetValue(relPath, out var previous))
                firstPassErrors.Add($"Duplicate song path {relPath}: {previous} and {dir.FullName}");
            else
                seenRelPaths[relPath] = dir.FullName;
        }

        // ---- Load + check every candidate, collecting problems ---------
        var songs = new List<Song>();
        var infernos = new List<(int Id, Song Song)>();
        var seenInfernoIds = new Dictionary<int, string>();
        foreach (var (songDir, parent) in candidateDirs)
        {
            Song song;
            try
            {
                Console.WriteLine(parent == "Inferno" ? $"Loading inf {songDir}" : $"Loading song {songDir}");
                song = Song.Load(songDir.ToString());
            }
            catch (Exception e)
            {
                firstPassErrors.Add($"{songDir}: failed to load: {e.Message}");
                continue;
            }

            if (parent != "Inferno")
            {
                CheckCommand.CheckSong(song, out var problems, out var warnings);
                foreach (var warn in warnings) Console.WriteLine($"\t[W] {songDir}: {warn}");
                foreach (var prob in problems) firstPassErrors.Add($"{songDir}: {prob}");
                if (problems.Length == 0) songs.Add(song);
            }
            else
            {
                if (!int.TryParse(songDir.Name, out int infId))
                {
                    firstPassErrors.Add($"{songDir}: Inferno folder name is not a numeric song ID");
                    continue;
                }
                if (infId < MinSongId || infId > MaxSongId)
                    firstPassErrors.Add($"{songDir}: Inferno ID {infId} is outside the valid ID range {MinSongId}-{MaxSongId}");
                if (seenInfernoIds.TryGetValue(infId, out var previousInf))
                    firstPassErrors.Add($"Duplicate Inferno ID {infId}: {previousInf} and {songDir.FullName}");
                else
                    seenInfernoIds[infId] = songDir.FullName;
                if (!existingIds.Contains(infId))
                    firstPassErrors.Add($"{songDir}: Inferno for {infId} does not have a track in the original MPT");

                CheckCommand.CheckInferno(song, out var problems, out var warnings);
                foreach (var warn in warnings) Console.WriteLine($"\t[W] {songDir}: {warn}");
                foreach (var prob in problems) firstPassErrors.Add($"{songDir}: {prob}");
                if (problems.Length == 0) infernos.Add((infId, song));
            }
        }

        if (songs.Count == 0 && infernos.Count == 0 && firstPassErrors.Count == 0)
            firstPassErrors.Add($"No songs or infernos found under {trackDir}; nothing to do");

        // ---- song_ids.toml validation ----------------------------------
        var idStore = IDStore.ReadFromFile($"{trackDir}/song_ids.toml");
        foreach (var group in idStore.GroupBy(kv => kv.Value).Where(g => g.Count() > 1))
        {
            firstPassErrors.Add(
                $"song_ids.toml: duplicate ID {group.Key} assigned to: {string.Join(", ", group.Select(kv => kv.Key))}");
        }
        foreach (var kv in idStore)
        {
            if (kv.Value < MinSongId || kv.Value > MaxSongId)
                firstPassErrors.Add($"song_ids.toml: ID {kv.Value} for \"{kv.Key}\" is outside the valid ID range {MinSongId}-{MaxSongId}");
        }

        // Stored IDs for the songs being injected must not collide with
        // IDs already in the game table.
        string? StoredKeyFor(string relPath)
        {
            if (idStore.ContainsKey(relPath)) return relPath;
            foreach (var key in idStore.Keys)
            {
                if (string.Equals(key, relPath, StringComparison.OrdinalIgnoreCase)) return key;
            }
            return null;
        }
        foreach (var song in songs)
        {
            var key = StoredKeyFor(song.GetRelativePath());
            if (key != null && existingIds.Contains(idStore[key]))
                firstPassErrors.Add(
                    $"song_ids.toml: ID {idStore[key]} for \"{key}\" collides with an existing song in MusicParameterTable");
        }

        // ---- recommend.toml validation ---------------------------------
        var recommendStore = RecommendStore.ReadFromFile($"{trackDir}/recommend.toml");
        var knownRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in songs) knownRelPaths.Add(song.GetRelativePath());
        foreach (var (_, infSong) in infernos) knownRelPaths.Add(infSong.GetRelativePath());
        // Also accept paths of candidates that failed checks, so one bad
        // song does not make every recommend entry look unknown; the
        // run aborts on the real problem anyway.
        foreach (var (dir, parent) in candidateDirs) knownRelPaths.Add($"{parent}/{dir.Name}");
        foreach (var entry in recommendStore)
        {
            if (!knownRelPaths.Contains(entry))
                firstPassErrors.Add($"recommend.toml: unknown song path \"{entry}\"");
        }
        var recommendSet = new HashSet<string>(recommendStore, StringComparer.OrdinalIgnoreCase);
        bool IsRecommended(Song song) =>
            recommendAll || recommendSet.Contains(song.GetRelativePath()) || (song.Extra?.Recommend ?? false);

        if (firstPassErrors.Count != 0)
        {
            throw new Exception(
                $"Modify aborted before writing anything; {firstPassErrors.Count} problem(s) found:\n" +
                string.Join("\n", firstPassErrors.Select(e => $"  - {e}")));
        }

        // ---- ID assignment (persisted once, right after) ---------------
        var songIdCounter = startId;
        var usedIds = new HashSet<int>(idStore.Values);
        List<Tuple<int, Song>> sortedSongs = new List<Tuple<int, Song>>();
        foreach (Song song in songs)
        {
            var songRelPath = song.GetRelativePath();
            var storedKey = StoredKeyFor(songRelPath);
            int songId;
            if (storedKey != null)
            {
                songId = idStore[storedKey];
            }
            else
            {
                while (usedIds.Contains(songIdCounter) || existingIds.Contains(songIdCounter)) songIdCounter += 1;
                if (songIdCounter > MaxSongId)
                    throw new Exception($"Ran out of song IDs (>{MaxSongId}) while assigning an ID to {songRelPath}");
                songId = songIdCounter;
                idStore[songRelPath] = songId;
                usedIds.Add(songId);
                songIdCounter += 1;
            }
            sortedSongs.Add(new Tuple<int, Song>(songId, song));
        }
        sortedSongs.Sort((a, b) => a.Item1.CompareTo(b.Item1));

        // Persist ID assignments now, before writing any song output, so
        // a crash mid-run cannot lose them. This is the only save.
        IDStore.SaveToFile(idStore, $"{trackDir}/song_ids.toml");

        // ----------------------------------------------------------------
        // Writing phase.
        // ----------------------------------------------------------------

        // Clear the recommended flag for all existing songs if any
        // recommendation source is in play.
        bool anyRecommend = recommendAll || recommendStore.Count != 0 ||
            songs.Any(s => s.Extra?.Recommend ?? false) ||
            infernos.Any(i => i.Song.Extra?.Recommend ?? false);
        if (anyRecommend) {
            foreach (var song in trackData)
            {
                (song["bRecommend"] as BoolPropertyData).Value = false;
            }
        }

        Directory.CreateDirectory($"{outputDir}/Mercury/Content/Sound/Bgm/");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        CriAfs2Archive awb = new CriAfs2Archive();
        uint awbCounter = 0;
        var awbId = (uint)cueFile.AddAwb("MER_BGM_V73");

        var diveOutput = new List<DiVEwallHelper.DiVEwallSongEntry>();
        var newMptEntries = new List<StructPropertyData>();
        foreach (var songTuple in sortedSongs)
        {
            var songId = songTuple.Item1;
            var song = songTuple.Item2;
            var extra = song.Extra ?? new Song.SongExtra();

            Console.WriteLine($"{songId:0000} | Processing {song.Info.Title} ({song.Info.Genre})");

            newMptEntries.Add(GetMPTEntry(musicTableAsset, song, songId, gameVersion, IsRecommended(song), offline));
            unlockData.Add(GetUMTEntry(unlockTableAsset, song, songId));
            if (!song.Inferno.Dummy) infUnlockData.Add(GetUITEntry(infUnlockTableAsset, song, songId));

            var jacketDir = $"{outputDir}/Mercury/Content/UI/Textures/JACKET/S{songId / 1000:00}";
            if (!Directory.Exists(jacketDir)) Directory.CreateDirectory(jacketDir);
            var jacketFilename = $"S{songId / 1000:00}/uT_J_S{songId:00_000}";
            var jacketName = $"uT_J_S{songId:00_000}";
            var jacket = new Texture2DAsset($"{gameDir}/Mercury/Content/UI/Textures/JACKET/S00/uT_J_S00_024.uasset");
            var image = SKImage.FromEncodedData($"{song.Directory}/jacket.png");
            if (image == null) throw new Exception($"{song.Directory}/jacket.png is corrupt/unreadable");
            var bitmap = SKBitmap.FromImage(image);
            if (bitmap == null) throw new Exception($"{song.Directory}/jacket.png could not be decoded");
            if (bitmap.Width != 256 || bitmap.Height != 256)
            {
                var resized = bitmap.Resize(new SKImageInfo(256, 256),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                if (resized == null) throw new Exception($"{song.Directory}/jacket.png could not be resized to 256x256");
                bitmap = resized;
            }
            jacket.SetBitmap(bitmap);
            jacket.SetName(jacketName);
            jacket.Save($"{outputDir}/Mercury/Content/UI/Textures/JACKET/{jacketFilename}.uasset");
            files.Add($"Mercury/Content/UI/Textures/JACKET/{jacketFilename}.uasset");
            files.Add($"Mercury/Content/UI/Textures/JACKET/{jacketFilename}.uexp");

            // Audio: track.wav alone, track.wav + track-inferno.wav, or
            // the full track-{normal,hard,expert[,inferno]}.wav set
            // (enforced by CheckSong in the first pass). Each file's cue
            // name is computed independently of enumeration order, and
            // every cue a written chart references must have been created.
            string baseCue = $"MER_BGM_S{songId:00_000}";
            string[] cueNames = { baseCue, baseCue, baseCue, baseCue };
            var createdCues = new HashSet<string>();

            var wavFiles = song.Directory.GetFiles("*.wav")
                .Where(f => f.Name.ToLowerInvariant().StartsWith("track"))
                .OrderBy(f => f.Name, StringComparer.Ordinal);
            foreach (var wavFile in wavFiles)
            {
                var (cueNameIdx, fileCueName) = wavFile.Name.ToLowerInvariant() switch {
                    "track.wav" => (-1, baseCue),
                    "track-normal.wav" => (0, $"{baseCue}_NRM"),
                    "track-hard.wav" => (1, $"{baseCue}_HRD"),
                    "track-expert.wav" => (2, $"{baseCue}_EXP"),
                    "track-inferno.wav" => (3, $"{baseCue}_INF"),
                    _ => throw new Exception(
                        $"{song.Directory}: unexpected audio file '{wavFile.Name}'. " +
                        "Expected track.wav and/or track-{normal,hard,expert,inferno}.wav."),
                };
                if (cueNameIdx >= 0) cueNames[cueNameIdx] = fileCueName;
                if (!createdCues.Add(fileCueName))
                    throw new Exception($"{song.Directory}: audio file '{wavFile.Name}' would create duplicate cue '{fileCueName}'");

                byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile($"{song.Directory}/{wavFile.Name}");
                var hca = new HcaTrack(hcaBytes);
                awb.Add(new CriAfs2Entry
                {
                    Id = awbCounter,
                    FilePath = new FileInfo($"{song.Directory}/{Path.ChangeExtension(wavFile.Name, "hca")}")
                });

                var spkId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 0);
                var hdpId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 1);
                cueFile.AddCue(fileCueName, new int[] { spkId, hdpId }, (int)hca.Milliseconds);
                awbCounter += 1;
            }

            var referencedCues = new List<string> { cueNames[0], cueNames[1], cueNames[2] };
            if (!song.Inferno.Dummy) referencedCues.Add(cueNames[3]);
            foreach (var referenced in referencedCues.Distinct())
            {
                if (!createdCues.Contains(referenced))
                {
                    throw new Exception(
                        $"{song.Directory}: charts reference audio cue '{referenced}' but no file created it. " +
                        "Provide track.wav (shared, optionally + track-inferno.wav) or the full track-{normal,hard,expert}.wav set.");
                }
            }

            var chartOutDirectory = $"{outputDir}/Mercury/Content/MusicData/S{songId:00-000}";
            Directory.CreateDirectory(chartOutDirectory);
            var nwa = new NotationWriteArgs()
            {
                ChartFormatVersion = ChartFormatVersion.Mer,
                WriteMusicFilePath = WriteMusicFilePathOption.NoExtension
            };
            song.Normal.Entry.AudioFile = cueNames[0];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_00.mer", song.Normal.Entry, song.Normal.Chart, nwa);
            files.Add($"Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_00.mer");
            song.Hard.Entry.AudioFile = cueNames[1];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_01.mer", song.Hard.Entry, song.Hard.Chart, nwa);
            files.Add($"Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_01.mer");
            song.Expert.Entry.AudioFile = cueNames[2];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_02.mer", song.Expert.Entry, song.Expert.Chart, nwa);
            files.Add($"Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_02.mer");
            if (!song.Inferno.Dummy) {
                song.Inferno.Entry.AudioFile = cueNames[3];
                NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_03.mer", song.Inferno.Entry, song.Inferno.Chart, nwa);
                files.Add($"Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_03.mer");
            }

            uint songVersion = extra.VersionNo != 0 ? extra.VersionNo : gameVersion;
            diveOutput.Add(new DiVEwallHelper.DiVEwallSongEntry()
            {
                id = songId,
                name = song.Info.Title ?? "",
                artist = song.Info.Artist ?? "",
                version = songVersion,
                bpm = song.Info.Bpm ?? "",
                // The game needs N/H/E to be above 0, but DiVEwall can handle it being empty for dummy diffs
                diffNormal = song.Normal.Dummy ? 0f : (float)song.Normal.Entry.Level,
                diffNormalDesigner = song.Normal.Dummy ? "" : song.Normal.Entry.NotesDesigner ?? "",
                diffHard = song.Hard.Dummy ? 0f : (float)song.Hard.Entry.Level,
                diffHardDesigner = song.Hard.Dummy ? "" : song.Hard.Entry.NotesDesigner ?? "",
                diffExpert = song.Expert.Dummy ? 0f : (float)song.Expert.Entry.Level,
                diffExpertDesigner = song.Expert.Dummy ? "" : song.Expert.Entry.NotesDesigner ?? "",
                diffInferno = song.Inferno.Dummy ? 0f : (float)song.Inferno.Entry.Level,
                diffInfernoDesigner = song.Inferno.Dummy ? "" : song.Inferno.Entry.NotesDesigner ?? "",
                verAdded = (int)songVersion * 10000,
                verRemoved = 0,
                infAdded = song.Inferno.Dummy ? 0 : (int)songVersion * 10000,
            });
        }

        // --insert-first inserts the whole block at the start, keeping
        // ID order (inserting one by one at 0 would reverse it).
        if (insertFirst) trackData.InsertRange(0, newMptEntries);
        else trackData.AddRange(newMptEntries);

        foreach (var (infId, song) in infernos)
        {
            var extra = song.Extra ?? new Song.SongExtra();
            var songEntry = trackData.Find(mpt => mpt.Name.ToString() == $"{infId}");
            if (songEntry == null)
                throw new Exception($"Inferno for {infId} does not have a track in the original MPT!");
            Console.WriteLine($"{infId:0000} | Processing Inferno for {songEntry["MusicMessage"]}");

            string cueName;
            // Separate inf cut; track-inferno.wav is accepted as an alias.
            var infWavName = File.Exists(Path.Combine(song.Directory.ToString(), "track.wav")) ? "track.wav"
                : File.Exists(Path.Combine(song.Directory.ToString(), "track-inferno.wav")) ? "track-inferno.wav"
                : null;
            if (infWavName != null)
            {
                byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile($"{song.Directory}/{infWavName}");

                var hca = new HcaTrack(hcaBytes);
                awb.Add(new CriAfs2Entry
                {
                    Id = awbCounter,
                    FilePath = new FileInfo($"{song.Directory}/{Path.ChangeExtension(infWavName, "hca")}")
                });

                var spkId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 0);
                var hdpId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 1);
                cueFile.AddCue($"MER_BGM_S{infId:00_000}_INF", new int[] { spkId, hdpId }, (int)hca.Milliseconds);
                awbCounter += 1;
                cueName = $"MER_BGM_S{infId:00_000}_INF";
            }
            else // Grab the cue name from the expert chart
            {
                var expert = new Song.ChartContainer($"{gameDir}/Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_02.mer", new NotationReadArgs());
                cueName = expert.Entry.AudioFile;
            }

            // Edit the MPT entry (inferno-specific fields only, so the
            // existing song's other data is not overwritten by defaults)
            (songEntry["NotesDesignerInferno"] as StrPropertyData).Value = FString.FromString(song.Inferno.Entry.NotesDesigner ?? "");
            (songEntry["DifficultyInfernoLv"] as FloatPropertyData).Value = (float)song.Inferno.Entry.Level;
            (songEntry["ClearNormaRateInferno"] as FloatPropertyData).Value =
                ClearRate(extra.ClearNormaInferno, song.Inferno, Difficulty.Inferno);
            if (!string.IsNullOrEmpty(extra.MovieAssetInferno) && extra.MovieAssetInferno != "-")
                (songEntry["MovieAssetNameInferno"] as StrPropertyData).Value = FString.FromString(extra.MovieAssetInferno);
            if (IsRecommended(song)) (songEntry["bRecommend"] as BoolPropertyData).Value = true;
            // Add UIT entry
            infUnlockData.Add(GetUITEntry(infUnlockTableAsset, song, infId));

            // Create the chart in the output dir
            Directory.CreateDirectory($"{outputDir}/Mercury/Content/MusicData/S{infId:00-000}");

            // Write the chart
            var nwa = new NotationWriteArgs()
            {
                ChartFormatVersion = ChartFormatVersion.Mer,
                WriteMusicFilePath = WriteMusicFilePathOption.NoExtension
            };
            song.Inferno.Entry.AudioFile = cueName;
            NotationSerializer.ToFile($"{outputDir}/Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_03.mer", song.Inferno.Entry, song.Inferno.Chart, nwa);
            files.Add($"Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_03.mer");

            diveOutput.Add(new DiVEwallHelper.DiVEwallSongEntry()
            {
                id = infId,
                name = (songEntry["MusicMessage"] as StrPropertyData).Value?.ToString() ?? "",
                artist = (songEntry["ArtistMessage"] as StrPropertyData).Value?.ToString() ?? "",
                version = (songEntry["VersionNo"] as UInt32PropertyData).Value,
                bpm = (songEntry["Bpm"] as StrPropertyData).Value?.ToString() ?? "",
                diffNormal = (songEntry["DifficultyNormalLv"] as FloatPropertyData).Value,
                diffNormalDesigner = (songEntry["NotesDesignerNormal"] as StrPropertyData).Value?.ToString() ?? "",
                diffHard = (songEntry["DifficultyHardLv"] as FloatPropertyData).Value,
                diffHardDesigner = (songEntry["NotesDesignerHard"] as StrPropertyData).Value?.ToString() ?? "",
                diffExpert = (songEntry["DifficultyExtremeLv"] as FloatPropertyData).Value,
                diffExpertDesigner = (songEntry["NotesDesignerExpert"] as StrPropertyData).Value?.ToString() ?? "",
                diffInferno = (songEntry["DifficultyInfernoLv"] as FloatPropertyData).Value,
                diffInfernoDesigner = (songEntry["NotesDesignerInferno"] as StrPropertyData).Value?.ToString() ?? "",
                verAdded = 0, // TODO: Figure out what should be here w/ yellow
                verRemoved = 0,
                infAdded = (int)gameVersion * 10000,
            });
        }

        var awbFile = File.Open(awbOutPath, FileMode.CreateNew);
        awb.Write(awbFile);
        awbFile.Close();
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM_V73.awb");

        var awbStream = File.Open(awbOutPath, FileMode.Open);
        var hash = MD5.HashData(awbStream);
        awbStream.Close();
        cueFile.SetAwbHash("MER_BGM_V73", hash);
        cueFile.SetAwbHeader((int)awbId, awb.Header);

        cueFile.Save($"{outputDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM.uexp");

        Directory.CreateDirectory($"{outputDir}/Mercury/Content/Table/");
        musicTableAsset.FixNameMapLookupIfNeeded();
        musicTableAsset.Write($"{outputDir}/Mercury/Content/Table/MusicParameterTable.uasset");
        unlockTableAsset.FixNameMapLookupIfNeeded();
        unlockTableAsset.Write($"{outputDir}/Mercury/Content/Table/UnlockMusicTable.uasset");
        infUnlockTableAsset.FixNameMapLookupIfNeeded();
        infUnlockTableAsset.Write($"{outputDir}/Mercury/Content/Table/UnlockInfernoTable.uasset");

        // Patch engine config file to increase audio bind count, each .awb needs a new bind
        // Just increasing by +10 flat for now, it slightly increases memory usage but w/e
        // (Patchability was verified in the first pass; patchedEngineIni
        // is the already-patched content.)
        Directory.CreateDirectory($"{outputDir}/Mercury/Config/");
        File.WriteAllText($"{outputDir}/Mercury/Config/DefaultEngine.ini", patchedEngineIni);
        files.Add("Mercury/Config/DefaultEngine.ini");

        if (printModified)
        {
            Console.WriteLine("--- Modified files ---");
            files.Sort();
            foreach (String fp in files)
            {
                Console.WriteLine(fp);
            }
        }
        File.WriteAllBytes($"{trackDir}/songs.tsv", DiVEwallHelper.FormatTsv(diveOutput));
    }

    // Clear rate for one difficulty: explicit extra.toml value wins,
    // then the chart's own ClearThreshold, then the auto threshold.
    // A dummy Inferno gets 0 (hidden); dummy N/H/E get the auto value.
    private static float ClearRate(float extraValue, Song.ChartContainer chart, Difficulty difficulty)
    {
        if (extraValue >= 0) return extraValue;
        if (chart.Dummy) return difficulty == Difficulty.Inferno ? 0f : Entry.GetAutoClearThreshold(difficulty);
        if (chart.Entry.ClearThreshold > 0) return (float)chart.Entry.ClearThreshold;
        return Entry.GetAutoClearThreshold(difficulty);
    }

    private static string DesignerOf(Song.ChartContainer chart)
    {
        return chart.Dummy ? "-" : chart.Entry.NotesDesigner ?? "";
    }

    private static StructPropertyData GetMPTEntry(UAsset asset, Song song, int songId, uint gameVersion, bool recommended = false, bool offline = false)
    {
        var extra = song.Extra ?? new Song.SongExtra();
        var tags = extra.Tags ?? Array.Empty<Song.SongTag>();
        int scoreGenre = extra.ScoreGenre >= 0
            ? extra.ScoreGenre
            : offline ? Array.IndexOf(GENRES_OFFLINE, song.Info.GenreOffline) : Array.IndexOf(GENRES, song.Info.Genre);
        return new StructPropertyData(FName.FromString(asset, $"{songId}"), FName.FromString(asset, "MusicParameterTableData"))
        {
            Value = new List<PropertyData>
            {
                new UInt32PropertyData(FName.FromString(asset, "UniqueID")) { Value = (uint) songId },
                new StrPropertyData(FName.FromString(asset, "MusicMessage")) { Value = FString.FromString(song.Info.Title ?? "") },
                new StrPropertyData(FName.FromString(asset, "ArtistMessage")) { Value = FString.FromString(song.Info.Artist ?? "") },
                new StrPropertyData(FName.FromString(asset, "CopyrightMessage")) { Value = FString.FromString(extra.Copyright ?? "-") },
                new UInt32PropertyData(FName.FromString(asset, "VersionNo")) { Value = extra.VersionNo != 0 ? extra.VersionNo : gameVersion },
                new StrPropertyData(FName.FromString(asset, "AssetDirectory")) { Value = FString.FromString($"S{songId:00-000}") },
                new StrPropertyData(FName.FromString(asset, "MovieAssetName")) { Value = FString.FromString(extra.MovieAsset ?? "-") },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameHard")) { Value = FString.FromString(extra.MovieAssetHard ?? "-") },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameExpert")) { Value = FString.FromString(extra.MovieAssetExpert ?? "-") },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameInferno")) { Value = FString.FromString(extra.MovieAssetInferno ?? "-") },
                new StrPropertyData(FName.FromString(asset, "JacketAssetName")) { Value = FString.FromString($"S{songId / 1000:00}/uT_J_S{songId:00_000}") },
                new StrPropertyData(FName.FromString(asset, "Rubi")) { Value = FString.FromString(song.Info.Rubi ?? "") },

                new BoolPropertyData(FName.FromString(asset, "bValidCulture_ja_JP")) { Value = extra.ValidCultureJaJp },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_US")) { Value = extra.ValidCultureEnUs },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_zh_Hant_TW")) { Value = extra.ValidCultureZhHantTw },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_HK")) { Value = extra.ValidCultureEnHk },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_SG")) { Value = extra.ValidCultureEnSg },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_ko_KR")) { Value = extra.ValidCultureKoKr },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_Guest")) { Value = extra.ValidCultureZhHansCnGuest },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_GeneralMember")) { Value = extra.ValidCultureZhHansCnGeneral },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_VipMember")) { Value = extra.ValidCultureZhHansCnVip },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_Offline")) { Value = extra.ValidCultureOffline },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_NoneActive")) { Value = extra.ValidCultureNoneActive },

                new BoolPropertyData(FName.FromString(asset, "bRecommend")) { Value = recommended },

                new IntPropertyData(FName.FromString(asset, "WaccaPointCost")) { Value = extra.WaccaPointCost },
                new BytePropertyData(FName.FromString(asset, "bCollaboration")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = extra.Collaboration },
                new BytePropertyData(FName.FromString(asset, "bWaccaOriginal")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = Convert.ToByte(extra.Original) },
                new BytePropertyData(FName.FromString(asset, "TrainingLevel")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = extra.TrainingLevel },
                new BytePropertyData(FName.FromString(asset, "Reserved")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = 0 },

                new StrPropertyData(FName.FromString(asset, "Bpm")) { Value = FString.FromString(song.Info.Bpm ?? "") },
                new StrPropertyData(FName.FromString(asset, "HashTag")) { Value = FString.FromString(extra.Hashtag ?? "") },

                new StrPropertyData(FName.FromString(asset, "NotesDesignerNormal")) { Value = FString.FromString(DesignerOf(song.Normal)) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerHard")) { Value = FString.FromString(DesignerOf(song.Hard)) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerExpert")) { Value = FString.FromString(DesignerOf(song.Expert)) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerInferno")) { Value = FString.FromString(DesignerOf(song.Inferno)) },

                new FloatPropertyData(FName.FromString(asset, "DifficultyNormalLv")) { Value = (float) song.Normal.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyHardLv")) { Value = (float) song.Hard.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyExtremeLv")) { Value = (float) song.Expert.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyInfernoLv")) { Value = song.Inferno.Dummy ? 0f : (float) song.Inferno.Entry.Level },

                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateNormal")) { Value = ClearRate(extra.ClearNormaNormal, song.Normal, Difficulty.Normal) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateHard")) { Value = ClearRate(extra.ClearNormaHard, song.Hard, Difficulty.Hard) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateExtreme")) { Value = ClearRate(extra.ClearNormaExpert, song.Expert, Difficulty.Expert) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateInferno")) { Value = ClearRate(extra.ClearNormaInferno, song.Inferno, Difficulty.Inferno) },

                new FloatPropertyData(FName.FromString(asset, "PreviewBeginTime")) { Value = song.Info.PreviewStart },
                new FloatPropertyData(FName.FromString(asset, "PreviewSeconds")) { Value = song.Info.PreviewLength },
                new IntPropertyData(FName.FromString(asset, "ScoreGenre")) { Value = scoreGenre },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock0")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(0)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock1")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(1)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock2")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(2)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock3")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(3)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock4")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(4)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock5")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(5)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock6")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(6)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock7")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(7)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock8")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(8)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock9")) { Value = ((int)tags.ElementAtOrDefault<Song.SongTag>(9)) },
                new UInt64PropertyData(FName.FromString(asset, "WorkBuffer")) { Value = extra.WorkBuffer },
                new StrPropertyData(FName.FromString(asset, "AssetFullPath")) { Value = FString.FromString($"D:/project/Mercury/Mercury/Content//MusicData/S{songId:00-000}") }
            }
        };
    }

    private static StructPropertyData GetUMTEntry(UAsset asset, Song song, int songId)
    {
        var extra = song.Extra ?? new Song.SongExtra();
        // TODO: The name (Data_{songId}) doesn't seem to be respected, investigate
        return new StructPropertyData(FName.FromString(asset, $"Data_{songId}"), FName.FromString(asset, "UnlockMusicTableData"))
        {
            Value = new List<PropertyData>
            {
                new IntPropertyData(FName.FromString(asset, "MusicId")) { Value = (int) songId },
                new Int64PropertyData(FName.FromString(asset, "AdaptStartTime")) { Value = extra.AdaptStartTime },
                new Int64PropertyData(FName.FromString(asset, "AdaptEndTime")) { Value = extra.AdaptEndTime },
                new BoolPropertyData(FName.FromString(asset, "bRequirePurchase")) { Value = extra.RequirePurchase },
                new IntPropertyData(FName.FromString(asset, "RequiredMusicOpenWaccaPoint")) { Value = extra.RequiredWPCost },
                new BoolPropertyData(FName.FromString(asset, "bVipPreOpen")) { Value = extra.VipPreOpen },
                new StrPropertyData(FName.FromString(asset, "NameTag")) { Value = FString.FromString(string.IsNullOrEmpty(extra.NameTag) ? song.Info.Title ?? "" : extra.NameTag) },
                new StrPropertyData(FName.FromString(asset, "ExplanationTextTag")) { Value = FString.FromString(extra.ExplanationTextTag ?? "") },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateStartTime")) { Value = extra.ReleaseDate.ToWaccaTime() },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateEndTime")) { Value = extra.DisableDate.ToWaccaTime() },
                new BoolPropertyData(FName.FromString(asset, "bIsInitItem")) { Value = extra.InitItem },
                new IntPropertyData(FName.FromString(asset, "GainWaccaPoint")) { Value = extra.GainWaccaPoint },
            }
        };
    }

    private static StructPropertyData GetUITEntry(UAsset asset, Song song, int songId)
    {
        var extra = song.Extra ?? new Song.SongExtra();
        return new StructPropertyData(FName.FromString(asset, $"{songId}"), FName.FromString(asset, "UnlockInfernoTableData"))
        {
            Value = new List<PropertyData>
            {
                new IntPropertyData(FName.FromString(asset, "MusicId")) { Value = (int) songId },
                new BoolPropertyData(FName.FromString(asset, "bRequirePurchase")) { Value = extra.InfRequirePurchase },
                new IntPropertyData(FName.FromString(asset, "RequiredInfernoOpenWaccaPoint")) { Value = extra.InfWPCost },
                new BoolPropertyData(FName.FromString(asset, "bVipPreOpen")) { Value = extra.InfVipPreOpen },
                new StrPropertyData(FName.FromString(asset, "NameTag")) { Value = FString.FromString(string.IsNullOrEmpty(extra.InfNameTag) ? song.Info.Title ?? "" : extra.InfNameTag) },
                new StrPropertyData(FName.FromString(asset, "ExplanationTextTag")) { Value = FString.FromString(extra.InfExplanationTextTag ?? "") },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateStartTime")) { Value = extra.InfReleaseDate.ToWaccaTime() },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateEndTime")) { Value = extra.InfDisableDate.ToWaccaTime() },
                new BoolPropertyData(FName.FromString(asset, "bIsInitItem")) { Value = extra.InfInitItem },
                new IntPropertyData(FName.FromString(asset, "GainWaccaPoint")) { Value = extra.InfGainWaccaPoint },
            }
        };
    }
}
