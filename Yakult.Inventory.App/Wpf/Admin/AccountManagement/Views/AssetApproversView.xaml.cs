using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SqlClient;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Yakult.Inventory.App.Core;
using Yakult.Inventory.App.Session;

namespace Yakult.Inventory.App.WPF.Admin.AccountManagement.Views
{
    /// <summary>
    /// Manages dbo.AssetApprover: the Comptroller and any delegates who give the final approval on
    /// asset requests in the Request Portal. Managers are not stored here; they come from
    /// dbo.ApprovalRoleTitle. Nothing on this page touches the cartridge approval tables.
    /// </summary>
    public partial class AssetApproversView : UserControl
    {
        private sealed class ApproverRow
        {
            public int AssetApproverId { get; set; }
            public int EmpId { get; set; }
            public string EmployeeName { get; set; }
            public string Position { get; set; }
            public string Department { get; set; }
            public bool IsDelegate { get; set; }
            public bool IsActive { get; set; }
            public DateTime? ValidFrom { get; set; }
            public DateTime? ValidTo { get; set; }
            public bool HasLogin { get; set; }

            public string RoleText => IsDelegate ? "Delegate" : "Comptroller";
            public string StatusText => IsActive ? "Active" : "Inactive";
            public string ValidFromText => ValidFrom.HasValue ? ValidFrom.Value.ToString("yyyy-MM-dd") : "-";
            public string ValidToText => ValidTo.HasValue ? ValidTo.Value.ToString("yyyy-MM-dd") : "-";
            public string LoginText => HasLogin ? "Has login" : "NO LOGIN";
        }

        private sealed class EmployeeOption
        {
            public int EmpId { get; set; }
            public string DisplayText { get; set; }
            public string SearchText { get; set; }
        }

        private readonly List<EmployeeOption> _employees = new List<EmployeeOption>();
        private ICollectionView _employeeView;

        public AssetApproversView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private bool CanManage => AppSession.IsSuperAdmin || AppSession.IsDeveloper;

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            if (!CanManage)
            {
                IsEnabled = false;
                TxtStatus.Text = "Super Admin or Developer access is required to change asset approvers.";
            }
            await ReloadAllAsync();
        }

        private async System.Threading.Tasks.Task ReloadAllAsync()
        {
            try
            {
                TxtStatus.Text = "Loading...";
                await LoadEmployeesAsync();
                await LoadApproversAsync();
                TxtStatus.Text = string.Empty;
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Empty;
                MessageBox.Show("Failed to load asset approvers.\n\n" + ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async System.Threading.Tasks.Task LoadEmployeesAsync()
        {
            const string sql = @"
                SELECT e.EmpId, e.Name, ISNULL(e.Position, ''), ISNULL(d.Name, '')
                FROM dbo.Employee e
                LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
                WHERE ISNULL(e.Active, 1) = 1
                ORDER BY e.Name";

            var list = new List<EmployeeOption>();
            using (var con = new SqlConnection(DatabaseConfig.ConnectionString))
            {
                await con.OpenAsync();
                using (var cmd = new SqlCommand(sql, con))
                using (var r = await cmd.ExecuteReaderAsync())
                {
                    while (await r.ReadAsync())
                    {
                        string name = r.GetString(1);
                        string pos = r.GetString(2);
                        string dept = r.GetString(3);
                        string text = name
                            + (pos.Length > 0 ? " - " + pos : string.Empty)
                            + (dept.Length > 0 ? " (" + dept + ")" : string.Empty);
                        list.Add(new EmployeeOption { EmpId = r.GetInt32(0), DisplayText = text, SearchText = text.ToLowerInvariant() });
                    }
                }
            }

            _employees.Clear();
            _employees.AddRange(list);
            _employeeView = CollectionViewSource.GetDefaultView(_employees);
            _employeeView.Filter = null;
            CmbEmployee.ItemsSource = _employeeView;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (_employeeView == null) return;
            string term = (TxtFilter.Text ?? string.Empty).Trim().ToLowerInvariant();
            _employeeView.Filter = term.Length == 0
                ? (Predicate<object>)null
                : o => ((EmployeeOption)o).SearchText.Contains(term);
            _employeeView.Refresh();
            if (term.Length > 0 && CmbEmployee.Items.Count > 0)
                CmbEmployee.SelectedIndex = 0;
        }

        private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private async System.Threading.Tasks.Task LoadApproversAsync()
        {
            const string sql = @"
                SELECT a.AssetApproverId, a.EmpId, e.Name, ISNULL(e.Position, ''), ISNULL(d.Name, ''),
                       a.IsDelegate, a.IsActive, a.ValidFrom, a.ValidTo,
                       CASE WHEN EXISTS (SELECT 1 FROM dbo.[User] u WHERE u.EmpId = a.EmpId AND ISNULL(u.IsActive, 1) = 1)
                            THEN 1 ELSE 0 END
                FROM dbo.AssetApprover a
                JOIN dbo.Employee e ON e.EmpId = a.EmpId
                LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
                WHERE a.ApprovalRole = 'Comptroller'
                ORDER BY a.IsDelegate, e.Name";

            var rows = new List<ApproverRow>();
            using (var con = new SqlConnection(DatabaseConfig.ConnectionString))
            {
                await con.OpenAsync();
                using (var cmd = new SqlCommand(sql, con))
                using (var r = await cmd.ExecuteReaderAsync())
                {
                    while (await r.ReadAsync())
                    {
                        rows.Add(new ApproverRow
                        {
                            AssetApproverId = r.GetInt32(0),
                            EmpId = r.GetInt32(1),
                            EmployeeName = r.GetString(2),
                            Position = r.GetString(3),
                            Department = r.GetString(4),
                            IsDelegate = r.GetBoolean(5),
                            IsActive = r.GetBoolean(6),
                            ValidFrom = r.IsDBNull(7) ? (DateTime?)null : r.GetDateTime(7),
                            ValidTo = r.IsDBNull(8) ? (DateTime?)null : r.GetDateTime(8),
                            HasLogin = r.GetInt32(9) == 1
                        });
                    }
                }
            }
            MainGrid.ItemsSource = rows;
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await ReloadAllAsync();

        private async void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManage) return;

            var emp = CmbEmployee.SelectedItem as EmployeeOption;
            if (emp == null)
            {
                MessageBox.Show("Pick an employee first.", "Asset Approvers", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            DateTime? from = DpFrom.SelectedDate;
            DateTime? to = DpTo.SelectedDate;
            if (from.HasValue && to.HasValue && to.Value < from.Value)
            {
                MessageBox.Show("'Valid until' cannot be earlier than 'Valid from'.", "Asset Approvers",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool isDelegate = ChkDelegate.IsChecked == true;

            // A second active primary Comptroller is allowed but unusual, so confirm it.
            if (!isDelegate)
            {
                var existing = (MainGrid.ItemsSource as IEnumerable<ApproverRow>)
                    ?.FirstOrDefault(r => !r.IsDelegate && r.IsActive && r.EmpId != emp.EmpId);
                if (existing != null)
                {
                    var answer = MessageBox.Show(
                        existing.EmployeeName + " is already the active Comptroller.\n\n" +
                        "Add " + emp.DisplayText + " as a second Comptroller? To cover an absence, tick 'Delegate' instead.",
                        "Asset Approvers", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer != MessageBoxResult.Yes) return;
                }
            }

            try
            {
                const string sql = @"
                    IF EXISTS (SELECT 1 FROM dbo.AssetApprover WHERE ApprovalRole = 'Comptroller' AND EmpId = @EmpId)
                        UPDATE dbo.AssetApprover
                        SET IsDelegate = @IsDelegate, IsActive = 1, ValidFrom = @From, ValidTo = @To
                        WHERE ApprovalRole = 'Comptroller' AND EmpId = @EmpId;
                    ELSE
                        INSERT INTO dbo.AssetApprover (ApprovalRole, EmpId, IsDelegate, IsActive, ValidFrom, ValidTo, CreatedByUserId)
                        VALUES ('Comptroller', @EmpId, @IsDelegate, 1, @From, @To, @CreatedBy);";

                using (var con = new SqlConnection(DatabaseConfig.ConnectionString))
                {
                    await con.OpenAsync();
                    using (var cmd = new SqlCommand(sql, con))
                    {
                        cmd.Parameters.AddWithValue("@EmpId", emp.EmpId);
                        cmd.Parameters.AddWithValue("@IsDelegate", isDelegate);
                        cmd.Parameters.AddWithValue("@From", (object)from ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@To", (object)to ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@CreatedBy", AppSession.CurrentUserId > 0 ? (object)AppSession.CurrentUserId : DBNull.Value);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                TxtFilter.Text = string.Empty;
                CmbEmployee.SelectedItem = null;
                ChkDelegate.IsChecked = false;
                DpFrom.SelectedDate = null;
                DpTo.SelectedDate = null;
                await LoadApproversAsync();
                TxtStatus.Text = "Saved.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not save the approver.\n\n" + ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManage) return;
            var row = MainGrid.SelectedItem as ApproverRow;
            if (row == null) { MessageBox.Show("Select a row first.", "Asset Approvers"); return; }

            if (row.IsActive && !row.IsDelegate)
            {
                var others = (MainGrid.ItemsSource as IEnumerable<ApproverRow>)
                    ?.Any(r => r.IsActive && r.AssetApproverId != row.AssetApproverId) ?? false;
                if (!others)
                {
                    var answer = MessageBox.Show(
                        "This is the only active Comptroller. If you deactivate " + row.EmployeeName +
                        ", asset requests cannot get their final approval until another person is added.\n\nDeactivate anyway?",
                        "Asset Approvers", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.Yes) return;
                }
            }

            try
            {
                using (var con = new SqlConnection(DatabaseConfig.ConnectionString))
                {
                    await con.OpenAsync();
                    using (var cmd = new SqlCommand(
                        "UPDATE dbo.AssetApprover SET IsActive = CASE WHEN IsActive = 1 THEN 0 ELSE 1 END WHERE AssetApproverId = @Id", con))
                    {
                        cmd.Parameters.AddWithValue("@Id", row.AssetApproverId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
                await LoadApproversAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not update the approver.\n\n" + ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManage) return;
            var row = MainGrid.SelectedItem as ApproverRow;
            if (row == null) { MessageBox.Show("Select a row first.", "Asset Approvers"); return; }

            var answer = MessageBox.Show(
                "Remove " + row.EmployeeName + " from the asset approvers?\n\n" +
                "Past approvals keep their record. To stop someone temporarily, use Activate / Deactivate instead.",
                "Asset Approvers", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            try
            {
                using (var con = new SqlConnection(DatabaseConfig.ConnectionString))
                {
                    await con.OpenAsync();
                    using (var cmd = new SqlCommand("DELETE FROM dbo.AssetApprover WHERE AssetApproverId = @Id", con))
                    {
                        cmd.Parameters.AddWithValue("@Id", row.AssetApproverId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
                await LoadApproversAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not remove the approver.\n\n" + ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
