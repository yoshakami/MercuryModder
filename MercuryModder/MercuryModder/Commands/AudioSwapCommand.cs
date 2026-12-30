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

public class AudioSwapCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("audioswap", "Audio swap (WIP)")
        {
            new Option<DirectoryInfo>("--audio") {
                Description = "Path to a folder with .wav files to be swapped in",
                Required = true
            },
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Path to the modified game base directory (WindowsNoEditor)",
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

        string awbPath = $"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM_V74.awb";
        // Refuse up front if a previous run already produced this AWB:
        // re-running would append a duplicate-named AWB row and leave
        // the new row's hash zeroed. Delete/rename it (and restore a
        // clean MER_BGM cue sheet) to run audioswap again.
        if (File.Exists(awbPath))
            throw new InvalidOperationException(
                $"{awbPath} already exists; refusing to run audioswap again over it. " +
                "Restore a clean game copy (or delete the .awb and the modded MER_BGM cue sheet) first.");

        var audioFiles = Directory.EnumerateFiles(audioDir.ToString(), "*.wav")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        if (audioFiles.Count == 0)
            throw new InvalidOperationException($"No .wav files found in {audioDir}; nothing to swap");

        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        CriAfs2Archive awb = new CriAfs2Archive();
        var awbId = (uint)cueFile.AddAwb("MER_BGM_V74");

        uint awbEntryId = 0;
        var seenCues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var newAudio in audioFiles)
        {
            var cueName = Path.GetFileNameWithoutExtension(newAudio);
            Console.WriteLine($"Cue name: {cueName}");
            if (!seenCues.Add(cueName))
                throw new InvalidOperationException($"Multiple .wav files for cue '{cueName}'; refusing to swap it twice");

            var originalCue = cueFile.GetCue(cueName);
            if (originalCue.TrackIds.Length == 0)
                throw new InvalidDataException($"Cue '{cueName}' has no tracks to swap");

            // Preserve the cue's track count and each track's command
            // index / loop flag / extension data, instead of forcing
            // exactly two tracks (speaker + headphone).
            var originalTracks = originalCue.TrackIds
                .Select(id => cueFile.GetTrack(id))
                .ToList();
            byte loopFlag = Convert.ToByte(originalTracks[0].waveRow["LoopFlag"]);

            byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile(newAudio, loopFlag != 1);
            HcaTrack hca = new HcaTrack(hcaBytes);
            awb.Add(new CriAfs2Entry
            {
                Id = awbEntryId,
                FilePath = new FileInfo(Path.ChangeExtension(newAudio, "hca"))
            });

            var trackIds = new int[originalTracks.Count];
            var extIds = new List<short>();
            for (int i = 0; i < originalTracks.Count; i++)
            {
                var originalTrack = originalTracks[i];
                short commandIndex = Convert.ToInt16(originalTrack.row["CommandIndex"]);
                byte trackLoopFlag = Convert.ToByte(originalTrack.waveRow["LoopFlag"]);
                int extValue = Convert.ToInt32(originalTrack.waveRow["ExtensionData"]);
                if (extValue == ushort.MaxValue) extValue = -1; // "no extension data" sentinel
                if (extValue < short.MinValue || extValue > short.MaxValue)
                    throw new InvalidDataException($"Cue '{cueName}' track {i}: ExtensionData {extValue} does not fit in short");
                short extId = (short)extValue;
                if (extId != -1 && !extIds.Contains(extId)) extIds.Add(extId);

                // Actual channels/sample rate from the new HCA, not the
                // 2ch/48000 defaults.
                trackIds[i] = cueFile.AddTrack(awbEntryId, awbId, hca.NumSamples, commandIndex,
                    trackLoopFlag, extId, hca.Channels, hca.SampleRate);
            }
            awbEntryId += 1;

            var cueNameId = cueFile.CueNameTable.Rows
                .Select((cueNameRow, index) => new { cueNameRow, index })
                .SkipWhile(pair => pair.cueNameRow.GetValue<string>("CueName") != cueName)
                .Select(pair => pair.index)
                .FirstOrDefault(-1);
            if (cueNameId == -1) throw new Exception($"Could not find cue {cueName}");

            var cueIndex = cueFile.CueNameTable.Rows[cueNameId].GetValue<ushort>("CueIndex");

            var cue = cueFile.CueTable.Rows[cueIndex];
            // Cue length must describe the new audio, not the original.
            cue["Length"] = checked((int)hca.Milliseconds);
            var sequenceId = cue.GetValue<ushort>("ReferenceIndex");
            var sequence = cueFile.SequenceTable.Rows[sequenceId];

            sequence["NumTracks"] = checked((short)trackIds.Length);
            var trackIndex = new byte[trackIds.Length * 2];
            for (int i = 0; i < trackIds.Length; i++) Buffer.BlockCopy(BitConverter.GetBytes(checked((ushort)trackIds[i])).Reverse().ToArray(), 0, trackIndex, i * 2, 2);
            sequence["TrackIndex"] = trackIndex;

            foreach (short extId in extIds)
            {
                if (cueFile.WaveformExtensionDataTable == null || extId < 0 || extId >= cueFile.WaveformExtensionDataTable.Rows.Count)
                    throw new InvalidDataException($"Cue '{cueName}': waveform extension data {extId} is missing from the cue sheet");
                var wavExt = cueFile.WaveformExtensionDataTable.Rows[extId];
                wavExt["LoopStart"] = (uint) 0;
                wavExt["LoopEnd"] = checked((uint) hca.NumSamples);
            }
        }

        // CreateNew: the existence check above is the friendly error,
        // this makes sure we can never truncate/append over an AWB
        // that appeared in the meantime.
        using (var awbFile = File.Open(awbPath, FileMode.CreateNew))
        {
            awb.Write(awbFile);
        }

        byte[] hash;
        using (var awbStream = File.Open(awbPath, FileMode.Open))
        {
            hash = MD5.HashData(awbStream);
        }
        cueFile.SetAwbHash("MER_BGM_V74", hash);
        cueFile.SetAwbHeader((int)awbId, awb.Header);

        File.WriteAllBytes(($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.acb"), cueFile.GetCueFile());
        cueFile.Save($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");

        // Deliberately no cleanup: the .hca files next to the user's
        // .wav files are an encoding cache (reused by mtime), and
        // deleting every .hca in the folder also deleted the user's
        // own files. They are left in place.
    }
}
