using AutoBodyService.Application.Landing;
using SkiaSharp;

namespace AutoBodyService.Infrastructure.Landing;

public sealed class LandingImageProcessor : ILandingImageProcessor, IDisposable
{
    public const int MaxPhotoBytes = 5 * 1024 * 1024;
    public const int MaxFaviconBytes = 512 * 1024;
    private readonly SemaphoreSlim imageWorkers = new(2);

    public async Task<LandingMedia?> ProcessAsync(Stream input, bool favicon, CancellationToken cancellationToken)
    {
        var byteLimit = favicon ? MaxFaviconBytes : MaxPhotoBytes;
        if (input.Length is < 12 || input.Length > byteLimit) return null;

        var signature = new byte[12];
        await input.ReadExactlyAsync(signature, cancellationToken);
        input.Position = 0;
        var format = ExpectedFormat(signature, favicon);
        if (format is null) return null;

        await imageWorkers.WaitAsync(cancellationToken);
        try
        {
            return DecodeAndEncode(input, format.Value, favicon, byteLimit);
        }
        finally
        {
            imageWorkers.Release();
        }
    }

    private static SKEncodedImageFormat? ExpectedFormat(ReadOnlySpan<byte> signature, bool favicon)
    {
        if (signature[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return SKEncodedImageFormat.Png;
        if (favicon) return null;
        if (signature[..3].SequenceEqual(new byte[] { 255, 216, 255 })) return SKEncodedImageFormat.Jpeg;
        if (signature[..4].SequenceEqual("RIFF"u8) && signature[8..].SequenceEqual("WEBP"u8)) return SKEncodedImageFormat.Webp;
        return null;
    }

    private static LandingMedia? DecodeAndEncode(Stream input, SKEncodedImageFormat format, bool favicon, int byteLimit)
    {
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.EncodedFormat != format) return null;

        var width = codec.Info.Width;
        var height = codec.Info.Height;
        var dimensionLimit = favicon ? 512 : 4096;
        if (width < 1 || height < 1 || width > dimensionLimit || height > dimensionLimit ||
            (long)width * height > 12_000_000 || codec.FrameCount > 1)
            return null;

        using var colorSpace = SKColorSpace.CreateSrgb();
        var pixelInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, colorSpace);
        using var bitmap = new SKBitmap();
        if (!bitmap.TryAllocPixels(pixelInfo) || codec.GetPixels(pixelInfo, bitmap.GetPixels()) != SKCodecResult.Success)
            return null;
        bitmap.SetImmutable();

        // Encode from pixels to drop source metadata, animation and non-image bytes.
        using var image = Orient(bitmap, codec.EncodedOrigin);
        using var data = image?.Encode(favicon ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Webp, 85);
        return data is not null && data.Size > 0 && data.Size <= byteLimit
            ? new LandingMedia(favicon ? "image/png" : "image/webp", data.ToArray())
            : null;
    }

    private static SKImage? Orient(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return SKImage.FromBitmap(bitmap);

        var width = bitmap.Width;
        var height = bitmap.Height;
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        var dimensions = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
            ? bitmap.Info.WithSize(height, width)
            : bitmap.Info;
        using var surface = SKSurface.Create(dimensions);
        if (surface is null) return null;
        surface.Canvas.SetMatrix(matrix);
        surface.Canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return surface.Snapshot();
    }

    public void Dispose() => imageWorkers.Dispose();
}
