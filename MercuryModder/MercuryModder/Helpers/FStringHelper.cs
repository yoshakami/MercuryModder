using System.Text;

namespace MercuryModder.Helpers;

// From https://github.com/yellowberryHN/WSongInject
internal class FStringHelper
{
    static readonly UTF8Encoding utf8 = new UTF8Encoding(false);

    // UE FString: a positive size is a byte count (incl. the NUL
    // terminator) of ANSI/UTF-8 text; a negative size is a character
    // count (incl. terminator) of UTF-16LE text, so -1 is the empty
    // string. Size 0 is also an empty/null string.
    public static string Read(BinaryReader reader)
    {
        int size = reader.ReadInt32();
        if (size == 0) return "";

        if (size > 0)
        {
            byte[] bytes = ReadExactly(reader, size, "FString (UTF-8)");
            int length = bytes.Length > 0 && bytes[^1] == 0 ? bytes.Length - 1 : bytes.Length;
            return utf8.GetString(bytes, 0, length);
        }

        long byteCount = -(long)size * 2;
        if (byteCount > int.MaxValue)
            throw new InvalidDataException($"FString UTF-16 size {size} is implausibly large");
        byte[] utf16 = ReadExactly(reader, (int)byteCount, "FString (UTF-16)");
        string text = Encoding.Unicode.GetString(utf16);
        return text.EndsWith('\0') ? text[..^1] : text;
    }

    private static byte[] ReadExactly(BinaryReader reader, int count, string what)
    {
        byte[] bytes = reader.ReadBytes(count);
        if (bytes.Length != count)
            throw new InvalidDataException($"Truncated {what}: expected {count} bytes, got {bytes.Length}");
        return bytes;
    }

    public static void Write(BinaryWriter writer, string text)
    {
        var bytes = utf8.GetBytes(text ?? "");
        writer.Write(bytes.Length + 1);
        writer.Write(bytes, 0, bytes.Length);
        writer.Write('\0');
    }
}
