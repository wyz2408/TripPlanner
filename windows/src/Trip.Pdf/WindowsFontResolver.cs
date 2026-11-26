using System.Buffers.Binary;
using PdfSharp.Fonts;
namespace Trip.Pdf;

// Extract the installed UI face from its TrueType collection so PDFsharp can embed a subset.
internal sealed class WindowsFontResolver : IFontResolver
{
    const string UiFamily = "Microsoft YaHei UI";
    static readonly string Folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    static string FontFile(string name) => Path.Combine(Folder, name);
    public static string DisplayFamily => File.Exists(FontFile("msyh.ttc")) ? UiFamily :
        File.Exists(FontFile("simhei.ttf")) ? "SimHei" : "DengXian";

    readonly Lazy<byte[]> regular = new(() => Load(false));
    readonly Lazy<byte[]> bold = new(() => Load(true));

    static byte[] Load(bool bold)
    {
        var collection = FontFile(bold ? "msyhbd.ttc" : "msyh.ttc");
        if (File.Exists(collection)) return ExtractFace(File.ReadAllBytes(collection), 1);
        var candidates = bold ? new[] { "msyh.ttc", "Dengb.ttf", "simhei.ttf", "Deng.ttf" }
                              : new[] { "simhei.ttf", "Deng.ttf" };
        string path = candidates.Select(FontFile).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("PDF 导出需要 Windows 中文字体，请安装中文补充字体。");
        var bytes = File.ReadAllBytes(path);
        return Path.GetExtension(path) == ".ttc" ? ExtractFace(bytes, 1) : bytes;
    }

    static byte[] ExtractFace(byte[] collection, int index)
    {
        int faceOffset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(collection.AsSpan(12 + 4 * index)));
        int tableCount = BinaryPrimitives.ReadUInt16BigEndian(collection.AsSpan(faceOffset + 4));
        int headerLength = 12 + tableCount * 16;
        using var font = new MemoryStream();
        font.Write(collection.AsSpan(faceOffset, headerLength));
        int adjustmentOffset = 0;
        for (int i = 0; i < tableCount; i++)
        {
            int entryOffset = 12 + i * 16;
            var entry = collection.AsSpan(faceOffset + entryOffset, 16);
            int source = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]));
            int length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            int destination = checked((int)font.Position);
            BinaryPrimitives.WriteUInt32BigEndian(font.GetBuffer().AsSpan(entryOffset + 8), (uint)destination);
            font.Write(collection.AsSpan(source, length));
            while (font.Position % 4 != 0) font.WriteByte(0);
            if (entry[..4].SequenceEqual("head"u8)) adjustmentOffset = destination + 8;
        }

        byte[] result = font.ToArray();
        var adjustment = result.AsSpan(adjustmentOffset, 4);
        adjustment.Clear();
        uint checksum = 0;
        for (int i = 0; i < result.Length; i += 4)
            checksum = unchecked(checksum + BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(i, 4)));
        BinaryPrimitives.WriteUInt32BigEndian(adjustment, unchecked(0xB1B0AFBAu - checksum));
        return result;
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(isBold ? "windows-ui-bold" : "windows-ui", false, isItalic);
    public byte[] GetFont(string faceName) => faceName == "windows-ui-bold" ? bold.Value : regular.Value;
}
