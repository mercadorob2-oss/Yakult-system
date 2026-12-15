namespace Yakult.SystemsPortal.Models;

/// <summary>
/// Sample requests shown when "View demo data" is switched on, so every Request Forms screen can be
/// seen without real data. Demo requests have negative ids, are never written to the database, and
/// cover every status the real flow can reach.
/// </summary>
public static class RequestFormsDemo
{
    public static bool IsDemoId(int id) => id < 0;

    public static AssetRequester Requester(bool asAdAccount = false) => new()
    {
        Name = "Demo Employee",
        Position = "Sr. Accounting Asst.",
        CompanyId = 0, CompanyName = "YPI",
        BranchId = 0, BranchName = "MANILA LIAISON OFFICE",
        DepartmentId = 0, DepartmentName = "Finance Section",
        IsAdAccount = asAdAccount,
        AdAccount = asAdAccount ? "S-1-5-21-DEMO" : null,
        Email = asAdAccount ? "demo.employee@example.invalid" : null
    };

    private sealed record Sample(
        int Id, string Type, string Status, string Item, string? Replaces, string? ReplacesSerial,
        string? DecidedItem, int? DecidedQty, string Reason, int DaysAgo, bool HasAssessment,
        bool ManagerSigned, bool ComptrollerSigned, bool ManagerRejected, bool ManagerStepSkipped, string? RejectionReason);

    // Request -1 was made by a Supervisor, so the Supervisor step is skipped. A Manager's request (-7) still has a Supervisor step.
    private static readonly HashSet<int> SupervisorSkipped = new() { -1 };

    // -9 was rejected by the department Supervisor, -10 by IT. Neither got any further.
    private static readonly HashSet<int> RejectedBySupervisor = new() { -9 };
    private static readonly HashSet<int> RejectedByIt = new() { -10 };

    private static readonly Sample[] Samples =
    {
        new(-8, "New", AssetRequestStatus.PendingSupervisor, "Standing desk for the accounting room", null, null, null, null,
            "Two staff members have back pain and the clinic recommended a standing desk.", 0, false, false, false, false, false, null),
        new(-1, "New", AssetRequestStatus.PendingIT, "Desktop computer for a new accounting staff member", null, null, null, null,
            "A new hire starts next month and has no workstation. (Requested by a Supervisor, so the Supervisor step was skipped.)", 1, false, false, false, false, false, null),
        new(-2, "Replacement", AssetRequestStatus.PendingManager, "Replacement for Lenovo ThinkPad E14 Gen7 (Laptop)", "Lenovo ThinkPad E14 Gen7 (Laptop)", "SPF5TKH66",
            null, null, "The screen is cracked and the laptop no longer turns on.", 2, false, false, false, false, false, null),
        new(-3, "New", AssetRequestStatus.PendingComptroller, "Wireless presenter and clicker", null, null,
            "Logitech R500 presenter", 2, "Needed for the branch training sessions.", 4, false, true, false, false, false, null),
        new(-4, "Replacement", AssetRequestStatus.Approved, "Replacement for BACKUP UPS APC 650", "BACKUP UPS APC 650", "5B1837T42805",
            "APC Back-UPS 650VA", 1, "The battery no longer holds a charge and the unit beeps constantly.", 9, true, true, true, false, false, null),
        new(-5, "New", AssetRequestStatus.Rejected, "Second monitor for every desk in the section", null, null,
            "Dell 24 inch monitor", 6, "To make reconciliation work faster.", 12, false, false, false, true, false, "Not in this quarter's budget. Please resubmit next quarter."),
        new(-6, "Replacement", AssetRequestStatus.Cancelled, "Replacement for HP LaserJet printer", "HP LaserJet Pro M404", "PHBDD12345",
            null, null, "Paper jams often. The requester later found a fix and cancelled.", 15, false, false, false, false, false, null),
        new(-7, "New", AssetRequestStatus.Approved, "Tablet for field inspections", null, null,
            "Samsung Galaxy Tab A9", 1, "Requested by a Manager, so the Manager step was not needed.", 20, false, false, true, false, true, null),
        new(-9, "New", AssetRequestStatus.Rejected, "Gaming laptops for the sales team", null, null,
            null, null, "To demonstrate the new product at events.", 14, false, false, false, false, false,
            "This is not a business need. Please talk to your Manager first."),
        new(-10, "Replacement", AssetRequestStatus.Rejected, "Replacement for Logitech K120 Keyboard", "Logitech K120 Keyboard", "2124LZ0A",
            null, null, "Some keys stick when typing.", 16, false, false, false, false, false,
            "IT checked the keyboard. It works after cleaning, so no replacement is needed.")
    };

    // Requests that hold more than one item or asset: the extra line of each, so the status page shows a real list.
    private static readonly Dictionary<int, (string Requested, string? Replaces, string? Serial, string? Decided, int Qty)> ExtraLines = new()
    {
        [-8] = ("Anti-fatigue mat", null, null, null, 2),
        [-2] = ("Replacement for Lenovo ThinkPad dock", "Lenovo ThinkPad USB-C Dock", "Y2PK81AB", "Lenovo ThinkPad USB-C Dock Gen 2", 1),
        [-3] = ("Laser pointer", null, null, "Logitech laser pointer", 1)
    };

    public static string Number(int id) => $"DEMO-{Math.Abs(id):0000}";

    public static List<AssetRequestListItem> List() =>
        Samples.Select(s => new AssetRequestListItem
        {
            AssetRequestId = s.Id,
            RequestNumber = Number(s.Id),
            RequestType = s.Type,
            Status = s.Status,
            ItemSummary = s.DecidedItem ?? s.Item,
            CreatedDate = DateTime.UtcNow.AddDays(-s.DaysAgo).AddHours(-1),
            CompletedDate = AssetRequestStatus.IsOpen(s.Status) ? null : DateTime.UtcNow.AddDays(-Math.Max(0, s.DaysAgo - 2))
        }).ToList();

    public static AssetRequestDetail? Detail(int id)
    {
        var s = Samples.FirstOrDefault(x => x.Id == id);
        if (s == null) return null;

        var created = DateTime.UtcNow.AddDays(-s.DaysAgo).AddHours(-1);
        var d = new AssetRequestDetail
        {
            AssetRequestId = s.Id,
            RequestNumber = Number(s.Id),
            RequestType = s.Type,
            Status = s.Status,
            Justification = s.Reason,
            RejectionReason = s.RejectionReason,
            RequesterName = "Demo Employee",
            CompanyName = "YPI",
            BranchName = "MANILA LIAISON OFFICE",
            DepartmentName = "Finance Section",
            CreatedDate = created,
            CompletedDate = AssetRequestStatus.IsOpen(s.Status) ? null : created.AddDays(Math.Min(2, s.DaysAgo))
        };

        d.Lines.Add(new AssetRequestLine
        {
            ReplacesName = s.Replaces,
            ReplacesSerialNumber = s.ReplacesSerial,
            CategoryName = s.Type == "New" ? "Computer Equipment" : null,
            RequestedDescription = s.Item,
            RequestedModel = s.Type == "New" ? "Preferred: any current model" : null,
            RequestedQuantity = s.Type == "New" ? Math.Max(1, s.DecidedQty ?? 1) : 1,
            DecidedDescription = s.DecidedItem,
            DecidedModel = s.DecidedItem != null ? "Standard issue" : null,
            DecidedQuantity = s.DecidedQty
        });

        if (ExtraLines.TryGetValue(s.Id, out var extra))
        {
            d.Lines.Add(new AssetRequestLine
            {
                ReplacesName = extra.Replaces,
                ReplacesSerialNumber = extra.Serial,
                CategoryName = s.Type == "New" ? "Computer Equipment" : null,
                RequestedDescription = extra.Requested,
                RequestedQuantity = extra.Qty,
                DecidedDescription = extra.Decided,
                DecidedModel = extra.Decided != null ? "Standard issue" : null,
                DecidedQuantity = extra.Decided != null ? extra.Qty : null
            });
        }

        if (s.HasAssessment)
        {
            d.Assessments.Add(new AssetRequestAssessmentInfo
            {
                Recommendation = "REPLACE",
                ConditionName = "Damaged",
                Findings = "Inspected on site. The unit is beyond economical repair, so replacement is recommended.",
                AssessedByName = "IT Supervisor (demo)",
                AssessedAt = created.AddHours(5),
                AssetName = s.Replaces
            });
            if (ExtraLines.TryGetValue(s.Id, out var second) && second.Replaces != null)
            {
                d.Assessments.Add(new AssetRequestAssessmentInfo
                {
                    Recommendation = "REPLACE",
                    ConditionName = "Poor",
                    Findings = "The dock no longer charges the laptop reliably.",
                    AssessedByName = "IT Supervisor (demo)",
                    AssessedAt = created.AddHours(5),
                    AssetName = second.Replaces
                });
            }
        }

        // The department Supervisor signs first (step 1). A Supervisor's own request skips this step.
        // Trail order: 1 Supervisor, 2 Manager, 3 IT, 4 IT Manager, 5 Comptroller. A skipped step has no row.
        bool rejectedBySupervisor = RejectedBySupervisor.Contains(s.Id);
        bool rejectedByIt = RejectedByIt.Contains(s.Id);
        bool rejectedByManager = s.ManagerRejected;

        if (s.Status != AssetRequestStatus.PendingSupervisor && s.Status != AssetRequestStatus.Cancelled && !SupervisorSkipped.Contains(s.Id))
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 1,
                Role = "Supervisor",
                Decision = rejectedBySupervisor ? "Rejected" : "Approved",
                ApproverName = "Demo Supervisor",
                Remarks = rejectedBySupervisor ? s.RejectionReason : "Approved for the department.",
                DecidedAt = created.AddHours(3)
            });
        }

        // The Manager signs before IT. The row exists once the request reached this step, unless the requester is a
        // Manager (the step is skipped) or the Supervisor rejected the request before it got here.
        bool reachedManager = rejectedByManager || rejectedByIt || s.Status is AssetRequestStatus.PendingManager
                              or AssetRequestStatus.PendingIT or AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved;
        if (!rejectedBySupervisor && !s.ManagerStepSkipped && reachedManager)
        {
            bool managerPending = s.Status == AssetRequestStatus.PendingManager;
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 2,
                Role = "Manager",
                Decision = rejectedByManager ? "Rejected" : managerPending ? "Pending" : "Approved",
                ApproverName = managerPending ? null : "Demo Manager",
                Remarks = rejectedByManager ? s.RejectionReason : managerPending ? null : "Approved for the department.",
                DecidedAt = managerPending ? null : created.AddDays(1)
            });
        }

        // The IT Secretary decides the item after the Manager. Requests that reached IT have this row.
        if (s.Status is AssetRequestStatus.PendingIT or AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved)
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 3,
                Role = "ITSecretary",
                Decision = "Approved",
                ApproverName = "Demo IT Secretary",
                Remarks = "Item decided.",
                DecidedAt = created.AddHours(4)
            });
        }

        // IT reviews after the IT Secretary. Its row exists once IT has signed, so only requests past IT have it.
        if (s.Status is AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved)
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 4,
                Role = "IT",
                Decision = "Approved",
                ApproverName = "IT Supervisor (demo)",
                DecidedAt = created.AddHours(5)
            });
        }

        // The IT Manager signs after IT and before the Comptroller. Requests that passed IT have this row.
        if (s.Status is AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved)
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 5,
                Role = "ITManager",
                Decision = "Approved",
                ApproverName = "Demo IT Manager",
                Remarks = "Reviewed after IT.",
                DecidedAt = created.AddHours(8)
            });
        }

        // The Comptroller signs last, after the IT Manager.
        if (s.Status is AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved)
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 6,
                Role = "Comptroller",
                Decision = s.ComptrollerSigned ? "Approved" : "Pending",
                ApproverName = s.ComptrollerSigned ? "Demo Comptroller" : null,
                Remarks = s.ComptrollerSigned ? "Final approval." : null,
                DecidedAt = s.ComptrollerSigned ? created.AddDays(2) : null
            });
        }

        // Materials records the purchase request last. Approved samples have this row.
        if (s.Status == AssetRequestStatus.Approved)
        {
            d.Steps.Add(new AssetRequestStep
            {
                StepOrder = 7,
                Role = "Materials",
                Decision = "Approved",
                ApproverName = "Demo Materials",
                Remarks = "Purchase request recorded.",
                DecidedAt = created.AddDays(3)
            });
        }
        // Approved samples show where they stand in Asset Management.
        if (s.Status == AssetRequestStatus.Approved)
        {
            d.Fulfillment = id == -4
                ? new AssetFulfillmentInfo
                {
                    Stage = "ToRetrieve", Required = 1, Received = 1, Issued = 1, ReplaceLines = 1, Returned = 0,
                    IssuedUnits = { new AssetIssuedUnit { ItemName = "APC Back-UPS 650VA", SerialNumber = "5B2245T11893", IssuedAt = created.AddDays(6) } }
                }
                : new AssetFulfillmentInfo { Stage = "ToReceive", Required = 1, Received = 0, Issued = 0 };
        }
        return d;
    }
}
