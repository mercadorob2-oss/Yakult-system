using Inventory.RequestPortal.Extensions;
using Inventory.RequestPortal.Models;
using Inventory.RequestPortal.Models.ViewModels;

namespace Inventory.RequestPortal.Services
{
    /// <summary>
    /// "View demo data" for the asset request pages. Developers can switch it on to see every queue,
    /// the detail panel and the history filled with sample requests in every status. Demo requests have
    /// negative ids, live only in this class, and can never be approved, rejected or saved.
    /// </summary>
    public interface IAssetDemoService
    {
        /// <summary>Only developer accounts may use demo data.</summary>
        bool CanUse { get; }
        bool IsEnabled { get; }
        void SetEnabled(bool enabled);

        List<AssetRequestViewModel> All();
        AssetRequestViewModel? Get(int id);
        List<AssetRequestViewModel> Queue(string role);
        (int Supervisor, int IT, int Manager, int Comptroller, int ITManager, int ITSecretary, int Materials) PendingCounts();
        (List<AssetRequestViewModel> Items, int Total) History(string? search, string? status, int page, int pageSize);
    }

    public class AssetDemoService : IAssetDemoService
    {
        private const string SessionKey = "AssetDemoData";
        private readonly IHttpContextAccessor _http;

        public AssetDemoService(IHttpContextAccessor http) { _http = http; }

        private UserSessionModel? User =>
            _http.HttpContext?.Session.GetObject<UserSessionModel>(Controllers.AccountController.SessionKeyUser);

        public bool CanUse => User?.IsDeveloper == true;

        public bool IsEnabled => CanUse && _http.HttpContext?.Session.GetString(SessionKey) == "true";

        public void SetEnabled(bool enabled)
        {
            var session = _http.HttpContext?.Session;
            if (session == null) return;
            if (enabled && CanUse) session.SetString(SessionKey, "true");
            else session.Remove(SessionKey);
        }

        public static bool IsDemoId(int id) => id < 0;

        public AssetRequestViewModel? Get(int id) => IsEnabled ? Build().FirstOrDefault(r => r.AssetRequestId == id) : null;

        public List<AssetRequestViewModel> All() => IsEnabled ? Build() : new();

        public List<AssetRequestViewModel> Queue(string role)
        {
            string? status = AssetRole.StatusFor(role);
            return All().Where(r => r.Status == status).OrderBy(r => r.CreatedDate).ToList();
        }

        public (int Supervisor, int IT, int Manager, int Comptroller, int ITManager, int ITSecretary, int Materials) PendingCounts()
        {
            var all = All();
            return (all.Count(r => r.Status == AssetRequestStatus.PendingSupervisor),
                    all.Count(r => r.Status == AssetRequestStatus.PendingIT),
                    all.Count(r => r.Status == AssetRequestStatus.PendingManager),
                    all.Count(r => r.Status == AssetRequestStatus.PendingComptroller),
                    all.Count(r => r.Status == AssetRequestStatus.PendingITManager),
                    all.Count(r => r.Status == AssetRequestStatus.PendingITSecretary),
                    all.Count(r => r.Status == AssetRequestStatus.PendingMaterials));
        }

        public (List<AssetRequestViewModel> Items, int Total) History(string? search, string? status, int page, int pageSize)
        {
            IEnumerable<AssetRequestViewModel> q = All();
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                q = q.Where(r => r.RequestNumber.Contains(s, StringComparison.OrdinalIgnoreCase)
                              || r.RequesterName.Contains(s, StringComparison.OrdinalIgnoreCase)
                              || r.Items.Any(i => i.RequestedDescription.Contains(s, StringComparison.OrdinalIgnoreCase)
                                 || (i.DecidedDescription ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase)
                                 || (i.ReplacesItemName ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase))
                              || (r.DepartmentName ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase));
            }
            var list = q.OrderByDescending(r => r.CreatedDate).ToList();
            return (list.Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToList(), list.Count);
        }

        // ── Sample data ─────────────────────────────────────────────────────

        private sealed record Org(string Company, string Branch, string Department);

        private static readonly Org Finance = new("YPI", "MANILA LIAISON OFFICE", "Finance Section");
        private static readonly Org Hr = new("YPI", "HEAD OFFICE", "Human Resources");
        private static readonly Org Sales = new("YPI", "CEBU BRANCH", "Sales Department");
        private static readonly Org Warehouse = new("YPI", "HEAD OFFICE", "Warehouse");

        private static AssetRequestViewModel Req(int id, string type, string status, string requester, string position, Org org,
            string justification, int daysAgo, params AssetRequestItemViewModel[] items)
        {
            var created = DateTime.Now.AddDays(-daysAgo).AddHours(-2);
            var r = new AssetRequestViewModel
            {
                AssetRequestId = id,
                RequestNumber = $"DEMO-{Math.Abs(id):0000}",
                RequestType = type,
                Status = status,
                RequesterName = requester,
                RequesterPosition = position,
                CompanyName = org.Company,
                BranchName = org.Branch,
                DepartmentName = org.Department,
                ComId = 9000, BranchId = 9000, DepartmentId = 9000,
                Justification = justification,
                CreatedDate = created,
                SubmittedByName = requester
            };
            r.Items.AddRange(items);
            int line = 1;
            foreach (var i in items) { i.AssetRequestId = id; i.AssetRequestItemId = id * 10 - line++; }
            return r;
        }

        private static AssetRequestItemViewModel NewItem(string description, int qty, string? category = "Computer Equipment", string? model = null) => new()
        {
            AssetRequestItemId = 0, RequestedDescription = description, RequestedQuantity = qty,
            RequestedCategoryName = category, RequestedModel = model
        };

        private static AssetRequestItemViewModel Replace(string name, string serial, string model, string description) => new()
        {
            ReplacesItemId = -1, ReplacesItemName = name, ReplacesSerialNumber = serial, ReplacesModelNumber = model,
            RequestedDescription = description, RequestedQuantity = 1
        };

        private static AssetRequestItemViewModel Decided(AssetRequestItemViewModel i, string description, string? model, int qty, decimal amount, string decidedBy = "IT Supervisor (demo)")
        {
            i.DecidedDescription = description; i.DecidedModel = model; i.DecidedQuantity = qty; i.DecidedAmount = amount;
            i.DecidedByName = decidedBy; i.DecidedAt = DateTime.Now.AddDays(-1);
            return i;
        }

        private static AssetAssessmentViewModel Assessment(string condition, string findings, string recommendation, int? itemId = null) => new()
        {
            AssetRequestItemId = itemId,
            ConditionName = condition, Findings = findings, Recommendation = recommendation,
            AssessedByName = "IT Supervisor (demo)", AssessedAt = DateTime.Now.AddDays(-1)
        };

        // A small hand-drawn looking squiggle so the sample approvals show a signature.
        private const string DemoSignature = "data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='120' height='48'%3E%3Cpath d='M4 34 C18 4 30 50 48 20 S80 40 116 12' fill='none' stroke='%231a1a2e' stroke-width='2.5' stroke-linecap='round'/%3E%3C/svg%3E";

        private static AssetApprovalViewModel Step(int order, string role, string decision, string? approver, string? remarks, int daysAgo) => new()
        {
            SignatureData = decision == "Approved" ? DemoSignature : null,
            SignatureSource = decision == "Approved" ? "draw" : null,
            HasSignature = decision == "Approved",
            StepOrder = order, ApprovalRole = role, Decision = decision, ApproverName = approver, Remarks = remarks,
            DecidedAt = decision == "Pending" ? null : DateTime.Now.AddDays(-daysAgo),
            SignerPosition = approver == null ? null : role switch { "Comptroller" => "Comptroller", "IT" => "IT Supervisor", "Supervisor" => "Supervisor", "ITSecretary" => "IT Secretary", "ITManager" => "IT Manager", "Materials" => "Materials", _ => "Manager" },
            SignerCompany = approver == null ? null : "YPI", SignerBranch = approver == null ? null : "HEAD OFFICE"
        };

        private static List<AssetRequestViewModel> Build()
        {
            var list = new List<AssetRequestViewModel>();

            // Supervisor approval queue (the requester's department Supervisor signs first)
            list.Add(Req(-11, "New", AssetRequestStatus.PendingSupervisor, "Maria Santos", "Accounting Staff", Finance,
                "A new hire starts next month and has no workstation.", 0,
                NewItem("Desktop computer for a new accounting staff member", 1, model: "Any current model")));
            list.Add(Req(-12, "Replacement", AssetRequestStatus.PendingSupervisor, "Pedro Garcia", "Warehouse Clerk", Warehouse,
                "The label printer no longer feeds paper.", 1,
                Replace("Zebra ZD220 label printer", "ZD220-3321", "ZD220", "Replacement label printer")));

            // Manager approval queue (after the Supervisor, before IT, so IT has not chosen an item or a cost yet)
            list.Add(Req(-1, "New", AssetRequestStatus.PendingManager, "Maria Santos", "Accounting Staff", Finance,
                "A new hire starts next month and has no workstation.", 0,
                NewItem("Desktop computer for a new accounting staff member", 1, model: "Any current model")));
            list.Add(Req(-2, "Replacement", AssetRequestStatus.PendingManager, "Juan Dela Cruz", "Sales Executive", Sales,
                "The screen is cracked and the laptop no longer turns on.", 1,
                Replace("Lenovo ThinkPad E14 Gen7 (Laptop)", "SPF5TKH66", "21SX", "Replacement laptop")));
            list.Add(Req(-3, "New", AssetRequestStatus.PendingManager, "Ana Reyes", "Supervisor", Hr,
                "Two interviewers need headsets and a webcam for online interviews. (Requested by a Supervisor, so the Supervisor step was skipped.)", 2,
                NewItem("USB headset", 2, "Peripherals"), NewItem("Full HD webcam", 1, "Peripherals")));
            foreach (var pendingManager in list.Where(x => x.Status == AssetRequestStatus.PendingManager))
                pendingManager.Approvals.Add(Step(AssetStep.Manager, "Manager", "Pending", null, null, 0));

            // IT review queue (the Supervisor and the Manager have signed; IT assesses, chooses the item and signs)
            list.Add(Req(-4, "Replacement", AssetRequestStatus.PendingIT, "Pedro Garcia", "Warehouse Clerk", Warehouse,
                "The battery no longer holds a charge and the unit beeps constantly. The switch next to it lost a port.", 3,
                Replace("BACKUP UPS APC 650", "5B1837T42805", "BK650M2-CH", "Replacement UPS"),
                Replace("Cisco SG110 switch", "FOC2145A0BC", "SG110-16", "Replacement switch")));
            list.Add(Req(-5, "New", AssetRequestStatus.PendingIT, "Liza Mendoza", "Sales Coordinator", Sales,
                "Field team needs a tablet for order taking.", 4,
                NewItem("Tablet for order taking", 1, "Mobile Devices")));

            // Comptroller approval queue (everyone before has signed, IT's choice and cost are known)
            list.Add(Req(-6, "New", AssetRequestStatus.PendingComptroller, "Carlo Bautista", "Finance Analyst", Finance,
                "Needed for the branch training sessions.", 5,
                Decided(NewItem("Wireless presenter", 2, "Peripherals"), "Logitech R500 presenter", "R500", 2, 2400m)));
            list[^1].Approvals.Add(Step(AssetStep.Comptroller, "Comptroller", "Pending", null, null, 0));
            list.Add(Req(-7, "Replacement", AssetRequestStatus.PendingComptroller, "Demo Manager (requester)", "Manager", Hr,
                "Requested by a Manager, so the Manager step was skipped.", 6,
                Decided(Replace("Dell Latitude 5420", "7HN3Q93", "5420", "Replacement laptop"), "Dell Latitude 5450", "5450", 1, 56500m)));
            list[^1].RequesterIsManager = true;
            list[^1].Assessments.Add(Assessment("Obsolete", "Out of warranty for 2 years and cannot run the current software.", "REPLACE", list[^1].Items[0].AssetRequestItemId));
            list[^1].Approvals.Add(Step(AssetStep.Comptroller, "Comptroller", "Pending", null, null, 0));

            // History: finished and closed requests
            list.Add(Req(-8, "Replacement", AssetRequestStatus.Approved, "Grace Lim", "Accounting Supervisor", Finance,
                "The printer jams on every job and the roller is worn.", 12,
                Decided(Replace("HP LaserJet Pro M404", "PHBDD12345", "M404dn", "Replacement printer"), "HP LaserJet Pro M404dn", "M404dn", 1, 21900m)));
            list[^1].CompletedDate = DateTime.Now.AddDays(-8);
            list[^1].Assessments.Add(Assessment("Poor", "Roller and fuser are worn. Repair cost is close to a new unit.", "REPLACE", list[^1].Items[0].AssetRequestItemId));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo IT Manager", "Signed as a Manager of the IT department, which can approve any request.", 10));
            list[^1].Approvals.Add(Step(AssetStep.Comptroller, "Comptroller", "Approved", "Demo Comptroller", "Final approval.", 8));
            // Rejected by the Manager, so IT never reviewed it and chose nothing.
            list.Add(Req(-9, "New", AssetRequestStatus.Rejected, "Mark Tan", "Sales Executive", Sales,
                "To make reconciliation work faster.", 15,
                NewItem("Second monitor for every desk", 6, "Computer Equipment")));
            list[^1].CompletedDate = DateTime.Now.AddDays(-12);
            list[^1].RejectionReason = "Not in this quarter's budget. Please resubmit next quarter.";
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Rejected", "Demo Manager", "Not in this quarter's budget. Please resubmit next quarter.", 12));
            list.Add(Req(-10, "Replacement", AssetRequestStatus.Cancelled, "Rosa Villanueva", "HR Officer", Hr,
                "The keyboard keys stick. The requester later found a fix and cancelled.", 20,
                Replace("Logitech K120 Keyboard", "2124LZ0A", "K120", "Replacement keyboard")));
            list[^1].CompletedDate = DateTime.Now.AddDays(-19);

            // The trail of every request that got past a step carries that step's signature. The requests whose requester holds
            // an approver position skip a step: -3 (a Supervisor) has no Supervisor step, -7 (a Manager) has no Manager step.
            var skippedSupervisor = new HashSet<int> { -3 };
            var skippedManager = new HashSet<int> { -7 };
            foreach (var r in list)
            {
                int days = Math.Max(1, (int)(DateTime.Now - r.CreatedDate).TotalDays);
                bool pastSupervisor = r.Status is AssetRequestStatus.PendingManager or AssetRequestStatus.PendingIT
                                      or AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved or AssetRequestStatus.Rejected;
                bool pastManager = r.Status is AssetRequestStatus.PendingIT or AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved;
                bool pastIt = r.Status is AssetRequestStatus.PendingComptroller or AssetRequestStatus.Approved;

                if (pastSupervisor && !skippedSupervisor.Contains(r.AssetRequestId) && !r.Approvals.Any(a => a.ApprovalRole == "Supervisor"))
                    r.Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", days));
                if (pastManager && !skippedManager.Contains(r.AssetRequestId) && !r.Approvals.Any(a => a.ApprovalRole == "Manager"))
                    r.Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", Math.Max(1, days - 1)));
                if (pastIt && !r.Approvals.Any(a => a.ApprovalRole == "IT"))
                    r.Approvals.Add(Step(AssetStep.IT, "IT", "Approved", "IT Supervisor (demo)", null, Math.Max(1, days - 2)));
            }

            // Ended early: -13 was rejected by the department Supervisor (step 1), -14 by IT (step 3) after the Supervisor and the
            // Manager had signed. Neither went further.
            list.Add(Req(-13, "New", AssetRequestStatus.Rejected, "Karen Uy", "Sales Executive", Sales,
                "To demonstrate the new product at events.", 14,
                NewItem("Gaming laptops for the sales team", 3, "Computer Equipment")));
            list[^1].CompletedDate = DateTime.Now.AddDays(-13);
            list[^1].RejectionReason = "This is not a business need. Please talk to your Manager first.";
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Rejected", "Demo Supervisor", list[^1].RejectionReason, 13));

            list.Add(Req(-14, "Replacement", AssetRequestStatus.Rejected, "Noel Cruz", "Warehouse Clerk", Warehouse,
                "The keyboard keys stick when typing.", 17,
                Replace("Logitech K120 Keyboard", "2124LZ0A", "K120", "Replacement keyboard")));
            list[^1].CompletedDate = DateTime.Now.AddDays(-15);
            list[^1].RejectionReason = "IT checked the keyboard. It works after cleaning, so no replacement is needed.";
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 16));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 15));

            // Samples for the IT Secretary decision and the Materials approval. Each sample carries the signatures of the steps before it,
            // in chain order: Supervisor, Manager, IT Secretary, IT review, IT Manager, Comptroller, Materials.

            // -15: waiting for the IT Secretary to decide the item (New).
            list.Add(Req(-15, "New", AssetRequestStatus.PendingITSecretary, "Ruby Ramos", "Sales Coordinator", Sales,
                "A new sales coordinator starts Monday and needs a laptop.", 2,
                NewItem("Laptop for a new sales coordinator", 1, "Computer Equipment", model: "Any current business model")));
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 2));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 1));
            list[^1].Approvals.Add(Step(AssetStep.ITSecretary, "ITSecretary", "Pending", null, null, 0));

            // -16: a Replacement waiting for the IT Secretary to decide which asset is replaced and what is bought instead.
            list.Add(Req(-16, "Replacement", AssetRequestStatus.PendingITSecretary, "Mario Dizon", "Warehouse Clerk", Warehouse,
                "The desktop restarts by itself every hour and loses work.", 3,
                Replace("Dell OptiPlex 3080", "DX7Q1P3", "3080", "Replacement desktop")));
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 3));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 2));
            list[^1].Approvals.Add(Step(AssetStep.ITSecretary, "ITSecretary", "Pending", null, null, 0));

            // -17: the IT Secretary has decided the item and signed. The IT review is next.
            list.Add(Req(-17, "New", AssetRequestStatus.PendingIT, "Jun Santos", "Finance Analyst", Finance,
                "Needs a laptop for the month-end closing work.", 4,
                Decided(NewItem("Laptop for month-end closing", 1, "Computer Equipment"), "Dell Latitude 5450", "5450", 1, 56500m, decidedBy: "IT Secretary (demo)")));
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 4));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 3));
            list[^1].Approvals.Add(Step(AssetStep.ITSecretary, "ITSecretary", "Approved", "Demo IT Secretary", "Chose the Dell Latitude 5450 as the standard laptop for finance.", 2));

            // -18: IT review, IT Manager and Comptroller have signed. The request waits for Materials to record the PR.
            list.Add(Req(-18, "New", AssetRequestStatus.PendingMaterials, "Nina Flores", "Sales Executive", Sales,
                "Presenters for the regional sales meeting.", 6,
                Decided(NewItem("Wireless presenter", 4, "Peripherals"), "Logitech R500 presenter", "R500", 4, 4800m)));
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 6));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 5));
            list[^1].Approvals.Add(Step(AssetStep.ITSecretary, "ITSecretary", "Approved", "Demo IT Secretary", "Chose the Logitech R500 presenter.", 5));
            list[^1].Approvals.Add(Step(AssetStep.IT, "IT", "Approved", "IT Supervisor (demo)", "Confirmed the item and the cost.", 4));
            list[^1].Approvals.Add(Step(AssetStep.ITManager, "ITManager", "Approved", "Demo IT Manager", "Approved for IT.", 3));
            list[^1].Approvals.Add(Step(AssetStep.Comptroller, "Comptroller", "Approved", "Demo Comptroller", "Within the branch budget.", 2));
            list[^1].Approvals.Add(Step(AssetStep.Materials, "Materials", "Pending", null, null, 0));

            // -19: finished. Materials recorded one PR number for the whole request.
            list.Add(Req(-19, "New", AssetRequestStatus.Approved, "Ramon Cruz", "Sales Coordinator", Sales,
                "A projector for the branch training room.", 9,
                Decided(NewItem("Projector for the training room", 1, "Peripherals"), "Epson EB-X51 projector", "EB-X51", 1, 38500m)));
            list[^1].PurchaseRequestNo = "PR-DEMO-0001";
            list[^1].CompletedDate = DateTime.Now.AddDays(-2);
            list[^1].Approvals.Add(Step(AssetStep.Supervisor, "Supervisor", "Approved", "Demo Supervisor", "Approved for the department.", 9));
            list[^1].Approvals.Add(Step(AssetStep.Manager, "Manager", "Approved", "Demo Manager", "Approved for the department.", 8));
            list[^1].Approvals.Add(Step(AssetStep.ITSecretary, "ITSecretary", "Approved", "Demo IT Secretary", "Chose the Epson EB-X51 projector.", 7));
            list[^1].Approvals.Add(Step(AssetStep.IT, "IT", "Approved", "IT Supervisor (demo)", "Confirmed the item and the cost.", 6));
            list[^1].Approvals.Add(Step(AssetStep.ITManager, "ITManager", "Approved", "Demo IT Manager", "Approved for IT.", 5));
            list[^1].Approvals.Add(Step(AssetStep.Comptroller, "Comptroller", "Approved", "Demo Comptroller", "Within the branch budget.", 4));
            list[^1].Approvals.Add(Step(AssetStep.Materials, "Materials", "Approved", "Demo Materials", "PR recorded for the whole request.", 2));

            foreach (var r in list) r.Approvals.Sort((a, b) => a.StepOrder.CompareTo(b.StepOrder));
            foreach (var r in list) r.Approvals.Sort((a, b) => a.StepOrder.CompareTo(b.StepOrder));
            return list;
        }
    }
}
