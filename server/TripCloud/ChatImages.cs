using Microsoft.AspNetCore.Http.Features;
using SkiaSharp;

namespace TripCloud;

internal sealed partial class Chat
{
    private const int MaxImage = 4 * 1024 * 1024;
    private async Task<IResult> Upload(HttpContext context)
    {
        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = MaxImage;
        var request = context.Request;
        if (!string.Equals(request.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase)) return Fail("jpeg_required", 415);
        if (request.ContentLength is not long length) return Fail("length_required", 411);
        if (length is < 4 or > MaxImage) return Fail("invalid_size", 413);
        byte[] input = new byte[(int)length];
        await request.Body.ReadExactlyAsync(input, context.RequestAborted);
        using var data = SKData.CreateCopy(input);
        using var codec = SKCodec.Create(data);
        if (input[0] != 255 || input[1] != 216 || codec?.EncodedFormat != SKEncodedImageFormat.Jpeg) return Fail("invalid_image");
        int width = codec.Info.Width, height = codec.Info.Height;
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || (long)width * height > 6000000) return Fail("invalid_dimensions");
        using var pixels = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) return Fail("invalid_image");
        var scale = Math.Min(1d, 320d / Math.Max(width, height));
        using var small = pixels.Resize(new SKImageInfo(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale))),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        using var thumb = small?.Encode(SKEncodedImageFormat.Jpeg, 80);
        using var image = pixels.Encode(SKEncodedImageFormat.Jpeg, 88);
        if (thumb == null || image == null || image.Size > MaxImage) return Fail("invalid_image");
        return Run(true, () =>
        {
            int bytes = checked((int)(image.Size + thumb.Size));
            if (CheckSpace(bytes) is IResult failure) return failure;
            var imageId = Id();
            long expires = Now + 3600;
            byte[] Seal(string kind, SKData file) => vault.Seal(Envelope(Me, kind, imageId), file.AsSpan());
            Exec($"""
                INSERT INTO ChatFiles VALUES({imageId},{Me},{bytes},{width},{height},
                {Seal("image", image)},{Seal("thumb", thumb)},{expires})
                """);
            return Results.Ok(new { imageId, width, height, bytes, expires });
        });
    }

    private IResult Discard(string id)
    {
        if (Exec($"DELETE FROM ChatFiles WHERE Id={id} AND Owner={Me} AND Expires IS NOT NULL") == 0) return Missing();
        return Results.NoContent();
    }

    private IResult Image(string id, bool thumb)
    {
        var file = Rows($"""
            SELECT f.Owner,CASE WHEN {thumb} THEN f.Thumb ELSE f.Image END FROM ChatFiles f
            LEFT JOIN ChatMessages m ON m.File=f.Id LEFT JOIN ChatPairs p ON p.Id=m.Pair
            WHERE f.Id={id} AND ((f.Expires>{Now} AND f.Owner={Me}) OR
            (f.Expires IS NULL AND m.Recalled IS NULL AND ((p.A={Me} AND NOT m.HideA) OR (p.B={Me} AND NOT m.HideB))))
            """, r => Envelope(r.GetString(0), thumb ? "thumb" : "image", id, (byte[])r[1])).SingleOrDefault();
        return file == null ? Missing() : Results.Bytes(vault.Open(file), "image/jpeg");
    }
}