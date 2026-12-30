using System.ComponentModel;
using SonicAudioLib.CriMw;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;
using VGAudio.Containers;
using VGAudio.Formats.CriHca;
using VGAudio.Formats;
using VGAudio.Containers.Hca;

namespace MercuryModder.Assets;

// TODO: Based on https://github.com/LazyBone152/XV2-Tools/blob/master/Xv2CoreLib/HCA/HcaMetadata.cs

public class HcaTrack
{
    private const ushort ADX_SIGNATURE = 0x80;

    public bool IsValidAudioFile { get; private set; }


    //Fmt
    public byte Channels { get; private set; }
    public ushort SampleRate { get; private set; }
    public int FrameCount { get; private set; }
    public int NumSamples { get; private set; }

    public uint Milliseconds { get { return checked((uint)(DurationSeconds * 1000.0)); } }
    // Prefer the exact sample count: FrameCount * 1024 overstates the
    // length by up to a frame of padding. Fall back to frames only when
    // the header carries no sample count.
    public double DurationSeconds { get { return NumSamples > 0 ? (double)NumSamples / SampleRate : BlocksToSeconds(checked((uint)FrameCount), SampleRate); } }
    public TimeSpan Duration { get { return TimeSpan.FromSeconds(DurationSeconds); } }

    //Loop
    public bool HasLoopData { get; private set; }
    public uint LoopStart { get; private set; } //HCA = frames
    public uint LoopEnd { get; private set; } //HCA = frames

    public double LoopStartSeconds { get { return BlocksToSeconds(LoopStart, SampleRate); } }
    public double LoopEndSeconds { get { return BlocksToSeconds(LoopEnd, SampleRate); } }

    public uint LoopStartMs => checked((uint)((LoopStart * 1024.0) / SampleRate * 1000f));
    public uint LoopEndMs => checked((uint)((LoopEnd * 1024.0) / SampleRate * 1000f));

    public uint LoopStartSamples { get { return BlocksToSamples(LoopStart); } }
    public uint LoopEndSamples { get { return BlocksToSamples(LoopEnd); } }

    public HcaTrack(byte[] bytes)
    {
        IAudioReader reader = new HcaReader();
        var audio = reader.ReadWithConfig(bytes);
        IAudioFormat format = audio.AudioFormat;
        CriHcaFormat hca = audio.Audio.GetFormat<CriHcaFormat>();

        if (hca?.Hca == null) throw new InvalidDataException("Not a valid HCA file (no HCA header)");
        if (hca.Hca.SampleRate <= 0) throw new InvalidDataException($"HCA has invalid sample rate {hca.Hca.SampleRate}");
        if (hca.Hca.ChannelCount <= 0) throw new InvalidDataException($"HCA has invalid channel count {hca.Hca.ChannelCount}");

        HasLoopData = hca.Hca.Looping;
        // Checked narrowing: throw on out-of-range values instead of
        // silently wrapping them into lying metadata.
        // Only meaningful when looping; a non-looping header may carry
        // negative placeholders, which must not wrap to huge values.
        LoopStart = HasLoopData ? checked((uint)hca.Hca.LoopStartFrame) : 0;
        LoopEnd = HasLoopData ? checked((uint)hca.Hca.LoopEndFrame) : 0;

        FrameCount = hca.Hca.FrameCount;
        Channels = checked((byte)hca.Hca.ChannelCount);
        SampleRate = checked((ushort)hca.Hca.SampleRate);
        NumSamples = hca.Hca.SampleCount;

        IsValidAudioFile = true;
    }

    private static uint BlocksToMs(uint blocks, ushort sampleRate)
    {
        return checked((uint)((blocks * 1024.0) / sampleRate * 1000f));
    }

    private static double BlocksToSeconds(uint blocks, ushort sampleRate)
    {
        return (blocks * 1024.0) / sampleRate;
    }

    private static uint BlocksToSamples(uint blocks)
    {
        return checked((uint)(blocks * 1024.0));
    }
}
