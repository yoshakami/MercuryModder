using MercuryModder.Helpers;
using SkiaSharp;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Assets;

public class Texture2DAsset
{
    // Jackets are 256x256, single mip, PF_B8G8R8A8 (confirmed correct
    // for WACCA jackets). Callers resize to 256x256 before SetBitmap;
    // anything else is rejected here instead of writing a texture
    // whose hardcoded platform-data fields would lie about its size.
    public const int ExpectedWidth = 256;
    public const int ExpectedHeight = 256;

    public UAsset Asset;
    public SKBitmap Bitmap;

    private NormalExport Export;

    public Texture2DAsset(string path)
    {
        Asset = new UAsset(path, true, EngineVersion.VER_UE4_19);
        Export = Asset.Exports.FirstOrDefault() as NormalExport
            ?? throw new InvalidDataException($"{path}: first export is not a texture (NormalExport)");
        Bitmap = GetBitmapFromAsset();
    }

    private SKBitmap GetBitmapFromAsset()
    {
        byte[] data = Export.Extras
            ?? throw new InvalidDataException("Texture export has no Extras data");
        MemoryStream stream = new MemoryStream(data);
        BinaryReader reader = new BinaryReader(stream);

        reader.ReadBytes(16); // FTexture2D Header
        reader.ReadUInt32(); // Platform data size
        reader.ReadInt32(); // SizeX
        reader.ReadInt32(); // SizeY
        reader.ReadInt32(); // NumSlices
        string format = FStringHelper.Read(reader);
        if (format != "PF_B8G8R8A8") throw new Exception($"Extracting bitmaps from assets with the format of {format} is not supported");
        reader.ReadInt32(); // FirstMip
        reader.ReadInt32(); // ?
        reader.ReadInt32(); // ?
        reader.ReadInt32(); // BulkByteFlags
        int pixelArrSize = reader.ReadInt32();
        reader.ReadInt32(); // Above again
        reader.ReadUInt64(); // ContainerOffset
        if (pixelArrSize < 0)
            throw new InvalidDataException($"Texture pixel array size is negative ({pixelArrSize})");
        byte[] pixels = reader.ReadBytes(pixelArrSize);
        if (pixels.Length != pixelArrSize)
            throw new InvalidDataException($"Truncated texture pixel data: expected {pixelArrSize} bytes, got {pixels.Length}");

        if (stream.Length - stream.Position < 8)
            throw new InvalidDataException("Truncated texture: missing trailing mip dimensions");
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();

        if (width <= 0 || height <= 0)
            throw new InvalidDataException($"Texture has invalid dimensions {width}x{height}");
        long expectedPixelBytes = (long)width * height * 4;
        if (pixelArrSize != expectedPixelBytes)
            throw new InvalidDataException(
                $"Texture pixel array size {pixelArrSize} does not match {width}x{height} BGRA ({expectedPixelBytes} bytes)");

        SKBitmap bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);

        unsafe
        {
            byte* basePtr = (byte*)bitmap.GetPixels();
            int i = 0;
            for (int y = 0; y < bitmap.Height; y++)
            {
                // Respect the bitmap row stride; it is not guaranteed
                // to be exactly Width * 4.
                byte* ptr = basePtr + y * bitmap.RowBytes;
                for (int x = 0; x < bitmap.Width; x++)
                {
                    *(ptr + 0) = pixels[i++];
                    *(ptr + 1) = pixels[i++];
                    *(ptr + 2) = pixels[i++];
                    *(ptr + 3) = pixels[i++];
                    ptr += 4;
                }
            }
        }

        return bitmap;
    }

    public void SetBitmap(SKBitmap bitmap)
    {
        if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
        if (bitmap.Width != ExpectedWidth || bitmap.Height != ExpectedHeight)
            throw new InvalidDataException(
                $"Jacket bitmap must be {ExpectedWidth}x{ExpectedHeight}, got {bitmap.Width}x{bitmap.Height} (resize before calling SetBitmap)");

        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            var converted = new SKBitmap(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            if (!bitmap.CopyTo(converted))
                throw new InvalidDataException($"Failed to convert jacket bitmap from {bitmap.ColorType} to Bgra8888");
            Bitmap = converted;
        }
        else
        {
            Bitmap = bitmap;
        }
    }

    public void SetName(string name)
    {
        Export.ObjectName = FName.FromString(Asset, name);
    }

    public void Save(string path)
    {
        if (Bitmap == null) throw new InvalidOperationException("No bitmap set on texture asset");
        if (Bitmap.Width != ExpectedWidth || Bitmap.Height != ExpectedHeight)
            throw new InvalidDataException(
                $"Jacket bitmap must be {ExpectedWidth}x{ExpectedHeight}, got {Bitmap.Width}x{Bitmap.Height} (resize before saving)");
        if (Bitmap.ColorType != SKColorType.Bgra8888)
            throw new InvalidDataException($"Jacket bitmap must be Bgra8888, got {Bitmap.ColorType} (use SetBitmap to convert)");

        var ms = new MemoryStream();
        var writer = new BinaryWriter(ms);

        var texture = new FTexture2D(Bitmap);

        texture.Write(writer);
        Export.Extras = ms.ToArray();

        // Write the .uasset/.uexp pair to temp files in the destination
        // directory first (including the uexp fixup, which can fail),
        // and only then move both into place. A failure before the
        // moves leaves any existing pair untouched; the two moves
        // themselves cannot be made truly atomic as a pair.
        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        string tempBase = Path.Combine(directory,
            Path.GetFileNameWithoutExtension(path) + ".tmp-" + Guid.NewGuid().ToString("N"));
        string tempAsset = tempBase + ".uasset";
        string tempExp = tempBase + ".uexp";
        string destExp = Path.ChangeExtension(path, "uexp");
        try
        {
            Asset.Write(tempAsset);
            if (!File.Exists(tempExp))
                throw new InvalidDataException($"Writing texture did not produce expected .uexp file ({tempExp})");
            ApplyUexpFixup(tempAsset, tempExp);

            File.Move(tempExp, destExp, overwrite: true);
            File.Move(tempAsset, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempAsset)) File.Delete(tempAsset);
            if (File.Exists(tempExp)) File.Delete(tempExp);
        }
    }

    private class FTexture2D
    {
        private SKBitmap Bitmap;

        public FTexture2D(SKBitmap bitmap)
        {
            Bitmap = bitmap;
        }

        public void Write(BinaryWriter writer)
        {
            // Copy bitmap into a buffer
            var pixels = new byte[4 * Bitmap.Width * Bitmap.Height];
            int i = 0;
            unsafe
            {
                var basePtr = (byte*)Bitmap.GetPixels();
                for (int y = 0; y < Bitmap.Height; y++)
                {
                    var ptr = basePtr + y * Bitmap.RowBytes;
                    for (int x = 0; x < Bitmap.Width; x++)
                    {
                        pixels[i++] = *(ptr + 0);
                        pixels[i++] = *(ptr + 1);
                        pixels[i++] = *(ptr + 2);
                        pixels[i++] = *(ptr + 3);
                        ptr += 4;
                    }
                }
            }

            var platformData = new FTexturePlatformData(Bitmap.Width, Bitmap.Height, pixels);

            writer.Write(new byte[] {
                // 0x00, 0x00, 0x00, 0x00,
                0x01, 0x00,
                0x01, 0x00,
                0x01, 0x00, 0x00, 0x00,
	            0x0E, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00
            });
            writer.Write((uint)platformData.CalculatePlatformDataSize());
            platformData.Write(writer);
        }
    }

    private class FTexturePlatformData
    {
        int SizeX { get; set; } = 256;
        int SizeY { get; set; } = 256;
        int NumSlices { get; set; } = 1;
        string PixelFormat { get; set; } = "PF_B8G8R8A8";
        int FirstMip { get; set; } = 0;
        uint BulkByteFlags { get; set; } = 72;
        ulong ContainerOffset { get; set; } = 1178; // ?
        byte[] Pixels { get; set; }
        ulong Unknown { get; set; } = 12; // ?

        public FTexturePlatformData(int sizeX, int sizeY, byte[] pixels)
        {
            SizeX = sizeX;
            SizeY = sizeY;
            Pixels = pixels;
        }

        public int CalculatePlatformDataSize()
        {
            return 60 + Pixels.Length + 16;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write(SizeX);
            writer.Write(SizeY);
            writer.Write(NumSlices);
            FStringHelper.Write(writer, PixelFormat);
            writer.Write(FirstMip);
            writer.Write(1);

            writer.Write(1);
            writer.Write(BulkByteFlags);

            writer.Write(Pixels.Length);
            writer.Write(Pixels.Length);

            writer.Write(ContainerOffset);
            writer.Write(Pixels);

            writer.Write(SizeX);
            writer.Write(SizeY);
            writer.Write(Unknown);
        }
    }

    private static void ApplyUexpFixup(string assetPath, string expPath)
    {
        if (!BitConverter.IsLittleEndian)
            // must double check the result of BitConveter.GetBytes() for the new size
            throw new Exception("Big-endian not handled yet");

        // Get the header size from the uasset file
        int headerSize = -1;
        using (var file = File.OpenRead(assetPath))
        {
            using (var reader = new BinaryReader(file))
            {
                file.Seek(0x18, SeekOrigin.Begin);
                headerSize = reader.ReadInt32();
            }
        }
        if (headerSize < 0 || headerSize > 2048)
            throw new InvalidDataException($"Texture header size {headerSize} is out of range (expected 0..2048)");

        // Get the size of the uexp file so we can subtract 12 from it
        // Since we're not changing the size of the export, it should be stable even after another save
        int uexpSize = (int)new FileInfo(expPath).Length;

        // Now, read the asset back in with UAssetAPI to modify the field in Extras
        var asset = new UAsset(assetPath, EngineVersion.VER_UE4_19);
        var jacket = asset.Exports.FirstOrDefault() as NormalExport
            ?? throw new InvalidDataException($"{assetPath}: first export is not a texture (NormalExport)");
        if (jacket.Extras == null || jacket.Extras.Length < 24)
            throw new InvalidDataException($"{assetPath}: texture Extras too short for uexp fixup");

        // ...hack lol
        var newSize = BitConverter.GetBytes(uexpSize - 12 + headerSize);
        for (var i = 0; i < newSize.Length; i++)
        {
            jacket.Extras[20 + i] = newSize[i];
        }
        asset.Write(assetPath);
    }
}
