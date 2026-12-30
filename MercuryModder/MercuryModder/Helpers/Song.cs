using SaturnData.Notation.Core;
using SaturnData.Notation.Serialization;
using Tomlet;
using Tomlet.Attributes;

namespace MercuryModder.Helpers;

public class Song
{
    public DirectoryInfo Directory;
    public SongInfo Info { get; private set; }
    public SongExtra? Extra { get ; private set; }

    public ChartContainer Normal { get; private set; }
    public ChartContainer Hard { get; private set; }
    public ChartContainer Expert { get; private set; }
    public ChartContainer? Inferno { get; private set; }

    public SongLoadType LoadType { get; private set; }

    // Canonical genre folder names (also used for genre indexing elsewhere).
    public static readonly string[] GENRES = new string[] { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC" };

    public Song(DirectoryInfo songDirectory)
    {
        Directory = songDirectory;
    }

    // Case-insensitive canonicalisation of a genre / "Inferno" folder name.
    // Returns null when the name is neither a known genre nor Inferno.
    public static string? CanonicalParentName(string? name)
    {
        if (name == null) return null;
        foreach (var genre in GENRES)
        {
            if (string.Equals(name, genre, StringComparison.OrdinalIgnoreCase)) return genre;
        }
        if (string.Equals(name, "Inferno", StringComparison.OrdinalIgnoreCase)) return "Inferno";
        return null;
    }

    public string GetRelativePath()
    {
        var parent = CanonicalParentName(Directory.Parent?.Name) ?? Directory.Parent?.Name ?? "";
        return $"{parent}/{Directory.Name}";
    }

    public static Song Load(string songDir)
    {
        var songDirectory = new DirectoryInfo(songDir);

        var merFiles = songDirectory.GetFiles("*.mer");
        var satFiles = songDirectory.GetFiles("*.sat");
        satFiles = satFiles.Concat(songDirectory.GetFiles("*.map")).ToArray();

        if (merFiles.Length != 0 && satFiles.Length != 0) throw new Exception($"Song directory can only contain .sat/.map or .mer files, not both ({songDir})");

        if (merFiles.Length != 0) return LoadMer(songDirectory);
        if (satFiles.Length != 0) return LoadSat(songDirectory);

        throw new Exception($"Song directory does not contain any chart files ({songDir})");
    }

    private static SongExtra LoadExtra(DirectoryInfo songDirectory)
    {
        var extraPath = songDirectory.ToString() + "/extra.toml";
        SongExtra extra = new();
        if (File.Exists(extraPath)) extra = TomletMain.To<SongExtra>(File.ReadAllText(extraPath)) ?? new SongExtra();
        extra.Tags ??= Array.Empty<int>();
        return extra;
    }

    // Genre from meta.toml wins when present and valid; otherwise the
    // (canonicalised) parent folder name is used. Never overwrites a
    // valid meta genre with the folder name.
    private static void ResolveGenre(SongInfo meta, DirectoryInfo songDirectory)
    {
        var metaGenre = CanonicalParentName(meta.Genre);
        if (metaGenre != null && metaGenre != "Inferno")
        {
            meta.Genre = metaGenre;
            return;
        }
        var folderGenre = CanonicalParentName(songDirectory.Parent?.Name);
        if (folderGenre != null && folderGenre != "Inferno")
        {
            meta.Genre = folderGenre;
        }
        // Otherwise leave whatever meta said (possibly null/invalid);
        // CheckSong reports it as a problem instead of us guessing.
    }

    // Validate + apply [[difficulties]] from meta.toml.
    // A present-but-malformed entry (missing/unknown name, missing
    // difficulty, duplicate) is a hard error, raised while loading,
    // i.e. before anything is written. A missing designer keeps the
    // chart's own designer. Entries for dummy (missing) charts are
    // validated but not applied, so a meta inferno entry can never
    // advertise an Inferno chart that does not exist.
    private static void ApplyDifficulties(SongInfo meta, DirectoryInfo songDirectory,
        ChartContainer normal, ChartContainer hard, ChartContainer expert, ChartContainer inferno)
    {
        if (meta.Difficulties == null) return;

        var containers = new Dictionary<string, ChartContainer>
        {
            { "normal", normal },
            { "hard", hard },
            { "expert", expert },
            { "inferno", inferno },
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var diff in meta.Difficulties)
        {
            if (diff == null || string.IsNullOrWhiteSpace(diff.Name))
                throw new Exception($"[meta.toml] {songDirectory}: [[difficulties]] entry is missing its \"name\"");
            var name = diff.Name.Trim().ToLowerInvariant();
            if (!containers.ContainsKey(name))
                throw new Exception($"[meta.toml] {songDirectory}: [[difficulties]] entry has unknown name \"{diff.Name}\" (expected normal/hard/expert/inferno)");
            if (!seen.Add(name))
                throw new Exception($"[meta.toml] {songDirectory}: duplicate [[difficulties]] entry for \"{name}\"");
            if (diff.Difficulty == null)
                throw new Exception($"[meta.toml] {songDirectory}: [[difficulties]] entry \"{name}\" is missing its \"difficulty\"");

            var container = containers[name];
            if (container.Dummy) continue; // never dress up a dummy chart
            container.Entry.Level = diff.Difficulty.Value;
            if (!string.IsNullOrEmpty(diff.Designer)) container.Entry.NotesDesigner = diff.Designer;
            container.Entry.NotesDesigner ??= "";
        }
    }

    // If meta.toml gave no usable preview length, fall back to the
    // preview stored in the first real chart.
    private static void ResolvePreview(SongInfo meta, params ChartContainer[] containers)
    {
        if (meta.PreviewLength > 0) return;
        foreach (var container in containers)
        {
            if (container == null || container.Dummy) continue;
            var length = (container.Entry.PreviewEnd.Time - container.Entry.PreviewBegin.Time) / 1000f;
            if (length > 0)
            {
                meta.PreviewStart = container.Entry.PreviewBegin.Time / 1000f;
                meta.PreviewLength = length;
                return;
            }
        }
    }

    public static Song LoadSat(DirectoryInfo songDirectory)
    {
        SongExtra extra = LoadExtra(songDirectory);

        var nra = new NotationReadArgs();

        // Missing N/H/E charts get a dummy at level 0.1 (the game
        // accepts that; level 0 can hide the song). A missing Inferno
        // dummy stays at level 0, which is how the game hides it.
        ChartContainer normal = ChartContainer.GetDummy(0.1f);
        ChartContainer hard = ChartContainer.GetDummy(0.1f);
        ChartContainer expert = ChartContainer.GetDummy(0.1f);
        ChartContainer inferno = ChartContainer.GetDummy(0f);

        var files = songDirectory.GetFiles("*.sat");
        files = files.Concat(songDirectory.GetFiles("*.map")).ToArray();
        var seenDifficulties = new HashSet<Difficulty>();
        foreach (var file in files.OrderBy(f => f.FullName, StringComparer.Ordinal))
        {
            var cc = new ChartContainer(file.FullName, nra);

            if (cc.Entry.Difficulty != Difficulty.Normal &&
                cc.Entry.Difficulty != Difficulty.Hard &&
                cc.Entry.Difficulty != Difficulty.Expert &&
                cc.Entry.Difficulty != Difficulty.Inferno)
            {
                Console.WriteLine($"ignored {file.FullName}: unknown chart difficulty {cc.Entry.Difficulty}");
                continue;
            }
            if (!seenDifficulties.Add(cc.Entry.Difficulty))
                throw new Exception($"[LoadSat] Duplicate {cc.Entry.Difficulty} chart in {songDirectory} ({file.Name})");

            if (cc.Entry.Difficulty == Difficulty.Normal) normal = cc;
            if (cc.Entry.Difficulty == Difficulty.Hard) hard = cc;
            if (cc.Entry.Difficulty == Difficulty.Expert) expert = cc;
            if (cc.Entry.Difficulty == Difficulty.Inferno) inferno = cc;
        }

        // TODO: Kinda scuffed but best way to do it for now?
        SongInfo? meta = null;
        if (!normal.Dummy) meta = SongInfo.FromEntry(normal.Entry);
        else if (!hard.Dummy) meta = SongInfo.FromEntry(hard.Entry);
        else if (!expert.Dummy) meta = SongInfo.FromEntry(expert.Entry);
        else if (!inferno.Dummy) meta = SongInfo.FromEntry(inferno.Entry);

        if (meta == null)
        {
            throw new Exception($"[LoadSat] No difficulty with metadata provided for {songDirectory}");
        }

        // meta.toml is honoured for .sat songs too when present:
        // non-empty fields override the chart-derived metadata.
        var metaPath = songDirectory.ToString() + "/meta.toml";
        if (File.Exists(metaPath))
        {
            var fileMeta = TomletMain.To<SongInfo>(File.ReadAllText(metaPath));
            if (fileMeta != null)
            {
                if (!string.IsNullOrEmpty(fileMeta.Title)) meta.Title = fileMeta.Title;
                if (!string.IsNullOrEmpty(fileMeta.Artist)) meta.Artist = fileMeta.Artist;
                if (!string.IsNullOrEmpty(fileMeta.Rubi)) meta.Rubi = fileMeta.Rubi;
                if (!string.IsNullOrEmpty(fileMeta.Bpm)) meta.Bpm = fileMeta.Bpm;
                if (!string.IsNullOrEmpty(fileMeta.Genre)) meta.Genre = fileMeta.Genre;
                if (fileMeta.PreviewLength > 0)
                {
                    meta.PreviewStart = fileMeta.PreviewStart;
                    meta.PreviewLength = fileMeta.PreviewLength;
                }
                meta.Difficulties = fileMeta.Difficulties;
            }
        }

        ResolveGenre(meta, songDirectory);
        ApplyDifficulties(meta, songDirectory, normal, hard, expert, inferno);
        ResolvePreview(meta, normal, hard, expert, inferno);

        return new Song(songDirectory)
        {
            Info = meta,
            Normal = normal,
            Hard = hard,
            Expert = expert,
            Inferno = inferno,
            LoadType = SongLoadType.LOAD_SAT,
            Extra = extra
        };
    }

    public static Song LoadMer(DirectoryInfo songDirectory)
    {
        var metaPath = songDirectory.ToString() + "/meta.toml";
        if (!File.Exists(metaPath)) throw new Exception($"[LoadMer] Song directory {songDirectory} does not contain a meta.toml file");
        var meta = TomletMain.To<SongInfo>(File.ReadAllText(metaPath));

        SongExtra extra = LoadExtra(songDirectory);

        var nra = new NotationReadArgs();

        // Load all difficulties with dummy values and replace with proper charts.
        // Missing N/H/E: dummy level 0.1. Missing Inferno: dummy level 0.
        ChartContainer normal = ChartContainer.GetDummy(0.1f);
        ChartContainer hard = ChartContainer.GetDummy(0.1f);
        ChartContainer expert = ChartContainer.GetDummy(0.1f);
        ChartContainer inferno = ChartContainer.GetDummy(0f);

        var knownNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "normal.mer", "normal" },
            { "0.mer", "normal" },
            { "hard.mer", "hard" },
            { "1.mer", "hard" },
            { "expert.mer", "expert" },
            { "2.mer", "expert" },
            { "inferno.mer", "inferno" },
            { "3.mer", "inferno" },
        };
        var seenSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in songDirectory.GetFiles("*.mer").OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (!knownNames.TryGetValue(file.Name, out var slot))
            {
                Console.WriteLine($"ignored {file.FullName}: unknown .mer filename (expected normal/0, hard/1, expert/2 or inferno/3 .mer)");
                continue;
            }
            if (seenSlots.TryGetValue(slot, out var previous))
                throw new Exception($"[LoadMer] Duplicate {slot} chart in {songDirectory}: both {previous} and {file.Name} present");
            seenSlots[slot] = file.Name;

            var cc = new ChartContainer(file.FullName, nra);
            if (slot == "normal") normal = cc;
            else if (slot == "hard") hard = cc;
            else if (slot == "expert") expert = cc;
            else if (slot == "inferno") inferno = cc;
        }

        ResolveGenre(meta, songDirectory);
        ApplyDifficulties(meta, songDirectory, normal, hard, expert, inferno);
        ResolvePreview(meta, normal, hard, expert, inferno);

        return new Song(songDirectory)
        {
            Info = meta,
            Normal = normal,
            Hard = hard,
            Expert = expert,
            Inferno = inferno,
            LoadType = SongLoadType.LOAD_MER,
            Extra = extra
        };
    }

    public class SongInfo
    {
        [TomlProperty("title")]
        public string Title { get; set; }
        [TomlProperty("artist")]
        public string Artist { get; set; }
        [TomlProperty("rubi")]
        public string Rubi { get; set; }
        [TomlProperty("bpm")]
        public string Bpm { get; set; }
        // TODO: Hack for backcompat with prerelease version
        [TomlProperty("genre")]
        public string Genre
        {
            get => _genre;
            set
            {
                if (value == "Anime/POP") _genre = "Anipop";
                else if (value == "HARDCORE TANO*C") _genre = "TanoC";
                else _genre = CanonicalParentName(value) ?? value;
            }
        }

        public string GenreOffline
        {
            get
            {
                if (_genre == "Vocaloid") return "Variety";
                if (_genre == "2_5D") return "Variety";
                return _genre;
            }
        }
        private string _genre;
        [TomlProperty("preview_start")]
        public float PreviewStart { get; set; }
        [TomlProperty("preview_length")]
        public float PreviewLength { get; set; }

        // TODO: Maybe get rid of this?
        [TomlProperty("difficulties")]
        public ChartDifficulty[]? Difficulties { get; set; }


        public static SongInfo FromEntry(Entry entry)
        {
            return new SongInfo()
            {
                Title = entry.Title,
                Artist = entry.Artist,
                Rubi = entry.Reading,
                Bpm = entry.BpmMessage,
                PreviewStart = entry.PreviewBegin.Time / 1000f,
                PreviewLength = (entry.PreviewEnd.Time - entry.PreviewBegin.Time) / 1000f
            };
        }
    }

    public class ChartDifficulty
    {
        public static string[] DIFFICULTIES = ["normal", "hard", "expert", "inferno"];


        [TomlProperty("name")]
        public string? Name { get; set; }
        [TomlProperty("difficulty")]
        public float? Difficulty { get; set; }
        [TomlProperty("designer")]
        public string? Designer { get; set; }

        public int DifficultyId { get => Name == null ? -1 : Array.IndexOf(DIFFICULTIES, Name.Trim().ToLowerInvariant()); }
    }


    public class ChartContainer
    {
        public Chart Chart;
        public Entry Entry;
        public string FileName;
        private bool _dummy = false;
        public bool Dummy { get => _dummy; }

        public ChartContainer(string path, NotationReadArgs nra)
        {
            Chart = NotationSerializer.ToChart(path, nra, out var chartExceptions);
            if (chartExceptions.Count != 0) throw new ExceptionList($"Exceptions occured while loading chart for \"{path}\"", chartExceptions);
            Entry = NotationSerializer.ToEntry(path, nra, out var entryExceptions);
            if (entryExceptions.Count != 0) throw new ExceptionList($"Exceptions occured while loading entry for \"{path}\"", entryExceptions);

            if (path.EndsWith(".mer") && Entry.ChartFormatVersion != ChartFormatVersion.Mer) throw new ExceptionList("Received a Sat format file with a .mer extension", []);

            FileName = Path.GetFileName(path);
            Chart.Build(Entry);
        }

        public ChartContainer(Chart chart, Entry entry)
        {
            Chart = chart;
            Entry = entry;
        }

        public static ChartContainer GetDummy(float difficulty)
        {
            var assembly = typeof(ChartContainer).Assembly;
            Stream resource = assembly.GetManifestResourceStream("MercuryModder.MercuryModder.Resources.dummy.mer");
            List<string> linesList = new List<string>();
            using (StreamReader reader = new StreamReader(resource))
            {
                while (!reader.EndOfStream) linesList.Add(reader.ReadLine());
            }
            string[] lines = linesList.ToArray();

            NotationReadArgs nra = new NotationReadArgs();
            Chart chart = NotationSerializer.ToChart(lines, nra, out var chartExceptions);
            Entry entry = NotationSerializer.ToEntry(lines, nra, out var entryExceptions);

            chart.Build(entry);

            entry.Title = "Dummy chart";
            entry.Artist = "MercuryModder";
            // Dummy designer is "-" (never null, never a fake name that
            // could leak into the tables as a real designer).
            entry.NotesDesigner = "-";
            entry.Level = difficulty;
            entry.ClearThreshold = 0f;

            ChartContainer cc = new ChartContainer(chart, entry);
            cc._dummy = true;

            return cc;
        }
    }

    public enum SongLoadType
    {
        LOAD_MER,
        LOAD_SAT
    }

    public enum SongTag
    {
        NONE = 0,
        // Genre
        Original = 1,
        Jpop = 2,
        Anime = 3,
        Vocaloid = 4,
        _25D = 5,
        AniPop = 6,
        Variety = 7,
        Touhou = 8,
        // ?
        SCORE_ROTATION = 1000,
        SCORE_HIGH_SPEED = 1001,
        // Artist
        tanoc = 10000,
        redalice = 10001,
        tpazolite = 10002,
        usao = 10003,
        plight = 10004,
        djgenki = 10005,
        djnoriken = 10006,
        massivenewkrew = 10007,
        djmyosuke = 10008,
        kobaryo = 10009,
        aran = 10010,
        minamotoya = 10011,
        kentavez = 10012,
        noizenecio = 10013,
        srav3r = 10014,
        getty = 10015,
        laur = 10016,
        gram = 10017,
        arufa = 10100,
        vtuber = 10101,
        kizunaai = 10102,
        hololive = 10103,
        cosmo = 10104,
        sakuzyo = 10105,
        camellia = 10106,
        // Collabs
        COLLAB_GROOVE_COASTER = 10200,
        COLLAB_BLEND_S = 10201,
        COLLAB_PRETTY_SERIES = 10202,
        COLLAB_DANMACHI = 10203,
        COLLAB_LANOTA = 10204,
        COLLAB_D4DJ = 10205,
        COLLAB_AZURLANE = 10206,
        COLLAB_ARCAEA = 10207,
        COLLAB_MUSEDASH = 10208,
        DIVE_WITH_YOU = 10209,
        // Boss
        BOSS_XTREME = 20000,
        BOSS_TENSHI = 20001,
    }

    // Everything extra.toml can carry. Defaults reproduce the values
    // modify used to hardcode, so existing extra.toml files (and songs
    // without one) inject exactly as before.
    public class SongExtra
    {
        [TomlProperty("release_date")]
        public DateTimeOffset? ReleaseDate { get; set; }

        [TomlProperty("inf_release_date")]
        public DateTimeOffset? InfReleaseDate { get; set; }

        [TomlProperty("disable_date")]
        public DateTimeOffset? DisableDate { get; set; }

        [TomlProperty("inf_disable_date")]
        public DateTimeOffset? InfDisableDate { get; set; }

        [TomlProperty("tags")]
        // Raw ints, not the SongTag enum: builds contain tag values the
        // enum does not declare (40022, 40025, ... in Nana+), and Tomlet
        // refuses to serialize undeclared enum values, losing the song.
        public int[] Tags { get; set; } = {};

        [TomlProperty("movie_asset")]
        public string MovieAsset { get; set; } = "-";

        [TomlProperty("movie_asset_hard")]
        public string MovieAssetHard { get; set; } = "-";

        [TomlProperty("movie_asset_expert")]
        public string MovieAssetExpert { get; set; } = "-";

        [TomlProperty("movie_asset_inferno")]
        public string MovieAssetInferno { get; set; } = "-";

        [TomlProperty("copyright")]
        public string Copyright { get; set; } = "-";

        [TomlProperty("hashtag")]
        public string Hashtag { get; set; } = "Nim_WAC";

        [TomlProperty("init_item")]
        public bool InitItem { get; set; } = true;

        [TomlProperty("inf_init_item")]
        public bool InfInitItem { get; set; } = true;

        [TomlProperty("require_purchase")]
        public bool RequirePurchase { get; set; } = false;

        [TomlProperty("required_wp_cost")]
        public int RequiredWPCost { get; set; } = 0;

        [TomlProperty("vip_pre_open")]
        public bool VipPreOpen { get; set; } = false;

        [TomlProperty("gain_wacca_point")]
        public int GainWaccaPoint { get; set; } = 0;

        // Raw wacca time values (not dates), written as-is.
        [TomlProperty("adapt_start_time")]
        public long AdaptStartTime { get; set; } = 0;

        [TomlProperty("adapt_end_time")]
        public long AdaptEndTime { get; set; } = 0;

        [TomlProperty("inf_require_purchase")]
        public bool InfRequirePurchase { get; set; } = false;

        [TomlProperty("inf_wp_cost")]
        public int InfWPCost { get; set; } = 0;

        [TomlProperty("inf_vip_pre_open")]
        public bool InfVipPreOpen { get; set; } = false;

        [TomlProperty("inf_gain_wacca_point")]
        public int InfGainWaccaPoint { get; set; } = 0;

        [TomlProperty("original")]
        public bool Original { get; set; } = false;

        [TomlProperty("collaboration")]
        public byte Collaboration { get; set; } = 0;

        [TomlProperty("training_level")]
        public byte TrainingLevel { get; set; } = 0;

        [TomlProperty("wacca_point_cost")]
        public int WaccaPointCost { get; set; } = 0;

        // 0 = use the --version option.
        [TomlProperty("version_no")]
        public uint VersionNo { get; set; } = 0;

        [TomlProperty("recommend")]
        public bool Recommend { get; set; } = false;

        [TomlProperty("work_buffer")]
        public ulong WorkBuffer { get; set; } = 0;

        // -1 = derive from the genre; >= 0 is written raw.
        [TomlProperty("score_genre")]
        public int ScoreGenre { get; set; } = -1;

        // -1 = chart ClearThreshold when available, else the auto
        // threshold for the difficulty.
        [TomlProperty("clear_norma_normal")]
        public float ClearNormaNormal { get; set; } = -1f;

        [TomlProperty("clear_norma_hard")]
        public float ClearNormaHard { get; set; } = -1f;

        [TomlProperty("clear_norma_expert")]
        public float ClearNormaExpert { get; set; } = -1f;

        [TomlProperty("clear_norma_inferno")]
        public float ClearNormaInferno { get; set; } = -1f;

        [TomlProperty("valid_culture_ja_jp")]
        public bool ValidCultureJaJp { get; set; } = true;

        [TomlProperty("valid_culture_en_us")]
        public bool ValidCultureEnUs { get; set; } = true;

        [TomlProperty("valid_culture_zh_hant_tw")]
        public bool ValidCultureZhHantTw { get; set; } = true;

        [TomlProperty("valid_culture_en_hk")]
        public bool ValidCultureEnHk { get; set; } = true;

        [TomlProperty("valid_culture_en_sg")]
        public bool ValidCultureEnSg { get; set; } = true;

        [TomlProperty("valid_culture_ko_kr")]
        public bool ValidCultureKoKr { get; set; } = true;

        [TomlProperty("valid_culture_zh_hans_cn_guest")]
        public bool ValidCultureZhHansCnGuest { get; set; } = true;

        [TomlProperty("valid_culture_zh_hans_cn_general")]
        public bool ValidCultureZhHansCnGeneral { get; set; } = true;

        [TomlProperty("valid_culture_zh_hans_cn_vip")]
        public bool ValidCultureZhHansCnVip { get; set; } = true;

        [TomlProperty("valid_culture_offline")]
        public bool ValidCultureOffline { get; set; } = true;

        [TomlProperty("valid_culture_none_active")]
        public bool ValidCultureNoneActive { get; set; } = false;

        // Empty = fall back to the song title (previous behaviour).
        [TomlProperty("name_tag")]
        public string NameTag { get; set; } = "";

        [TomlProperty("explanation_text_tag")]
        public string ExplanationTextTag { get; set; } = "";

        [TomlProperty("inf_name_tag")]
        public string InfNameTag { get; set; } = "";

        [TomlProperty("inf_explanation_text_tag")]
        public string InfExplanationTextTag { get; set; } = "";
    }
}
