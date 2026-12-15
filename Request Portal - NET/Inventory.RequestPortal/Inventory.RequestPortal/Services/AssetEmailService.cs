using System.Net;
using System.Net.Mail;
using System.Text;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Repositories;

namespace Inventory.RequestPortal.Services
{
    /// <summary>One email about an asset request, sent to a set of portal users.</summary>
    public sealed class AssetEmailMessage
    {
        /// <summary>Portal users (dbo.[User].UserId) to email. Each one is looked up for an address.</summary>
        public IReadOnlyCollection<int> UserIds { get; init; } = Array.Empty<int>();
        /// <summary>One of the AssetNotificationType values. Shown in the log.</summary>
        public string Kind { get; init; } = string.Empty;
        public AssetEmailContent Content { get; init; } = new();
        public AssetRequestViewModel Request { get; init; } = new();
    }

    /// <summary>
    /// Emails the people an asset request is waiting on, with a link to it. It sits next to the bell
    /// notifications and never throws: a mail problem must not undo or block an approval step.
    /// It sends only when an administrator has switched it on (Email Notifications page), or, before anyone has,
    /// when AssetEmail:Enabled is true. Every email, failure and skipped person is written to dbo.AssetEmailLog.
    /// </summary>
    public interface IAssetEmailService
    {
        Task SendAsync(AssetEmailMessage message);
        /// <summary>The switch as it stands now: the administrator's setting, else AssetEmail:Enabled.</summary>
        Task<bool> IsEnabledAsync();
        /// <summary>The finished HTML of one email, built from made-up data, for the preview page.</summary>
        (string Subject, string Html)? BuildSample(string kind);
        /// <summary>Sends a sample to one address so an administrator can check the mail setup. Returns an error, or null.</summary>
        Task<string?> SendTestAsync(string kind, string toAddress, int adminUserId, string adminName);
        /// <summary>True when a mail server and a sender address are set, on the SMTP settings page or in the configuration file.</summary>
        Task<bool> IsSmtpConfiguredAsync();
    }

    /// <summary>Sends one finished message. Replaced in tests so no real mail leaves the machine.</summary>
    public interface IAssetMailTransport
    {
        Task SendAsync(string to, string subject, string htmlBody);
    }

    /// <summary>Plain SMTP. The server, port, sender and timeout come from the SMTP settings page, else the "Smtp" section of the configuration.</summary>
    public sealed class SmtpAssetMailTransport : IAssetMailTransport
    {
        private readonly ISmtpSettingsProvider _settings;
        private readonly ILogger<SmtpAssetMailTransport> _logger;

        public SmtpAssetMailTransport(ISmtpSettingsProvider settings, ILogger<SmtpAssetMailTransport> logger)
        {
            _settings = settings;
            _logger = logger;
        }

        public async Task SendAsync(string to, string subject, string htmlBody)
        {
            var s = await _settings.GetAsync();
            if (string.IsNullOrWhiteSpace(s.Host))
                throw new InvalidOperationException("The mail server is not set. Set it on the SMTP settings page, or in Smtp:Host.");
            if (string.IsNullOrWhiteSpace(s.From))
                throw new InvalidOperationException("The sender address is not set. Set it on the SMTP settings page, or in Smtp:From.");

            using var mail = new MailMessage
            {
                From = new MailAddress(s.From, s.FromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            mail.To.Add(to);

            using var client = new SmtpClient(s.Host, s.Port)
            {
                EnableSsl = s.EnableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Timeout = s.TimeoutSeconds * 1000
            };
            // A login always comes from the configuration file. This relay does not ask for one.
            if (s.HasUsername)
                client.Credentials = new NetworkCredential(s.Username, s.Password);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(s.TimeoutSeconds));
            try
            {
                await client.SendMailAsync(mail, timeout.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException || (ex is SmtpException && ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase)))
            {
                // Say which server was tried, so a wrong host shows up in the log and on the page.
                throw new TimeoutException($"No answer from the mail server {s.Host}:{s.Port} within {s.TimeoutSeconds} seconds.");
            }
            _logger.LogDebug("[AssetEmail] SMTP accepted the message for {To}.", to);
        }
    }
    public sealed class AssetEmailService : IAssetEmailService
    {
        /// <summary>How many emails for one request go out at the same time.</summary>
        private const int MaxParallelSends = 4;

        /// <summary>One email waiting to go out, and the log row that records its outcome.</summary>
        private sealed record PendingSend(AssetEmailLogEntry Entry, string Address, string Body);

        private readonly IAssetEmailRepository _repo;
        private readonly IConfiguration _configuration;
        private readonly IAssetMailTransport _transport;
        private readonly ISmtpSettingsProvider _smtp;
        private readonly ILogger<AssetEmailService> _logger;

        public AssetEmailService(
            IAssetEmailRepository repo,
            IConfiguration configuration,
            IAssetMailTransport transport,
            ISmtpSettingsProvider smtp,
            ILogger<AssetEmailService> logger)
        {
            _repo = repo;
            _configuration = configuration;
            _transport = transport;
            _smtp = smtp;
            _logger = logger;
        }

        public async Task<bool> IsSmtpConfiguredAsync() => (await _smtp.GetAsync()).IsConfigured;

        public async Task<bool> IsEnabledAsync()
        {
            var setting = await _repo.GetEnabledSettingAsync();
            return setting ?? _configuration.GetValue<bool>("AssetEmail:Enabled");
        }

        public async Task SendAsync(AssetEmailMessage message)
        {
            try
            {
                if (message.UserIds.Count == 0) return;
                if (!await IsEnabledAsync()) return;
                if (await _repo.IsMailPausedAsync()) return;

                var recipients = await _repo.ResolveRecipientsAsync(message.UserIds);
                var req = message.Request;
                string html = BuildBody(message.Content, req, shared: false);
                string sharedHtml = BuildBody(message.Content, req, shared: true);
                var sentTo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var toSend = new List<PendingSend>();

                foreach (var person in recipients)
                {
                    var entry = new AssetEmailLogEntry
                    {
                        AssetRequestId = req.AssetRequestId,
                        RequestNumber = req.RequestNumber,
                        EmailKind = message.Kind,
                        RecipientUserId = person.UserId,
                        RecipientName = person.Name,
                        RecipientAddress = person.Address,
                        Subject = message.Content.Subject
                    };

                    if (string.IsNullOrWhiteSpace(person.Address) || !MailAddress.TryCreate(person.Address, out _))
                    {
                        entry.Status = "Skipped";
                        entry.Detail = string.IsNullOrWhiteSpace(person.Address) ? "No email address on file." : "The address on file is not a valid email address.";
                        await _repo.LogAsync(entry);
                        continue;
                    }

                    // A shared branch mailbox is used by several people: it gets one copy.
                    if (!sentTo.Add(person.Address))
                    {
                        entry.Status = "Skipped";
                        entry.Detail = "Same address as another recipient, which already received it.";
                        await _repo.LogAsync(entry);
                        continue;
                    }

                    // A branch mailbox is read by several people, so it gets the short version: no names, items or amounts.
                    bool shared = person.Source == "Branch";
                    if (shared) entry.Detail = "Sent to the branch mailbox (no personal address). It got the short version: request number and link.";
                    toSend.Add(new PendingSend(entry, person.Address, shared ? sharedHtml : html));
                }

                // Sends run a few at a time, so one slow mail server adds about one timeout to the approval, not one per recipient.
                await Parallel.ForEachAsync(toSend, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelSends }, async (item, _) =>
                {
                    try
                    {
                        await _transport.SendAsync(item.Address, message.Content.Subject, item.Body);
                        item.Entry.Status = "Sent";
                    }
                    catch (Exception ex)
                    {
                        item.Entry.Status = "Failed";
                        item.Entry.Detail = ex.Message;
                        _logger.LogWarning(ex, "[AssetEmail] Could not send '{Subject}' to {To}.", message.Content.Subject, item.Address);
                    }
                });

                foreach (var item in toSend) await _repo.LogAsync(item.Entry);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AssetEmail] Could not prepare the email for request {Number}.", message.Request.RequestNumber);
            }
        }

        // ── Preview and test ────────────────────────────────────────────────

        public (string Subject, string Html)? BuildSample(string kind)
        {
            var sample = AssetEmailWording.SampleRequest(kind);
            var content = AssetEmailWording.Build(kind, sample, "Maria Cruz");
            return content == null ? null : (content.Subject, BuildBody(content, sample, shared: false));
        }

        public async Task<string?> SendTestAsync(string kind, string toAddress, int adminUserId, string adminName)
        {
            toAddress = (toAddress ?? string.Empty).Trim();
            if (toAddress.Length == 0 || toAddress.Length > 255 || !MailAddress.TryCreate(toAddress, out var parsed) || parsed.Address != toAddress)
                return "Enter one valid email address.";

            var sample = BuildSample(kind);
            if (sample == null) return "Choose one of the emails from the list.";

            if (await _repo.IsMailPausedAsync())
                return "Mail sending is paused on the SMTP server page. Resume it there before sending a test.";

            // The test goes to the typed address, not to the administrator, so the log names no recipient user.
            var entry = new AssetEmailLogEntry
            {
                EmailKind = "TEST",
                RecipientAddress = toAddress,
                Subject = "[TEST] " + sample.Value.Subject
            };
            try
            {
                await _transport.SendAsync(toAddress, "[TEST] " + sample.Value.Subject, sample.Value.Html);
                entry.Status = "Sent";
                entry.Detail = $"Test email of the '{kind}' message, requested by {adminName}.";
                await _repo.LogAsync(entry);
                return null;
            }
            catch (Exception ex)
            {
                entry.Status = "Failed";
                entry.Detail = ex.Message;
                await _repo.LogAsync(entry);
                _logger.LogWarning(ex, "[AssetEmail] Test email to {To} failed.", toAddress);
                return "The test email could not be sent: " + ex.Message;
            }
        }

        // ── Body ─────────────────────────────────────────────────────────────

        /// <summary>
        /// The full email. With shared: true, the short version for a branch mailbox that several people read:
        /// the request number and the link only, with no names, items or amounts.
        /// </summary>
        private string BuildBody(AssetEmailContent c, AssetRequestViewModel req, bool shared)
        {
            string baseUrl = (_configuration["BaseUrl"] ?? string.Empty).TrimEnd('/');
            string link = baseUrl.Length > 0 && c.LinkPath.Length > 0 ? baseUrl + c.LinkPath : string.Empty;

            var rows = new List<(string Label, string Value)> { ("Request", req.RequestNumber) };
            string message = c.Message;
            if (shared)
            {
                message = "Open the request in the portal to see the details.";
            }
            else
            {
                string who = string.IsNullOrWhiteSpace(req.RequesterName) ? "An employee" : req.RequesterName;
                string org = string.Join(", ", new[] { req.DepartmentName, req.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x)));
                rows.Add(("Type", req.IsReplacement ? "Replacement" : "New item"));
                rows.Add(("Requested by", string.IsNullOrWhiteSpace(org) ? who : $"{who} ({org})"));
                rows.Add(("Items", ItemsText(req)));
                if (c.ShowAmount)
                {
                    decimal total = req.Items.Where(i => i.DecidedAmount.HasValue).Sum(i => i.DecidedAmount!.Value);
                    if (total > 0) rows.Add(("Estimated cost", "about " + total.ToString("N2")));
                }
            }

            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'></head>");
            sb.Append("<body style='margin:0;padding:0;background:#f3f4f6;font-family:Segoe UI,Arial,sans-serif;color:#1f2937;'>");
            sb.Append("<div style='max-width:600px;margin:20px auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:6px;overflow:hidden;'>");
            sb.Append("<div style='background:#d50032;color:#ffffff;padding:16px 24px;font-size:18px;font-weight:bold;'>")
              .Append(WebUtility.HtmlEncode(c.Subject)).Append("</div>");
            sb.Append("<div style='padding:20px 24px;'>");
            sb.Append("<p style='margin:0 0 16px;font-size:14px;line-height:1.5;'>").Append(WebUtility.HtmlEncode(message)).Append("</p>");
            sb.Append("<table style='width:100%;border-collapse:collapse;font-size:14px;'>");
            foreach (var (label, value) in rows)
            {
                sb.Append("<tr><td style='padding:7px 10px;border-bottom:1px solid #eee;color:#6b7280;width:140px;'>")
                  .Append(WebUtility.HtmlEncode(label)).Append("</td><td style='padding:7px 10px;border-bottom:1px solid #eee;'>")
                  .Append(WebUtility.HtmlEncode(value)).Append("</td></tr>");
            }
            sb.Append("</table>");
            if (link.Length > 0)
            {
                sb.Append("<p style='margin:22px 0 4px;'><a href='").Append(WebUtility.HtmlEncode(link))
                  .Append("' style='background:#d50032;color:#ffffff;text-decoration:none;padding:10px 20px;border-radius:4px;font-weight:bold;font-size:14px;'>")
                  .Append(WebUtility.HtmlEncode(c.ButtonText)).Append("</a></p>");
            }
            sb.Append("</div>");
            sb.Append("<div style='padding:10px 24px;font-size:11px;color:#9ca3af;border-top:1px solid #eee;'>This is an automatic message from the Yakult Request Portal. Please do not reply.</div>");
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        private static string ItemsText(AssetRequestViewModel req)
        {
            if (req.Items.Count == 0) return "-";
            var first = req.Items[0];
            string text = !string.IsNullOrWhiteSpace(first.DecidedDescription) ? first.DecidedDescription! : first.RequestedDescription;
            int qty = first.DecidedQuantity ?? first.RequestedQuantity;
            string line = $"{text} x {qty}";
            return req.Items.Count > 1 ? $"{line} (+{req.Items.Count - 1} more)" : line;
        }
    }
}
