using System.Net;
using System.Text;
using Microsoft.Data.SqlClient;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;

namespace Yakult.SystemsPortal.Services;

/// <summary>
/// Emails the department approvers when a cartridge/consumable request submitted from the
/// Systems Portal is waiting for authorization, with a button linking to the authorization
/// queue in the Request Portal (where approvers sign). Same switch, mail pause and log as the
/// asset approver mail, so it behaves exactly like the asset emails: off unless the switch on
/// the Request Portal's Email Notifications page is on (AssetEmail:Enabled decides until
/// someone sets it), and tracked in dbo.AssetEmailLog under kind CARTRIDGE_PENDING_AUTH.
/// It never throws: the request is already saved.
/// </summary>
public interface ICartridgeRequestEmailService
{
    Task SendPendingAuthorizationAsync(
        int comId, int branchId, int deptId,
        string requesterName, string organization, string summary,
        int authorizationId, string requestNumbers);
}

public sealed class CartridgeRequestEmailService(
    ICartridgeAuthorizationWebRepository authorizations,
    IAssetRequestRepository repository,
    IApproverMailTransport transport,
    IConnectionStringProvider connections,
    IConfiguration configuration,
    ILogger<CartridgeRequestEmailService> logger) : ICartridgeRequestEmailService
{
    private const string Kind = "CARTRIDGE_PENDING_AUTH";

    /// <summary>How many emails for one request go out at the same time.</summary>
    private const int MaxParallelSends = 4;

    /// <summary>One email waiting to go out. Status and Detail are filled in once the send has run.</summary>
    private sealed record PendingSend(AssetEmailRecipient Person, string Address, string Body)
    {
        public string Status { get; set; } = "Sent";
        public string? Detail { get; set; }
    }

    public async Task SendPendingAuthorizationAsync(
        int comId, int branchId, int deptId,
        string requesterName, string organization, string summary,
        int authorizationId, string requestNumbers)
    {
        try
        {
            bool enabled = await repository.GetAssetEmailEnabledSettingAsync() ?? configuration.GetValue<bool>("AssetEmail:Enabled");
            if (!enabled) return;

            string subject = $"Cartridge request {requestNumbers} needs authorization";
            var approvers = await authorizations.GetApproversByScopeAsync(comId, branchId, deptId);
            if (approvers.Count == 0)
            {
                logger.LogWarning("No approver was found to email for cartridge request {Numbers}.", requestNumbers);
                await LogAsync(authorizationId, requestNumbers, null, subject, "Skipped", "No approver was found for the chosen department.");
                return;
            }

            string message = $"{requesterName}{(string.IsNullOrWhiteSpace(organization) ? string.Empty : $" ({organization})")} requested: {summary}. Please review and authorize.";
            string baseUrl = (configuration["AssetEmail:RequestPortalUrl"] ?? string.Empty).TrimEnd('/');
            string link = baseUrl.Length > 0 ? $"{baseUrl}/Authorization/SupervisorQueue?selectedId={authorizationId}" : string.Empty;
            string html = BuildBody(subject, message, requestNumbers, requesterName, organization, summary, link, shared: false);
            string sharedHtml = BuildBody(subject, message, requestNumbers, string.Empty, string.Empty, string.Empty, link, shared: true);

            var sentTo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var toSend = new List<PendingSend>();
            foreach (var approver in approvers)
            {
                var person = await ResolveRecipientAsync(approver.EmpId, approver.DisplayName, branchId);
                if (string.IsNullOrWhiteSpace(person.Address) || !System.Net.Mail.MailAddress.TryCreate(person.Address, out _))
                {
                    await LogAsync(authorizationId, requestNumbers, person, subject, "Skipped",
                        string.IsNullOrWhiteSpace(person.Address) ? "No email address on file." : "The address on file is not a valid email address.");
                    continue;
                }
                if (!sentTo.Add(person.Address))
                {
                    await LogAsync(authorizationId, requestNumbers, person, subject, "Skipped",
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

            await Parallel.ForEachAsync(toSend, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelSends }, async (item, _) =>
            {
                try
                {
                    await transport.SendAsync(item.Address, subject, item.Body);
                    logger.LogInformation("Cartridge authorization email for {Numbers} sent to {To}.", requestNumbers, item.Address);
                }
                catch (MailPausedException)
                {
                    item.Status = "Skipped";
                    item.Detail = "Mail is paused. Not sent.";
                    logger.LogInformation("Cartridge authorization email for {Numbers} not sent to {To}: mail is paused.", requestNumbers, item.Address);
                }
                catch (Exception ex)
                {
                    item.Status = "Failed";
                    item.Detail = ex.Message;
                    logger.LogWarning(ex, "Could not email {To} about cartridge request {Numbers}.", item.Address, requestNumbers);
                }
            });

            foreach (var item in toSend)
                await LogAsync(authorizationId, requestNumbers, item.Person, subject, item.Status, item.Detail);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not prepare the cartridge authorization email for {Numbers}.", requestNumbers);
        }
    }

    /// <summary>
    /// The full email. With shared: true, the short version for a branch mailbox: request number and link only.
    /// </summary>
    private static string BuildBody(string title, string message, string number, string requester, string organization, string summary, string link, bool shared)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var rows = new List<(string, string)> { ("Request", number) };
        if (!shared)
        {
            rows.Add(("Type", "Cartridge / consumable"));
            rows.Add(("Requested by", string.IsNullOrWhiteSpace(organization) ? requester : $"{requester} ({organization})"));
            rows.Add(("Items", summary));
            rows.Add(("Status", "Awaiting authorization"));
        }
        string text = shared ? "Open the authorization queue in the portal to see the details." : message;

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'></head>");
        sb.Append("<body style='margin:0;padding:0;background:#f3f4f6;font-family:Segoe UI,Arial,sans-serif;color:#1f2937;'>");
        sb.Append("<div style='max-width:600px;margin:20px auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:6px;overflow:hidden;'>");
        sb.Append("<div style='background:#d50032;color:#ffffff;padding:16px 24px;font-size:18px;font-weight:bold;'>").Append(E(title)).Append("</div>");
        sb.Append("<div style='padding:20px 24px;'>");
        sb.Append("<p style='margin:0 0 16px;font-size:14px;line-height:1.5;'>").Append(E(text)).Append("</p>");
        sb.Append("<table style='width:100%;border-collapse:collapse;font-size:14px;'>");
        foreach (var (label, value) in rows)
            sb.Append("<tr><td style='padding:7px 10px;border-bottom:1px solid #eee;color:#6b7280;width:140px;'>").Append(E(label))
              .Append("</td><td style='padding:7px 10px;border-bottom:1px solid #eee;'>").Append(E(value)).Append("</td></tr>");
        sb.Append("</table>");
        if (link.Length > 0)
            sb.Append("<p style='margin:22px 0 4px;'><a href='").Append(E(link))
              .Append("' style='background:#d50032;color:#ffffff;text-decoration:none;padding:10px 20px;border-radius:4px;font-weight:bold;font-size:14px;'>Open authorization queue</a></p>");
        sb.Append("</div>");
        sb.Append("<div style='padding:10px 24px;font-size:11px;color:#9ca3af;border-top:1px solid #eee;'>This is an automatic message from the Yakult Employee Portal. Please do not reply.</div>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    // The authorization id stands in for the asset id in dbo.AssetEmailLog; the EmailKind
    // (CARTRIDGE_PENDING_AUTH) and the request numbers keep the rows readable in the log.
    private Task LogAsync(int authorizationId, string requestNumbers, AssetEmailRecipient? recipient, string subject, string status, string? detail) =>
        repository.LogAssetEmailAsync(authorizationId, requestNumbers, Kind, recipient, subject, status, detail);

    /// <summary>
    /// One approver's address, same rules as the cartridge fulfillment mail: employee primary
    /// email, falling back to the branch mailbox. Source marks the fallback so it gets the short version.
    /// </summary>
    private async Task<AssetEmailRecipient> ResolveRecipientAsync(int empId, string displayName, int branchId)
    {
        var person = new AssetEmailRecipient { Name = displayName, Source = "None" };
        try
        {
            await using var con = new SqlConnection(connections.GetConnectionString());
            await con.OpenAsync();

            await using (var userCmd = new SqlCommand(
                "SELECT TOP 1 UserId FROM dbo.[User] WHERE EmpId = @EmpId AND ISNULL(IsActive, 1) = 1 ORDER BY UserId", con))
            {
                userCmd.Parameters.AddWithValue("@EmpId", empId);
                var userId = await userCmd.ExecuteScalarAsync();
                if (userId != null && userId != DBNull.Value) person.UserId = Convert.ToInt32(userId);
            }

            await using (var empCmd = new SqlCommand(@"
                SELECT TOP 1 ea.EmailAddress
                FROM dbo.EmployeeEmail ee
                INNER JOIN dbo.EmailAddress ea ON ee.EmailId = ea.EmailId
                WHERE ee.EmpId = @EmpId AND ee.IsActive = 1 AND ea.IsActive = 1
                ORDER BY ee.EmailId", con))
            {
                empCmd.Parameters.AddWithValue("@EmpId", empId);
                var email = await empCmd.ExecuteScalarAsync();
                if (email != null && email != DBNull.Value && !string.IsNullOrWhiteSpace(email.ToString()))
                {
                    person.Address = email.ToString();
                    person.Source = "Own";
                    return person;
                }
            }

            if (branchId > 0)
            {
                await using var branchCmd = new SqlCommand(@"
                    SELECT ea.EmailAddress
                    FROM dbo.Branch b
                    INNER JOIN dbo.EmailAddress ea ON b.EmailId = ea.EmailId
                    WHERE b.BranchId = @BranchId AND ea.IsActive = 1", con);
                branchCmd.Parameters.AddWithValue("@BranchId", branchId);
                var branchEmail = await branchCmd.ExecuteScalarAsync();
                if (branchEmail != null && branchEmail != DBNull.Value && !string.IsNullOrWhiteSpace(branchEmail.ToString()))
                {
                    person.Address = branchEmail.ToString();
                    person.Source = "Branch";
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not resolve email for approver EmpId {EmpId}.", empId);
        }
        return person;
    }
}
