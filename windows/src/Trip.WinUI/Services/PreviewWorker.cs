using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trip.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Trip.WinUI.Services;

// Each active preview owns its PDF engine and font caches. Only the visible sheets' encoded images
// cross the pipes. Closing stdin also ends an idle worker if the editor exits unexpectedly.
internal sealed class PreviewWorker : IDisposable
{
    readonly Process process;
    readonly Stream input, output;
    readonly SemaphoreSlim requests = new(1);
    readonly Task<string> errors;
    Task sending = Task.CompletedTask;
    bool disposed;
    internal int Id => process.Id;
    public string FilePath { get; }

    public PreviewWorker(string file)
    {
        FilePath = file;
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("--render-preview");
        start.ArgumentList.Add(file);
        process = Process.Start(start) ?? throw new IOException("无法启动 PDF 预览。");
        input = process.StandardInput.BaseStream;
        output = process.StandardOutput.BaseStream;
        errors = process.StandardError.ReadToEndAsync();
    }
    sealed record Request(JsonObject? Project, ExportOptions Options);
    public async Task<(int Pages, double Aspect)> Prepare(JsonObject project, ExportOptions options, byte[]? cachedPdf = null)
    {
        // Serialize on the worker thread without making a second large JSON string on the UI thread.
        sending = Task.Run(async () =>
        {
            if (cachedPdf != null) await File.WriteAllBytesAsync(FilePath, cachedPdf);
            await JsonSerializer.SerializeAsync(input, new Request(cachedPdf == null ? project : null, options));
            await input.WriteAsync(new byte[] { 10 });
            await input.FlushAsync();
        });
        await sending;
        byte[] metadata = new byte[12];
        await Read(metadata);
        return (BitConverter.ToInt32(metadata), BitConverter.ToDouble(metadata, 4));
    }
    async Task Read(byte[] bytes)
    {
        try { await output.ReadExactlyAsync(bytes).ConfigureAwait(false); }
        catch (EndOfStreamException)
        {
            string message = (await errors.ConfigureAwait(false)).Trim();
            throw new IOException(message.Length == 0 ? "PDF 预览已结束。" : message);
        }
    }
    public async Task<byte[]?> Render(uint page, int width, Func<bool> stillVisible)
    {
        await requests.WaitAsync();
        try
        {
            if (disposed || !stillVisible()) return null;
            await input.WriteAsync(Encoding.ASCII.GetBytes($"{page} {width}\n"));
            await input.FlushAsync();
            var header = new byte[4];
            await Read(header);
            int size = BitConverter.ToInt32(header);
            if (size <= 0 || size > 64 * 1024 * 1024) throw new IOException("PDF 预览图像大小无效。");
            byte[] data = new byte[size];
            await Read(data);
            return data;
        }
        finally { requests.Release(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        _ = CleanUp();
    }
    async Task CleanUp()
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            try { await sending.ConfigureAwait(false); }
            catch (IOException) { /* The input pipe closed during cancellation. */ }
            finally { input.Dispose(); output.Dispose(); process.Dispose(); }
            File.Delete(FilePath);
            // If an option changed mid-export, PDFsharp's atomic save may have been interrupted.
            foreach (var staging in Directory.EnumerateFiles(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath) + ".*.tmp"))
                File.Delete(staging);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static async Task<int> Run(string file)
    {
        try
        {
            using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            using var writer = new BinaryWriter(Console.OpenStandardOutput());
            var request = JsonSerializer.Deserialize<Request>(await reader.ReadLineAsync() ?? "") ?? throw new InvalidDataException();
            if (request.Project != null)
            {
                var layout = ExportService.Layout(request.Project, request.Options, "");
                ExportService.Save(layout, file);
            }
            var document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(file));
            using (var first = document.GetPage(0))
            {
                writer.Write((int)document.PageCount); writer.Write(first.Size.Height / first.Size.Width); writer.Flush();
            }
            while (await reader.ReadLineAsync() is { } line)
            {
                var parts = line.Split(' ');
                using var page = document.GetPage(uint.Parse(parts[0]));
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = Math.Clamp(uint.Parse(parts[1]), 600u, 2400u),
                    BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
                });
                writer.Write(checked((int)stream.Size));
                stream.Seek(0);
                using var image = stream.AsStreamForRead();
                await image.CopyToAsync(writer.BaseStream);
                writer.Flush();
            }
            return 0;
        }
        catch (Exception e)
        {
            using var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false));
            await error.WriteLineAsync(e.Message);
            return 1;
        }
    }
}
