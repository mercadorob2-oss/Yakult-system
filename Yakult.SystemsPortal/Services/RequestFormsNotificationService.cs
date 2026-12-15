using System.Net;
using System.Net.Mail;
using Yakult.SystemsPortal.Models;

namespace Yakult.SystemsPortal.Services;

public sealed record RequestFormsNotificationResult(bool Sent, string Message);

/// <summary>Emails IT when a request form is submitted, the same way Help IT does for tickets.</summary>
public interface IRequestFormsNotificationService
{
    Task<RequestFormsNotificationResult> NotifyItAsync(
        string requestNumber, string typeLabel, AssetRequester requester, string summary, string reason, string detailsUrl);
}

/// <summary>
/// Reuses the Help IT SMTP settings (HelpIt:Email). When mail is not configured the request is still
/// saved and IT is still told through the Request Portal bell; the requester is told so.
/// </summary>
public sealed class RequestFormsNotificationService(
    IConfiguration configuration,
    IMailSendingPause mailPause,
    ILogger<RequestFormsNotificationService> logger) : IRequestFormsNotificationService
{
    public async Task<RequestFormsNotificationResult> NotifyItAsync(
        string requestNumber, string typeLabel, AssetRequester requester, string summary, string reason, string detailsUrl)
    {
        if (await mailPause.IsPausedAsync())
        {
            logger.LogWarning("Request form email for {Number} not sent: mail is paused.", requestNumber);
            return new(false, "IT has been notified in the Request Portal. Email notifications are paused right now; you do not need to submit again.");
        }

        var settings = configuration.GetSection("HelpIt:Email");
        var recipient = settings["SupportRecipient"];
        var server = settings["SmtpServer"];
        var from = settings["FromEmail"];
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(recipient))
        {
            logger.LogWarning("Request form email skipped for {Number}: SMTP or support recipient is not configured.", requestNumber);
            return new(false, "IT has been notified in the Request Portal. The email notification is unavailable; you do not need to submit again.");
        }

        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(from, settings["FromName"] ?? "Yakult Employee Portal"),
                Subject = $"[IT Request] {requestNumber} | {typeLabel}",
                Body = BuildBody(requestNumber, typeLabel, requester, summary, reason, detailsUrl),
                IsBodyHtml = false
            };
            message.To.Add(new MailAddress(recipient));
            if (!string.IsNullOrWhiteSpace(requester.Email) && MailAddress.TryCreate(requester.Email, out var replyTo))
                message.ReplyToList.Add(replyTo);

            using var smtp = new SmtpClient(server, settings.GetValue("SmtpPort", 587))
            {
                EnableSsl = settings.GetValue("UseSsl", true),
                UseDefaultCredentials = false,
                Timeout = 15000
            };
            if (!string.IsNullOrWhiteSpace(settings["Username"]))
                smtp.Credentials = new NetworkCredential(settings["Username"], settings["Password"]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await smtp.SendMailAsync(message, timeout.Token);
            logger.LogInformation("Request form email sent for {Number}.", requestNumber);
            return new(true, "IT has been notified by email and in the Request Portal.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Request form email failed for saved request {Number}.", requestNumber);
            return new(false, "Your request is saved and IT was notified in the Request Portal, but the email could not be sent. You do not need to submit again.");
        }
    }

    private static string BuildBody(string number, string type, AssetRequester r, string summary, string reason, string url) =>
        $"New request form submission: {number}\n\n" +
        $"Type: {type}\nItem: {summary}\n\nReason:\n{reason}\n\n" +
        $"Requester: {r.Name}\nCompany: {r.CompanyName}\nDepartment: {r.DepartmentName}\nBranch: {r.BranchName}\n" +
        $"Email: {r.Email ?? "Not provided"}\n\nFollow it up in the Request Portal under IT Review.\nStatus page: {url}\n";
}
