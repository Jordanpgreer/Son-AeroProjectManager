using System.Text.Json.Serialization;

namespace EstimatingDashboard.Api.Models;

public sealed class PastEstimateVersion
{
    public long Id { get; set; }
    public required string SourceId { get; set; }
    public int QuoteNumber { get; set; }
    public bool IsCurrent { get; set; }
    public required string VersionLabel { get; set; }
    public string? SourceRevision { get; set; }
    public DateOnly? RevisionDate { get; set; }
    public DateTime CapturedUtc { get; set; }
    public required string SourceStamp { get; set; }
    public required string SearchText { get; set; }
    public string? Customer { get; set; }
    public string? SalesPerson { get; set; }
    public string? Estimator { get; set; }
    public string? Outcome { get; set; }
    public string? RfqReference { get; set; }
    public DateTime? ReceivedDate { get; set; }
    public DateTime? AssignedDate { get; set; }
    public DateTime? CompletedDate { get; set; }
    public DateTime? DueDate { get; set; }
    public decimal? Total { get; set; }
    public string? Currency { get; set; }
    public required string DocumentJson { get; set; }
}

public sealed record PastEstimateDocument(
    int QuoteNumber, string? Customer, string? SalesPerson, string? Estimator, string? Outcome,
    string? RfqReference, DateTime? ReceivedDate, DateTime? AssignedDate, DateTime? CompletedDate,
    DateTime? DueDate, decimal? Total, string? Currency, string? TotalCurrency, string? Contact,
    string? CustomerNotes, DateTime? QuotedDate, DateTime? ClosedDate, DateTime? ExpirationDate,
    string? Revision, IReadOnlyList<PastEstimatePart> Parts, IReadOnlyList<PastEstimateFee> Fees,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PastEstimatePresentation? Presentation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Priority = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ModifiedUtc = null);

public sealed record PastEstimatePresentation(string? SellerName = null, string? SellerAddress = null,
    string? SellerEmail = null, string? SellerPhone = null, string? CustomerEmail = null, string? CustomerPhone = null,
    string? BillingAddress = null, string? ShippingAddress = null, string? ShippingMethod = null,
    string? PaymentTerms = null, string? TermsAndConditions = null, decimal? Subtotal = null,
    decimal? Discount = null, decimal? Tax = null, bool? ShowItemPrices = null, bool? ShowTotal = null);

public sealed record PastEstimatePart(string Id, string? Number, string? Revision, string? Description,
    string? LeadTime, string? Unit, decimal? Quantity, decimal? UnitPrice, decimal? Total,
    IReadOnlyList<PastEstimateTier> Tiers,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PastEstimateTier? BaseTier = null);
public sealed record PastEstimateTier(decimal? Quantity, decimal? UnitPrice, bool? ShowOnPdf = null);
public sealed record PastEstimateFee(string Id, string? Name, string? Description, decimal? Quantity,
    decimal? UnitPrice, decimal? Total, string? PartLineId);
