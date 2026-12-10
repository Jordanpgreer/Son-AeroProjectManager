using System.Data;
using ClosedXML.Excel;
using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal static class PastEstimateWorkbook
{
    internal static async Task<MemoryStream> BuildAsync(EstimatingAccessDbContext db, DateTime exportedUtc, CancellationToken ct)
    {
        using var book = new XLWorkbook();
        var summary = new Sheets(book, "Backup", "Field", "Value");
        var quotes = new Sheets(book, "Quotes", "Source ID", "Version ID", "Quote", "Version", "Fulcrum revision",
            "Current", "Captured UTC", "Customer", "Contact", "Salesperson", "Estimator", "Outcome",
            "RFQ / reference", "Received", "Assigned", "Completed", "RFQ due", "Quoted", "Closed", "Expires",
            "Total", "Total currency", "Line currency", "Note to customer", "Source revision date", "Priority",
            "Source created UTC", "Source modified UTC");
        var layout = new Sheets(book, "PDF Details", "Source ID", "Version ID", "Seller", "Seller address",
            "Seller email", "Seller phone", "Customer email", "Customer phone", "Billing address", "Shipping address",
            "Shipping method", "Payment terms", "Terms and conditions", "Subtotal", "Discount", "Tax",
            "Itemized pricing visible", "Total visible");
        var parts = new Sheets(book, "Parts", "Source ID", "Version ID", "Line ID", "Part number",
            "Linked part revision", "Description", "Lead time", "Unit", "Quantity", "Unit price", "Total", "Currency",
            "Base tier quantity", "Base tier unit price", "Base tier shown on quote PDF");
        var tiers = new Sheets(book, "Quantity Pricing", "Source ID", "Version ID", "Line ID",
            "Part number", "Quantity", "Unit price", "Currency", "Show on quote PDF");
        var fees = new Sheets(book, "Charges", "Source ID", "Version ID", "Fee ID", "Name", "Description",
            "Quantity", "Unit price", "Total", "Currency", "Related part line ID");
        var documents = new Sheets(book, "Quote Data", "Source ID", "Version ID", "Chunk number", "Document JSON");
        Sheets? files = null;
        Sheets? fileData = null;
        int currentCount = 0;
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            await foreach (var version in PastEstimateQueries.EligibleVersions(db).OrderBy(row => row.QuoteNumber)
                .ThenBy(row => row.Id).AsAsyncEnumerable().WithCancellation(ct))
            {
                var doc = PastEstimateQueries.ReadDocument(version);
                if (version.IsCurrent) currentCount++;
                quotes.Add(version.SourceId, version.Id, version.QuoteNumber, version.VersionLabel, version.SourceRevision,
                    version.IsCurrent, version.CapturedUtc, doc.Customer, doc.Contact, doc.SalesPerson, doc.Estimator,
                    doc.Outcome, doc.RfqReference, doc.ReceivedDate, doc.AssignedDate, doc.CompletedDate, doc.DueDate,
                    doc.QuotedDate, doc.ClosedDate, doc.ExpirationDate, doc.Total, doc.TotalCurrency, doc.Currency,
                    doc.CustomerNotes, version.RevisionDate?.ToDateTime(TimeOnly.MinValue), doc.Priority,
                    doc.CreatedUtc?.UtcDateTime, doc.ModifiedUtc?.UtcDateTime);
                if (doc.Presentation is { } pdf)
                    layout.Add(version.SourceId, version.Id, pdf.SellerName, pdf.SellerAddress, pdf.SellerEmail,
                        pdf.SellerPhone, pdf.CustomerEmail, pdf.CustomerPhone, pdf.BillingAddress, pdf.ShippingAddress,
                        pdf.ShippingMethod, pdf.PaymentTerms, pdf.TermsAndConditions, pdf.Subtotal, pdf.Discount,
                        pdf.Tax, pdf.ShowItemPrices, pdf.ShowTotal);
                foreach (var part in doc.Parts)
                {
                    parts.Add(version.SourceId, version.Id, part.Id, part.Number, part.Revision, part.Description,
                        part.LeadTime, part.Unit, part.Quantity, part.UnitPrice, part.Total, doc.Currency,
                        part.BaseTier?.Quantity, part.BaseTier?.UnitPrice, part.BaseTier?.ShowOnPdf);
                    foreach (var tier in part.Tiers)
                        tiers.Add(version.SourceId, version.Id, part.Id, part.Number, tier.Quantity,
                            tier.UnitPrice, doc.Currency, tier.ShowOnPdf);
                }
                foreach (var fee in doc.Fees)
                    fees.Add(version.SourceId, version.Id, fee.Id, fee.Name, fee.Description, fee.Quantity,
                        fee.UnitPrice, fee.Total, doc.Currency, fee.PartLineId);

                // The exact stored document preserves precision, long notes, and fields added in future versions.
                var chunkNumber = 0;
                for (var offset = 0; offset < version.DocumentJson.Length;)
                {
                    var length = Math.Min(30000, version.DocumentJson.Length - offset);
                    if (char.IsHighSurrogate(version.DocumentJson[offset + length - 1])) length--;
                    documents.Add(version.SourceId, version.Id, ++chunkNumber, version.DocumentJson.Substring(offset, length));
                    offset += length;
                }
            }
            var eligibleSources = PastEstimateQueries.EligibleCurrent(db).Select(version => version.SourceId);
            await foreach (var file in db.PastEstimateRevisionFiles.AsNoTracking()
                .Where(row => eligibleSources.Contains(row.SourceId)).OrderBy(row => row.Id)
                .AsAsyncEnumerable().WithCancellation(ct))
            {
                // Older installations may still contain original documents attached before structured revisions.
                files ??= new Sheets(book, "Revision Files", "Source ID", "File ID", "Revision", "File name",
                    "SHA-256", "Bytes", "Uploaded UTC", "Uploaded by");
                fileData ??= new Sheets(book, "Revision PDF Data", "File ID", "Chunk number", "PDF bytes (base64)");
                files.Add(file.SourceId, file.Id, file.RevisionLabel, file.FileName, file.Sha256, file.Content.Length,
                    file.UploadedUtc, file.UploadedBy);
                // Each block encodes to at most 30,000 characters, inside Excel's cell limit.
                const int bytesPerChunk = 22500;
                for (var offset = 0; offset < file.Content.Length; offset += bytesPerChunk)
                    fileData.Add(file.Id, 1 + offset / bytesPerChunk,
                        Convert.ToBase64String(file.Content, offset, Math.Min(bytesPerChunk, file.Content.Length - offset)));
            }
            var coverage = await PastEstimateCoverage.ReadAsync(db, ct, currentCount);
            summary.Add("Current Sent, Won or Lost quotes", coverage.StoredQuotes);
            summary.Add("Quotes in last full Fulcrum pull", (object?)coverage.LastFullPullQuotes ?? "Unknown");
            summary.Add("Last full Fulcrum pull UTC", (object?)coverage.LastFullPullUtc ?? "Unknown");
            await transaction.CommitAsync(ct);
        }
        summary.Add("Exported UTC", exportedUtc);
        summary.Add("Stored versions", quotes.Count);
        summary.Add("Part lines across versions", parts.Count);
        summary.Add("Quantity prices across versions", tiers.Count);
        summary.Add("Charges across versions", fees.Count);
        summary.Add("Quote Data", "Join JSON chunks in chunk-number order for an exact stored version.");
        if (files is not null)
        {
            summary.Add("Legacy PDF attachments", files.Count);
            summary.Add("Revision PDF Data", "Join a file's base64 chunks in chunk-number order, decode, and verify its SHA-256.");
        }
        ct.ThrowIfCancellationRequested();
        var output = new MemoryStream();
        try
        {
            book.SaveAs(output);
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private sealed class Sheets
    {
        private readonly XLWorkbook book;
        private readonly string name;
        private readonly string[] columns;
        private IXLWorksheet sheet;
        private int part = 1;
        private int rowIndex = 1;
        public long Count { get; private set; }

        public Sheets(XLWorkbook book, string name, params string[] columns)
        {
            this.book = book;
            this.name = name;
            this.columns = columns;
            sheet = NewSheet();
        }

        public void Add(params object?[] values)
        {
            if (rowIndex == XLHelper.MaxRowNumber)
            {
                part++;
                sheet = NewSheet();
                rowIndex = 1;
            }
            rowIndex++;
            Count++;
            for (var index = 0; index < values.Length; index++)
            {
                var value = values[index];
                if (value is null) continue;
                var cell = sheet.Cell(rowIndex, index + 1);
                if (value is string { Length: > 32767 } longValue)
                    value = longValue[..32000] + "… [full text in Quote Data]";
                cell.Value = XLCellValue.FromObject(value);
                if (value is DateTime)
                    cell.Style.DateFormat.Format = columns[index].Contains("UTC") || (name == "Backup")
                        ? "yyyy-mm-dd hh:mm:ss" : "yyyy-mm-dd";
            }
        }

        private IXLWorksheet NewSheet()
        {
            var output = book.AddWorksheet(part == 1 ? name : $"{name} {part}");
            for (var index = 0; index < columns.Length; index++)
            {
                output.Cell(1, index + 1).Value = columns[index];
                output.Column(index + 1).Width = Math.Max(18, columns[index].Length + 4);
            }
            output.Row(1).Style.Font.Bold = true;
            output.SheetView.FreezeRows(1);
            return output;
        }
    }
}
