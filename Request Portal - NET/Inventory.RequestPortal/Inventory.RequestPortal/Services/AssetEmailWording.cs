using Inventory.RequestPortal.Models.ViewModels;

namespace Inventory.RequestPortal.Services
{
    /// <summary>What one asset request email says and where its button goes.</summary>
    public sealed class AssetEmailContent
    {
        public string Subject { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string LinkPath { get; init; } = string.Empty;
        public string ButtonText { get; init; } = "Open request";
        /// <summary>The Manager and the Comptroller see what IT chose to buy and about what it costs.</summary>
        public bool ShowAmount { get; init; }
    }

    /// <summary>
    /// The wording of every asset request email, in one place. The notification service sends these and the
    /// preview page shows the same ones, so what an administrator previews is what people receive.
    /// </summary>
    public static class AssetEmailWording
    {
        /// <summary>The emails, in the order a request meets them. Keys are the AssetNotificationType values.</summary>
        public static readonly (string Type, string Label)[] Kinds =
        {
            (AssetNotificationType.PendingSupervisor, "Submitted: to the department Supervisor"),
            (AssetNotificationType.PendingManager, "Supervisor signed: to the department Manager"),
            (AssetNotificationType.PendingITSecretary, "Manager signed: to the IT Secretary"),
            (AssetNotificationType.PendingIT, "Secretary decided: to IT Supervisors"),
            (AssetNotificationType.PendingITManager, "IT signed: to the IT Manager"),
            (AssetNotificationType.PendingComptroller, "IT Manager signed: to the Comptroller"),
            (AssetNotificationType.FulfillReady, "Final approval: to IT staff"),
            (AssetNotificationType.Rejected, "Rejected: to the requester")
        };

        public static AssetEmailContent? Build(string type, AssetRequestViewModel request, string actedByName)
        {
            string number = request.RequestNumber;
            string who = string.IsNullOrWhiteSpace(request.RequesterName) ? "An employee" : request.RequesterName;
            string details = $"/AssetRequest/Details/{request.AssetRequestId}";

            switch (type)
            {
                case AssetNotificationType.PendingSupervisor:
                {
                    string org = string.Join(", ", new[] { request.DepartmentName, request.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs your approval",
                        Message = $"{who}{(org.Length > 0 ? $" ({org})" : string.Empty)} requested: {FirstItemText(request)}. Please review and sign.",
                        LinkPath = $"{details}?role={AssetRole.Supervisor}"
                    };
                }
                case AssetNotificationType.PendingIT:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} is ready for IT review",
                        Message = $"{who} requested: {FirstItemText(request)}. Its required approvals are complete. It is ready for IT review.",
                        LinkPath = $"{details}?role={AssetRole.IT}"
                    };
                case AssetNotificationType.PendingManager:
                {
                    // The Manager signs before IT, so there is normally no IT choice or cost to show yet. A request that
                    // IT had already reviewed (filed before the Manager step moved in front of IT) still shows it.
                    bool itDecided = request.Items.Any(i => i.HasDecision);
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs your approval",
                        Message = itDecided
                            ? $"{who} requested: {FirstItemText(request)}. IT has reviewed it{DecidedText(request)}"
                            : $"{who} requested: {FirstItemText(request)}. It is waiting for your approval. Please review and sign.",
                        LinkPath = $"{details}?role={AssetRole.Manager}",
                        ShowAmount = itDecided
                    };
                }
                case AssetNotificationType.PendingITSecretary:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs the item decision",
                        Message = $"{who} requested: {FirstItemText(request)}. Its approvals are complete. Please decide the item.",
                        LinkPath = $"{details}?role={AssetRole.ITSecretary}"
                    };
                case AssetNotificationType.PendingMaterials:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs the purchase request",
                        Message = $"{who} requested: {FirstItemText(request)}. The Comptroller has approved it. Enter the PR number to finish it.",
                        LinkPath = $"{details}?role={AssetRole.Materials}"
                    };
                case AssetNotificationType.PendingITManager:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs your approval",
                        Message = $"{who} requested: {FirstItemText(request)}. IT has reviewed it. It is waiting for IT Manager approval. Please review and sign.",
                        LinkPath = $"{details}?role={AssetRole.ITManager}"
                    };
                case AssetNotificationType.PendingComptroller:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} needs your approval",
                        Message = $"{who} requested: {FirstItemText(request)}. IT has reviewed it{DecidedText(request)} Waiting for final approval.",
                        LinkPath = $"{details}?role={AssetRole.Comptroller}",
                        ShowAmount = true
                    };
                case AssetNotificationType.FulfillReady:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} is approved",
                        Message = "Ready to receive in Asset Management.",
                        LinkPath = $"/AssetManagement/Fulfill/{request.AssetRequestId}",
                        ButtonText = "Open in Asset Management"
                    };
                case AssetNotificationType.Rejected:
                    return new AssetEmailContent
                    {
                        Subject = $"Asset request {number} was rejected",
                        Message = $"Rejected by {actedByName} at the {StepName(request)} step. Open the request to read the reason.",
                        LinkPath = details
                    };
                default:
                    return null;
            }
        }

        /// <summary>"Desktop computer x 1" for the first line, with "(+n more)" when there are others.</summary>
        public static string FirstItemText(AssetRequestViewModel request)
        {
            if (request.Items.Count == 0) return request.ItemSummary;
            var first = request.Items[0];
            string text = !string.IsNullOrWhiteSpace(first.RequestedDescription) ? first.RequestedDescription : request.ItemSummary;
            string line = $"{text} x {first.RequestedQuantity}";
            return request.Items.Count > 1 ? $"{line} (+{request.Items.Count - 1} more)" : line;
        }

        /// <summary>What IT chose and about what it costs, for the Manager's email. Ends the sentence.</summary>
        public static string DecidedText(AssetRequestViewModel request)
        {
            var decided = request.Items.Where(i => i.HasDecision).ToList();
            if (decided.Count == 0) return ".";
            var first = decided[0];
            string chosen = $" and chosen: {first.DecidedDescription}" + (decided.Count > 1 ? $" (+{decided.Count - 1} more)" : string.Empty);
            decimal total = decided.Where(i => i.DecidedAmount.HasValue).Sum(i => i.DecidedAmount!.Value);
            return chosen + (total > 0 ? $", about {total:N2}." : ".");
        }

        /// <summary>The step that rejected the request, read from its approval trail.</summary>
        public static string StepName(AssetRequestViewModel request) =>
            (request.Approvals.LastOrDefault(a => string.Equals(a.Decision, "Rejected", StringComparison.OrdinalIgnoreCase))?.ApprovalRole ?? string.Empty).ToLowerInvariant() switch
            {
                "supervisor"  => "Supervisor",
                "it"          => "IT review",
                "manager"     => "Manager",
                "comptroller" => "Comptroller",
                _             => "approval"
            };

        /// <summary>A made-up request for the preview page and the test email. Nothing here is real.</summary>
        public static AssetRequestViewModel SampleRequest(string type)
        {
            var r = new AssetRequestViewModel
            {
                AssetRequestId = 0,
                RequestNumber = "AR-00123",
                RequestType = "New",
                RequesterName = "Maria Santos",
                DepartmentName = "Finance Section",
                BranchName = "MANILA LIAISON OFFICE",
                CreatedDate = DateTime.Now.AddDays(-2),
                Status = AssetRequestStatus.PendingIT
            };
            r.Items.Add(new AssetRequestItemViewModel
            {
                RequestedDescription = "Desktop computer", RequestedQuantity = 1
            });
            // IT chooses the item and its cost after the Manager has signed, so only the later emails show that choice.
            if (type is AssetNotificationType.PendingComptroller or AssetNotificationType.FulfillReady or AssetNotificationType.Rejected)
            {
                r.Items[0].DecidedDescription = "Dell OptiPlex 7010";
                r.Items[0].DecidedQuantity = 1;
                r.Items[0].DecidedAmount = 38500m;
            }
            if (type == AssetNotificationType.Rejected)
                r.Approvals.Add(new AssetApprovalViewModel { ApprovalRole = "Manager", Decision = "Rejected", ApproverName = "Maria Cruz" });
            return r;
        }
    }
}
