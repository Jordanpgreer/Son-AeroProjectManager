using PdfSharp.Fonts;

namespace EstimatingDashboard.Api.Services;

internal static class EstimatingPdfFonts
{
    static EstimatingPdfFonts()
    {
        if (OperatingSystem.IsWindows()) GlobalFontSettings.UseWindowsFontsUnderWindows = true;
    }

    // The CLR runs the initializer exactly once before PDFsharp constructs the first font.
    public static void Initialize() { }
}
