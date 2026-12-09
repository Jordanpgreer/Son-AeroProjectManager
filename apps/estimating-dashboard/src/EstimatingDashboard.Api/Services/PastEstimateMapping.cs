using System.Globalization;
using System.Text.Json;
using EstimatingDashboard.Api.Models;

namespace EstimatingDashboard.Api.Services;

internal static class PastEstimateMapping
{
    public static PastEstimateDocument Header(FulcrumQuoteSnapshot snapshot, EstimatingHistoryImportRow row)
    {
        var quote = snapshot.Quote;
        var report = snapshot.Report;
        var contact = string.Join(" ", new[] { Text(quote.Contact, "firstName"), Text(quote.Contact, "lastName") }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var received = FulcrumQuoteDateFields.Find(quote, snapshot.DateDefinitions, "RFQ Receive Date (From Customer)");
        var receivedDate = received.Found && DateTimeOffset.TryParse(received.Value.ToString(),
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.Date : (DateTime?)null;
        return new(row.QuoteNumber, row.Customer, row.SalesPerson, row.EstimatingRep, row.QuoteStatus, row.RfqReferenceNumber,
            receivedDate, row.DateToEstimating, row.EstimatingCompletionDate, row.RfqDueDate,
            report?.TotalInPrimaryCurrency ?? quote.TotalInPrimaryCurrency, Text(quote.CurrencyInfo, "documentCurrencyCode"),
            Text(quote.CurrencyInfo, "primaryCurrencyCode"), contact.Length == 0 ? row.CustomerContact : contact,
            quote.NotesToCustomer ?? report?.PublicNote, (report?.QuotedDate ?? quote.QuotedDate)?.Date,
            report?.ClosedDate?.Date, report?.ExpirationDate?.Date, null, [], [], Presentation(quote, report),
            report?.Priority, (quote.CreatedUtc ?? report?.CreatedUtc)?.ToUniversalTime(), quote.ModifiedUtc?.ToUniversalTime());
    }

    private static PastEstimatePresentation? Presentation(FulcrumQuoteDto quote, FulcrumQuoteReportDto? report)
    {
        static string? Join(string separator, IEnumerable<string?> values)
        {
            var text = string.Join(separator, values.Where(value => !string.IsNullOrWhiteSpace(value)));
            return text.Length == 0 ? null : text;
        }
        static string? Address(JsonElement element) => Join("\n", [
            Text(element, "name"), Text(element, "address1"), Text(element, "address2"), Text(element, "address3"),
            Join(" ", [Text(element, "city"), Text(element, "stateProvince"), Text(element, "postalCode")]),
            Text(element, "country"), Text(element, "email"), Text(element, "phone")]);
        var currency = Text(quote.CurrencyInfo, "documentCurrencyCode");
        var primary = Text(quote.CurrencyInfo, "primaryCurrencyCode");
        var sameCurrency = !string.IsNullOrWhiteSpace(currency) && string.Equals(currency, primary, StringComparison.OrdinalIgnoreCase);
        var presentation = new PastEstimatePresentation(CustomerEmail: Text(quote.Contact, "email"),
            CustomerPhone: Text(quote.Contact, "phone") ?? Text(quote.Contact, "cellPhone"),
            BillingAddress: Address(quote.BillingAddress),
            ShippingAddress: quote.ShippingAddresses.ValueKind == JsonValueKind.Array
                ? Join("\n\n", quote.ShippingAddresses.EnumerateArray().Select(Address)) : null,
            PaymentTerms: Text(quote.PaymentTerms, "name"), Discount: sameCurrency ? report?.Discount : null);
        return presentation == new PastEstimatePresentation() ? null : presentation;
    }

    public static PastEstimatePart Part(JsonElement line, JsonElement item)
    {
        var tiers = line.TryGetProperty("priceBreaks", out var breaks) && breaks.ValueKind == JsonValueKind.Array
            ? breaks.EnumerateArray().Select(tier => new PastEstimateTier(Number(tier, "quantity"), Number(tier, "price"), Bool(tier, "showOnPdf")))
                .OrderBy(t => t.Quantity).ToArray() : [];
        var customerItem = Bool(line, "isCustomerItem") == true;
        var number = (customerItem ? Text(line, "customerPartNumber") : null) ?? Text(item, "number");
        var description = (customerItem ? Text(line, "customerPartDescription") : null) ?? Text(line, "description");
        var revision = Text(Field(item, "revision"), "revision");
        return new(RequiredId(line), number, revision, description,
            Text(Field(line, "leadTime"), "name"), Text(item, "unitOfMeasureName"), Number(line, "quantity"),
            Number(line, "discountedPrice") ?? Number(line, "price"), Number(line, "subTotal"), tiers);
    }

    public static PastEstimateFee Fee(JsonElement line)
    {
        var quantity = Number(line, "quantity");
        var price = Number(line, "price");
        return new(RequiredId(line), Text(line, "name"), Text(line, "description"), quantity, price,
            quantity * price, null);
    }

    public static string RequiredId(JsonElement value) => Text(value, "id")
        ?? throw new InvalidDataException("Fulcrum returned a quote line without its ID.");

    public static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;

    public static string? Text(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;

    private static bool? Bool(JsonElement value, string name) => Field(value, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    public static decimal? Number(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Number } field && field.TryGetDecimal(out var number) ? number : null;
}
