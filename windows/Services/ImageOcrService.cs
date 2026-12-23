using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace xRepoNotes.Services;

public static class ImageOcrService
{
    public static async Task<string> ExtractTextAsync(byte[] imageBytes)
    {
        if (imageBytes == null || imageBytes.Length == 0)
            return "";

        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
        if (engine == null)
            throw new InvalidOperationException("Windows OCR engine is not available on this system.");

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(imageBytes.AsBuffer());
        stream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(softwareBitmap);
        if (result == null || result.Lines.Count == 0)
            return "";

        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }
}
