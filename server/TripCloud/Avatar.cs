using SkiaSharp;

namespace TripCloud;

internal static class Avatar
{
    public const int MaxBytes = 512 * 1024;

    public static byte[]? Normalize(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return null;
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Jpeg) return null;
        var size = codec.Info.Width;
        if (size is < 1 or > 512 || codec.Info.Height != size) return null;

        // Only pixel data survives re-encoding. Discard original EXIF, GPS and comments.
        using var pixels = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Opaque);
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) return null;
        using var output = pixels.Encode(SKEncodedImageFormat.Jpeg, 88);
        return output is { Size: > 0 and <= MaxBytes } ? output.ToArray() : null;
    }
}
