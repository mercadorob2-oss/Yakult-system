namespace Inventory.RequestPortal.Models.ViewModels
{
    /// <summary>Where an approved asset request stands (dbo.vw_AssetFulfillment.Stage).</summary>
    public static class FulfillmentStage
    {
        public const string ToReceive         = "ToReceive";
        public const string PartiallyReceived = "PartiallyReceived";
        public const string ToIssue           = "ToIssue";
        public const string ToRetrieve        = "ToRetrieve";
        public const string Completed         = "Completed";

        public static string Display(string? stage) => stage switch
        {
            ToReceive         => "To receive",
            PartiallyReceived => "Partly received",
            ToIssue           => "To issue",
            ToRetrieve        => "To retrieve",
            Completed         => "Completed",
            _                 => stage ?? string.Empty
        };

        public static string BadgeClass(string? stage) => stage switch
        {
            Completed                          => "bg-success",
            ToRetrieve                         => "bg-info text-dark",
            ToIssue                            => "bg-primary",
            ToReceive or PartiallyReceived     => "bg-warning text-dark",
            _                                  => "bg-secondary"
        };

        /// <summary>The queue pages group stages: receive = ToReceive and PartiallyReceived.</summary>
        public static string[] StagesFor(string? queue) => (queue ?? string.Empty).ToLowerInvariant() switch
        {
            "receive"   => new[] { ToReceive, PartiallyReceived },
            "issue"     => new[] { ToIssue },
            "retrieve"  => new[] { ToRetrieve },
            "completed" => new[] { Completed },
            _           => new[] { ToReceive, PartiallyReceived, ToIssue, ToRetrieve }
        };
    }

    public class FulfillmentRow
    {
        public int AssetRequestId { get; set; }
        public string RequestNumber { get; set; } = string.Empty;
        public string RequestType { get; set; } = string.Empty;
        public string RequesterName { get; set; } = string.Empty;
        public string? DepartmentName { get; set; }
        public string? BranchName { get; set; }
        public string? CompanyName { get; set; }
        public string ItemSummary { get; set; } = string.Empty;
        public DateTime? ApprovedDate { get; set; }
        public int RequiredUnits { get; set; }
        public int ReceivedUnits { get; set; }
        public int IssuedUnits { get; set; }
        public int ReplaceLines { get; set; }
        public int ReturnedLines { get; set; }
        public string Stage { get; set; } = string.Empty;
        public bool IsReplacement => string.Equals(RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);
    }

    public class FulfillmentCounts
    {
        public int ToReceive { get; set; }
        public int ToIssue { get; set; }
        public int ToRetrieve { get; set; }
        public int Completed { get; set; }
    }

    public class FulfillmentUnitView
    {
        public int UnitId { get; set; }
        public int AssetRequestItemId { get; set; }
        public int ItemId { get; set; }
        public string? ItemName { get; set; }
        public string? SerialNumber { get; set; }
        public string? ModelNumber { get; set; }
        public string Status { get; set; } = "InStock";
        public bool CreatedItem { get; set; }
        public DateTime ReceivedAt { get; set; }
        public string? ReceivedByName { get; set; }
        public DateTime? IssuedAt { get; set; }
        public string? IssuedByName { get; set; }
        public string? IssuedToName { get; set; }
        public string? IssuedToDepartment { get; set; }
        public string? SetCode { get; set; }
        public int? SetId { get; set; }
        public int? ReqId { get; set; }
        public string? ReceiverName { get; set; }
        public bool HasSignature { get; set; }
        public bool IsIssued => string.Equals(Status, "Issued", StringComparison.OrdinalIgnoreCase);
    }

    public class FulfillmentReturnView
    {
        public int ReturnId { get; set; }
        public int ItemId { get; set; }
        public string Decision { get; set; } = string.Empty;
        public DateTime ReturnedAt { get; set; }
        public string? ReceivedByName { get; set; }
        public string? ReturnedByName { get; set; }
        public string? RecipientName { get; set; }
        public decimal? SaleAmount { get; set; }
        public string? Remarks { get; set; }
    }

    /// <summary>One line of the approved request, with what has been received and issued against it.</summary>
    public class FulfillmentLineView
    {
        public int AssetRequestItemId { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? Model { get; set; }
        public int Quantity { get; set; }
        public decimal? Amount { get; set; }
        public int? CategoryId { get; set; }
        public string? CategoryName { get; set; }

        // Replacement: the old asset
        public int? ReplacesItemId { get; set; }
        public string? ReplacesName { get; set; }
        public string? ReplacesSerial { get; set; }
        public string? ReplacesModel { get; set; }

        public List<FulfillmentUnitView> Units { get; set; } = new();
        public FulfillmentReturnView? Return { get; set; }

        public int Received => Units.Count;
        public int Issued => Units.Count(u => u.IsIssued);
        public int Remaining => Math.Max(0, Quantity - Received);
        public bool IsReplacement => ReplacesItemId.HasValue;
    }

    public class FulfillmentDetailsViewModel
    {
        public AssetRequestViewModel Request { get; set; } = new();
        public string Stage { get; set; } = FulfillmentStage.ToReceive;
        public List<FulfillmentLineView> Lines { get; set; } = new();
        public List<AssetLookupOption> Categories { get; set; } = new();

        /// <summary>The requester's employee id, when the request came from an employee. Issuing to a person needs it.</summary>
        public int? RequesterEmpId => Request.RequesterEmpId;

        public int InStockCount => Lines.Sum(l => l.Units.Count(u => !u.IsIssued));
        public int RequiredUnits => Lines.Sum(l => l.Quantity);
        public int ReceivedUnits => Lines.Sum(l => l.Received);
        public int IssuedUnits => Lines.Sum(l => l.Issued);

        // The signer shown on the receiver block of the issue form.
        public string SignerFullName { get; set; } = string.Empty;
        public string SignerPosition { get; set; } = string.Empty;
        public string SignerCompany { get; set; } = string.Empty;
    }

    public class AssetManagementIndexViewModel
    {
        public FulfillmentCounts Counts { get; set; } = new();
        public bool Ready { get; set; } = true;
    }

    public class AssetManagementQueueViewModel
    {
        public string Queue { get; set; } = "receive";
        public List<FulfillmentRow> Rows { get; set; } = new();
        public bool Ready { get; set; } = true;
        /// <summary>Per-stage counts shown on the queue tabs.</summary>
        public FulfillmentCounts Counts { get; set; } = new();
    }

    public class AssetManagementHistoryViewModel
    {
        public List<FulfillmentRow> Rows { get; set; } = new();
        public string? Search { get; set; }
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public int TotalCount { get; set; }
    }

    // ── Inputs ──────────────────────────────────────────────────────────────

    public class ReceiveUnitInput
    {
        public int AssetRequestItemId { get; set; }
        public string? SerialNumber { get; set; }
        public string? Name { get; set; }
        public string? ModelNumber { get; set; }
        public int? CategoryId { get; set; }
        public decimal? Amount { get; set; }
        public int? WarrantyYears { get; set; }
        public string? FixedAssetNumber { get; set; }
        public string? Remarks { get; set; }
        /// <summary>The serial is already registered (for example added in the desktop first): link that item instead of creating a new one.</summary>
        public bool LinkExisting { get; set; }
        /// <summary>Ticked on the form for each unit that actually arrived. Unticked rows are ignored.</summary>
        public bool Receive { get; set; }
    }
    public class ReceiveInput
    {
        public int AssetRequestId { get; set; }
        public List<ReceiveUnitInput> Units { get; set; } = new();
    }

    public class IssueInput
    {
        public int AssetRequestId { get; set; }
        public List<int> UnitIds { get; set; } = new();
        /// <summary>"person" (the requester) or "department" (the requester's department and branch).</summary>
        public string Target { get; set; } = "person";
        public string? ReceiverName { get; set; }
        public string? SignatureData { get; set; }
        public string? SignatureSource { get; set; }
        public string? SignatureFileName { get; set; }
        public string? Remarks { get; set; }
    }

    public class ReturnInput
    {
        public int AssetRequestId { get; set; }
        public int AssetRequestItemId { get; set; }
        /// <summary>Keep, Dispose or Sell.</summary>
        public string Decision { get; set; } = "Keep";
        public string? ReturnedByName { get; set; }
        public string? RecipientName { get; set; }
        public decimal? SaleAmount { get; set; }
        public string? Remarks { get; set; }
    }

    public class FulfillmentResult
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public string? Message { get; set; }
        public int? SetId { get; set; }
        public string? SetCode { get; set; }
        public int Count { get; set; }
        public int AssetRequestId { get; set; }
        public string? RequestNumber { get; set; }
        public int? RequesterEmpId { get; set; }

        public static FulfillmentResult Fail(string error) => new() { Success = false, Error = error };
    }
}
