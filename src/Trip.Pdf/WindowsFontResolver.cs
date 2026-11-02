using PdfSharp.Fonts;
namespace Trip.Pdf;

// Read installed, embeddable Chinese TrueType fonts directly. WPF font-family
// lookup can fail for TTC families; no font files or machine paths are shipped.
internal sealed class WindowsFontResolver : IFontResolver
{
    public static string DisplayFamily => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "Deng.ttf")) ? "DengXian" : "SimHei";
    readonly string regular, bold;
    public WindowsFontResolver()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        regular = new[] { "Deng.ttf", "simhei.ttf" }.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("PDF 导出需要 Windows 中文字体（等线或黑体），请在 Windows 可选语言功能中安装中文补充字体。");
        var candidate = Path.Combine(folder, "Dengb.ttf"); bold = File.Exists(candidate) ? candidate : regular;
    }
    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "windows-cjk-bold" : "windows-cjk", false, isItalic);
    public byte[] GetFont(string faceName) => File.ReadAllBytes(faceName == "windows-cjk-bold" ? bold : regular);
}
