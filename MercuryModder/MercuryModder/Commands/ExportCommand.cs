using System.CommandLine;
using System.Globalization;
using System.Text;
using MercuryModder.Assets;
using MercuryModder.Helpers;
using Newtonsoft.Json;
using SaturnData.Notation.Core;
using SaturnData.Notation.Serialization;
using SkiaSharp;
using SonicAudioLib.Archives;
using SonicAudioLib.CriMw;
using Tomlet;
using Tomlet.Attributes;
using Tomlet.Models;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Commands;

public class ExportCommand : ICommand
{
    static string[] GENRE_DIRS = { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC", "Invalid7", "Invalid8" };
    static string[] DIFF_NAMES = { "normal", "hard", "expert", "inferno" };

    public Command Build()
    {
        Command cmd = new Command("export", "Export songs.")
        {
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Game dir",
                Required = true
            },
            new Option<DirectoryInfo>("--outputDir") {
                Description = "Output",
                Required = true
            },
            new Option<int>("--startId") {
                Description = "Start ID to export",
                Required = true
            },
            new Option<int>("--infDate") {
                Description = "Wacca datecode from which to include any infernos in the output",
                Required = true
            }
        };

        cmd.SetAction(Command);

        return cmd;
    }

    public static void Command(ParseResult result)
    {
        DirectoryInfo gameDir = result.GetValue<DirectoryInfo>("--gameDir");
        DirectoryInfo outputDir = result.GetValue<DirectoryInfo>("--outputDir");
        int startId = result.GetValue<int>("--startId");
        int infDate = result.GetValue<int>("--infDate");
        PrepareCommand.Command(new PrepareCommand().Build().Parse(new string[]{"--tracks", outputDir.FullName}));

        string musicTablePath = $"{gameDir}/Mercury/Content/Table/MusicParameterTable.uasset";
        if (!File.Exists(musicTablePath)) throw new Exception($"{musicTablePath} could not be accessed!");
        UAsset musicTableAsset = new UAsset(musicTablePath, true, EngineVersion.VER_UE4_19);
        DataTableExport mpt = musicTableAsset["MusicParameterTable"] as DataTableExport
            ?? throw new Exception("MusicParameterTable export not found in MusicParameterTable.uasset");

        string unlockMusicPath = $"{gameDir}/Mercury/Content/Table/UnlockMusicTable.uasset";
        if (!File.Exists(unlockMusicPath)) throw new Exception($"{unlockMusicPath} could not be accessed!");
        UAsset unlockMusicAsset = new UAsset(unlockMusicPath, true, EngineVersion.VER_UE4_19);
        DataTableExport umt = unlockMusicAsset["UnlockMusicTable"] as DataTableExport
            ?? throw new Exception("UnlockMusicTable export not found in UnlockMusicTable.uasset");

        string unlockInfernoPath = $"{gameDir}/Mercury/Content/Table/UnlockInfernoTable.uasset";
        if (!File.Exists(unlockInfernoPath)) throw new Exception($"{unlockInfernoPath} could not be accessed!");
        UAsset unlockInfernoAsset = new UAsset(unlockInfernoPath, true, EngineVersion.VER_UE4_19);
        DataTableExport uit = unlockInfernoAsset["UnlockInfernoTable"] as DataTableExport
            ?? throw new Exception("UnlockInfernoTable export not found in UnlockInfernoTable.uasset");

        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        List<CriAfs2Archive> banks = new List<CriAfs2Archive>();
        List<Stream> bankStreams = new List<Stream>();
        foreach (CriRow row in cueFile.StreamAwbTable.Rows)
        {
            string bankName = row.GetValue<string>("Name");
            CriAfs2Archive bank = new CriAfs2Archive();
            FileStream bankStream = File.Open($"{gameDir}/Mercury/Content/Sound/Bgm/{bankName}.awb", FileMode.Open, FileAccess.Read);
            bank.Read(bankStream);
            banks.Add(bank);
            bankStreams.Add(bankStream);
        }

        Dictionary<string, int> idStore = new();
        // "<genre>/<slug>" -> song id, for slug collision detection. Case-insensitive:
        // case-insensitive filesystems would merge "ABC" and "abc" into one folder.
        Dictionary<string, uint> usedSlugs = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (StructPropertyData mptEntry in mpt.Table.Data)
            {
                uint id = 0;
                try
                {
                    id = (mptEntry["UniqueID"] as UInt32PropertyData).Value;
                    if (id > 99000) continue; // A bit arbitrary, but IDs that high get used for test charts internally by the game

                    StructPropertyData? umtEntry = umt.Table.Data.FirstOrDefault(row => row.GetValue<int>("MusicId") == id, null);
                    StructPropertyData? uitEntry = uit.Table.Data.FirstOrDefault(row => row.GetValue<int>("MusicId") == id, null);
                    float diffInferno = mptEntry.GetValue<float>("DifficultyInfernoLv");

                    if (diffInferno != 0.0f && uitEntry == null)
                    {
                        Console.WriteLine($"{id:0000} has an Inferno chart but no UnlockInfernoTable entry, skipping song");
                        continue;
                    }

                    // Only do inf-only extract on IDs below the start ID
                    if (id < startId)
                    {
                        if (diffInferno != 0.0f && uitEntry != null
                            && TryGet<long>(uitEntry, "ItemActivateStartTime", out long infStart)
                            && infStart >= infDate)
                        {
                            ExportInfernoOnly(gameDir, outputDir, id, mptEntry, umtEntry, uitEntry, cueFile, banks, bankStreams);
                        }
                        continue; // Only run full song extract on songs above target ID
                    }

                    if (umtEntry == null)
                    {
                        Console.WriteLine($"{id:0000} has no UnlockMusicTable entry, skipping song");
                        continue;
                    }

                    ExportFullSong(gameDir, outputDir, id, mptEntry, umtEntry, uitEntry, diffInferno,
                        cueFile, banks, bankStreams, idStore, usedSlugs);
                }
                catch (Exception e)
                {
                    // One bad song (including the inferno-only path) must not abort
                    // the whole export or lose the IDs collected so far.
                    Console.WriteLine($"Error while extracting {id:0000}:");
                    Console.WriteLine(e);
                    SaveIdStore(idStore, outputDir);
                }
                Console.WriteLine("------------------------------");
            }
        }
        finally
        {
            SaveIdStore(idStore, outputDir);
            foreach (Stream bankStream in bankStreams) bankStream.Close();
        }
    }

    static void SaveIdStore(Dictionary<string, int> idStore, DirectoryInfo outputDir)
    {
        try
        {
            IDStore.SaveToFile(idStore, $"{outputDir}/song_ids.toml");
        }
        catch (Exception e)
        {
            Console.WriteLine($"Error while saving song_ids.toml: {e}");
        }
    }

    static void ExportFullSong(DirectoryInfo gameDir, DirectoryInfo outputDir, uint id,
        StructPropertyData mptEntry, StructPropertyData umtEntry, StructPropertyData? uitEntry, float diffInferno,
        AcbAsset cueFile, List<CriAfs2Archive> banks, List<Stream> bankStreams,
        Dictionary<string, int> idStore, Dictionary<string, uint> usedSlugs)
    {
        string assetDir = mptEntry.GetValue<string>("AssetDirectory");
        string title = mptEntry.GetValue<string>("MusicMessage");
        int genreId = TryGet<int>(mptEntry, "ScoreGenre", out int rawGenre) ? rawGenre : -1;

        string genreDir;
        if (genreId >= 0 && genreId < GENRE_DIRS.Length)
        {
            genreDir = GENRE_DIRS[genreId];
        }
        else
        {
            // Don't lose the song over a genre we don't know: the raw ScoreGenre
            // is preserved in extra.toml, so the real genre stays recoverable.
            Console.WriteLine($"{id:0000} has out-of-range ScoreGenre {genreId}, exporting under Invalid/");
            genreDir = "Invalid";
        }

        string slug = GenerateSlug(title);
        if (slug.Length == 0)
        {
            Console.WriteLine($"{id:0000} title \"{title}\" produces an empty slug, skipping song");
            return;
        }

        // Slug collision: another song already claimed this folder. Disambiguate
        // with the song ID instead of merging two songs into one directory.
        // Re-exporting the same song (same id) intentionally reuses its folder.
        if (usedSlugs.TryGetValue($"{genreDir}/{slug}", out uint slugOwner) && slugOwner != id)
        {
            string disambiguated = $"{slug}_{id}";
            while (usedSlugs.TryGetValue($"{genreDir}/{disambiguated}", out uint otherOwner) && otherOwner != id)
                disambiguated = $"{disambiguated}_{id}";
            Console.WriteLine($"{id:0000} slug \"{genreDir}/{slug}\" already used by song {slugOwner:0000}, exporting as \"{genreDir}/{disambiguated}\" instead");
            slug = disambiguated;
        }
        // Claim the slug now, before writing: even if this export fails partway,
        // no other song may move into the (possibly half-written) folder.
        usedSlugs[$"{genreDir}/{slug}"] = id;

        DirectoryInfo outDir = new DirectoryInfo($"{outputDir}/{genreDir}/{slug}");

        // ---- Preflight: verify and prepare everything before writing anything,
        // so a missing chart can't leave a half-updated song folder behind. ----
        int diffCount = diffInferno != 0.0f ? 4 : 3;
        string[] chartPaths = new string[diffCount];
        List<string> missing = new();
        for (int diff = 0; diff < diffCount; diff++)
        {
            chartPaths[diff] = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_{diff:00}.mer";
            if (!File.Exists(chartPaths[diff])) missing.Add(chartPaths[diff]);
        }
        // Missing diffs (6267-6283 group: no normal/hard .mer) export
        // partially instead of losing the song; modify fills the gaps
        // with dummy charts. Only a song with NO charts is skipped.
        HashSet<int> presentDiffs = new();
        for (int diff = 0; diff < diffCount; diff++)
            if (File.Exists(chartPaths[diff])) presentDiffs.Add(diff);
        if (presentDiffs.Count == 0)
        {
            Console.WriteLine($"{id:0000} no chart files at all, skipping song untouched:");
            foreach (string path in missing) Console.WriteLine($"\t{path}");
            return;
        }
        if (missing.Count != 0)
        {
            Console.WriteLine($"{id:0000} missing chart file(s), exporting the diffs that exist:");
            foreach (string path in missing) Console.WriteLine($"\t{path}");
        }

        // Load charts to get cue names (also validates that they parse).
        Dictionary<int, string> diffCues = new();
        foreach (int diff in presentDiffs)
        {
            Song.ChartContainer cc = new Song.ChartContainer(chartPaths[diff], new NotationReadArgs());
            diffCues[diff] = cc.Entry.AudioFile;
        }

        // Audio layout (audit 18): if normal/hard/expert share one cue, a single
        // track.wav covers them; otherwise each gets track-<diff>.wav (duplicate
        // cues still get their own file, which the modify side accepts).
        // Inferno gets track-inferno.wav whenever the files above would not
        // provide its cue: in per-diff mode that is always (no inferno file is
        // written by the N/H/E set, even if its cue happens to equal hard's),
        // and in single-track mode whenever its cue differs from the shared cue.
        // Inferno is therefore never exported without audio.
        List<(string FileName, byte[] WavBytes)> audioFiles = new();
        void AddAudio(string fileName, string cueName)
        {
            byte[]? wav = ExtractCueWav(cueFile, banks, bankStreams, cueName);
            if (wav != null) audioFiles.Add((fileName, wav));
        }
        var baseCues = diffCues.Where(kv => kv.Key < 3).Select(kv => kv.Value).Distinct().ToList();
        bool singleTrack = baseCues.Count <= 1;
        if (singleTrack && baseCues.Count == 1)
        {
            AddAudio("track.wav", baseCues[0]);
        }
        else
        {
            foreach (int diff in presentDiffs.Where(d => d < 3))
                AddAudio($"track-{DIFF_NAMES[diff]}.wav", diffCues[diff]);
        }
        if (diffInferno != 0.0f && diffCues.ContainsKey(3)
            && !(singleTrack && baseCues.Contains(diffCues[3])))
            AddAudio("track-inferno.wav", diffCues[3]);

        // Jacket is best-effort: a broken jacket shouldn't lose the whole song.
        byte[]? jacketPng = null;
        try
        {
            Texture2DAsset jacketAsset = new Texture2DAsset($"{gameDir}/Mercury/Content/UI/Textures/JACKET/S{id / 1000:00}/uT_J_S{id:00_000}.uasset");
            using SKData data = jacketAsset.Bitmap.Encode(SKEncodedImageFormat.Png, 80);
            jacketPng = data.ToArray();
        }
        catch (Exception e)
        {
            Console.WriteLine($"\tError while extracting jacket: {e}");
        }

        Song.SongInfo meta = BuildMeta(mptEntry, title, genreDir, diffInferno, infernoOnly: false);
        Song.SongExtra extra = BuildExtra(mptEntry, umtEntry, uitEntry, diffInferno);

        // ---- Write phase ----
        Directory.CreateDirectory(outDir.ToString());
        Console.WriteLine($"{id:0000} {outDir}");

        File.WriteAllText($"{outDir}/meta.toml", TomletMain.TomlStringFrom(meta));
        File.WriteAllText($"{outDir}/extra.toml", TomletMain.TomlStringFrom(extra));
        WriteRawFields($"{outDir}/raw_fields.toml", mptEntry, umtEntry, uitEntry);

        if (jacketPng != null)
        {
            // File.Create truncates, unlike File.OpenWrite: a smaller new PNG
            // must not leave trailing garbage from the previous export.
            using FileStream stream = File.Create($"{outDir}/jacket.png");
            stream.Write(jacketPng, 0, jacketPng.Length);
        }

        foreach (int diff in presentDiffs)
            File.Copy(chartPaths[diff], $"{outDir}/{DIFF_NAMES[diff]}.mer", overwrite: true);

        foreach ((string fileName, byte[] wavBytes) in audioFiles)
            File.WriteAllBytes($"{outDir}/{fileName}", wavBytes);

        // Only register the ID once the song is fully written, and persist it
        // immediately so a later failure can't lose it.
        idStore[$"{genreDir}/{slug}"] = (int)id;
        SaveIdStore(idStore, outputDir);
    }

    static void ExportInfernoOnly(DirectoryInfo gameDir, DirectoryInfo outputDir, uint id,
        StructPropertyData mptEntry, StructPropertyData? umtEntry, StructPropertyData uitEntry,
        AcbAsset cueFile, List<CriAfs2Archive> banks, List<Stream> bankStreams)
    {
        string assetDir = mptEntry.GetValue<string>("AssetDirectory");
        string chartPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_03.mer";
        // The modify side falls back to the expert chart's cue when no track.wav
        // is present, so compare against expert (normal only as a fallback).
        string expertPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_02.mer";
        string normalPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_00.mer";
        string? comparePath = File.Exists(expertPath) ? expertPath : File.Exists(normalPath) ? normalPath : null;

        // Preflight before writing anything.
        if (!File.Exists(chartPath) || comparePath == null)
        {
            Console.WriteLine($"{id:0000} inferno-only export missing chart file(s) ({chartPath}" +
                (comparePath == null ? $", {expertPath} and {normalPath}" : "") + "), skipping song untouched");
            return;
        }

        Song.ChartContainer compare = new Song.ChartContainer(comparePath, new NotationReadArgs());
        Song.ChartContainer inf = new Song.ChartContainer(chartPath, new NotationReadArgs());

        byte[]? trackWav = null;
        if (compare.Entry.AudioFile != inf.Entry.AudioFile)
            trackWav = ExtractCueWav(cueFile, banks, bankStreams, inf.Entry.AudioFile);

        int genreId = TryGet<int>(mptEntry, "ScoreGenre", out int rawGenre) ? rawGenre : -1;
        string genreDir = genreId >= 0 && genreId < GENRE_DIRS.Length ? GENRE_DIRS[genreId] : "Invalid";
        Song.SongInfo meta = BuildMeta(mptEntry, mptEntry.GetValue<string>("MusicMessage"), genreDir,
            mptEntry.GetValue<float>("DifficultyInfernoLv"), infernoOnly: true);
        Song.SongExtra extra = BuildExtra(mptEntry, umtEntry, uitEntry, mptEntry.GetValue<float>("DifficultyInfernoLv"));

        DirectoryInfo outDir = new DirectoryInfo($"{outputDir}/Inferno/{id}");
        Directory.CreateDirectory(outDir.ToString());
        Console.WriteLine($"{id:0000} {outDir} (inferno only)");

        File.WriteAllText($"{outDir}/meta.toml", TomletMain.TomlStringFrom(meta));
        File.WriteAllText($"{outDir}/extra.toml", TomletMain.TomlStringFrom(extra));
        WriteRawFields($"{outDir}/raw_fields.toml", mptEntry, umtEntry, uitEntry);
        File.Copy(chartPath, $"{outDir}/inferno.mer", overwrite: true);
        if (trackWav != null) File.WriteAllBytes($"{outDir}/track.wav", trackWav);
    }

    static Song.SongInfo BuildMeta(StructPropertyData mptEntry, string title, string genreDir, float diffInferno, bool infernoOnly)
    {
        List<Song.ChartDifficulty> difficulties = new();
        if (!infernoOnly)
        {
            // Normal/hard/expert are always listed, at whatever level (incl. >= 10).
            difficulties.Add(new Song.ChartDifficulty
            {
                Name = "normal",
                Difficulty = mptEntry.GetValue<float>("DifficultyNormalLv"),
                Designer = mptEntry.GetValue<string>("NotesDesignerNormal")
            });
            difficulties.Add(new Song.ChartDifficulty
            {
                Name = "hard",
                Difficulty = mptEntry.GetValue<float>("DifficultyHardLv"),
                Designer = mptEntry.GetValue<string>("NotesDesignerHard")
            });
            difficulties.Add(new Song.ChartDifficulty
            {
                Name = "expert",
                Difficulty = mptEntry.GetValue<float>("DifficultyExtremeLv"),
                Designer = mptEntry.GetValue<string>("NotesDesignerExpert")
            });
        }
        if (diffInferno != 0.0f)
        {
            difficulties.Add(new Song.ChartDifficulty
            {
                Name = "inferno",
                Difficulty = diffInferno,
                Designer = mptEntry.GetValue<string>("NotesDesignerInferno")
            });
        }

        return new Song.SongInfo
        {
            Title = title,
            Artist = mptEntry.GetValue<string>("ArtistMessage"),
            Rubi = mptEntry.GetValue<string>("Rubi"),
            Bpm = mptEntry.GetValue<string>("Bpm"),
            Genre = genreDir,
            PreviewStart = mptEntry.GetValue<float>("PreviewBeginTime"),
            PreviewLength = mptEntry.GetValue<float>("PreviewSeconds"),
            Difficulties = difficulties.ToArray()
        };
    }

    // Export EVERYTHING the tables carry (audit 17): every field the modify side
    // synthesizes a default for is captured here so a round-trip keeps the real
    // values. Fields absent from a row are left at the SongExtra default rather
    // than failing the song; raw_fields.toml still records exactly what was there.
    static Song.SongExtra BuildExtra(StructPropertyData mptEntry, StructPropertyData? umtEntry,
        StructPropertyData? uitEntry, float diffInferno)
    {
        Song.SongExtra extra = new();

        // --- MusicParameterTable ---
        List<int> tags = new();
        for (int i = 0; i < 10; i++)
            tags.Add(TryGet<int>(mptEntry, $"MusicTagForUnlock{i}", out int tag) ? tag : 0);
        extra.Tags = tags.ToArray();

        Assign<string>(mptEntry, "MovieAssetName", v => extra.MovieAsset = v);
        Assign<string>(mptEntry, "MovieAssetNameHard", v => extra.MovieAssetHard = v);
        Assign<string>(mptEntry, "MovieAssetNameExpert", v => extra.MovieAssetExpert = v);
        Assign<string>(mptEntry, "MovieAssetNameInferno", v => extra.MovieAssetInferno = v);
        Assign<bool>(mptEntry, "bWaccaOriginal", v => extra.Original = v);
        Assign<string>(mptEntry, "CopyrightMessage", v => extra.Copyright = v);
        Assign<string>(mptEntry, "HashTag", v => extra.Hashtag = v);
        Assign<uint>(mptEntry, "VersionNo", v => extra.VersionNo = v);
        Assign<ulong>(mptEntry, "WorkBuffer", v => extra.WorkBuffer = v);
        // Raw genre index (-1 if absent); meta Genre/folder derive from it.
        extra.ScoreGenre = TryGet<int>(mptEntry, "ScoreGenre", out int genreId) ? genreId : -1;
        Assign<int>(mptEntry, "WaccaPointCost", v => extra.WaccaPointCost = v);
        Assign<byte>(mptEntry, "bCollaboration", v => extra.Collaboration = v);
        Assign<byte>(mptEntry, "TrainingLevel", v => extra.TrainingLevel = v);
        Assign<bool>(mptEntry, "bRecommend", v => extra.Recommend = v);
        Assign<float>(mptEntry, "ClearNormaRateNormal", v => extra.ClearNormaNormal = v);
        Assign<float>(mptEntry, "ClearNormaRateHard", v => extra.ClearNormaHard = v);
        Assign<float>(mptEntry, "ClearNormaRateExtreme", v => extra.ClearNormaExpert = v);
        Assign<float>(mptEntry, "ClearNormaRateInferno", v => extra.ClearNormaInferno = v);
        Assign<bool>(mptEntry, "bValidCulture_ja_JP", v => extra.ValidCultureJaJp = v);
        Assign<bool>(mptEntry, "bValidCulture_en_US", v => extra.ValidCultureEnUs = v);
        Assign<bool>(mptEntry, "bValidCulture_zh_Hant_TW", v => extra.ValidCultureZhHantTw = v);
        Assign<bool>(mptEntry, "bValidCulture_en_HK", v => extra.ValidCultureEnHk = v);
        Assign<bool>(mptEntry, "bValidCulture_en_SG", v => extra.ValidCultureEnSg = v);
        Assign<bool>(mptEntry, "bValidCulture_ko_KR", v => extra.ValidCultureKoKr = v);
        // The modify side writes these as "bValidCulture_h_Hans_CN_*" (missing z);
        // accept both spellings so either table generation round-trips.
        AssignFirst<bool>(mptEntry, v => extra.ValidCultureZhHansCnGuest = v,
            "bValidCulture_zh_Hans_CN_Guest", "bValidCulture_h_Hans_CN_Guest");
        AssignFirst<bool>(mptEntry, v => extra.ValidCultureZhHansCnGeneral = v,
            "bValidCulture_zh_Hans_CN_GeneralMember", "bValidCulture_h_Hans_CN_GeneralMember");
        AssignFirst<bool>(mptEntry, v => extra.ValidCultureZhHansCnVip = v,
            "bValidCulture_zh_Hans_CN_VipMember", "bValidCulture_h_Hans_CN_VipMember");
        Assign<bool>(mptEntry, "bValidCulture_Offline", v => extra.ValidCultureOffline = v);
        Assign<bool>(mptEntry, "bValidCulture_NoneActive", v => extra.ValidCultureNoneActive = v);

        // --- UnlockMusicTable ---
        if (umtEntry != null)
        {
            if (TryGet<long>(umtEntry, "ItemActivateStartTime", out long release))
                extra.ReleaseDate = DateHelper.FromWaccaTime((long)release);
            if (TryGet<long>(umtEntry, "ItemActivateEndTime", out long disable))
                extra.DisableDate = DateHelper.FromWaccaTime((long)disable);
            Assign<bool>(umtEntry, "bIsInitItem", v => extra.InitItem = v);
            Assign<bool>(umtEntry, "bRequirePurchase", v => extra.RequirePurchase = v);
            Assign<int>(umtEntry, "RequiredMusicOpenWaccaPoint", v => extra.RequiredWPCost = v);
            Assign<bool>(umtEntry, "bVipPreOpen", v => extra.VipPreOpen = v);
            Assign<int>(umtEntry, "GainWaccaPoint", v => extra.GainWaccaPoint = v);
            Assign<long>(umtEntry, "AdaptStartTime", v => extra.AdaptStartTime = v);
            Assign<long>(umtEntry, "AdaptEndTime", v => extra.AdaptEndTime = v);
            Assign<string>(umtEntry, "NameTag", v => extra.NameTag = v);
            Assign<string>(umtEntry, "ExplanationTextTag", v => extra.ExplanationTextTag = v);
        }

        // --- UnlockInfernoTable ---
        if (diffInferno != 0.0f && uitEntry != null)
        {
            if (TryGet<long>(uitEntry, "ItemActivateStartTime", out long infRelease))
                extra.InfReleaseDate = DateHelper.FromWaccaTime((long)infRelease);
            if (TryGet<long>(uitEntry, "ItemActivateEndTime", out long infDisable))
                extra.InfDisableDate = DateHelper.FromWaccaTime((long)infDisable);
            Assign<bool>(uitEntry, "bIsInitItem", v => extra.InfInitItem = v);
            // HAHA do not ask why this had to be done: some UIT rows lack
            // bRequirePurchase, and those default to requiring purchase.
            extra.InfRequirePurchase = TryGet<bool>(uitEntry, "bRequirePurchase", out bool infPurchase) ? infPurchase : true;
            Assign<int>(uitEntry, "RequiredInfernoOpenWaccaPoint", v => extra.InfWPCost = v);
            Assign<bool>(uitEntry, "bVipPreOpen", v => extra.InfVipPreOpen = v);
            Assign<int>(uitEntry, "GainWaccaPoint", v => extra.InfGainWaccaPoint = v);
            Assign<string>(uitEntry, "NameTag", v => extra.InfNameTag = v);
            Assign<string>(uitEntry, "ExplanationTextTag", v => extra.InfExplanationTextTag = v);
        }

        return extra;
    }

    // Returns null (with a warning naming the cue) instead of throwing:
    // some charts point at cues that are not in the cue sheet
    // ('empty.ogg', the 6269/6270/6274/6275/6278/6279 group), and losing
    // the audio must not lose the charts/meta/jacket with it.
    static byte[]? ExtractCueWav(AcbAsset cueFile, List<CriAfs2Archive> banks, List<Stream> bankStreams, string cueName)
    {
        Cue? cue;
        try { cue = cueFile.GetCue(cueName); }
        catch (KeyNotFoundException) { cue = null; }
        Track? track = (cue?.TrackIds != null && cue.TrackIds.Length > 1)
            ? cueFile.GetTrack(cue.TrackIds[1]) : null;
        CriAfs2Archive? bank = (track != null && track.StreamAwbPortNo < banks.Count)
            ? banks[track.StreamAwbPortNo] : null;
        CriAfs2Entry? entry = bank?.GetById(track!.StreamAwbId);
        if (entry == null)
        {
            Console.WriteLine($"\tWARNING: audio cue '{cueName}' not found in cue sheet, track.wav not written -- supply it by hand");
            return null;
        }
        byte[] hcaBytes = new byte[entry.Length];
        using var trackStream = entry.Open(bankStreams[track.StreamAwbPortNo]);
        // A single Read() may return short; ReadExactly fills the buffer or throws.
        trackStream.ReadExactly(hcaBytes);
        return AudioHelper.ConvertHCAToWAV(hcaBytes);
    }

    // Sidecar dump of EVERY property on the song's MPT/UMT/UIT rows, so nothing
    // is lost even if it has no typed extra.toml field yet (e.g. any bingo*
    // field). Not read back by the modify side; it is the lossless record.
    static void WriteRawFields(string path, StructPropertyData mptEntry,
        StructPropertyData? umtEntry, StructPropertyData? uitEntry)
    {
        StringBuilder sb = new();
        sb.AppendLine("# Raw MusicParameterTable / UnlockMusicTable / UnlockInfernoTable row dump.");
        sb.AppendLine("# Every property as exported, including fields with no typed extra.toml");
        sb.AppendLine("# counterpart. Informational only; not read back on import.");
        AppendRawSection(sb, "music_parameter", mptEntry);
        if (umtEntry != null) AppendRawSection(sb, "unlock_music", umtEntry);
        if (uitEntry != null) AppendRawSection(sb, "unlock_inferno", uitEntry);
        File.WriteAllText(path, sb.ToString());
    }

    static void AppendRawSection(StringBuilder sb, string section, StructPropertyData entry)
    {
        sb.AppendLine();
        sb.AppendLine($"[{section}]");
        HashSet<string> seen = new();
        foreach (PropertyData prop in entry.Value)
        {
            string name = prop.Name.ToString();
            if (name.Contains("bingo", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"\tBingo field {section}.{name} captured in raw_fields.toml (no typed import field)");

            string key = TableDiffCommand.Key(name);
            if (!seen.Add(key))
            {
                int suffix = 2;
                while (!seen.Add($"{key}__{suffix}")) suffix++;
                key = $"{key}__{suffix}";
            }
            sb.AppendLine($"{key} = {RawTomlValue(prop)}");
        }
    }

    static string RawTomlValue(PropertyData prop)
    {
        try
        {
            return prop switch
            {
                BytePropertyData v => TableDiffCommand.StringValue((long)v.Value),
                Int8PropertyData v => TableDiffCommand.StringValue((long)v.Value),
                Int16PropertyData v => TableDiffCommand.StringValue((long)v.Value),
                UInt16PropertyData v => TableDiffCommand.StringValue((long)v.Value),
                IntPropertyData v => TableDiffCommand.StringValue((long)v.Value),
                UInt32PropertyData v => TableDiffCommand.StringValue((long)v.Value),
                Int64PropertyData v => TableDiffCommand.StringValue(v.Value),
                // TOML integers are signed 64-bit; keep bigger ulongs lossless as strings.
                UInt64PropertyData v => v.Value <= (ulong)long.MaxValue
                    ? TableDiffCommand.StringValue((long)v.Value)
                    : TableDiffCommand.StringValue(v.Value.ToString(CultureInfo.InvariantCulture)),
                FloatPropertyData v => TableDiffCommand.StringValue(v.Value),
                DoublePropertyData v => TableDiffCommand.StringValue(v.Value),
                BoolPropertyData v => TableDiffCommand.StringValue(v.Value),
                StrPropertyData v => TableDiffCommand.StringValue(v.Value?.Value ?? ""),
                ArrayPropertyData v => $"[ {string.Join(", ", v.Value.Select(RawTomlValue))} ]",
                StructPropertyData v => "{ " + string.Join(", ",
                    v.Value.GroupBy(p => TableDiffCommand.Key(p.Name.ToString()))
                        .Select(g => $"{g.Key} = {RawTomlValue(g.Last())}")) + " }",
                // Name/enum/anything else: full JSON fingerprint, still lossless.
                _ => TableDiffCommand.StringValue(JsonConvert.SerializeObject(prop, UAsset.jsonSettings)),
            };
        }
        catch (Exception e)
        {
            return TableDiffCommand.StringValue($"<unreadable {prop.GetType().Name}: {e.Message}>");
        }
    }

    static bool TryGet<T>(StructPropertyData entry, string property, out T value)
    {
        try
        {
            return entry.TryGetValue<T>(property, out value);
        }
        catch (Exception)
        {
            // Present but not convertible to T (e.g. enum byte): treat as absent.
            value = default!;
            return false;
        }
    }

    static void Assign<T>(StructPropertyData entry, string property, Action<T> setter)
    {
        if (TryGet<T>(entry, property, out T value)) setter(value);
    }

    static void AssignFirst<T>(StructPropertyData entry, Action<T> setter, params string[] properties)
    {
        foreach (string property in properties)
        {
            if (TryGet<T>(entry, property, out T value))
            {
                setter(value);
                return;
            }
        }
    }

    static string GenerateSlug(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        if (name.Contains("|")) name = name.Split(new[] { '|' }, 2)[1].Trim(); // Very situational, but for my dataset this extracts latin-character written names
        name = name.Trim();

        // Windows-illegal characters become their full-width lookalikes, so the
        // folder still reads like the title. Unconditional: on Linux
        // GetInvalidFileNameChars() would let most of these through.
        StringBuilder slug = new();
        foreach (char c in name)
        {
            switch (c)
            {
                case '<': slug.Append('\uFF1C'); break; // ＜
                case '>': slug.Append('\uFF1E'); break; // ＞
                case ':': slug.Append('\uFF1A'); break; // ：
                case '"': slug.Append('\uFF02'); break; // ＂
                case '/': slug.Append('\uFF0F'); break; // ／
                case '\\': slug.Append('\uFF3C'); break; // ＼
                case '|': slug.Append('\uFF5C'); break; // ｜
                case '?': slug.Append('\uFF1F'); break; // ？
                case '*': slug.Append('\uFF0A'); break; // ＊
                case ' ': slug.Append('_'); break;
                case '-':
                case '.':
                case ',': break; // stripped, as before
                default:
                    slug.Append(c < ' ' || c == '\u007F' ? '_' : c);
                    break;
            }
        }

        string result = slug.ToString().TrimEnd('.', ' ');

        // Windows reserved device names (dots are stripped above, so the whole
        // slug is the base name).
        string upper = result.ToUpperInvariant();
        if ((upper is "CON" or "PRN" or "AUX" or "NUL")
            || (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT"))
                && upper[3] >= '1' && upper[3] <= '9'))
        {
            result += "_";
        }

        return result;
    }
}
