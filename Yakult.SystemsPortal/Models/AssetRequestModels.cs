using System.ComponentModel.DataAnnotations;

namespace Yakult.SystemsPortal.Models;

/// <summary>Status values stored in dbo.AssetRequest.Status.</summary>
public static class AssetRequestStatus
{
    public const string PendingAssessment = "PendingAssessment";
    public const string PendingSupervisor = "PendingSupervisor";
    public const string PendingIT = "PendingIT";
    public const string PendingManager = "PendingManager";
    public const string PendingITManager = "PendingITManager";
    public const string PendingComptroller = "PendingComptroller";
    public const string PendingITSecretary = "PendingITSecretary";
    public const string PendingMaterials = "PendingMaterials";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";

    public static string Display(string? status) => status switch
    {
        PendingAssessment => "Waiting for IT assessment",
        PendingSupervisor => "Waiting for your department Supervisor",
        PendingIT => "With IT for review",
        PendingManager => "Waiting for Manager approval",
        PendingITManager => "Waiting for IT Manager approval",
        PendingComptroller => "Waiting for Comptroller approval",
        PendingITSecretary => "Waiting for the IT Secretary's item decision",
        PendingMaterials => "Waiting for Materials (purchase request)",
        Approved => "Approved",
        Rejected => "Rejected",
        Cancelled => "Cancelled",
        _ => status ?? string.Empty
    };

    /// <summary>Short label for chips and tight spaces.</summary>
    public static string Short(string? status) => status switch
    {
        PendingAssessment => "IT assessment",
        PendingSupervisor => "With Supervisor",
        PendingIT => "With IT",
        PendingManager => "With Manager",
        PendingITManager => "With IT Manager",
        PendingComptroller => "With Comptroller",
        PendingITSecretary => "With IT Secretary",
        PendingMaterials => "With Materials",
        Approved => "Approved",
        Rejected => "Rejected",
        Cancelled => "Cancelled",
        _ => status ?? string.Empty
    };

    /// <summary>CSS modifier used by the request-forms stylesheet.</summary>
    public static string Tone(string? status) => status switch
    {
        Approved => "ok",
        PendingAssessment or PendingSupervisor or PendingIT or PendingManager or PendingITSecretary or PendingITManager or PendingComptroller or PendingMaterials => "wait",
        Rejected => "bad",
        _ => "off"
    };

    public static bool IsOpen(string? status) =>
        status is PendingAssessment or PendingSupervisor or PendingIT or PendingManager or PendingITSecretary or PendingITManager or PendingComptroller or PendingMaterials;

    /// <summary>1-based position on the progress tracker; 0 when the request ended without approval.</summary>
    public static int ProgressStep(string? status) => status switch
    {
        PendingSupervisor => 1,
        PendingManager => 2,
        PendingITSecretary => 3,
        PendingIT => 4,
        PendingITManager => 5,
        PendingComptroller => 6,
        PendingMaterials => 7,
        Approved => 8,
        _ => 0
    };
}

/// <summary>
/// Who is submitting. Either an employee found through the signed-in account's EmployeeId claim,
/// or a normal Active Directory account that only gives the portal a name (the employee then
/// picks company, department and branch on the form).
/// </summary>
public sealed class AssetRequester
{
    public int? EmployeeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Position { get; set; }

    public int? CompanyId { get; set; }
    public string? CompanyName { get; set; }
    public int? BranchId { get; set; }
    public string? BranchName { get; set; }
    public int? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }

    /// <summary>True for an AD account that is not linked to an employee record.</summary>
    public bool IsAdAccount { get; set; }
    public string? AdAccount { get; set; }
    public string? Email { get; set; }

    public bool HasOrganization => CompanyId.HasValue && BranchId.HasValue && DepartmentId.HasValue;
}

public sealed class AssetCategoryOption
{
    public int CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class AssetSearchResult
{
    public int ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? SerialNumber { get; set; }
    public string? ModelNumber { get; set; }
    public string? Category { get; set; }
    /// <summary>0 = held by the requester, 1 = in the requester's department, 2 = anyone else.</summary>
    public int Rank { get; set; }
}

public sealed class AssetRequestListItem
{
    public int AssetRequestId { get; set; }
    public string RequestNumber { get; set; } = string.Empty;
    public string RequestType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ItemSummary { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
    public DateTime? CompletedDate { get; set; }

    public bool IsReplacement => string.Equals(RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One cartridge/consumable submission (all its request rows) on the Request Forms landing page.</summary>
public sealed class CartridgeRequestListItem
{
    public string NumberDisplay { get; set; } = string.Empty;
    public string ItemSummary { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
    public string DestinationBranch { get; set; } = string.Empty;
}

/// <summary>
/// One row in the unified "My requests" list on the Request Forms landing page: an asset
/// request and a cartridge submission look the same there, only the link target differs.
/// </summary>
public sealed class MyRequestListItem
{
    public string Number { get; set; } = string.Empty;
    public string TypeLabel { get; set; } = string.Empty;
    public bool IsReplacement { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    /// <summary>CSS tone modifier: ok / wait / bad / off.</summary>
    public string Tone { get; set; } = "off";
    /// <summary>Chip filter group: open / approved / closed.</summary>
    public string Group { get; set; } = "closed";
    public string ItemSummary { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
    public string? Branch { get; set; }
    public string Controller { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public int? RouteId { get; set; }
    /// <summary>Asset rows show the 8-step progress mini-bar; cartridge rows do not.</summary>
    public bool ShowProgress { get; set; }
    public int ProgressStep { get; set; }
}

public sealed class AssetRequestLine
{
    public string? ReplacesName { get; set; }
    public string? ReplacesSerialNumber { get; set; }
    public string? ReplacesModelNumber { get; set; }
    public string? CategoryName { get; set; }
    public string RequestedDescription { get; set; } = string.Empty;
    public string? RequestedModel { get; set; }
    public int RequestedQuantity { get; set; }
    public string? DecidedDescription { get; set; }
    public string? DecidedModel { get; set; }
    public int? DecidedQuantity { get; set; }
    public bool HasDecision => !string.IsNullOrWhiteSpace(DecidedDescription);
}

public sealed class AssetRequestStep
{
    public int StepOrder { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Decision { get; set; } = "Pending";
    public string? ApproverName { get; set; }
    public string? Remarks { get; set; }
    public DateTime? DecidedAt { get; set; }
}

/// <summary>Where an approved request stands in Asset Management: IT receives the items, then hands them over.</summary>
public sealed class AssetFulfillmentInfo
{
    public string Stage { get; set; } = "ToReceive";   // ToReceive | PartiallyReceived | ToIssue | ToRetrieve | Completed
    public int Required { get; set; }
    public int Received { get; set; }
    public int Issued { get; set; }
    public int ReplaceLines { get; set; }
    public int Returned { get; set; }
    public List<AssetIssuedUnit> IssuedUnits { get; set; } = new();

    public string Headline => Stage switch
    {
        "ToReceive"         => "IT is getting your items",
        "PartiallyReceived" => "Some of your items have arrived",
        "ToIssue"           => "Your items are ready to be handed over",
        "ToRetrieve"        => "Your items were handed over. IT will take back the old asset",
        "Completed"         => "Everything was handed over",
        _                   => Stage
    };
}

public sealed class AssetIssuedUnit
{
    public string ItemName { get; set; } = string.Empty;
    public string? SerialNumber { get; set; }
    public DateTime IssuedAt { get; set; }
}

public sealed class AssetRequestAssessmentInfo
{
    /// <summary>The asset this assessment is about, when the request replaces several.</summary>
    public string? AssetName { get; set; }
    public string Recommendation { get; set; } = string.Empty;
    public string? ConditionName { get; set; }
    public string? Findings { get; set; }
    public string? AssessedByName { get; set; }
    public DateTime AssessedAt { get; set; }
}

public sealed class AssetRequestDetail
{
    public int AssetRequestId { get; set; }
    public string RequestNumber { get; set; } = string.Empty;
    public string RequestType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Justification { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }

    /// <summary>The requester's short problem description, sent with the IT assessment email.</summary>
    public string? AssessmentNote { get; set; }

    /// <summary>The purchase request number Materials recorded for the whole request. Null until the request is approved.</summary>
    public string? PurchaseRequestNo { get; set; }

    /// <summary>The IT recommendation the requester typed when completing the request.</summary>
    public string? ITRecommendation { get; set; }
    public string? RequesterName { get; set; }
    public string? CompanyName { get; set; }
    public string? BranchName { get; set; }
    public string? DepartmentName { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? CompletedDate { get; set; }
    public List<AssetRequestLine> Lines { get; set; } = new();
    public List<AssetRequestStep> Steps { get; set; } = new();
    public List<AssetRequestAssessmentInfo> Assessments { get; set; } = new();

    /// <summary>Set for an approved request once Asset Management is in use; null otherwise.</summary>
    public AssetFulfillmentInfo? Fulfillment { get; set; }

    public bool IsReplacement => string.Equals(RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);
    /// <summary>The requester can still withdraw the request until IT has signed its review.</summary>
    public bool CanCancel => Status == AssetRequestStatus.PendingAssessment || Status == AssetRequestStatus.PendingSupervisor || Status == AssetRequestStatus.PendingITSecretary || Status == AssetRequestStatus.PendingIT
        || (Status == AssetRequestStatus.PendingManager && !Steps.Any(s => s.Role == "IT" && s.Decision == "Approved"));
}

/// <summary>
/// Where a new request starts. It waits for the requester's department Supervisor first, like the cartridge
/// flow, unless the requester already holds an approver title or the department has nobody who can approve.
/// </summary>
public sealed record AssetRoute(string InitialStatus, string Reason, bool Ready)
{
    public bool StartsWithSupervisor => InitialStatus == AssetRequestStatus.PendingSupervisor;
}

/// <summary>Company, department and branch picked on the form by an AD account with no employee record.</summary>
public class OrganizationInput
{
    public int? CompanyId { get; set; }
    public int? DepartmentId { get; set; }
    public int? BranchId { get; set; }

    /// <summary>Set by the Review dialog's "Confirm and submit" button. A plain form post is not enough.</summary>
    public bool ConfirmedSubmission { get; set; }

    /// <summary>Ticked in the review dialog when the employee already submitted a request in this session.</summary>
    public bool ConfirmedRepeatSubmission { get; set; }
}

/// <summary>One item of a new-item request.</summary>
public sealed class NewItemLine
{
    public int? CategoryId { get; set; }
    public string? Description { get; set; }
    public string? Model { get; set; }
    public int Quantity { get; set; } = 1;
}

public sealed class NewItemRequestInput : OrganizationInput
{
    public List<NewItemLine> Lines { get; set; } = new();

    [Required, StringLength(1000, MinimumLength = 10)]
    public string? Justification { get; set; }
}

public sealed class ReplacementRequestInput : OrganizationInput
{
    [Required, StringLength(1000, MinimumLength = 10)]
    public string? Justification { get; set; }
}

/// <summary>What one row of the form needs to draw itself.</summary>
public sealed class AssetLineRow
{
    public int Index { get; set; }
    public AssetLineInput Line { get; set; } = new();
    public IReadOnlyList<AssetCategoryOption> Categories { get; set; } = Array.Empty<AssetCategoryOption>();
    /// <summary>The picked asset's label (Replacement rows).</summary>
    public string? Label { get; set; }
}

/// <summary>One line of the form: an item wanted (New) or an asset to replace (Replacement).</summary>
public sealed class AssetLineInput
{
    [StringLength(400)] public string? Description { get; set; }
    public int? CategoryId { get; set; }
    [StringLength(500)] public string? Model { get; set; }
    public int Quantity { get; set; } = 1;
    public int? ReplacesItemId { get; set; }
}
/// <summary>Everything the single Asset Request form can post. RequestType decides which fields are used.</summary>
/// <summary>What the requester adds to a replacement once IT has given a recommendation (the second step of a replacement).</summary>
public sealed class AssessmentCompleteInput
{
    public int AssetRequestId { get; set; }
    public string? Justification { get; set; }
    public string? ITRecommendation { get; set; }
}

public sealed class AssetRequestInput : OrganizationInput
{
    /// <summary>"New" or "Replacement".</summary>
    public string? RequestType { get; set; }

    /// <summary>The most items or assets one request can hold.</summary>
    public const int MaxLines = 10;

    /// <summary>The items (New) or assets (Replacement) of the request, one row each on the form.</summary>
    public List<AssetLineInput> Items { get; set; } = new();

    // Single-line fields. The form no longer posts them, but a page that was open before the form
    // learned to take several items, and simple scripted posts, still work.
    [StringLength(400)] public string? Description { get; set; }
    public int? CategoryId { get; set; }
    [StringLength(500)] public string? Model { get; set; }
    public int Quantity { get; set; } = 1;
    public int? ReplacesItemId { get; set; }

    /// <summary>The rows to work with: the posted rows, or the single-line fields as one row.</summary>
    public List<AssetLineInput> Lines() =>
        Items.Count > 0
            ? Items
            : new List<AssetLineInput> { new() { Description = Description, CategoryId = CategoryId, Model = Model, Quantity = Quantity, ReplacesItemId = ReplacesItemId } };
    [StringLength(1000)] public string? Justification { get; set; }
}

public sealed class AssetRequestFormViewModel
{
    public AssetRequester? Requester { get; set; }
    public List<AssetCategoryOption> Categories { get; set; } = new();
    public AssetRequestInput Input { get; set; } = new();
    public string? ErrorMessage { get; set; }
    /// <summary>Name of the asset chosen in the picker, so the form can show it again after a validation error.</summary>
    public string? SelectedAssetLabel { get; set; }

    /// <summary>True for AD accounts with no employee record: they choose company, department and branch.</summary>
    public bool ShowOrganizationPicker { get; set; }

    /// <summary>Label of each picked asset, by item id, so a Replacement form shows its rows again after an error.</summary>
    public Dictionary<int, string> AssetLabels { get; set; } = new();

    /// <summary>True when this session already submitted a request, so the review dialog asks for a second confirmation.</summary>
    public bool HasPriorSubmission { get; set; }
    public string? PriorRequestNumber { get; set; }
    public IReadOnlyList<HelpItOrganizationCompanyOption> OrganizationOptions { get; set; } = Array.Empty<HelpItOrganizationCompanyOption>();
}

public sealed class RequestFormsIndexViewModel
{
    /// <summary>True when "View demo data" is on: the list is sample data, never the employee's real requests.</summary>
    public bool IsDemoData { get; set; }
    public AssetRequester? Requester { get; set; }
    public List<AssetRequestListItem> Requests { get; set; } = new();
    /// <summary>The signed-in user's own cartridge/consumable submissions, grouped by submission.</summary>
    public List<CartridgeRequestListItem> CartridgeRequests { get; set; } = new();
    /// <summary>Asset + cartridge requests merged into the one "My requests" list, newest first.</summary>
    public List<MyRequestListItem> AllRequests { get; set; } = new();
    public string? NotLinkedMessage { get; set; }
    /// <summary>True for a visitor who has not signed in: the list of forms is shown, with no requests and no personal details.</summary>
    public bool IsSignedOut { get; set; }

    public int OpenCount => Requests.Count(r => AssetRequestStatus.IsOpen(r.Status));
}

/// <summary>One form inside a group, for example "Request a new item" inside "IT Forms".</summary>
public sealed record RequestFormInfo(
    string Title,
    string Summary,
    string Flow,
    string Controller,
    string Action,
    string Icon);

/// <summary>A department's forms, shown as one card on the Request Forms page.</summary>
public sealed record RequestFormGroup(
    string Title,
    string Subtitle,
    string Icon,
    IReadOnlyList<RequestFormInfo> Forms);

/// <summary>
/// The Request Forms catalog. A new department or a new form is one new entry here and nothing else changes.
/// </summary>
public static class RequestFormCatalog
{
    public static IReadOnlyList<RequestFormGroup> Groups { get; } = new[]
    {
        new RequestFormGroup(
            "IT Forms",
            "Information Technology",
            "it",
            new[]
            {
                new RequestFormInfo(
                    "Request a new item",
                    "Ask for something you do not have yet, such as a computer. You do not need to know the exact model.",
                    "Department Supervisor, Manager, then IT Secretary, IT review, IT Manager and Comptroller approval, then Materials",
                    "AssetRequest", "NewItem", "plus"),
                new RequestFormInfo(
                    "Request a replacement",
                    "An asset you use is broken or no longer works. IT assesses it before the request is approved.",
                    "Department Supervisor, Manager, then IT Secretary, IT assessment, IT Manager and Comptroller approval, then Materials",
                    "AssetRequest", "Replacement", "swap"),
                new RequestFormInfo(
                    "Request a cartridge or consumable",
                    "Ask for a printer cartridge, ink, printerhead or toner. Pick the model and quantity, and your department approver authorizes it.",
                    "You submit, your department approver authorizes, then IT fulfills it",
                    "CartridgeRequest", "Index", "plus")
            })
    };

    public static int FormCount => Groups.Sum(g => g.Forms.Count);
}
/// <summary>One person an asset request email can go to, and where it would be sent.</summary>
public sealed class AssetEmailRecipient
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }
    /// <summary>Own (the employee's email), Branch (a shared branch mailbox) or None.</summary>
    public string Source { get; set; } = "None";
}
