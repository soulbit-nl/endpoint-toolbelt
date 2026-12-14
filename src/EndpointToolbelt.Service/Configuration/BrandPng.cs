using System;

namespace EndpointToolbelt.Service.Configuration;

/// <summary>
/// What a PNG file's header says, read from its bytes without decoding the image: the service never
/// decodes an image, it only checks the signature, the size and whether the image can be transparent.
/// </summary>
public sealed class BrandPng
{
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>An alpha channel (colour type 4 or 6) or a tRNS chunk before the image data.</summary>
    public bool Transparent { get; private set; }

    /// <summary>The header of a PNG; null when the bytes are no PNG with a whole IHDR chunk first.</summary>
    public static BrandPng Read(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 33) { return null; }
        for (var i = 0; i < Signature.Length; i++) { if (bytes[i] != Signature[i]) { return null; } }
        if (UInt(bytes, 8) != 13 || !Type(bytes, 12, "IHDR")) { return null; }
        var width = UInt(bytes, 16);
        var height = UInt(bytes, 20);
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue) { return null; }
        var png = new BrandPng { Width = (int)width, Height = (int)height };
        var colourType = bytes[25];
        png.Transparent = colourType == 4 || colourType == 6;
        // Walk the chunks after IHDR up to the image data, within the bytes, for a tRNS chunk.
        long offset = 33;
        while (!png.Transparent && offset + 8 <= bytes.Length)
        {
            var length = UInt(bytes, (int)offset);
            if (Type(bytes, (int)offset + 4, "IDAT") || Type(bytes, (int)offset + 4, "IEND")) { break; }
            if (Type(bytes, (int)offset + 4, "tRNS")) { png.Transparent = true; break; }
            offset += 12L + length;
        }
        return png;
    }

    private static uint UInt(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

    private static bool Type(byte[] b, int at, string type)
        => at + 4 <= b.Length && b[at] == type[0] && b[at + 1] == type[1] && b[at + 2] == type[2] && b[at + 3] == type[3];
}
