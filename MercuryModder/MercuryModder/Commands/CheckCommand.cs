using System.CommandLine;
using MercuryModder.Helpers;
using SkiaSharp;

namespace MercuryModder.Commands;

public class CheckCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("check", "Go through the custom tracks and ensure the files are correct.")
        {
            new Option<DirectoryInfo>("--tracks") {
                Description = "Path to a directory with the custom tracks",
                Required = true
            },
            new Option<bool>("--info") {
                Description = "Whether to print song information",
                Required = false
            }
        };

        cmd.SetAction(Command);

        return cmd;
    }

    // Used both as dir names and for genre indexing
    static string[] GENRES = new string[] { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC", "Invalid7", "Invalid8" };

    // Find a direct child directory by name, case-insensitively.
    private static string? FindChildDir(string parent, string name)
    {
        if (!Directory.Exists(parent)) return null;
        foreach (var dir in Directory.GetDirectories(parent))
        {
            if (string.Equals(Path.GetFileName(dir), name, StringComparison.OrdinalIgnoreCase)) return dir;
        }
        return null;
    }

    public static void Command(ParseResult result)
    {
        DirectoryInfo trackDir = result.GetValue<DirectoryInfo>("--tracks");
        bool printInfo = result.GetValue<bool>("--info");

        // Anything at the top level that is not a genre / Inferno
        // folder is not checked; say so instead of staying silent.
        if (trackDir.Exists)
        {
            foreach (var dir in trackDir.EnumerateDirectories().OrderBy(d => d.FullName, StringComparer.Ordinal))
            {
                if (Song.CanonicalParentName(dir.Name) == null)
                    Console.WriteLine($"ignored {dir.FullName}: not a genre or Inferno folder");
            }
        }

        foreach (var genre in GENRES)
        {
            var genreDir = FindChildDir(trackDir.ToString(), genre);

            if (genreDir == null)
            {
                Console.WriteLine($"Genre directory {Path.Combine(trackDir.ToString(), genre)} does not exist");
                continue;
            }

            foreach (var songDir in Directory.GetDirectories(genreDir).OrderBy(d => d, StringComparer.Ordinal))
            {
                try
                {
                    var song = Song.Load(songDir);

                    CheckSong(song, out var problems, out var warnings);
                    if (problems.Length != 0)
                    {
                        Console.WriteLine($"[FAIL] {songDir}");
                    }
                    else if (warnings.Length != 0)
                    {
                        Console.WriteLine($"[WARN] {songDir}");
                    }
                    else
                    {
                        Console.WriteLine($"[ OK ] {songDir}");
                    }

                    if (printInfo) PrintSong(song);

                    foreach (var prob in problems) Console.WriteLine($"\t[E] {prob}");
                    foreach (var warn in warnings) Console.WriteLine($"\t[W] {warn}");
                }
                catch (ExceptionList e)
                {
                    Console.WriteLine(e);
                    Console.WriteLine($"[FAIL] SaturnData errored while loading song from {songDir}, see System.Exception lines above");
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[FAIL] Errored while loading song from {songDir}");
                    Console.WriteLine(e);
                }
            }
        }

        var infernoDir = FindChildDir(trackDir.ToString(), "Inferno");
        if (infernoDir != null)
        {
            var seenInfernoIds = new Dictionary<int, string>();
            foreach (var songDir in Directory.GetDirectories(infernoDir).OrderBy(d => d, StringComparer.Ordinal))
            {
                try
                {
                    if (!int.TryParse(Path.GetFileName(songDir), out int songId))
                    {
                        Console.WriteLine($"[FAIL] {songDir}: Inferno folder name is not a numeric song ID");
                        continue;
                    }
                    if (seenInfernoIds.TryGetValue(songId, out var previous))
                    {
                        Console.WriteLine($"[FAIL] {songDir}: duplicate Inferno ID {songId} (also {previous})");
                        continue;
                    }
                    seenInfernoIds[songId] = songDir;

                    Song song = Song.Load(songDir);
                    bool hasSeparateAudio = File.Exists($"{song.Directory}/track.wav") ||
                                            File.Exists($"{song.Directory}/track-inferno.wav");

                    CheckInferno(song, out var problems, out var warnings);
                    if (problems.Length != 0)
                    {
                        Console.WriteLine($"[FAIL] {songDir}");
                    }
                    else if (warnings.Length != 0)
                    {
                        Console.WriteLine($"[WARN] {songDir}");
                    }
                    else
                    {
                        Console.WriteLine($"[ OK ] Inferno for song {songId}");
                    }

                    if (printInfo)
                    {
                        Console.WriteLine($"\tChart Inferno: {song.Inferno.Entry.Level:00.00} - {song.Inferno.Entry.NotesDesigner}");
                        Console.WriteLine($"\tSeparate audio: {hasSeparateAudio}");
                    }

                    foreach (var prob in problems) Console.WriteLine($"\t[E] {prob}");
                    foreach (var warn in warnings) Console.WriteLine($"\t[W] {warn}");
                } catch (Exception e)
                {
                    Console.WriteLine($"[FAIL] Errored while loading inferno chart from {songDir}");
                    Console.WriteLine(e);
                }
            }
        }
    }

    public static void PrintSong(Song song)
    {
        Console.WriteLine($"\tLoad type: {song.LoadType}");
        Console.WriteLine($"\tTitle: {song.Info.Title}");
        Console.WriteLine($"\tRubi: {song.Info.Rubi}");
        Console.WriteLine($"\tArtist: {song.Info.Artist}");
        Console.WriteLine($"\tBpm: {song.Info.Bpm}");
        Console.WriteLine($"\tGenre: {song.Info.Genre}");
        Console.WriteLine($"\tPreview: {TimeSpan.FromSeconds(song.Info.PreviewStart):mm\\:ss}-{TimeSpan.FromSeconds(song.Info.PreviewStart + song.Info.PreviewLength):mm\\:ss}");
        // TODO: Add lines for extra data
        if (!song.Normal.Dummy) Console.WriteLine($"\tChart Normal : {song.Normal.Entry.Level:00.00} - {song.Normal.Entry.NotesDesigner} ({song.Normal.FileName})");
        else Console.WriteLine($"\tChart Normal : Missing");
        if (!song.Hard.Dummy) Console.WriteLine($"\tChart Hard   : {song.Hard.Entry.Level:00.00} - {song.Hard.Entry.NotesDesigner} ({song.Hard.FileName})");
        else Console.WriteLine($"\tChart Hard   : Missing");
        if (!song.Expert.Dummy) Console.WriteLine($"\tChart Expert : {song.Expert.Entry.Level:00.00} - {song.Expert.Entry.NotesDesigner} ({song.Expert.FileName})");
        else Console.WriteLine($"\tChart Expert : Missing");
        if (!song.Inferno.Dummy) Console.WriteLine($"\tChart Inferno: {song.Inferno.Entry.Level:00.00} - {song.Inferno.Entry.NotesDesigner} ({song.Inferno.FileName})");
    }

    // Level rules shared by every difficulty (Inferno included):
    // allowed 0..15.96 inclusive; outside that, NaN or Infinity is a
    // problem. 14.67-14.96 and 15.67-15.96 only warn (crash/jank
    // without a modded exe).
    private static void CheckLevel(string difficultyName, float level, List<string> probs, List<string> warns)
    {
        if (float.IsNaN(level) || float.IsInfinity(level))
        {
            probs.Add($"{difficultyName} has invalid level {level}");
            return;
        }
        if (level < 0f || level > 15.96f)
        {
            probs.Add($"{difficultyName} has level {level:00.00} outside the allowed 0-15.96 range");
            return;
        }
        if ((14.67f <= level && level <= 14.96f) || (15.67f <= level && level <= 15.96f))
            warns.Add($"{difficultyName} has level set to {level:00.00} which can crash/jank the game unless patched");
    }

    // All track*.wav files in a song folder, keyed by lowercase name.
    // Unknown names and zero-byte files are problems, never ignored.
    private static Dictionary<string, FileInfo> TrackWavFiles(Song song, List<string> probs)
    {
        var found = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in song.Directory.GetFiles("*.wav").OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var lower = file.Name.ToLowerInvariant();
            if (!lower.StartsWith("track")) continue;
            if (found.ContainsKey(lower))
            {
                probs.Add($"Duplicate audio file {file.Name}");
                continue;
            }
            found[lower] = file;
            if (file.Length == 0) probs.Add($"{file.Name} is zero bytes");
        }
        return found;
    }

    private static readonly string[] KNOWN_TRACK_WAVS =
        { "track.wav", "track-normal.wav", "track-hard.wav", "track-expert.wav", "track-inferno.wav" };

    public static bool CheckSong(Song song, out string[] problems, out string[] warnings)
    {
        var probs = new List<string>();
        var warns = new List<string>();

        if (string.IsNullOrEmpty(song.Info.Title)) probs.Add("Song title is not defined/empty");
        if (string.IsNullOrEmpty(song.Info.Rubi)) probs.Add("Song rubi/reading is not defined/empty");
        if (string.IsNullOrEmpty(song.Info.Artist)) probs.Add("Song artist is not defined/empty");
        if (string.IsNullOrEmpty(song.Info.Bpm)) probs.Add("Song Bpm is not defined/empty");
        if (string.IsNullOrEmpty(song.Info.Genre) || Array.IndexOf(GENRES, song.Info.Genre) == -1)
            probs.Add($"Invalid genre {song.Info.Genre}");

        if (float.IsNaN(song.Info.PreviewStart) || float.IsInfinity(song.Info.PreviewStart) || song.Info.PreviewStart < 0)
            probs.Add($"Invalid preview_start {song.Info.PreviewStart}");
        if (float.IsNaN(song.Info.PreviewLength) || float.IsInfinity(song.Info.PreviewLength) || song.Info.PreviewLength < 0)
            probs.Add($"Invalid preview_length {song.Info.PreviewLength}");
        else if (song.Info.PreviewLength == 0)
            warns.Add("Preview length is 0");

        if (song.Extra != null && song.Extra.Tags != null && song.Extra.Tags.Length > 10)
            probs.Add($"Too many tags ({song.Extra.Tags.Length}); at most 10 fit in the table");

        if (!File.Exists(Path.Join(song.Directory.ToString(), "jacket.png")))
        {
            probs.Add("jacket.png is missing");
        } else {
            var image = SKImage.FromEncodedData($"{song.Directory}/jacket.png");
            if (image == null)
            {
                probs.Add("jacket.png is corrupt/unreadable");
            }
            else
            {
                if (image.Width != image.Height) warns.Add("Jacket is not square");
                if (image.Width != 256 && image.Width != 512) warns.Add("Jacket is not 256x256 or 512x512 (modify will resize it to 256x256)");
                image.Dispose();
            }
        }

        // Exact valid audio sets: track.wav alone, track.wav +
        // track-inferno.wav, or the full per-difficulty set
        // track-{normal,hard,expert}.wav (+ optional track-inferno.wav).
        var wavFiles = TrackWavFiles(song, probs);
        foreach (var name in wavFiles.Keys)
        {
            if (!KNOWN_TRACK_WAVS.Contains(name))
                probs.Add($"Unknown audio file {wavFiles[name].Name} (expected track.wav and/or track-{{normal,hard,expert,inferno}}.wav)");
        }
        bool hasBase = wavFiles.ContainsKey("track.wav");
        bool hasNormal = wavFiles.ContainsKey("track-normal.wav");
        bool hasHard = wavFiles.ContainsKey("track-hard.wav");
        bool hasExpert = wavFiles.ContainsKey("track-expert.wav");
        bool hasInfernoWav = wavFiles.ContainsKey("track-inferno.wav");
        bool sharedSet = hasBase && !hasNormal && !hasHard && !hasExpert;
        bool perDiffSet = !hasBase && hasNormal && hasHard && hasExpert;
        if (!sharedSet && !perDiffSet)
        {
            probs.Add("Invalid audio file set: provide track.wav (optionally + track-inferno.wav), " +
                      "or track-normal.wav + track-hard.wav + track-expert.wav (optionally + track-inferno.wav)");
        }
        if (hasInfernoWav && song.Inferno.Dummy)
            warns.Add("track-inferno.wav provided but there is no Inferno chart");

        if (song.Normal.Dummy) warns.Add("Normal diff was not provided");
        if (song.Hard.Dummy) warns.Add("Hard diff was not provided");
        if (song.Expert.Dummy) warns.Add("Expert diff was not provided");
        if (song.Normal.Dummy && song.Hard.Dummy && song.Expert.Dummy && song.Inferno.Dummy) probs.Add("No chart was provided");

        var diffs = new List<Song.ChartContainer>()
        {
            song.Normal,
            song.Hard,
            song.Expert,
            song.Inferno,
        };
        foreach (var diff in diffs)
        {
            if (diff.Dummy) continue; // Don't print warnings about dummy diffs

            var difficultyName = diff.Entry.Difficulty.ToString();
            if (string.IsNullOrEmpty(diff.Entry.NotesDesigner)) warns.Add($"{difficultyName} note designer is empty");
            if (diff.Entry.Level == 0f) warns.Add($"{difficultyName} has level set to 0 (can make the song not show up)");
            CheckLevel(difficultyName, (float)diff.Entry.Level, probs, warns);
        }

        problems = probs.ToArray();
        warnings = warns.ToArray();
        return problems.Length == 0 && warnings.Length == 0;
    }

    public static bool CheckInferno(Song song, out string[] problems, out string[] warnings)
    {
        var probs = new List<string>();
        var warns = new List<string>();

        if (song.Extra != null && song.Extra.Tags != null && song.Extra.Tags.Length > 10)
            probs.Add($"Too many tags ({song.Extra.Tags.Length}); at most 10 fit in the table");

        // Inferno-only audio: nothing (reuse the Expert cue),
        // track.wav, or track-inferno.wav. Anything else is a problem.
        var wavFiles = TrackWavFiles(song, probs);
        foreach (var name in wavFiles.Keys)
        {
            if (name != "track.wav" && name != "track-inferno.wav")
                probs.Add($"Unknown audio file {wavFiles[name].Name} in Inferno folder (expected track.wav or track-inferno.wav)");
        }
        if (wavFiles.ContainsKey("track.wav") && wavFiles.ContainsKey("track-inferno.wav"))
            probs.Add("Both track.wav and track-inferno.wav provided; keep only one");

        if (song.Inferno.Dummy)
        {
            probs.Add("Inferno chart not provided");
        }
        else
        {
            if (string.IsNullOrEmpty(song.Inferno.Entry.NotesDesigner)) probs.Add("Inferno diff note designer is empty");
            if (song.Inferno.Entry.Level == 0f) probs.Add("Inferno diff has level set to 0");
            CheckLevel("Inferno", (float)song.Inferno.Entry.Level, probs, warns);
        }

        problems = probs.ToArray();
        warnings = warns.ToArray();
        return problems.Length == 0 && warnings.Length == 0;
    }
}
