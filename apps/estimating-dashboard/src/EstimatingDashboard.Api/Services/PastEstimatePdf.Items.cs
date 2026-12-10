using System.Globalization;
using EstimatingDashboard.Api.Models;
using PdfSharp.Drawing;

namespace EstimatingDashboard.Api.Services;

internal static partial class PastEstimatePdf
{
    private sealed partial class QuoteLayout
    {
        // The reference grid spans 718 units, including the four gutters between cells.
        private const double GridScale = (Right - Left) / 718.0;
        private const double ItemHeadingHeight = 12;
        private const double RowPadding = 9.4;
        private const double RowGap = 3.2;
        private const double ColumnInset = 4;
        private readonly XPen cellBorder = new(XColor.FromArgb(230, 231, 235), 0.72);
        private readonly XBrush numberFill = new XSolidBrush(XColor.FromArgb(234, 235, 239));
        private readonly XBrush totalFill = new XSolidBrush(XColor.FromArgb(234, 233, 236));
        private readonly XFont grandTotalFont = new("Arial", 23.2, XFontStyleEx.Bold);

        private sealed record ItemColumn(string Label, double X, double Width);
        private sealed record ProductText(string Text, XFont Font, string? Prefix = null);
        private sealed record PrintItem(string? Name, string? Description, string? LeadTime, IReadOnlyList<string> Additional,
            string? Price, string? Qty, string? Unit, string? Amount);
        private sealed record SummaryLine(string Label, string Value, bool Grand);

        public void ItemsAndTotals(PastEstimateDocument quote)
        {
            bool showPrices = quote.Presentation?.ShowItemPrices != false;
            var totals = SummaryLines(quote);
            var columns = ItemColumns(showPrices);
            int rowCount = quote.Parts.Count + quote.Fees.Count;
            double gutter = Math.Max(16 * GridScale,
                graphics.MeasureString(rowCount.ToString(CultureInfo.InvariantCulture), body).Width + 3);
            bool headingNeeded = true;
            int index = 0;
            foreach (var item in PrintItems(quote, showPrices))
            {
                ct.ThrowIfCancellationRequested();
                index++;
                var product = ProductLines(item, columns[0].Width - gutter - 2 * ColumnInset);
                var values = showPrices ? new[] { item.Price, item.Qty, item.Unit, item.Amount } : [item.Qty, item.Unit];
                var cells = values.Select((value, i) => Wrap(value, body, columns[i + 1].Width - 2 * ColumnInset)).ToArray();
                int lineCount = Math.Max(1, Math.Max(product.Count, cells.Max(c => c.Count)));
                double reserve = index == rowCount ? SummaryHeight(totals) : 0;
                DrawItem(index, columns, gutter, product, cells, lineCount, reserve, ref headingNeeded);
            }
            DrawSummary(totals);
        }

        private static IEnumerable<PrintItem> PrintItems(PastEstimateDocument quote, bool showPrices)
        {
            foreach (var part in quote.Parts)
            {
                string name = string.Join(" - ", new[] { part.Number, part.Revision }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var pricing = part.BaseTier is { } baseTier ? part.Tiers.Prepend(baseTier) : part.Tiers;
                var breaks = showPrices ? pricing.Where(t => t.ShowOnPdf == true && t.Quantity.HasValue && t.UnitPrice.HasValue)
                    .Select(t => $"Qty {Quantity(t.Quantity)}  ·  {Money(t.UnitPrice, quote.Currency)} each").ToArray() : [];
                yield return new(name, part.Description, part.LeadTime, breaks, Money(part.UnitPrice, quote.Currency),
                    Quantity(part.Quantity), part.Unit, Money(part.Total, quote.Currency));
            }
            foreach (var fee in quote.Fees)
            {
                var link = fee.PartLineId is null ? null : quote.Parts.FirstOrDefault(p => p.Id == fee.PartLineId)?.Number;
                yield return new(fee.Name, fee.Description, null, link is null ? [] : [$"Part {link}"],
                    Money(fee.UnitPrice, quote.Currency), Quantity(fee.Quantity), null, Money(fee.Total, quote.Currency));
            }
        }

        private static ItemColumn[] ItemColumns(bool showPrices)
        {
            static ItemColumn Col(string name, int start, int end) =>
                new(name, Left + start * GridScale, (end - start) * GridScale);
            return showPrices
                ? [Col("PRODUCT", 0, 356), Col("PRICE", 360, 470), Col("QTY", 475, 561),
                    Col("UNIT", 566, 630), Col("SUBTOTAL", 635, 718)]
                : [Col("PRODUCT", 0, 543), Col("QTY", 548, 630), Col("UNIT", 635, 718)];
        }

        private List<ProductText> ProductLines(PrintItem item, double width)
        {
            var lines = Wrap(item.Name, bold, width).Select(v => new ProductText(v, bold)).ToList();
            lines.AddRange(Wrap(item.Description, body, width).Select(v => new ProductText(v, body)));
            const string lead = "LEAD TIME ";
            var leadLines = Wrap(item.LeadTime, body, width - graphics.MeasureString(lead, bold).Width);
            for (int i = 0; i < leadLines.Count; i++)
                lines.Add(new(leadLines[i], body, i == 0 ? lead : null));
            foreach (var extra in item.Additional)
                lines.AddRange(Wrap(extra, body, width).Select(v => new ProductText(v, body)));
            return lines;
        }

        private void ColumnHeadings(ItemColumn[] columns, double gutter)
        {
            Write(columns[0].Label, bold, Left + gutter + ColumnInset, y);
            foreach (var column in columns.Skip(1))
                WriteInColumn(column.Label, bold, column, y);
            y += ItemHeadingHeight;
        }

        private void WriteInColumn(string value, XFont font, ItemColumn column, double top)
        {
            var width = graphics.MeasureString(value, font).Width;
            double offset = column.Label == "SUBTOTAL" ? column.Width - ColumnInset - width : (column.Width - width) / 2;
            Write(value, font, column.X + offset, top);
        }

        private void DrawItem(int index, ItemColumn[] columns, double gutter, List<ProductText> product,
            List<string>[] cells, int lineCount, double summaryReserve, ref bool headingNeeded)
        {
            // Leave room for at least one row with each header, and keep the final row with its totals where possible.
            double height = lineCount * LineHeight + RowPadding + RowGap;
            double header = headingNeeded ? ItemHeadingHeight : 0;
            double available = Bottom - y - header;
            double fresh = Bottom - 53 - ItemHeadingHeight;
            if (available < RowPadding + LineHeight ||
                (height + summaryReserve <= fresh && height + summaryReserve > available) ||
                (height <= fresh && height > available))
            {
                NewPage();
                headingNeeded = true;
            }

            int offset = 0;
            while (offset < lineCount)
            {
                if (headingNeeded) { ColumnHeadings(columns, gutter); headingNeeded = false; }
                int labelLines = offset == 0 ? 0 : 1;
                int capacity = (int)Math.Floor((Bottom - y - RowPadding) / LineHeight) - labelLines;
                int take = Math.Min(capacity, lineCount - offset);
                if (take <= 0) throw new InvalidOperationException("The quote page cannot fit one item line.");
                // A split final row should bring enough content to the final page to anchor the total.
                if (summaryReserve > 0 && take == lineCount - offset &&
                    (take + labelLines) * LineHeight + RowPadding + RowGap + summaryReserve > Bottom - y &&
                    take > 1)
                    take--;
                var rowHeight = RowPadding + (take + labelLines) * LineHeight;
                DrawCells(index, columns, gutter, rowHeight);
                var textX = Left + gutter + ColumnInset - 1;
                double top = y + 5.8;
                if (labelLines != 0)
                {
                    Write($"Item {index} (continued)", bold, textX, top);
                    top += LineHeight;
                }
                for (int i = offset; i < offset + take; i++, top += LineHeight)
                {
                    if (i < product.Count)
                    {
                        double x = textX;
                        if (product[i].Prefix is { } prefix)
                        {
                            Write(prefix, bold, x, top);
                            x += graphics.MeasureString(prefix, bold).Width;
                        }
                        Write(product[i].Text, product[i].Font, x, top);
                    }
                    for (int c = 0; c < cells.Length; c++)
                        if (i < cells[c].Count) WriteInColumn(cells[c][i], body, columns[c + 1], top);
                }
                y += rowHeight + RowGap;
                offset += take;
                if (offset < lineCount) { NewPage(); headingNeeded = true; }
            }
        }

        private void DrawCells(int index, ItemColumn[] columns, double gutter, double height)
        {
            foreach (var column in columns)
                graphics.DrawRoundedRectangle(cellBorder, column.X, y, column.Width, height, 2, 2);
            graphics.DrawRoundedRectangle(numberFill, Left, y, gutter, height, 2, 2);
            var number = index.ToString(CultureInfo.InvariantCulture);
            Write(number, body, Left + (gutter - graphics.MeasureString(number, body).Width) / 2,
                y + (height - body.GetHeight()) / 2);
        }

        private static List<SummaryLine> SummaryLines(PastEstimateDocument quote)
        {
            var result = new List<SummaryLine>();
            if (quote.Presentation?.ShowTotal == false) return result;
            void Add(string label, decimal? amount, bool grand = false)
            {
                if (Money(amount, quote.TotalCurrency) is { } value) result.Add(new(label, value, grand));
            }
            Add("Subtotal", quote.Presentation?.Subtotal ?? VerifiedSubtotal(quote));
            Add("Discount", quote.Presentation?.Discount);
            Add("Tax", quote.Presentation?.Tax);
            Add("Total", quote.Total, true);
            return result;
        }

        private static decimal? VerifiedSubtotal(PastEstimateDocument quote)
        {
            if (quote.Total is null || string.IsNullOrWhiteSpace(quote.Currency) || quote.TotalCurrency != quote.Currency ||
                quote.Presentation?.Discount is not (null or 0) || quote.Presentation?.Tax is not (null or 0)) return null;
            var amounts = quote.Parts.Select(p => p.Total).Concat(quote.Fees.Select(f => f.Total)).ToArray();
            if (amounts.Length == 0 || amounts.Any(x => x is null)) return null;
            // Accumulate in decimal units without allowing an overflowing line sum to prevent printing.
            try { return amounts.Sum() == quote.Total ? quote.Total : null; }
            catch (OverflowException) { return null; }
        }

        private static double SummaryHeight(List<SummaryLine> lines) =>
            lines.Sum(line => line.Grand ? 35.3 : 21 + RowGap);

        private void DrawSummary(List<SummaryLine> lines)
        {
            if (lines.Count == 0) return;
            Ensure(SummaryHeight(lines));
            var width = 237 * GridScale;
            foreach (var line in lines)
            {
                var font = SummaryFont(line);
                width = Math.Max(width, graphics.MeasureString(line.Label, font).Width +
                    graphics.MeasureString(line.Value, font).Width + 18);
            }
            width = Math.Min(width, Right - Left);
            foreach (var line in lines)
            {
                var font = SummaryFont(line);
                double height = line.Grand ? 35.3 : 21;
                double top = y + (height - font.GetHeight()) / 2;
                double valueWidth = graphics.MeasureString(line.Value, font).Width;
                if (line.Grand)
                {
                    graphics.DrawRectangle(totalFill, Right - width, y, width, height);
                    Write(line.Label, font, Right - width + 8, top);
                    Write(line.Value, font, Right - 4 - valueWidth, top);
                }
                else
                {
                    double amountWidth = Math.Max(81 * GridScale, valueWidth + 2 * ColumnInset);
                    double labelWidth = Math.Max(150 * GridScale, width - amountWidth - 5 * GridScale);
                    double labelRight = Right - amountWidth - 5 * GridScale;
                    graphics.DrawRectangle(cellBorder, labelRight - labelWidth, y, labelWidth, height);
                    graphics.DrawRectangle(cellBorder, Right - amountWidth, y, amountWidth, height);
                    Write(line.Label, font, labelRight - ColumnInset - graphics.MeasureString(line.Label, font).Width, top);
                    Write(line.Value, font, Right - ColumnInset - valueWidth, top);
                }
                y += height + (line.Grand ? 0 : RowGap);
            }
        }

        private XFont SummaryFont(SummaryLine line)
        {
            if (!line.Grand) return body;
            double measured = graphics.MeasureString(line.Label, grandTotalFont).Width +
                graphics.MeasureString(line.Value, grandTotalFont).Width;
            double available = Right - Left - 18;
            return measured <= available ? grandTotalFont
                : new XFont("Arial", grandTotalFont.Size * available / measured, XFontStyleEx.Bold);
        }
    }
}
