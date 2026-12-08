using Inventory.RequestPortal.Repositories;

namespace Inventory.RequestPortal.Models.ViewModels
{
    /// <summary>Email Notifications page: the switch, the mail setup and who would be emailed.</summary>
    public class AssetEmailOverviewViewModel
    {
        /// <summary>False until Migration_AssetEmail_CreateTables.sql has run.</summary>
        public bool Ready { get; set; }
        public bool Enabled { get; set; }
        /// <summary>The administrator's choice, or null when nobody has chosen yet (the configuration decides).</summary>
        public bool? EnabledSetting { get; set; }
        public bool ConfigEnabled { get; set; }
        public bool SmtpConfigured { get; set; }
        public string BaseUrl { get; set; } = string.Empty;
        public AssetEmailLogSummary Summary { get; set; } = new();
        /// <summary>The Systems Portal's emails over the last 7 days, from the same log. The Request Portal cannot read that portal's settings.</summary>
        public AssetEmailPortalHealth SystemsPortal { get; set; } = new();
        public List<AssetEmailRecipient> People { get; set; } = new();
        /// <summary>The whole list's counts, whatever the filter shows.</summary>
        public int TotalPeople { get; set; }
        public int OwnAddress { get; set; }
        public int BranchAddress { get; set; }
        public int NoAddress { get; set; }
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
    }

    public class AssetEmailPreviewViewModel
    {
        public bool Ready { get; set; }
        public bool SmtpConfigured { get; set; }
        public List<AssetEmailPreviewItem> Items { get; set; } = new();
    }

    public class AssetEmailPreviewItem
    {
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
    }
}
