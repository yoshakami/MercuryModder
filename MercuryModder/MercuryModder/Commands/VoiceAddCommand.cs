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

public class VoiceAddCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("voiceadd", "Voice inject")
        {
            new Option<DirectoryInfo>("--audio") {
                Description = "Path to a folder with .wav files to be swapped in",
                Required = true
            },
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Path to the clean game base directory (WindowsNoEditor)",
                Required = true
            },
            new Option<DirectoryInfo>("--output") {
                Description = "Path to the output modified data",
                Required = true
            },
        };
        
        cmd.SetAction(Command);
        
        return cmd;
    }

    public static void Command(ParseResult result)
    {
        DirectoryInfo audioDir = result.GetValue<DirectoryInfo>("--audio");
        DirectoryInfo gameDir = result.GetValue<DirectoryInfo>("--gameDir");
        DirectoryInfo outputDir = result.GetValue<DirectoryInfo>("--output");

        string awbPath = $"{outputDir}/Mercury/Content/Sound/Voice/MER_VOICE_MOD.awb";
        // Refuse up front if a previous run already produced this AWB:
        // re-running would append a duplicate-named AWB row and leave
        // the new row's hash zeroed. Delete/rename it to run again.
        if (File.Exists(awbPath))
            throw new InvalidOperationException(
                $"{awbPath} already exists; refusing to run voiceadd again over it. " +
                "Delete or rename it (and use a clean MER_VOICE cue sheet) first.");

        var audioFiles = audioDir.EnumerateFiles("*.wav")
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        if (audioFiles.Count == 0)
            throw new InvalidOperationException($"No .wav files found in {audioDir}; nothing to add");

        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Voice/MER_VOICE.uasset");
        CriAfs2Archive awb = new CriAfs2Archive();
        uint awbCounter = 0;
        var awbId = (uint)cueFile.AddAwb("MER_VOICE_MOD");

        var seenCues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in audioFiles)
        {
            string cueName = Path.GetFileNameWithoutExtension(file.Name);
            Console.WriteLine(cueName);
            if (!seenCues.Add(cueName))
                throw new InvalidOperationException($"Multiple .wav files for cue '{cueName}'; refusing to add it twice");

            byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile(file.FullName);
            var hca = new HcaTrack(hcaBytes);
            awb.Add(new CriAfs2Entry
            {
                Id = awbCounter,
                FilePath = new FileInfo(Path.ChangeExtension(file.FullName, "hca"))
            });

            // Actual channels/sample rate and cue length from the HCA.
            var trackId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, -1, 1, -1, hca.Channels, hca.SampleRate);
            cueFile.AddCue(cueName, new int[] { trackId }, checked((int)hca.Milliseconds));
            awbCounter += 1;
        }

        Directory.CreateDirectory($"{outputDir}/Mercury/Content/Sound/Voice/");
        // CreateNew, for the same reason as the existence check above.
        using (var awbFile = File.Open(awbPath, FileMode.CreateNew))
        {
            awb.Write(awbFile);
        }

        byte[] hash;
        using (var awbStream = File.Open(awbPath, FileMode.Open))
        {
            hash = MD5.HashData(awbStream);
        }
        cueFile.SetAwbHash("MER_VOICE_MOD", hash);
        cueFile.SetAwbHeader((int)awbId, awb.Header);

        cueFile.Save($"{outputDir}/Mercury/Content/Sound/Voice/MER_VOICE.uasset");
    }
}
