using System.Net;
using System.Net.Mail;
using System.Text;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;

namespace Yakult.SystemsPortal.Services;

/// <summary>
/// Emails the department Supervisors when an asset request is waiting for their first approval, with a link to it in the
/// Request Portal. Off unless the switch on the Request Portal's Email Notifications page is on (AssetEmail:Enabled decides
/// until someone sets it). It never throws: the request is already saved, and the Supervisors have their bell notification either way.
/// </summary>
public interface IAssetApproverEmailService
{
    Task NotifySupervisorsAsync(int assetRequestId, string requestNumber, string requesterName, string organization, string summary, bool isReplacement);
    Task NotifyManagersAsync(int assetRequestId, string requestNumber, string requesterName, string organization, string summary, bool isReplacement);
}

/// <summary>Sends one finished message. Replaced in tests so no real mail leaves the machine.</summary>
public interface IApproverMailTransport
{
    Task SendAsync(string to, string subject, string htmlBody);
}

/// <summary>Thrown when mail is paused. The caller records the email as skipped, not sent.</summary>
public sealed class MailPausedException : Exception
{
    public MailPausedException() : base("Mail is paused. Nothing was sent.") { }
}

/// <summary>Plain SMTP, using the same HelpIt:Email settings as the IT notification.</summary>
public sealed class HelpItApproverMailTransport(IConfiguration configuration, IMailSendingPause mailPause, ILogger<HelpItApproverMailTransport> logger) : IApproverMailTransport
{
    /// <summary>The longest one send may take. An approval waits on the send, so this bounds the wait.</summary>
    private const int TimeoutMs = 15_000;

    public async Task SendAsync(string to, string subject, string htmlBody)
    {
        if (await mailPause.IsPausedAsync())
        {
            logger.LogWarning("[ApproverEmail] mail is paused - email to {To} not sent", to);
            throw new MailPausedException();
        }

        var settings = configuration.GetSection("HelpIt:Email");
        var server = settings["SmtpServer"];
        var from = settings["FromEmail"];
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(from))
            throw new InvalidOperationException("HelpIt:Email SmtpServer and FromEmail are not configured.");

        using var message = new MailMessage
        {
            From = new MailAddress(from, settings["FromName"] ?? "Yakult Employee Portal"),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8
        };
        message.To.Add(new MailAddress(to));

        using var smtp = new SmtpClient(server, settings.GetValue("SmtpPort", 587))
        {
            EnableSsl = settings.GetValue("UseSsl", true),
            UseDefaultCredentials = false,
            Timeout = TimeoutMs
        };
        if (!string.IsNullOrWhiteSpace(settings["Username"]))
            smtp.Credentials = new NetworkCredential(settings["Username"], settings["Password"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(TimeoutMs));
        await smtp.SendMailAsync(message, timeout.Token);
        logger.LogDebug("[ApproverEmail] SMTP accepted the message for {To}.", to);
    }
}

public sealed class AssetApproverEmailService(
    IAssetRequestRepository repository,
    IApproverMailTransport transport,
    IConfiguration configuration,
    ILogger<AssetApproverEmailService> logger) : IAssetApproverEmailService
{
    private const string Kind = "ASSET_PENDING_SUPERVISOR";
    private const string ManagerKind = "ASSET_PENDING_MANAGER";

    /// <summary>How many emails for one request go out at the same time.</summary>
    private const int MaxParallelSends = 4;

    /// <summary>One email waiting to go out. Status and Detail are filled in once the send has run.</summary>
    private sealed record PendingSend(AssetEmailRecipient Person, string Address, string Body)
    {
        public string Status { get; set; } = "Sent";
        public string? Detail { get; set; }
    }

    public Task NotifySupervisorsAsync(
        int assetRequestId, string requestNumber, string requesterName, string organization, string summary, bool isReplacement) =>
        SendApproverEmailsAsync("supervisor", Kind, assetRequestId, requestNumber, requesterName, organization, summary, isReplacement);

    public Task NotifyManagersAsync(
        int assetRequestId, string requestNumber, string requesterName, string organization, string summary, bool isReplacement) =>
        SendApproverEmailsAsync("manager", ManagerKind, assetRequestId, requestNumber, requesterName, organization, summary, isReplacement);

    private async Task SendApproverEmailsAsync(
        string role, string kind, int assetRequestId, string requestNumber, string requesterName, string organization, string summary, bool isReplacement)
    {
        try
        {
            // The administrator's switch on the Request Portal's Email Notifications page decides. Before anyone has set it,
            // AssetEmail:Enabled does.
            bool enabled = await repository.GetAssetEmailEnabledSettingAsync() ?? configuration.GetValue<bool>("AssetEmail:Enabled");
            if (!enabled) return;

            string subject = $"Asset request {requestNumber} needs your approval";
                    var recipients = role == "manager"
                ? await repository.GetManagerRecipientsAsync(assetRequestId)
                : await repository.GetSupervisorRecipientsAsync(assetRequestId);
            if (recipients.Count == 0)
            {
                logger.LogWarning("No {Role} was found to email for asset request {Number}.", role, requestNumber);
                await repository.LogAssetEmailAsync(assetRequestId, requestNumber, kind, null, subject, "Skipped", $"No {(role == "manager" ? "Manager" : "Supervisor")} was found for the requester's department.");
                return;
            }

            string message = $"{requesterName}{(string.IsNullOrWhiteSpace(organization) ? string.Empty : $" ({organization})")} requested: {summary}. Please review and sign.";
            string baseUrl = (configuration["AssetEmail:RequestPortalUrl"] ?? string.Empty).TrimEnd('/');
            string link = baseUrl.Length > 0 ? $"{baseUrl}/AssetRequest/Details/{assetRequestId}?role={role}" : string.Empty;
            string html = BuildBody(subject, message, requestNumber, isReplacement ? "Replacement" : "New item", requesterName, organization, summary, link, shared: false);
            string sharedHtml = BuildBody(subject, message, requestNumber, string.Empty, string.Empty, string.Empty, string.Empty, link, shared: true);

            var sentTo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var toSend = new List<PendingSend>();
            foreach (var person in recipients)
            {
                if (string.IsNullOrWhiteSpace(person.Address) || !MailAddress.TryCreate(person.Address, out _))
                {
                    await repository.LogAssetEmailAsync(assetRequestId, requestNumber, kind, person, subject, "Skipped",
                        string.IsNullOrWhiteSpace(person.Address) ? "No email address on file." : "The address on file is not a valid email address.");
                    continue;
                }
                if (!sentTo.Add(person.Address))
                {
                    await repository.LogAssetEmailAsync(assetRequestId, requestNumber, kind, person, subject, "Skipped",
                        "Same address as another recipient, which already received it.");
                    continue;
                }

                // A branch mailbox is read by several people, so it gets the short version: no names, items or organisation.
                bool shared = person.Source == "Branch";
                toSend.Add(new PendingSend(person, person.Address, shared ? sharedHtml : html)
                {
                    Detail = shared ? "Sent to the branch mailbox (no personal address). It got the short version: request number and link." : null
                });
            }

            // Sends run a few at a time, so one slow mail server adds about one timeout to the approval, not one per recipient.
            await Parallel.ForEachAsync(toSend, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelSends }, async (item, _) =>
            {
                try
                {
                    await transport.SendAsync(item.Address, subject, item.Body);
                    logger.LogInformation("Approver email for {Number} sent to {To}.", requestNumber, item.Address);
                }
                catch (MailPausedException)
                {
                    item.Status = "Skipped";
                    item.Detail = "Mail is paused. Not sent.";
                    logger.LogInformation("Approver email for {Number} not sent to {To}: mail is paused.", requestNumber, item.Address);
                }
                catch (Exception ex)
                {
                    item.Status = "Failed";
                    item.Detail = ex.Message;
                    logger.LogWarning(ex, "Could not email {To} about asset request {Number}.", item.Address, requestNumber);
                }
            });

            foreach (var item in toSend)
                await repository.LogAssetEmailAsync(assetRequestId, requestNumber, kind, item.Person, subject, item.Status, item.Detail);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not prepare the Supervisor email for asset request {Number}.", requestNumber);
        }
    }

    /// <summary>
    /// The full email. With shared: true, the short version for a branch mailbox: the request number and the link only.
    /// </summary>
    private static string BuildBody(string subject, string message, string number, string type, string requester, string organization, string summary, string link, bool shared)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var rows = new List<(string, string)> { ("Request", number) };
        if (!shared)
        {
            rows.Add(("Type", type));
            rows.Add(("Requested by", string.IsNullOrWhiteSpace(organization) ? requester : $"{requester} ({organization})"));
            rows.Add(("Items", summary));
            rows.Add(("Status", "Submitted today"));
        }
        string text = shared ? "Open the request in the portal to see the details." : message;

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'></head>");
        sb.Append("<body style='margin:0;padding:0;background:#f3f4f6;font-family:Segoe UI,Arial,sans-serif;color:#1f2937;'>");
        sb.Append("<div style='max-width:600px;margin:20px auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:6px;overflow:hidden;'>");
        sb.Append("<div style='background:#d50032;color:#ffffff;padding:16px 24px;font-size:18px;font-weight:bold;'>").Append(E(subject)).Append("</div>");
        sb.Append("<div style='padding:20px 24px;'>");
        sb.Append("<p style='margin:0 0 16px;font-size:14px;line-height:1.5;'>").Append(E(text)).Append("</p>");
        sb.Append("<table style='width:100%;border-collapse:collapse;font-size:14px;'>");
        foreach (var (label, value) in rows)
            sb.Append("<tr><td style='padding:7px 10px;border-bottom:1px solid #eee;color:#6b7280;width:140px;'>").Append(E(label))
              .Append("</td><td style='padding:7px 10px;border-bottom:1px solid #eee;'>").Append(E(value)).Append("</td></tr>");
        sb.Append("</table>");
        if (link.Length > 0)
            sb.Append("<p style='margin:22px 0 4px;'><a href='").Append(E(link))
              .Append("' style='background:#d50032;color:#ffffff;text-decoration:none;padding:10px 20px;border-radius:4px;font-weight:bold;font-size:14px;'>Open request</a></p>");
        sb.Append("</div>");
        sb.Append("<div style='padding:10px 24px;font-size:11px;color:#9ca3af;border-top:1px solid #eee;'>This is an automatic message from the Yakult Request Portal. Please do not reply.</div>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }
}
