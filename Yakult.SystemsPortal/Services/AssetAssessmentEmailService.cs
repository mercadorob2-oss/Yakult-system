using System.Net;
using System.Net.Mail;
using System.Text;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;

namespace Yakult.SystemsPortal.Services;

/// <summary>
/// Emails IT when a replacement needs an assessment: every IT Supervisor (to the address on file), and the IT support mailbox.
/// Always sent, not behind the Asset Email switch. Never throws: the request is already saved.
/// </summary>
public interface IAssetAssessmentEmailService
{
    Task<RequestFormsNotificationResult> SendAsync(
        int assetRequestId, string requestNumber, string requesterName, string organization, string problem, IReadOnlyList<string> assetNames);
}

public sealed class AssetAssessmentEmailService(
    IAssetRequestRepository repository,
    IApproverMailTransport transport,
    IConfiguration configuration,
    ILogger<AssetAssessmentEmailService> logger) : IAssetAssessmentEmailService
{
    private const string Kind = "ASSET_ASSESSMENT";
    private const string DefaultMailbox = "itd.support@yakult.phil";

    public async Task<RequestFormsNotificationResult> SendAsync(
        int assetRequestId, string requestNumber, string requesterName, string organization, string problem, IReadOnlyList<string> assetNames)
    {
        string subject = $"Replacement assessment requested: {requestNumber}";
        string baseUrl = (configuration["AssetEmail:RequestPortalUrl"] ?? string.Empty).TrimEnd('/');
        string link = baseUrl.Length > 0 ? $"{baseUrl}/AssetRequest/Details/{assetRequestId}" : string.Empty;
        string body = BuildBody(requestNumber, requesterName, organization, problem, assetNames, link);
        string mailbox = configuration["AssetAssessment:Mailbox"] ?? DefaultMailbox;

        var emailed = new List<string>();
        bool paused = false;
        IReadOnlyList<AssetEmailRecipient> recipients = Array.Empty<AssetEmailRecipient>();
        try
        {
            recipients = await repository.GetITSupervisorRecipientsAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not look up the IT Supervisors for the assessment of {Number}.", requestNumber);
        }

        foreach (var person in recipients)
        {
            if (string.IsNullOrWhiteSpace(person.Address) || !MailAddress.TryCreate(person.Address, out _))
            {
                await LogSafeAsync(assetRequestId, requestNumber, person, subject, "Skipped", "No email address on file for this IT Supervisor.");
                continue;
            }

            // The send and its log row are separate. A failed log write is logged and skipped, so it never changes what was sent.
            string status;
            string? detail = null;
            try
            {
                await transport.SendAsync(person.Address, subject, body);
                emailed.Add(person.Name);
                status = "Sent";
            }
            catch (MailPausedException)
            {
                paused = true;
                status = "Skipped";
                detail = "Mail is paused. Not sent.";
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not email {To} about the assessment of {Number}.", person.Address, requestNumber);
                status = "Failed";
                detail = ex.Message;
            }
            await LogSafeAsync(assetRequestId, requestNumber, person, subject, status, detail);
        }

        // The IT support mailbox always gets it, whether or not a supervisor could be emailed.
        bool mailboxSent;
        string mailboxStatus;
        string? mailboxDetail;
        try
        {
            await transport.SendAsync(mailbox, subject, body);
            mailboxSent = true;
            mailboxStatus = "Sent";
            mailboxDetail = $"IT support mailbox: {mailbox}";
        }
        catch (MailPausedException)
        {
            paused = true;
            mailboxSent = false;
            mailboxStatus = "Skipped";
            mailboxDetail = "Mail is paused. Not sent.";
        }
        catch (Exception ex)
        {
            mailboxSent = false;
            logger.LogWarning(ex, "Could not email the IT support mailbox about the assessment of {Number}.", requestNumber);
            mailboxStatus = "Failed";
            mailboxDetail = ex.Message;
        }
        await LogSafeAsync(assetRequestId, requestNumber, null, subject, mailboxStatus, mailboxDetail);

        string who = emailed.Count > 0
            ? $"IT Supervisors emailed: {string.Join(", ", emailed)}."
            : paused ? "Email is paused, so no IT Supervisor was emailed." : "No IT Supervisor could be emailed (no email address on file).";
        string box = mailboxSent ? $"The IT support mailbox ({mailbox}) was emailed too." : paused ? "Email is paused, so the IT support mailbox was not emailed." : "The IT support mailbox could not be emailed.";
        return new RequestFormsNotificationResult(emailed.Count > 0 || mailboxSent, $"{who} {box}");
    }

    /// <summary>Writes one email log row. A failed write is logged and skipped, so the send result is not affected.</summary>
    private async Task LogSafeAsync(int assetRequestId, string requestNumber, AssetEmailRecipient? recipient, string subject, string status, string? detail)
    {
        try
        {
            await repository.LogAssetEmailAsync(assetRequestId, requestNumber, Kind, recipient, subject, status, detail);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not write the {Status} email log row for the assessment of {Number}.", status, requestNumber);
        }
    }

    private static string BuildBody(string number, string requester, string organization, string problem, IReadOnlyList<string> assets, string link)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'></head>");
        sb.Append("<body style='font-family:Segoe UI,Arial,sans-serif;color:#1f2937;'>");
        sb.Append("<h2 style='color:#d50032;'>Replacement assessment requested</h2>");
        sb.Append("<p>").Append(E(requester));
        if (!string.IsNullOrWhiteSpace(organization)) sb.Append(" (").Append(E(organization)).Append(')');
        sb.Append(" asks for an IT assessment of the asset(s) below before a replacement is requested.</p>");
        sb.Append("<p><strong>Assets:</strong> ").Append(E(string.Join("; ", assets))).Append("</p>");
        sb.Append("<p><strong>Problem:</strong><br/>").Append(E(problem ?? string.Empty).Replace("\n", "<br/>")).Append("</p>");
        sb.Append("<p><strong>Request:</strong> ").Append(E(number)).Append("</p>");
        if (link.Length > 0)
            sb.Append("<p><a href='").Append(E(link)).Append("'>Open the request in the Request Portal</a></p>");
        sb.Append("<p style='font-size:12px;color:#6b7280;'>Please assess the asset and give the requester your recommendation. ");
        sb.Append("The requester then completes the request in the portal. This is an automatic message from the Yakult Request Portal. Please do not reply.</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
