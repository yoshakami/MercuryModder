using Tomlet;

namespace MercuryModder.Helpers;

public class IDStore
{
    public static Dictionary<string, int> ReadFromFile(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, int>();
        return TomletMain.To<Dictionary<string, int>>(File.ReadAllText(path))
            ?? new Dictionary<string, int>();
    }

    /// <summary>IDs held by more than one key, mapped to those keys.</summary>
    public static Dictionary<int, List<string>> FindDuplicateIds(Dictionary<string, int> dict)
    {
        return dict
            .GroupBy(kv => kv.Value)
            .Where(g => g.Count() > 1)
            .ToDictionary(
                g => g.Key,
                g => g.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList());
    }

    public static void SaveToFile(Dictionary<string, int> dict, string path)
    {
        var duplicates = FindDuplicateIds(dict);
        if (duplicates.Count > 0)
        {
            string detail = string.Join("; ", duplicates.Select(
                kv => $"id {kv.Key} is assigned to {string.Join(", ", kv.Value)}"));
            throw new InvalidDataException($"Refusing to save song id store with duplicate ids: {detail}");
        }

        // Sorted keys, so the file is deterministic and diffs cleanly
        // regardless of the order songs were discovered in.
        var sorted = new Dictionary<string, int>();
        foreach (var key in dict.Keys.OrderBy(k => k, StringComparer.Ordinal))
            sorted[key] = dict[key];

        File.WriteAllText(path, TomletMain.TomlStringFrom(sorted));
    }
}
