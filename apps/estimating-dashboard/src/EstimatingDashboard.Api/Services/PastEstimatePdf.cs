using System.Globalization;
using EstimatingDashboard.Api.Models;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace EstimatingDashboard.Api.Services;

internal static partial class PastEstimatePdf
{
    internal static byte[] Build(PastEstimateVersion version, PastEstimateDocument quote, CancellationToken ct = default)
    {
        EstimatingPdfFonts.Initialize();
        using var pdf = new PdfDocument();
        var revision = version.SourceRevision ?? quote.Revision ?? version.VersionLabel;
        pdf.Info.Title = $"Quote {quote.QuoteNumber} · {revision}";
        pdf.Info.Author = quote.Presentation?.SellerName ?? "SON-AERO";
        pdf.Info.Creator = "Arda Estimating";
        pdf.Info.Subject = "Arda archive preview";
        using var stream = typeof(PastEstimatePdf).Assembly.GetManifestResourceStream("EstimatingDashboard.QuoteLogo.png")
            ?? throw new InvalidOperationException("Missing quote template logo.");
        using var logo = XImage.FromStream(stream);
        using (var layout = new QuoteLayout(pdf, logo, quote.QuoteNumber, revision, ct))
        {
            layout.FirstPageHeader(version, quote);
            layout.ItemsAndTotals(quote);
            layout.EndNotes(quote.CustomerNotes, quote.Presentation?.TermsAndConditions);
        }
        using var bytes = new MemoryStream();
        pdf.Save(bytes, false);
        return bytes.ToArray();
    }

    private static string? Quantity(decimal? value) => value?.ToString("#,##0.########", CultureInfo.InvariantCulture);
    private static string? Money(decimal? value, string? currency)
    {
        if (!value.HasValue) return null;
        var number = value.Value.ToString("#,##0.00##########################", CultureInfo.InvariantCulture);
        return currency == "USD" ? "$" + number : string.IsNullOrWhiteSpace(currency) ? number : number + " " + currency;
    }

    private sealed partial class QuoteLayout : IDisposable
    {
        private const double Left = 18, Right = 594, Bottom = 769, LineHeight = 12.4;
        private readonly PdfDocument pdf;
        private readonly XImage logo;
        private readonly int quoteNumber;
        private readonly string revision;
        private readonly CancellationToken ct;
        private readonly XFont body = new("Arial", 8.65);
        private readonly XFont bold = new("Arial", 8.65, XFontStyleEx.Bold);
        private readonly XBrush dark = new XSolidBrush(XColor.FromArgb(19, 19, 21));
        private readonly XBrush muted = new XSolidBrush(XColor.FromArgb(91, 91, 95));
        private XGraphics graphics = null!;
        private double y;

        public QuoteLayout(PdfDocument pdf, XImage logo, int quoteNumber, string revision, CancellationToken ct)
        {
            this.pdf = pdf;
            this.logo = logo;
            this.quoteNumber = quoteNumber;
            this.revision = revision;
            this.ct = ct;
            NewPage();
        }

        private void NewPage()
        {
            ct.ThrowIfCancellationRequested();
            graphics?.Dispose();
            var page = pdf.AddPage();
            page.Size = PageSize.Letter;
            graphics = XGraphics.FromPdfPage(page);
            y = 18;
            if (pdf.PageCount == 1) return;

            var label = $"Quote {quoteNumber}";
            var font = new XFont("Arial", 14);
            var labelWidth = graphics.MeasureString(label, font).Width + 12;
            graphics.DrawRectangle(new XSolidBrush(XColor.FromArgb(234, 233, 236)), Left, y, labelWidth, 23);
            Write(label, font, Left + 6, y + 3);
            var context = string.IsNullOrWhiteSpace(revision) ? $"Page {pdf.PageCount}"
                : $"{revision}   ·   Page {pdf.PageCount}";
            var contextLines = Wrap(context, body, Right - Left - labelWidth - 100);
            var contextY = y + 5;
            foreach (var line in contextLines)
            {
                Write(line, body, Left + labelWidth + 9, contextY, muted);
                contextY += LineHeight;
            }
            graphics.DrawImage(logo, Right - 78, y - 1, 78, 78 * logo.PixelHeight / logo.PixelWidth);
            y = Math.Max(y + 35, contextY + 9);
        }

        private void Ensure(double height)
        {
            ct.ThrowIfCancellationRequested();
            if (y + height > Bottom) NewPage();
        }

        private void Write(string value, XFont font, double x, double top, XBrush? brush = null) =>
            graphics.DrawString(value, font, brush ?? dark, new XPoint(x, top), XStringFormats.TopLeft);

        private List<string> Wrap(string? value, XFont font, double width)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(value)) return result;
            foreach (var paragraph in value.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = "";
                foreach (var word in paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    ct.ThrowIfCancellationRequested();
                    var next = line.Length == 0 ? word : line + " " + word;
                    if (next.Length < 512 && graphics.MeasureString(next, font).Width <= width) { line = next; continue; }
                    if (line.Length > 0) { result.Add(line); line = ""; }
                    var characters = StringInfo.GetTextElementEnumerator(word);
                    while (characters.MoveNext())
                    {
                        var element = characters.GetTextElement();
                        if (line.Length > 0 && graphics.MeasureString(line + element, font).Width > width)
                        {
                            result.Add(line);
                            line = "";
                        }
                        line += element;
                    }
                }
                result.Add(line);
            }
            return result;
        }

        public void EndNotes(string? customerNotes, string? terms)
        {
            if (!string.IsNullOrWhiteSpace(customerNotes))
                NoteBlock("Note to Customer", customerNotes, body, dark, LineHeight, 15);
            if (!string.IsNullOrWhiteSpace(terms))
                NoteBlock("Terms & Conditions", terms, new XFont("Arial", 6.6),
                    new XSolidBrush(XColor.FromArgb(108, 108, 114)), 9.6, 26);
        }

        private void NoteBlock(string title, string content, XFont font, XBrush ink, double spacing, double gap)
        {
            var lines = Wrap(content, font, Right - Left);
            var minimum = (Math.Min(2, lines.Count) + 1) * spacing;
            if (y + gap + minimum > Bottom) NewPage();
            else y += gap;
            Write(title, font, Left, y, ink);
            y += spacing;
            foreach (var line in lines)
            {
                ct.ThrowIfCancellationRequested();
                if (y + spacing > Bottom)
                {
                    NewPage();
                    Write(title + " (continued)", font, Left, y, ink);
                    y += spacing;
                }
                Write(line, font, Left, y, ink);
                y += spacing;
            }
        }

        public void Dispose() => graphics.Dispose();
    }
}
