using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Storage;
using Trip.WinUI.Views;
using static Trip.Storage.CloudData;

namespace Trip.WinUI;

public sealed partial class MainWindow
{
    static async Task<BitmapImage> Bitmap(byte[] bytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer()); stream.Seek(0);
        var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream); return bitmap;
    }
    async Task<IRandomAccessStream?> PickPicture()
    {
        var picker = new FileOpenPicker();
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".heic" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync(); return file == null ? null : await file.OpenReadAsync();
    }
    async Task<byte[]?> ChooseImage(bool avatar = false, IRandomAccessStream? pasted = null)
    {
        using var stream = pasted ?? await PickPicture();
        if (stream == null) return null;
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
        var scale = avatar ? Math.Min(1, 512 / Math.Min(w, h)) : Math.Min(1, Math.Min(4096 / Math.Max(w, h), Math.Sqrt(5500000 / (w * h))));
        for (int i = 0; i < 5; i++, scale *= .75)
        {
            uint width = (uint)Math.Max(1, w * scale), height = (uint)Math.Max(1, h * scale);
            var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height };
            if (avatar)
            {
                uint side = Math.Min(width, height);
                transform.Bounds = new BitmapBounds { X = (width - side) / 2, Y = (height - side) / 2, Width = side, Height = side };
                width = height = side;
            }
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
            await encoder.FlushAsync();
            if (output.Size > (avatar ? 524288UL : 4194304UL)) continue;
            output.Seek(0); var bytes = new byte[output.Size]; await output.AsStreamForRead().ReadExactlyAsync(bytes);
            return bytes;
        }
        throw new InvalidDataException("图片过大，请换一张图片");
    }
    async Task MyCode()
    {
        var api = Api;
        var code = (await api.Call("chat/qr")).S("content");
        var data = new ZXing.BarcodeWriterPixelData { Format = ZXing.BarcodeFormat.QR_CODE, Options = new() { Width = 300, Height = 300 } }.Write(code);
        var bmp = new WriteableBitmap(data.Width, data.Height); using (var output = bmp.PixelBuffer.AsStream()) output.Write(data.Pixels);
        if (await Ask("我的二维码", Stack(new Image { Source = bmp, Width = 300, Height = 300 }, Label("好友可通过此码找到你。重置后旧码失效。")), "重置二维码") && await ConfirmCloud("重置二维码？", "旧二维码将立即失效。"))
        {
            await api.Call("chat/qr/reset", new { }); await MyCode();
        }
    }
    async Task ScanCode()
    {
        using var stream = await PickPicture(); if (stream == null) return;
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double scale = Math.Min(1, 2048d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        uint w = (uint)Math.Max(1, decoder.PixelWidth * scale), h = (uint)Math.Max(1, decoder.PixelHeight * scale);
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform { ScaledWidth = w, ScaledHeight = h }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        var content = await Task.Run(() => new ZXing.BarcodeReaderGeneric().Decode(pixels, (int)w, (int)h, ZXing.RGBLuminanceSource.BitmapFormat.BGRA32)?.Text);
        Contract.Require(content != null && System.Text.RegularExpressions.Regex.IsMatch(content, "^tripplanner://friend/[0-9a-f]{48}$"), "未识别到好友二维码");
        await Person(await Api.Call("chat/qr/resolve", new { content }));
    }
    async Task PastePicture()
    {
        var data = Clipboard.GetContent();
        if (!data.Contains(StandardDataFormats.Bitmap)) { Report("剪贴板中没有图片"); return; }
        await SendPhoto(await (await data.GetBitmapAsync()).OpenReadAsync());
    }
}
