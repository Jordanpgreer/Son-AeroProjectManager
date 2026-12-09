using System.Globalization;
using EstimatingDashboard.Api.Models;
using PdfSharp.Drawing;

namespace EstimatingDashboard.Api.Services;

internal static partial class PastEstimatePdf
{
    private sealed partial class QuoteLayout
    {
        private readonly XFont contactFont = new("Arial", 7.5);
        private readonly XFont contactNameFont = new("Arial", 8.75, XFontStyleEx.Bold);
        private readonly XFont headerLabel = new("Arial", 9.25, XFontStyleEx.Bold);
        private readonly XFont dateLabel = new("Arial", 8.1, XFontStyleEx.Bold);
        private readonly XBrush headerFill = new XSolidBrush(XColor.FromArgb(234, 233, 236));
        private readonly XPen headerBorder = new(XColor.FromArgb(227, 225, 230), 0.5);
        private sealed record HeaderLine(string Text, XFont Font);

        public void FirstPageHeader(PastEstimateVersion version, PastEstimateDocument quote)
        {
            var form = quote.Presentation;
            var revision = version.SourceRevision ?? quote.Revision;
            var caption = $"Quote {quote.QuoteNumber}";
            if (!string.IsNullOrWhiteSpace(revision)
                && !string.Equals(revision, "Initial", StringComparison.OrdinalIgnoreCase))
                caption += " " + revision;

            var heading = new XFont("Arial", 22.8);
            var headingLines = Wrap(caption, heading, 365);
            var captionWidth = headingLines.Max(line => graphics.MeasureString(line, heading).Width) + 14;
            const double logoWidth = 156;
            var top = y;
            graphics.DrawImage(logo, Right - 5 - logoWidth, top - 1,
                logoWidth, logoWidth * logo.PixelHeight / logo.PixelWidth);
            foreach (var line in headingLines)
            {
                Ensure(38);
                graphics.DrawRectangle(headerFill, Left, y, captionWidth, 38);
                Write(line, heading, Left + 3.6, y + 5);
                y += 38;
            }
            y = Math.Max(y + 5, top + 52.5);

            DrawContactBlock(quote);
            DrawDateCells(quote.QuotedDate, quote.ExpirationDate);
            DrawAddressCells(form);
            DrawRfqReference(quote.RfqReference);
            y += 25;
        }

        private List<HeaderLine> ContactLines(string? name, IEnumerable<string?> lines, double width)
        {
            var result = Wrap(name, contactNameFont, width)
                .Select(line => new HeaderLine(line, contactNameFont)).ToList();
            foreach (var value in lines)
                result.AddRange(Wrap(value, contactFont, width).Select(line => new HeaderLine(line, contactFont)));
            return result;
        }

        private void DrawContactBlock(PastEstimateDocument quote)
        {
            var form = quote.Presentation;
            const double divider = Right - 113;
            var customer = ContactLines(quote.Customer, [quote.Contact, form?.CustomerEmail, form?.CustomerPhone], 238);
            var sales = ContactLines(quote.SalesPerson, [form?.SellerEmail], 198);
            var seller = ContactLines(form?.SellerName, [form?.SellerAddress, form?.SellerPhone], Right - divider - 6);
            int count = Math.Max(customer.Count, Math.Max(sales.Count, seller.Count));
            const double lineHeight = 11.3;
            for (var i = 0; i < count; i++)
            {
                Ensure(lineHeight);
                if (i < customer.Count) Write(customer[i].Text, customer[i].Font, Left + 6.4, y + 1);
                if (i < sales.Count)
                {
                    var value = sales[i];
                    Write(value.Text, value.Font, divider - 4 - graphics.MeasureString(value.Text, value.Font).Width, y + 1);
                }
                if (i < seller.Count) Write(seller[i].Text, seller[i].Font, divider + 4, y + 1);
                if (i < Math.Min(4, count) && seller.Count > 0 && sales.Count > 0)
                    graphics.DrawLine(headerBorder, divider, y + 1, divider, y + lineHeight + 1);
                y += lineHeight;
            }
            y += 7;
        }

        private void DrawDateCells(DateTime? quoted, DateTime? expires)
        {
            const double first = Right - 162;
            const double width = 65;
            Ensure(34);
            void Cell(double x, string label, DateTime? date)
            {
                graphics.DrawRectangle(headerFill, x, y, width, 13.4);
                graphics.DrawRectangle(headerBorder, x, y + 13.4, width, 13);
                Write(label, dateLabel, x + (width - graphics.MeasureString(label, dateLabel).Width) / 2, y + 1.5);
                if (date is { } value)
                {
                    var text = value.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
                    Write(text, body, x + (width - graphics.MeasureString(text, body).Width) / 2, y + 14);
                }
            }
            Cell(first, "QUOTED", quoted);
            Cell(first + width + 4, "EXPIRATION", expires);
            y += 34;
        }

        private void DrawAddressCells(PastEstimatePresentation? form)
        {
            const double leftWidth = 183;
            const double shippingX = Left + 192;
            const double methodX = shippingX + 199;
            var billing = Wrap(form?.BillingAddress, body, leftWidth - 12)
                .Select(line => new HeaderLine(line, body)).ToList();
            var spacerRow = billing.Count > 0 ? billing.Count : -1;
            if (spacerRow >= 0) billing.Add(new HeaderLine("", body));
            billing.Add(new HeaderLine("PAYMENT TERMS", headerLabel));
            billing.AddRange(Wrap(form?.PaymentTerms, body, leftWidth - 12).Select(line => new HeaderLine(line, body)));
            var shipping = Wrap(form?.ShippingAddress, body, methodX - shippingX - 17);
            var methods = Wrap(form?.ShippingMethod, body, Right - methodX - 7);
            var lineCount = Math.Max(billing.Count, Math.Max(shipping.Count, 1 + methods.Count));
            int start = 0;
            while (start < lineCount)
            {
                Ensure(36);
                Write("BILLING", headerLabel, Left + 6, y);
                Write("SHIPPING", headerLabel, shippingX + 6, y);
                y += 13;
                var rows = Math.Min(lineCount - start, (int)Math.Floor((Bottom - y - 7) / LineHeight));
                // A short gap separates payment terms from the address without consuming a full address line.
                var compactGap = spacerRow >= start && spacerRow < start + rows
                    && shipping.Count <= spacerRow && methods.Count + 1 <= spacerRow ? 3 : 0;
                var height = rows * LineHeight + 7 - compactGap;
                graphics.DrawRectangle(headerBorder, Left, y, leftWidth, height);
                graphics.DrawRectangle(headerBorder, shippingX, y, Right - shippingX, height);
                for (int i = start; i < start + rows; ++i)
                {
                    var rowY = y + 3.7 + (i - start) * LineHeight - (i > spacerRow ? compactGap : 0);
                    if (i < billing.Count) Write(billing[i].Text, billing[i].Font, Left + 6, rowY);
                    if (i < shipping.Count) Write(shipping[i], body, shippingX + 6, rowY);
                    if (i == 0) Write("METHOD", headerLabel, methodX, rowY + 3);
                    else if (i - 1 < methods.Count) Write(methods[i - 1], body, methodX, rowY + 3);
                }
                start += rows;
                y += height;
                if (start < lineCount) NewPage();
            }
            y += 8.5;
        }

        private void DrawRfqReference(string? reference)
        {
            const string label = "RFQ/REF No: ";
            var valueX = Left + 7 + graphics.MeasureString(label, bold).Width;
            var lines = Wrap(reference, body, Right - valueX - 4);
            Ensure(LineHeight);
            Write(label, bold, Left + 7, y);
            if (lines.Count == 0) y += LineHeight;
            foreach (var line in lines)
            {
                Ensure(LineHeight);
                Write(line, body, valueX, y);
                y += LineHeight;
            }
        }
    }
}
