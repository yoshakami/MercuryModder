using SonicAudioLib.Archives;
using Tomlet;
using Tomlet.Attributes;

namespace MercuryModder.Helpers;

public class RecommendStore
{
    public static List<string> ReadFromFile(string path)
    {
        if (!File.Exists(path)) return new List<string>();
        // A recommend.toml without a `songs` key (or an empty file) means
        // "no recommendations", not a NullReferenceException.
        var config = TomletMain.To<RecommendConfig>(File.ReadAllText(path));
        if (config?.Songs == null) return new List<string>();
        return config.Songs.Where(s => s != null).ToList();
    }

    public static void SaveToFile(List<string> songs, string path)
    {
        var c = new RecommendConfig();
        c.Songs = songs.ToArray();
        File.WriteAllText(path, TomletMain.TomlStringFrom(c));
    }

    internal class RecommendConfig
    {
        [TomlProperty("songs")]
        public string[] Songs { get; set; }
    }
}
