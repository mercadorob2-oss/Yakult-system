namespace Inventory.RequestPortal.Models.ViewModels
{
    /// <summary>Status values stored in dbo.AssetRequest.Status.</summary>
    public static class AssetRequestStatus
    {
        public const string PendingAssessment = "PendingAssessment";
        public const string PendingSupervisor  = "PendingSupervisor";
        public const string PendingIT          = "PendingIT";
        public const string PendingManager     = "PendingManager";
        public const string PendingITManager   = "PendingITManager";
        public const string PendingComptroller = "PendingComptroller";
        public const string PendingITSecretary = "PendingITSecretary";
        public const string PendingMaterials   = "PendingMaterials";
        public const string Approved           = "Approved";
        public const string Rejected           = "Rejected";
        public const string Cancelled          = "Cancelled";

        public static readonly string[] All =
        {
            PendingAssessment, PendingSupervisor, PendingIT, PendingManager, PendingITSecretary, PendingITManager, PendingComptroller, PendingMaterials, Approved, Rejected, Cancelled
        };

        public static string Display(string? status) => status switch
        {
            PendingAssessment  => "Waiting for IT assessment",
            PendingSupervisor  => "Pending Supervisor approval",
            PendingIT          => "Pending IT review",
            PendingManager     => "Pending Manager approval",
            PendingITManager   => "Pending IT Manager approval",
            PendingComptroller => "Pending Comptroller approval",
            PendingITSecretary => "Pending IT Secretary decision",
            PendingMaterials   => "Pending Materials (purchase request)",
            Approved           => "Approved",
            Rejected           => "Rejected",
            Cancelled          => "Cancelled",
            _                  => status ?? string.Empty
        };

        public static string BadgeClass(string? status) => status switch
        {
            Approved                                   => "bg-success",
            Rejected                                   => "bg-danger",
            Cancelled                                  => "bg-secondary",
            PendingAssessment or PendingSupervisor or PendingIT or PendingManager or PendingITSecretary or PendingITManager or PendingComptroller or PendingMaterials => "bg-warning text-dark",
            _                                          => "bg-secondary"
        };
    }

    /// <summary>Queue / role keys used in routes and the repository.</summary>
    public static class AssetRole
    {
        public const string Supervisor  = "supervisor";
        /// <summary>Everyone in the IT department. Used for notifications about approved requests, not for approvals.</summary>
        public const string ITStaff     = "itstaff";
        public const string IT          = "it";
        public const string Manager     = "manager";
        /// <summary>The IT department Manager. Signs once IT has reviewed the request, before the Comptroller.</summary>
        public const string ITManager   = "itmanager";
        /// <summary>The IT department Secretary. Decides the item before the IT review.</summary>
        public const string ITSecretary = "itsecretary";
        /// <summary>Materials Section approver. Enters the purchase request number and signs last.</summary>
        public const string Materials   = "materials";
        public const string Comptroller = "comptroller";

        public static string Display(string role) => role switch
        {
            Supervisor  => "Supervisor Approval",
            IT          => "IT Review",
            Manager     => "Manager Approval",
            ITManager   => "IT Manager Approval",
            ITSecretary => "IT Secretary Decision",
            Materials   => "Materials Approval",
            Comptroller => "Comptroller Approval",
            _           => role
        };

        /// <summary>The request status that this role's queue works on.</summary>
        public static string? StatusFor(string role) => role switch
        {
            Supervisor  => AssetRequestStatus.PendingSupervisor,
            IT          => AssetRequestStatus.PendingIT,
            Manager     => AssetRequestStatus.PendingManager,
            ITManager   => AssetRequestStatus.PendingITManager,
            ITSecretary => AssetRequestStatus.PendingITSecretary,
            Materials   => AssetRequestStatus.PendingMaterials,
            Comptroller => AssetRequestStatus.PendingComptroller,
            _           => null
        };
    }

    /// <summary>
    /// Order of the approval trail rows in dbo.AssetRequestApproval:
    /// 1 = department Supervisor, 2 = Manager, 3 = IT review, 4 = IT Manager, 5 = Comptroller.
    /// A step that was skipped has no row. Rows are always looked up by role, never by number, because requests
    /// filed before a step moved keep their old numbers (Migration_AssetRequest_ManagerBeforeIT.sql,
    /// Migration_AssetRequest_ITManagerStep.sql renumber them).
    /// </summary>
    public static class AssetStep
    {
        public const int Supervisor  = 1;
        public const int Manager     = 2;
        public const int ITSecretary = 3;
        public const int IT          = 4;
        public const int ITManager   = 5;
        public const int Comptroller = 6;
        public const int Materials   = 7;

        public static int Order(string approvalRole) => approvalRole switch
        {
            "Supervisor"  => Supervisor,
            "IT"          => IT,
            "Manager"     => Manager,
            "ITSecretary" => ITSecretary,
            "ITManager"   => ITManager,
            "Comptroller" => Comptroller,
            "Materials"   => Materials,
            _             => 0
        };

        /// <summary>Row value of dbo.AssetRequestApproval.ApprovalRole for a role key (it, manager, ...).</summary>
        public static string RoleName(string role) => role switch
        {
            AssetRole.Supervisor  => "Supervisor",
            AssetRole.IT          => "IT",
            AssetRole.Manager     => "Manager",
            AssetRole.ITManager   => "ITManager",
            AssetRole.ITSecretary => "ITSecretary",
            AssetRole.Materials   => "Materials",
            AssetRole.Comptroller => "Comptroller",
            _                     => string.Empty
        };

        public static string Label(string? approvalRole) => approvalRole switch
        {
            "Supervisor"  => "Supervisor approval",
            "IT"          => "IT review",
            "Manager"     => "Manager approval",
            "ITManager"   => "IT Manager approval",
            "ITSecretary" => "IT Secretary decision",
            "Materials"   => "Materials (purchase request)",
            "Comptroller" => "Comptroller approval",
            _             => approvalRole ?? string.Empty
        };
    }


    /// <summary>Which asset-request roles the signed-in user holds. Cached in session.</summary>
    public class AssetAccessInfo
    {
        /// <summary>Holds any active approver title (Coordinator, Supervisor, Manager in dbo.ApprovalRoleTitle): approves the first step for requests from their own company, branch and department, like the cartridge queue.</summary>
        public bool IsSupervisor { get; set; }
        /// <summary>Works in the IT department and holds a Supervisor title: does the IT review.</summary>
        public bool IsIT { get; set; }
        /// <summary>Holds a Manager title. Approves the Manager step for their own department's requests.</summary>
        public bool IsManager { get; set; }
        /// <summary>A Manager who works in the IT department: may also approve the Manager step for any request.</summary>
        public bool IsITManager { get; set; }
        /// <summary>IT department Secretary (position Secretary). Decides the item before the IT review.</summary>
        public bool IsITSecretary { get; set; }
        /// <summary>Materials Section employee with an approver title. Enters the purchase request number.</summary>
        public bool IsMaterials { get; set; }
        /// <summary>Works in the IT department (any position): may see every request.</summary>
        public bool IsITStaff { get; set; }
        public bool IsComptroller { get; set; }
        public bool IsDeveloper { get; set; }

        /// <summary>When the comptroller flag came from a delegate row, the primary Comptroller's EmpId.</summary>
        public int? ComptrollerPrimaryEmpId { get; set; }
        public bool IsComptrollerDelegate { get; set; }

        public DateTime LoadedAtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>The user these flags were computed for (guards against a stale session cache).</summary>
        public int UserId { get; set; }

        /// <summary>IT department staff (and developers) work in Asset Management: receive, issue and take back assets.</summary>
        public bool CanManageAssets => IsITStaff || IsDeveloper;

        public bool HasAnyRole => IsSupervisor || IsIT || IsManager || IsITSecretary || IsITManager || IsMaterials || IsComptroller || IsDeveloper;

        public bool CanUse(string role) => role switch
        {
            AssetRole.Supervisor  => IsSupervisor || IsDeveloper,
            AssetRole.IT          => IsIT || IsDeveloper,
            AssetRole.Manager     => IsManager || IsDeveloper,
            AssetRole.ITManager   => IsITManager || IsDeveloper,
            AssetRole.ITSecretary => IsITSecretary || IsDeveloper,
            AssetRole.Materials   => IsMaterials || IsDeveloper,
            AssetRole.Comptroller => IsComptroller || IsDeveloper,
            _                     => false
        };

        /// <summary>History and detail are visible company-wide for these roles.</summary>
        public bool SeesAll => IsITStaff || IsIT || IsComptroller || IsDeveloper;
    }

    public class AssetRequestItemViewModel
    {
        public int AssetRequestItemId { get; set; }
        public int AssetRequestId { get; set; }

        // Replacement: the existing asset being replaced.
        public int? ReplacesItemId { get; set; }
        public string? ReplacesItemName { get; set; }
        public string? ReplacesSerialNumber { get; set; }
        public string? ReplacesModelNumber { get; set; }

        // Requested by the employee.
        public int? RequestedCategoryId { get; set; }
        public string? RequestedCategoryName { get; set; }
        public string RequestedDescription { get; set; } = string.Empty;
        public string? RequestedModel { get; set; }
        public int RequestedQuantity { get; set; } = 1;

        // Decided by IT.
        public int? DecidedItemId { get; set; }
        public string? DecidedDescription { get; set; }
        public string? DecidedModel { get; set; }
        public int? DecidedQuantity { get; set; }
        public decimal? DecidedAmount { get; set; }
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }

        public bool HasDecision => !string.IsNullOrWhiteSpace(DecidedDescription);
    }

    public class AssetAssessmentViewModel
    {
        public int AssessmentId { get; set; }
        public int? AssetRequestItemId { get; set; }
        public int? ConditionId { get; set; }
        public string? ConditionName { get; set; }
        public string? Findings { get; set; }
        public string Recommendation { get; set; } = string.Empty;
        public string? AssessedByName { get; set; }
        public DateTime AssessedAt { get; set; }
    }

    public class AssetApprovalViewModel
    {
        public int ApprovalId { get; set; }
        public int StepOrder { get; set; }
        public string ApprovalRole { get; set; } = string.Empty;
        public string Decision { get; set; } = "Pending";
        public int? ApproverUserId { get; set; }
        public string? ApproverName { get; set; }
        public string? ActedForName { get; set; }
        public string? Remarks { get; set; }
        public DateTime? DecidedAt { get; set; }

        public string? SignatureData { get; set; }
        public string? SignatureSource { get; set; }
        public string? SignatureFileName { get; set; }
        public string? SignerPosition { get; set; }
        public string? SignerCompany { get; set; }
        public string? SignerBranch { get; set; }

        /// <summary>True when a signature is stored (SignatureData itself is only loaded on the detail page).</summary>
        public bool HasSignature { get; set; }
    }

    public class AssetRequestViewModel
    {
        public int AssetRequestId { get; set; }
        public string RequestNumber { get; set; } = string.Empty;
        public string RequestType { get; set; } = string.Empty;   // New | Replacement
        /// <summary>Null when the request came from an Active Directory account with no employee record.</summary>
        public int? RequesterEmpId { get; set; }
        public string RequesterName { get; set; } = string.Empty;
        public string? RequesterEmail { get; set; }
        public bool IsAdRequester { get; set; }
        public string? RequesterPosition { get; set; }
        public int ComId { get; set; }
        public string? CompanyName { get; set; }
        public int BranchId { get; set; }
        public string? BranchName { get; set; }
        public int DepartmentId { get; set; }
        public string? DepartmentName { get; set; }
        public string Status { get; set; } = string.Empty;
        public string Justification { get; set; } = string.Empty;
        public string? RejectionReason { get; set; }

        /// <summary>The requester's short problem description, sent with the IT assessment email.</summary>
        public string? AssessmentNote { get; set; }

        /// <summary>The IT recommendation the requester entered when completing the request.</summary>
        public string? ITRecommendation { get; set; }

        /// <summary>Purchase request number that Materials recorded for the whole request. Null until Materials signs.</summary>
        public string? PurchaseRequestNo { get; set; }
        public string? SubmittedByName { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime? CompletedDate { get; set; }

        /// <summary>True when the requester's own position is a Manager, so the Manager step is skipped.</summary>
        public bool RequesterIsManager { get; set; }

        public List<AssetRequestItemViewModel> Items { get; set; } = new();
        public List<AssetAssessmentViewModel> Assessments { get; set; } = new();
        public List<AssetApprovalViewModel> Approvals { get; set; } = new();

        public bool IsReplacement => string.Equals(RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);

        /// <summary>False when the request went straight to IT (the requester holds an approver title, or the department has no approver).</summary>
        public bool SupervisorStepApplies => Status == AssetRequestStatus.PendingSupervisor || Approvals.Any(a => a.ApprovalRole == "Supervisor");
        public string StatusDisplay => AssetRequestStatus.Display(Status);
        public string StatusBadge => AssetRequestStatus.BadgeClass(Status);

        public string ItemSummary
        {
            get
            {
                if (Items.Count == 0) return string.Empty;
                var first = Items[0];
                var text = !string.IsNullOrWhiteSpace(first.DecidedDescription)
                    ? first.DecidedDescription!
                    : first.RequestedDescription;
                return Items.Count > 1 ? $"{text} (+{Items.Count - 1} more)" : text;
            }
        }
    }

    public class AssetLookupOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    // ── Page view models ────────────────────────────────────────────────────

    public class AssetRequestIndexViewModel
    {
        public AssetAccessInfo Access { get; set; } = new();
        public int PendingSupervisor { get; set; }
        public int PendingIT { get; set; }
        public int PendingManager { get; set; }
        public int PendingITManager { get; set; }
        public int PendingITSecretary { get; set; }
        public int PendingMaterials { get; set; }
        public int PendingComptroller { get; set; }
    }

    public class AssetQueueViewModel
    {
        public string Role { get; set; } = AssetRole.IT;
        public List<AssetRequestViewModel> Pending { get; set; } = new();
    }

    public class AssetRequestDetailsViewModel
    {
        public AssetRequestViewModel Request { get; set; } = new();
        public AssetAccessInfo Access { get; set; } = new();

        /// <summary>The role queue the user is acting from (it/manager/comptroller) or empty for read-only.</summary>
        public string ActingRole { get; set; } = string.Empty;
        public bool CanAct { get; set; }
        public string? CannotActReason { get; set; }

        public List<AssetLookupOption> Conditions { get; set; } = new();

        /// <summary>False until Migration_AssetRequest_AddSupervisorStep.sql has run (the IT signature cannot be stored yet).</summary>
        public bool ChainReady { get; set; } = true;

        public string SignerFullName { get; set; } = string.Empty;
        public string SignerPosition { get; set; } = string.Empty;
        public string SignerCompany { get; set; } = string.Empty;
        public string SignerBranch { get; set; } = string.Empty;
    }

    /// <summary>Settings for the shared e-signature pad partial (_AssetSignaturePad).</summary>
    public class AssetSignaturePadModel
    {
        /// <summary>Id of the form the pad sits in. Its submit is blocked while no signature is given.</summary>
        public string FormId { get; set; } = string.Empty;
        /// <summary>Caption above the signer block, for example "Approved by:" or "Reviewed by:".</summary>
        public string SignedByLabel { get; set; } = "Signed by:";
        /// <summary>Finishes the sentence "Please draw your signature ...", for example "before approving".</summary>
        public string ActionPhrase { get; set; } = "before continuing";
        public string SignerFullName { get; set; } = string.Empty;
        public string SignerPosition { get; set; } = string.Empty;
        public string SignerCompany { get; set; } = string.Empty;
    }

    /// <summary>The printed copy of a request (_AssetPrintSheet). Preview shows it before approval, with blank signature slots.</summary>
    public class AssetPrintSheetModel
    {
        public AssetRequestViewModel Request { get; set; } = new();
        public bool Preview { get; set; }
    }

    public class AssetHistoryViewModel
    {
        public List<AssetRequestViewModel> Items { get; set; } = new();
        public string? Search { get; set; }
        public string? Status { get; set; }
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public int TotalCount { get; set; }
        public AssetAccessInfo Access { get; set; } = new();
    }

    // ── Input models ────────────────────────────────────────────────────────

    public class AssetItemDecisionInput
    {
        public int AssetRequestItemId { get; set; }
        public string? DecidedDescription { get; set; }
        public string? DecidedModel { get; set; }
        public int? DecidedQuantity { get; set; }
        public decimal? DecidedAmount { get; set; }

        // Replacement: the assessment of this asset. A request can replace several assets, and each is assessed on its own.
        public int? ConditionId { get; set; }
        public string? Recommendation { get; set; }
        public string? Findings { get; set; }
    }

    public class AssetItDecisionInput
    {
        public int AssetRequestId { get; set; }
        /// <summary>"it" for the IT Supervisor review, "itsecretary" for the IT Secretary's item decision.</summary>
        public string? Role { get; set; }

        // Replacement assessment (ignored for New Item requests).
        public int? ConditionId { get; set; }
        public string? Findings { get; set; }
        public string? Recommendation { get; set; }

        public List<AssetItemDecisionInput> Items { get; set; } = new();

        // The IT e-signature (draw or upload), same layout as the Manager and Comptroller approvals.
        // The request does not move to the next stage without it.
        public string? SignatureData { get; set; }
        public string? SignatureSource { get; set; }
        public string? SignatureFileName { get; set; }
    }

    public class AssetApproveInput
    {
        public int AssetRequestId { get; set; }
        public string Role { get; set; } = string.Empty;
        /// <summary>The purchase request number. Required at the Materials step only, one per request.</summary>
        public string? PurchaseRequestNo { get; set; }
        public string? SignatureData { get; set; }
        public string? SignatureSource { get; set; }
        public string? SignatureFileName { get; set; }
        public string? Remarks { get; set; }
    }

    public class AssetRejectInput
    {
        public int AssetRequestId { get; set; }
        public string Role { get; set; } = string.Empty;
        public string? Reason { get; set; }
    }

    /// <summary>Outcome of an IT decision, approval or rejection.</summary>
    public class AssetStepResult
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public int AssetRequestId { get; set; }
        public string? RequestNumber { get; set; }
        public string? NewStatus { get; set; }
        public int? RequesterEmpId { get; set; }

        public static AssetStepResult Fail(string error) => new() { Success = false, Error = error };
    }
}
