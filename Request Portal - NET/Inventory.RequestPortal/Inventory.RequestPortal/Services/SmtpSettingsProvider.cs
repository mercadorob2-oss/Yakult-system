using Inventory.RequestPortal.Repositories;

namespace Inventory.RequestPortal.Services
{
    /// <summary>The mail server settings the portal uses right now, and where they came from.</summary>
    public sealed record EffectiveSmtp(
        string Host,
        int Port,
        bool EnableSsl,
        string From,
        string FromName,
        string Username,
        string Password,
        int TimeoutSeconds,
        string Source)
    {
        public const string FromPage = "SMTP settings page";
        public const string FromConfig = "Configuration file";

        /// <summary>A server and a sender address are the minimum needed to send.</summary>
        public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
        public bool HasUsername => !string.IsNullOrWhiteSpace(Username);
        public bool HasPassword => !string.IsNullOrEmpty(Password);
    }

    /// <summary>
    /// Works out the mail server settings: the ones saved on the SMTP settings page win, otherwise the Smtp section of
    /// the configuration (appsettings.Local.json) is used. A login (user name and password) always comes from the
    /// configuration: the page never stores or shows a password.
    /// </summary>
    public interface ISmtpSettingsProvider
    {
        Task<EffectiveSmtp> GetAsync();
        /// <summary>The settings in the configuration file alone, ignoring anything saved on the page.</summary>
        EffectiveSmtp GetFromConfiguration();
    }

    public sealed class SmtpSettingsProvider : ISmtpSettingsProvider
    {
        public const int DefaultPort = 587;
        public const int DefaultTimeoutSeconds = 30;
        public const int MinTimeoutSeconds = 5;
        public const int MaxTimeoutSeconds = 120;
        public const string DefaultFromName = "Yakult Request Portal";

        private readonly IAssetEmailRepository _repo;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SmtpSettingsProvider> _logger;

        public SmtpSettingsProvider(IAssetEmailRepository repo, IConfiguration configuration, ILogger<SmtpSettingsProvider> logger)
        {
            _repo = repo;
            _configuration = configuration;
            _logger = logger;
        }

        public EffectiveSmtp GetFromConfiguration()
        {
            var smtp = _configuration.GetSection("Smtp");
            string username = smtp["Username"] ?? string.Empty;
            int port = int.TryParse(smtp["Port"], out int p) && p is >= 1 and <= 65535 ? p : DefaultPort;
            int seconds = int.TryParse(smtp["TimeoutSeconds"], out int t) ? Math.Clamp(t, MinTimeoutSeconds, MaxTimeoutSeconds) : DefaultTimeoutSeconds;
            return new EffectiveSmtp(
                Host: (smtp["Host"] ?? string.Empty).Trim(),
                Port: port,
                EnableSsl: bool.TryParse(smtp["EnableSsl"], out bool ssl) && ssl,
                From: ((smtp["From"] ?? username) ?? string.Empty).Trim(),
                FromName: string.IsNullOrWhiteSpace(smtp["FromName"]) ? DefaultFromName : smtp["FromName"]!.Trim(),
                Username: username,
                Password: smtp["Password"] ?? string.Empty,
                TimeoutSeconds: seconds,
                Source: EffectiveSmtp.FromConfig);
        }

        public async Task<EffectiveSmtp> GetAsync()
        {
            var fromConfig = GetFromConfiguration();
            try
            {
                var saved = await _repo.GetSmtpAsync();
                if (saved != null && !string.IsNullOrWhiteSpace(saved.Host))
                {
                    return fromConfig with
                    {
                        Host = saved.Host.Trim(),
                        Port = saved.Port,
                        EnableSsl = saved.EnableSsl,
                        From = saved.FromAddress.Trim(),
                        FromName = string.IsNullOrWhiteSpace(saved.FromName) ? DefaultFromName : saved.FromName.Trim(),
                        TimeoutSeconds = Math.Clamp(saved.TimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds),
                        Source = EffectiveSmtp.FromPage
                    };
                }
            }
            catch (Exception ex)
            {
                // A database problem must never stop mail that the configuration file can still send.
                _logger.LogWarning(ex, "[AssetEmail] Could not read the saved SMTP settings; using the configuration file.");
            }
            return fromConfig;
        }
    }
}
