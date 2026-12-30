namespace MercuryModder.Helpers;

// Display-only TSV export for DiVEwall; nothing here affects gameplay.
// Difficulties are written with two decimals (13.75 stays 13.75 instead
// of being rounded to 13.8), and tabs/newlines in text fields are
// replaced with spaces so a title/artist/designer cannot break columns.
public class DiVEwallHelper
{
    private static string Escape(string? text)
        => (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public static byte[] FormatTsv(List<DiVEwallSongEntry> entries)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms);

        writer.WriteLine("id\tname\tartist\tversion\tbpm\tdiffNormal\tdiffNormalDesigner\tdiffHard\tdiffHardDesigner\tdiffExpert\tdiffExpertDesigner\tdiffInferno\tdiffInfernoDesigner\tverAdded\tverRemoved\tinfAdded");

        foreach (var entry in entries)
        {
            // Workaround to have dots as decimal points for floats
            writer.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{entry.id}\t{Escape(entry.name)}\t{Escape(entry.artist)}\t{entry.version}\t{Escape(entry.bpm)}\t{entry.diffNormal:0.00}\t{Escape(entry.diffNormalDesigner)}\t{entry.diffHard:0.00}\t{Escape(entry.diffHardDesigner)}\t{entry.diffExpert:0.00}\t{Escape(entry.diffExpertDesigner)}\t{entry.diffInferno:0.00}\t{Escape(entry.diffInfernoDesigner)}\t{entry.verAdded}\t{entry.verRemoved}\t{entry.infAdded}"));
        }

        writer.Flush();

        return ms.ToArray();
    }

    public struct DiVEwallSongEntry
    {
        public int id;
        public string name;
        public string artist;
        public uint version;
        public string bpm;
        public float diffNormal;
        public string diffNormalDesigner;
        public float diffHard;
        public string diffHardDesigner;
        public float diffExpert;
        public string diffExpertDesigner;
        public float diffInferno;
        public string diffInfernoDesigner;
        public int verAdded;
        public int verRemoved;
        public int infAdded;
    }
}
