using Inventory.RequestPortal.Models;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Repositories;

namespace Inventory.RequestPortal.Services
{
    /// <summary>notification_type strings for asset request events (dbo.Notification has no CHECK on this column).</summary>
    public static class AssetNotificationType
    {
        public const string Prefix             = "ASSET_";
        public const string PendingSupervisor  = "ASSET_PENDING_SUPERVISOR";
        public const string PendingIT          = "ASSET_PENDING_IT";
        public const string PendingManager     = "ASSET_PENDING_MANAGER";
        public const string PendingComptroller = "ASSET_PENDING_COMPTROLLER";
        public const string Approved           = "ASSET_APPROVED";
        public const string Rejected           = "ASSET_REJECTED";
        public const string FulfillReady       = "ASSET_FULFILL_READY";
        public const string Issued             = "ASSET_ISSUED";
    }

    /// <summary>
    /// Creates bell notifications for the asset request workflow. Best effort: a failure to
    /// notify never blocks or undoes the approval step that triggered it.
    /// </summary>
    public interface IAssetNotificationService
    {
        /// <summary>Tells the next approver(s) (and the requester) what happened after a step completed.</summary>
        Task NotifyAfterStepAsync(AssetRequestViewModel request, AssetStepResult result, string actedByName);

        /// <summary>Tells the requester that units were issued to them (or to their department).</summary>
        Task NotifyIssuedAsync(FulfillmentResult result);
    }

    public class AssetNotificationService : IAssetNotificationService
    {
        private readonly IAssetRequestWebRepository _repo;
        private readonly INotificationService _notifications;
        private readonly IAssetManagementGate _gate;
        private readonly IAssetEmailService _email;
        private readonly ILogger<AssetNotificationService> _logger;

        public AssetNotificationService(
            IAssetRequestWebRepository repo,
            INotificationService notifications,
            IAssetManagementGate gate,
            IAssetEmailService email,
            ILogger<AssetNotificationService> logger)
        {
            _repo = repo;
            _notifications = notifications;
            _gate = gate;
            _email = email;
            _logger = logger;
        }

        public async Task NotifyIssuedAsync(FulfillmentResult result)
        {
            try
            {
                if (!result.RequesterEmpId.HasValue) return;
                var userId = await _repo.GetUserIdForEmployeeAsync(result.RequesterEmpId.Value);
                if (userId == null) return;

                await _notifications.CreateNotificationAsync(new NotificationCreateDto
                {
                    UserId = userId.Value,
                    Title = $"Asset request {result.RequestNumber}: items issued",
                    Message = $"{result.Count} item(s) were issued ({result.SetCode}). Open the request to see what was issued.",
                    NotificationType = AssetNotificationType.Issued,
                    ReferenceId = result.AssetRequestId
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AssetNotification] Could not tell the requester about the issue for request {Id}", result.AssetRequestId);
            }
        }

        public async Task NotifyAfterStepAsync(AssetRequestViewModel request, AssetStepResult result, string actedByName)
        {
            try
            {
                string number = request.RequestNumber;
                string summary = request.ItemSummary;
                string who = string.IsNullOrWhiteSpace(request.RequesterName) ? "An employee" : request.RequesterName;

                switch (result.NewStatus)
                {
                    case AssetRequestStatus.PendingIT:
                        await NotifyRoleAsync(AssetRole.IT, request, AssetNotificationType.PendingIT,
                            $"Asset request {number} is ready for IT review",
                            $"{who} requested: {summary}. The department Supervisor has approved it.",
                            actedByName);
                        await NotifyRequesterAsync(request, AssetNotificationType.PendingIT,
                            $"Asset request {number} approved by your Supervisor",
                            "Your Supervisor approved your request. It is now with IT for review.");
                        break;

                    case AssetRequestStatus.PendingManager:
                        await NotifyRoleAsync(AssetRole.Manager, request, AssetNotificationType.PendingManager,
                            $"Asset request {number} needs your approval",
                            $"{who} requested: {summary}. IT has reviewed and signed it. It is waiting for Manager approval.",
                            actedByName);
                        await NotifyRequesterAsync(request, AssetNotificationType.PendingManager,
                            $"Asset request {number} reviewed by IT",
                            "IT has reviewed your request. It is now waiting for Manager approval.");
                        break;

                    case AssetRequestStatus.PendingComptroller:
                        await NotifyRoleAsync(AssetRole.Comptroller, request, AssetNotificationType.PendingComptroller,
                            $"Asset request {number} needs your approval",
                            $"{who} requested: {summary}. It is waiting for Comptroller approval.",
                            actedByName);
                        await NotifyRequesterAsync(request, AssetNotificationType.PendingComptroller,
                            $"Asset request {number} is with the Comptroller",
                            "Your request has moved to the Comptroller for the final approval.");
                        break;

                    case AssetRequestStatus.Approved:
                        // IT is told so the units can be received. Only when Asset Management is switched on.
                        if (_gate.Enabled)
                            await NotifyRoleAsync(AssetRole.ITStaff, request, AssetNotificationType.FulfillReady,
                                $"Asset request {number} is approved",
                                $"{who} requested: {summary}. It is approved and ready to receive in Asset Management.",
                                actedByName);
                        await NotifyRequesterAsync(request, AssetNotificationType.Approved,
                            $"Asset request {number} approved",
                            $"Your request for {summary} has been approved at every step, ending with the Comptroller.");
                        break;

                    case AssetRequestStatus.Rejected:
                        await NotifyRequesterAsync(request, AssetNotificationType.Rejected,
                            $"Asset request {number} rejected",
                            $"Your request was rejected by {actedByName}. Open the request to see the reason.",
                            actedByName: actedByName,
                            email: true);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AssetNotification] Could not notify for request {Id}", request.AssetRequestId);
            }
        }

        private async Task NotifyRoleAsync(
            string role, AssetRequestViewModel request, string type, string title, string message, string actedByName)
        {
            var userIds = await _repo.GetRoleUserIdsAsync(role, request.ComId, request.BranchId, request.DepartmentId);
            var notified = new List<int>();
            foreach (var userId in userIds.Distinct())
            {
                // Never notify the requester about approving their own request.
                if (request.RequesterEmpId.HasValue)
                {
                    var requesterUserId = await _repo.GetUserIdForEmployeeAsync(request.RequesterEmpId.Value);
                    if (requesterUserId == userId) continue;
                }

                await _notifications.CreateNotificationAsync(new NotificationCreateDto
                {
                    UserId = userId,
                    Title = title,
                    Message = message,
                    NotificationType = type,
                    ReferenceId = request.AssetRequestId
                });
                notified.Add(userId);
            }

            // The same people get an email with a link, when the administrator has switched email on.
            var content = AssetEmailWording.Build(type, request, actedByName);
            if (content != null)
                await _email.SendAsync(new AssetEmailMessage { UserIds = notified, Kind = type, Content = content, Request = request });
        }
        private async Task NotifyRequesterAsync(
            AssetRequestViewModel request, string type, string title, string message,
            string actedByName = "", bool email = false)
        {
            if (!request.RequesterEmpId.HasValue)
            {
                _logger.LogInformation("[AssetNotification] Request {Number} was made by an AD account with no employee record; no bell notification.", request.RequestNumber);
                return;
            }

            var userId = await _repo.GetUserIdForEmployeeAsync(request.RequesterEmpId.Value);
            if (userId == null)
            {
                _logger.LogInformation("[AssetNotification] Requester employee {EmpId} has no active user account; skipping bell notification.", request.RequesterEmpId);
                return;
            }

            await _notifications.CreateNotificationAsync(new NotificationCreateDto
            {
                UserId = userId.Value,
                Title = title,
                Message = message,
                NotificationType = type,
                ReferenceId = request.AssetRequestId
            });

            if (email)
            {
                var content = AssetEmailWording.Build(type, request, actedByName);
                if (content != null)
                    await _email.SendAsync(new AssetEmailMessage { UserIds = new[] { userId.Value }, Kind = type, Content = content, Request = request });
            }
        }
    }
}



