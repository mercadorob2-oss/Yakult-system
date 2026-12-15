using Inventory.RequestPortal.Repositories;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Models.ViewModels
{
    /// <summary>How many of the people in one role can be emailed, and where the email would go.</summary>
    public class AssetEmailRoleCoverage
    {
        public string Role { get; set; } = string.Empty;
        public int Total { get; set; }
        public int OwnAddress { get; set; }
        public int BranchAddress { get; set; }
        public int NoAddress { get; set; }
        public int Reachable => OwnAddress + BranchAddress;
        public int ReachablePercent => Total == 0 ? 0 : (int)Math.Round(100.0 * Reachable / Total);
    }

    /// <summary>One line of the readiness checklist on the overview.</summary>
    public class AssetEmailReadinessItem
    {
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        /// <summary>ok, warn or bad.</summary>
        public string State { get; set; } = "ok";
        public string? ActionText { get; set; }
        public string? ActionController { get; set; }
        public string? ActionAction { get; set; }
    }

    /// <summary>Email Notifications overview: the switch, whether everything is ready, and who would be emailed.</summary>
    public class AssetEmailOverviewViewModel
    {
        /// <summary>False until Migration_AssetEmail_CreateTables.sql has run.</summary>
        public bool Ready { get; set; }
        public bool Enabled { get; set; }
        /// <summary>The administrator's choice, or null when nobody has chosen yet (the configuration decides).</summary>
        public bool? EnabledSetting { get; set; }
        public bool ConfigEnabled { get; set; }
        public bool SmtpConfigured { get; set; }
        public EffectiveSmtp Smtp { get; set; } = new("", 0, false, "", "", "", "", 30, string.Empty);
        public bool IsDeveloper { get; set; }
        public string BaseUrl { get; set; } = string.Empty;
        public AssetEmailLogSummary Summary { get; set; } = new();
        /// <summary>The Systems Portal's emails over the last 7 days, from the same log. The Request Portal cannot read that portal's settings.</summary>
        public AssetEmailPortalHealth SystemsPortal { get; set; } = new();
        /// <summary>The newest test email in the log, or null when none has been sent.</summary>
        public AssetEmailLogEntry? LastTest { get; set; }
        public List<AssetEmailRecipient> People { get; set; } = new();
        public List<AssetEmailRoleCoverage> Roles { get; set; } = new();
        public List<AssetEmailReadinessItem> Checklist { get; set; } = new();
        /// <summary>The whole list's counts, whatever the filter shows.</summary>
        public int TotalPeople { get; set; }
        public int OwnAddress { get; set; }
        public int BranchAddress { get; set; }
        public int NoAddress { get; set; }
        public int ReachablePercent => TotalPeople == 0 ? 0 : (int)Math.Round(100.0 * (OwnAddress + BranchAddress) / TotalPeople);
        public string Filter { get; set; } = "all";
    }

    public class AssetEmailLogViewModel
    {
        public bool Ready { get; set; }
        public List<AssetEmailLogEntry> Rows { get; set; } = new();
        public string? Status { get; set; }
        public string? Search { get; set; }
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public int TotalCount { get; set; }
        /// <summary>Counts for every result over the whole log, for the filter chips.</summary>
        public AssetEmailLogSummary Totals { get; set; } = new();
    }

    public class AssetEmailPreviewViewModel
    {
        public bool Ready { get; set; }
        public bool SmtpConfigured { get; set; }
        public bool IsDeveloper { get; set; }
        public string SmtpSummary { get; set; } = string.Empty;
        public string SelectedKind { get; set; } = string.Empty;
        public List<AssetEmailPreviewItem> Items { get; set; } = new();
    }

    public class AssetEmailPreviewItem
    {
        public int Step { get; set; }
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        /// <summary>Who receives this email.</summary>
        public string Audience { get; set; } = string.Empty;
        /// <summary>When it goes out.</summary>
        public string Trigger { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
    }

    /// <summary>The values typed on the SMTP settings form.</summary>
    public class AssetEmailSmtpForm
    {
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 25;
        public bool EnableSsl { get; set; }
        public string FromAddress { get; set; } = string.Empty;
        public string FromName { get; set; } = string.Empty;
        public int TimeoutSeconds { get; set; } = 30;
    }

    /// <summary>SMTP settings page (developer accounts only).</summary>
    public class AssetEmailSmtpViewModel
    {
        /// <summary>False until Migration_AssetEmailSmtp_CreateTable.sql has run.</summary>
        public bool TableReady { get; set; }
        /// <summary>True when the mail pause switch table exists (Migration_MailSendingPause_CreateTable.sql).</summary>
        public bool PauseTableReady { get; set; }
        /// <summary>True while the SMTP page has paused all outgoing mail from the Request Portal.</summary>
        public bool MailPaused { get; set; }
        public AssetEmailSmtpForm Form { get; set; } = new();
        public AssetEmailSmtpRow? Saved { get; set; }
        /// <summary>What the portal uses right now.</summary>
        public EffectiveSmtp Effective { get; set; } = new("", 0, false, "", "", "", "", 30, string.Empty);
        /// <summary>What the configuration file says, whatever is saved on the page.</summary>
        public EffectiveSmtp Config { get; set; } = new("", 0, false, "", "", "", "", 30, string.Empty);
        /// <summary>True when the page is served over HTTPS. A password is never entered on this page either way.</summary>
        public bool IsHttps { get; set; }
        public bool EmailEnabled { get; set; }
        public List<string> Errors { get; set; } = new();
    }
}
