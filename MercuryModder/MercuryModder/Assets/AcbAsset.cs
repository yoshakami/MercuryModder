using System.ComponentModel;
using System.Formats.Asn1;
using SonicAudioLib.CriMw;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Assets;

public class AcbAsset
{
    public UAsset Asset;

    // Root UTF table in ACB
    public CriTable MainTable;

    // All necessary "child" tables from ACB to inject songs
    public CriTable WaveformTable;
    public CriTable SynthTable;
    public CriTable TrackEventTable;
    public CriTable TrackTable;
    public CriTable SequenceTable;
    public CriTable CueTable;
    public CriTable CueNameTable;
    public CriTable StreamAwbTable;
    public CriTable StreamAwbHeadersTable;
    public CriTable WaveformExtensionDataTable;

    private Dictionary<string, ushort> cueNames = new();
    private Dictionary<ushort, Cue> cues = new();
    private Dictionary<ushort, Track> tracks = new();

    public bool IsInline = false;

    private uint lastCueID;

    public AcbAsset(string path)
    {
        // Extract the ACB contents out of the asset
        Asset = new UAsset(path, true, EngineVersion.VER_UE4_19);
        var cueSheet = Asset.Exports.FirstOrDefault() as NormalExport
            ?? throw new InvalidDataException($"{path}: first export is not a cue sheet (NormalExport)");
        if (cueSheet.Extras == null || cueSheet.Extras.Length < 20)
            throw new InvalidDataException($"{path}: cue sheet has no ACB data (Extras missing or shorter than the 20-byte prefix)");
        var cueData = cueSheet.Extras.ToList().Skip(20).ToArray();

        // Parse the root table
        MainTable = new CriTable();
        MainTable.Load(cueData);
        if (MainTable.Rows.Count == 0)
            throw new InvalidDataException($"{path}: ACB root table has no rows");

        // Parse relevant tables. Required tables fail with the field
        // named; optional ones (AWB hash/header, waveform extension)
        // may be absent and are then left null.
        WaveformTable = LoadChildTable("WaveformTable", required: true);
        SynthTable = LoadChildTable("SynthTable", required: true);
        TrackEventTable = LoadChildTable("TrackEventTable", required: true);
        TrackTable = LoadChildTable("TrackTable", required: true);
        SequenceTable = LoadChildTable("SequenceTable", required: true);
        CueTable = LoadChildTable("CueTable", required: true);
        CueNameTable = LoadChildTable("CueNameTable", required: true);
        StreamAwbTable = LoadChildTable("StreamAwbHash", required: false, minLength: 17);
        StreamAwbHeadersTable = LoadChildTable("StreamAwbAfs2Header", required: false, minLength: 1);
        WaveformExtensionDataTable = LoadChildTable("WaveformExtensionDataTable", required: false, minLength: 1);

        SetFieldDefault(CueTable, "UserData", "");
        SetFieldDefault(SynthTable, "VoiceLimitGroupName", "");
        SetFieldDefault(TrackTable, "TargetName", "");
        SetFieldDefault(TrackTable, "TargetAcbName", "");

        for (int i = 0; i < CueNameTable.Rows.Count; i++)
        {
            var nameRow = CueNameTable.Rows[i];
            string cueName = nameRow.GetValue<string>("CueName")
                ?? throw new InvalidDataException($"CueNameTable row {i} has no CueName");
            int cueIndex = ReadInt(nameRow, "CueIndex", $"cue '{cueName}'");
            if (cueIndex < 0 || cueIndex > ushort.MaxValue)
                throw new InvalidDataException($"Cue '{cueName}' has out-of-range CueIndex {cueIndex}");
            if (!cueNames.TryAdd(cueName, (ushort)cueIndex))
                throw new InvalidDataException($"Duplicate cue name '{cueName}' in cue sheet");
        }

        for (int i = 0; i < CueTable.Rows.Count; i++)
        {
            var cueRow = CueTable.Rows[i];
            cues[checked((ushort) i)] = Cue.FromRow(this, cueRow, checked((ushort) i));

            var cueId = cueRow.GetValue<uint>("CueId");
            if (cueId > lastCueID) lastCueID = cueId;
        }

        for (int i = 0; i < TrackTable.Rows.Count; i++)
        {
            var trackRow = TrackTable.Rows[i];
            tracks[checked((ushort) i)] = Track.FromRow(this, trackRow);
        }
    }

    private CriTable LoadChildTable(string field, bool required, int minLength = 1)
    {
        byte[] data = MainTable.Rows[0][field] as byte[];
        if (data == null || data.Length < minLength)
        {
            if (required)
                throw new InvalidDataException($"ACB root table is missing required child table '{field}'");
            return null;
        }
        var table = new CriTable();
        table.Load(data);
        return table;
    }

    private static void SetFieldDefault(CriTable table, string field, object value)
    {
        var f = table.Fields[field];
        if (f != null) f.DefaultValue = value;
    }

    // CRI integer fields are not always stored in the CLR type a caller
    // would guess (short vs ushort), and unboxing the wrong one throws;
    // read through Convert so e.g. an EventIndex of -1 is seen as -1.
    internal static int ReadInt(CriRow row, string field, string context)
    {
        object raw = row[field]
            ?? throw new InvalidDataException($"{context}: missing field '{field}'");
        try
        {
            return Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"{context}: field '{field}' value '{raw}' is not a valid integer", e);
        }
    }

    internal static CriRow RowAt(CriTable table, int index, string context, string tableName)
    {
        if (table == null)
            throw new InvalidDataException($"{context}: {tableName} is missing from the cue sheet");
        if (index < 0 || index >= table.Rows.Count)
            throw new InvalidDataException($"{context}: {tableName} index {index} is out of range (table has {table.Rows.Count} rows)");
        return table.Rows[index];
    }

    public Cue GetCue(string name)
    {
        if (name == null || !cueNames.TryGetValue(name, out ushort index) || !cues.TryGetValue(index, out Cue cue))
            throw new KeyNotFoundException($"No cue named '{name}' in cue sheet");
        return cue;
    }

    public Track GetTrack(ushort id)
    {
        if (!tracks.TryGetValue(id, out Track track))
            throw new KeyNotFoundException($"No track with id {id} in cue sheet");
        return track;
    }

    public int AddAwb(string name)
    {
        if (StreamAwbTable == null)
            throw new InvalidOperationException("Cannot add an AWB: cue sheet has no StreamAwbHash table");
        if (StreamAwbTable.Rows.Any(row => (row["Name"] as string) == name))
            throw new InvalidOperationException($"AWB '{name}' already exists in cue sheet (refusing to add a duplicate row)");

        CriRow row = StreamAwbTable.NewRow();

        // Using a placeholder hash here since it won't be known until after all
        // tracks are added to the audio bank file
        row["Name"] = name;
        row["Hash"] = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

        StreamAwbTable.Rows.Add(row);
        return StreamAwbTable.Rows.Count - 1;
    }

    public void SetAwbHash(string name, byte[] hash)
    {
        if (hash == null || hash.Length != 16)
            throw new ArgumentException($"AWB hash for '{name}' must be 16 bytes (MD5), got {hash?.Length.ToString() ?? "null"}", nameof(hash));
        var row = StreamAwbTable?.Rows.FirstOrDefault(row => (row["Name"] as string) == name)
            ?? throw new KeyNotFoundException($"No AWB named '{name}' in cue sheet");
        row["Hash"] = hash;
    }

    public void SetAwbHeader(int index, byte[] header)
    {
        if (StreamAwbHeadersTable == null)
            throw new InvalidOperationException("Cannot set an AWB header: cue sheet has no StreamAwbAfs2Header table");
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), index, "AWB header index must not be negative");
        if (index >= StreamAwbHeadersTable.Rows.Count)
        {
            while (StreamAwbHeadersTable.Rows.Count <= index)
            {
                StreamAwbHeadersTable.Rows.Add(StreamAwbHeadersTable.NewRow());
            }
        }

        var row = StreamAwbHeadersTable.Rows[index];
        row["Header"] = header;
    }

    public int AddTrack(uint streamAwbId, uint streamAwbPortNo, int sampleCount, short commandIndex, int loopFlag = 1, short extData = -1, byte channels = 2, ushort sampleRate = 48000)
    {
        // Validate every narrowing cast up front, before mutating any
        // table, so an overflow throws instead of wrapping an id.
        int waveformId = WaveformTable.Rows.Count;
        int synthId = SynthTable.Rows.Count;
        int trackEventId = TrackEventTable.Rows.Count;
        if (streamAwbId > ushort.MaxValue) throw new OverflowException($"StreamAwbId {streamAwbId} does not fit in ushort");
        if (streamAwbPortNo > ushort.MaxValue) throw new OverflowException($"StreamAwbPortNo {streamAwbPortNo} does not fit in ushort");
        if (sampleCount < 0) throw new ArgumentOutOfRangeException(nameof(sampleCount), sampleCount, "Sample count must not be negative");
        if (loopFlag < 0 || loopFlag > byte.MaxValue) throw new OverflowException($"LoopFlag {loopFlag} does not fit in byte");
        if (waveformId > ushort.MaxValue) throw new OverflowException($"Waveform id {waveformId} does not fit in ushort");
        if (synthId > ushort.MaxValue) throw new OverflowException($"Synth id {synthId} does not fit in ushort");
        if (trackEventId > short.MaxValue) throw new OverflowException($"Track event id {trackEventId} does not fit in short (EventIndex)");

        var waveform = WaveformTable.NewRow();
        waveform["NumChannels"] = channels;
        waveform["LoopFlag"] = (byte)loopFlag;
        waveform["NumSamples"] = (uint)sampleCount;
        waveform["SamplingRate"] = sampleRate;
        waveform["ExtensionData"] = (short)extData;
        waveform["StreamAwbPortNo"] = (ushort)streamAwbPortNo;
        waveform["StreamAwbId"] = (ushort)streamAwbId;
        WaveformTable.Rows.Add(waveform);

        var synth = SynthTable.NewRow();
        var referenceItems = new byte[4];
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)1).Reverse().ToArray(), 0, referenceItems, 0, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)waveformId).Reverse().ToArray(), 0, referenceItems, 2, 2);
        synth["ReferenceItems"] = referenceItems;
        synth["ControlWorkArea1"] = (ushort)synthId;
        synth["ControlWorkArea2"] = (ushort)synthId;
        // synth["VoiceLimitGroupName"] = "";
        SynthTable.Rows.Add(synth);

        var trackEvent = TrackEventTable.NewRow();
        // TODO: Figure out what the commands do/are
        var command = new byte[10];
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)2000).Reverse().ToArray(), 0, command, 0, 2);
        command[2] = 4;
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)2).Reverse().ToArray(), 0, command, 3, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)synthId).Reverse().ToArray(), 0, command, 5, 2);
        command[7] = 0;
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)0).Reverse().ToArray(), 0, command, 8, 2);
        trackEvent["Command"] = command;
        TrackEventTable.Rows.Add(trackEvent);

        var track = TrackTable.NewRow();
        track["CommandIndex"] = commandIndex;
        track["EventIndex"] = (short)trackEventId;
        // track["TargetName"] = "";
        // track["TargetAcbName"] = "";
        TrackTable.Rows.Add(track);
        int trackId = TrackTable.Rows.Count - 1;
        // Keep the lookup dictionary in sync so GetTrack sees new tracks.
        tracks[checked((ushort)trackId)] = Track.FromRow(this, track);
        return trackId;
    }

    public uint AddCue(string name, int[] trackIds, int length, short commandIndex = 1)
    {
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("Cue name must not be null or empty", nameof(name));
        if (cueNames.ContainsKey(name))
            throw new InvalidOperationException($"Cue '{name}' already exists in cue sheet (refusing to add a duplicate)");
        if (trackIds == null)
            throw new ArgumentNullException(nameof(trackIds));
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "Cue length must not be negative");
        foreach (int trackId in trackIds)
        {
            if (trackId < 0 || trackId > ushort.MaxValue)
                throw new OverflowException($"Track id {trackId} for cue '{name}' does not fit in ushort");
        }
        if (trackIds.Length > short.MaxValue)
            throw new OverflowException($"Cue '{name}' has {trackIds.Length} tracks, more than fits in short (NumTracks)");

        var sequenceId = SequenceTable.Rows.Count;
        int cueIndex = CueTable.Rows.Count;
        if (sequenceId > short.MaxValue)
            throw new OverflowException($"Sequence id {sequenceId} for cue '{name}' does not fit in short (ReferenceIndex)");
        if (cueIndex > short.MaxValue)
            throw new OverflowException($"Cue index {cueIndex} for cue '{name}' does not fit in short (CueIndex)");
        if (lastCueID == uint.MaxValue)
            throw new OverflowException($"No cue ids left for cue '{name}'");

        var sequence = SequenceTable.NewRow();
        sequence["NumTracks"] = (short)trackIds.Length;
        var trackIndex = new byte[trackIds.Length * 2];
        for (int i = 0; i < trackIds.Length; i++) Buffer.BlockCopy(BitConverter.GetBytes((ushort)trackIds[i]).Reverse().ToArray(), 0, trackIndex, i * 2, 2);
        sequence["TrackIndex"] = trackIndex;
        sequence["CommandIndex"] = commandIndex;
        sequence["ControlWorkArea1"] = (ushort) sequenceId;
        sequence["ControlWorkArea2"] = (ushort) sequenceId;
        SequenceTable.Rows.Add(sequence);

        uint cueId = lastCueID + 1;
        lastCueID += 1;
        var cue = CueTable.NewRow();
        cue["CueId"] = cueId;
        cue["ReferenceIndex"] = (short)sequenceId;
        cue["Length"] = (int)length;
        CueTable.Rows.Add(cue);

        var cueName = CueNameTable.NewRow();
        cueName["CueName"] = name;
        cueName["CueIndex"] = (short)cueIndex;
        CueNameTable.Rows.Add(cueName);

        // Keep the lookup dictionaries in sync so GetCue sees new cues.
        cueNames[name] = checked((ushort)cueIndex);
        cues[checked((ushort)cueIndex)] = new Cue
        {
            ID = cueId,
            Name = name,
            TrackIds = trackIds.Select(id => checked((ushort)id)).ToArray(),
        };
        cues[checked((ushort)cueIndex)].SetRow(cue, this);

        return cueId;
    }
    
    public byte[] GetCueFile()
    {
        // Sort CueNames before serializing
        CueNameTable.Rows.Sort(new CueNameComparer());

        // Serialize the child tables back into the root table
        MainTable.Rows[0]["WaveformTable"] = WaveformTable.Save();
        MainTable.Rows[0]["SynthTable"] = SynthTable.Save();
        MainTable.Rows[0]["TrackEventTable"] = TrackEventTable.Save();
        MainTable.Rows[0]["TrackTable"] = TrackTable.Save();
        MainTable.Rows[0]["SequenceTable"] = SequenceTable.Save();
        MainTable.Rows[0]["CueTable"] = CueTable.Save();
        MainTable.Rows[0]["CueNameTable"] = CueNameTable.Save();
        if (StreamAwbTable != null) MainTable.Rows[0]["StreamAwbHash"] = StreamAwbTable.Save();
        if (StreamAwbHeadersTable != null) MainTable.Rows[0]["StreamAwbAfs2Header"] = StreamAwbHeadersTable.Save();
        if (WaveformExtensionDataTable != null) MainTable.Rows[0]["WaveformExtensionDataTable"] = WaveformExtensionDataTable.Save();

        // NOTE: the 172-byte-per-cue StreamAwbTocWork size, the 0x40C
        // prefix offset in Save(), and the rebuilt 20-byte prefix are
        // left exactly as they were: changing any of them changes the
        // output ACB for valid inputs, and they are unverified across
        // game versions.
        // Extend AwbTocWork, seems to be used as some internal scratch buffer in memory after loading? (lol)
        // var tocWork = MainTable.Rows[0]["StreamAwbTocWork"] as byte[];
        // Array.Resize(ref tocWork, tocWork.Length + 172 * 24); // TODO: seems to be 172 * song count from checks, but need to do comparisons between game vers
        MainTable.Rows[0]["StreamAwbTocWork"] = new byte[172 * CueTable.Rows.Count];

        // Serialize root table
        MainTable.WriterSettings = CriTableWriterSettings.Adx2Settings;
        return MainTable.Save();
    }

    private static int CountAwbSlots(byte[] acbContent)
    {
        var root = new CriTable();
        root.Load(acbContent);
        if (root.Rows.Count == 0)
            throw new InvalidDataException("Imported ACB root table has no rows");
        byte[] streamAwbData = root.Rows[0]["StreamAwbHash"] as byte[];
        if (streamAwbData == null || streamAwbData.Length <= 16) return 0;
        var streamAwbTable = new CriTable();
        streamAwbTable.Load(streamAwbData);
        return streamAwbTable.Rows.Count;
    }

    public void Save(string path, byte[] content = null)
    {
        var acbContent = content != null ? content : GetCueFile();

        // Add prefix necessary for the asset
        List<byte> acbExtra = new List<byte>();
        acbExtra.AddRange(BitConverter.GetBytes((uint)0));                 // Flags
        acbExtra.AddRange(BitConverter.GetBytes((uint)acbContent.Length)); // Element count
        acbExtra.AddRange(BitConverter.GetBytes((uint)acbContent.Length)); // Size on disk?
        acbExtra.AddRange(BitConverter.GetBytes((uint)0x40C));             // Offset of this in combined asset (.uasset + .uexp)
        acbExtra.AddRange(BitConverter.GetBytes((uint)0));                 // ?
        acbExtra.AddRange(acbContent);

        // Re-pack the asset
        var cueSheet = Asset.Exports.FirstOrDefault() as NormalExport
            ?? throw new InvalidDataException("First export is not a cue sheet (NormalExport)");
        cueSheet.Extras = acbExtra.ToArray();
        // NumSlots must describe the ACB being written: when importing
        // an external ACB that is the imported file's AWB count, not
        // the count from the asset being overwritten.
        int? slotCount = content != null ? CountAwbSlots(content) : StreamAwbTable?.Rows.Count;
        if (slotCount.HasValue && cueSheet["NumSlots"] is IntPropertyData numSlots)
            numSlots.Value = slotCount.Value;
        Asset.Write(path);
    }
}

class CueNameComparer : Comparer<CriRow>
{
    public override int Compare(CriRow x, CriRow y)
    {
        var xName = x?.GetValue<string>("CueName");
        var yName = y?.GetValue<string>("CueName");

        // Ordinal (bytewise) order, matching what CRI's binary search
        // over cue names expects. The old culture-sensitive CompareTo
        // could order "_"/case/Japanese names differently under e.g.
        // fr-FR vs ja-JP; this can change row order vs such locales.
        return StringComparer.Ordinal.Compare(xName, yName);
    }
}

public class Cue
{
    public uint ID { get; set; }
    public string Name { get; set; }
    public ushort[] TrackIds { get; set; }

    private CriRow row;
    private AcbAsset parent;

    internal void SetRow(CriRow cueRow, AcbAsset asset)
    {
        row = cueRow;
        parent = asset;
    }

    public static Cue FromRow(AcbAsset asset, CriRow row, ushort id)
    {
        CriRow nameRow = asset.CueNameTable.Rows.FirstOrDefault(
            r => AcbAsset.ReadInt(r, "CueIndex", $"cue index {id}") == id);
        string name = nameRow?.GetValue<string>("CueName")
            ?? throw new InvalidDataException($"Cue index {id} has no CueName row");

        int sequenceId = AcbAsset.ReadInt(row, "ReferenceIndex", $"cue '{name}'");
        CriRow sequenceRow = AcbAsset.RowAt(asset.SequenceTable, sequenceId, $"cue '{name}'", "SequenceTable");

        var tracksBuf = sequenceRow.GetValue<byte[]>("TrackIndex")
            ?? throw new InvalidDataException($"Cue '{name}': sequence {sequenceId} has no TrackIndex");
        if (tracksBuf.Length % 2 != 0)
            throw new InvalidDataException($"Cue '{name}': TrackIndex has odd length {tracksBuf.Length}");
        ushort[] tracks = new ushort[tracksBuf.Length / 2];
        for (int i = 0; i < tracksBuf.Length; i += 2)
        {
            tracks[i / 2] = (ushort) (tracksBuf[i + 1] | (tracksBuf[i] << 8));
        }

        return new Cue() {
            ID = row.GetValue<uint>("CueId"),
            Name = name,
            TrackIds = tracks,

            row = row,
            parent = asset,
        };
    }

    public override string ToString()
    {
        return $"Cue(ID={ID}, Name=\"{Name}\", Tracks={TrackIds})";
    }
}

public class Track
{
    public ushort StreamAwbPortNo {get; set; }
    public ushort StreamAwbId {get; set; }

    public CriRow row;
    public CriRow waveRow;
    private AcbAsset parent;

    public static Track FromRow(AcbAsset asset, CriRow row)
    {
        int eventIndex = AcbAsset.ReadInt(row, "EventIndex", "track");
        var eventRow = AcbAsset.RowAt(asset.TrackEventTable, eventIndex, "track", "TrackEventTable");
        byte[] command = eventRow.GetValue<byte[]>("Command")
            ?? throw new InvalidDataException($"Track event {eventIndex} has no Command");
        if (command.Length < 7)
            throw new InvalidDataException($"Track event {eventIndex}: Command is {command.Length} bytes, expected at least 7");

        // __Very__ naive, assumes that all cues will have the same pattern of commands
        // to extract the ID of the synth played in the given track
        // Also ignores the fact that multiple synths can be played in a single track
        ushort synthId = (ushort) (command[6] | (command[5] << 8));
        var synthRow = AcbAsset.RowAt(asset.SynthTable, synthId, $"track event {eventIndex}", "SynthTable");
        byte[] synthRefs = synthRow.GetValue<byte[]>("ReferenceItems")
            ?? throw new InvalidDataException($"Synth {synthId} has no ReferenceItems");
        if (synthRefs.Length < 4)
            throw new InvalidDataException($"Synth {synthId}: ReferenceItems is {synthRefs.Length} bytes, expected at least 4");

        ushort waveformId = (ushort) (synthRefs[3] | (synthRefs[2] << 8));
        var waveformRow = AcbAsset.RowAt(asset.WaveformTable, waveformId, $"synth {synthId}", "WaveformTable");

        return new Track() {
            StreamAwbPortNo = waveformRow.GetValue<ushort>("StreamAwbPortNo"),
            StreamAwbId = waveformRow.GetValue<ushort>("StreamAwbId"),

            row = row,
            parent = asset,
            waveRow = waveformRow, // I'm sorry
        };
    }

    public override string ToString()
    {
        return $"Track(StreamAwbPortNo={StreamAwbPortNo}, StreamAwbId={StreamAwbId})";
    }
}
