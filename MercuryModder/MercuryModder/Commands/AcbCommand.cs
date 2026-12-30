using System.CommandLine;
using MercuryModder.Assets;

namespace MercuryModder.Commands;

public class AcbCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("acb", "Acb asset import/export") {
            new Option<bool>("--import") {
                Description = "Whether to import the acb back into the asset (by default acb is extracted out)",
                Required = false
            },
            new Option<FileInfo>("--asset") {
                Description = "Path to the cue file .uasset",
                Required = true
            },
            new Option<FileInfo>("--acb") {
                Description = "Path to the cue file .acb",
                Required = true
            },
        };
        
        cmd.SetAction(Command);
        
        return cmd;
    }

    public static void Command(ParseResult result)
    {
        bool import = result.GetValue<bool>("--import");
        FileInfo assetPath = result.GetValue<FileInfo>("--asset");
        FileInfo acbPath = result.GetValue<FileInfo>("--acb");

        if (!assetPath.Exists)
            throw new FileNotFoundException($"Cue sheet asset not found: {assetPath.FullName}", assetPath.FullName);
        if (import && !acbPath.Exists)
            throw new FileNotFoundException($"ACB file to import not found: {acbPath.FullName}", acbPath.FullName);

        AcbAsset cueFile = new AcbAsset(assetPath.ToString());

        if (import)
        {
            var acbContent = File.ReadAllBytes(acbPath.ToString());
            if (acbContent.Length == 0)
                throw new InvalidDataException($"ACB file to import is empty: {acbPath.FullName}");
            // NumSlots is derived from the imported ACB in Save(), not
            // from the asset being overwritten.
            cueFile.Save(assetPath.ToString(), acbContent);
            Console.WriteLine($"Imported {acbPath.FullName} into {assetPath.FullName}");
        } else
        {
            // Note: this is a re-serialization of the parsed cue sheet,
            // not a byte-for-byte extraction of the original ACB.
            string directory = Path.GetDirectoryName(acbPath.FullName);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllBytes(acbPath.ToString(), cueFile.GetCueFile());
            Console.WriteLine($"Wrote {acbPath.FullName}");
        }
    }
}
