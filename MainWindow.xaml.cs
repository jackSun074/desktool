using DeskTool.Models;
using DeskTool.Services;
using DeskTool.Views;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;

namespace DeskTool;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly ConnectionRepository _repository = new();
    private readonly PasswordProtector _passwordProtector = new();
    private readonly RemoteDesktopLauncher _remoteDesktopLauncher = new();
    private readonly HostConfigurationReader _hostConfigurationReader = new();
    private readonly MstscHistoryReader _mstscHistoryReader = new();
    private readonly ConnectionImportExportService _importExportService = new();
    private readonly ThemeService _themeService = new();
    private AppTheme _currentTheme;
    private List<RemoteConnection> _allConnections = new();
    private RemoteConnection? _selectedConnection;
    private string _searchText = string.Empty;
    private ConnectionFilterMode _currentFilterMode = ConnectionFilterMode.All;
    private string? _selectedGroupName;

    public ObservableCollection<RemoteConnection> Connections { get; } = new();

    public ObservableCollection<string> GroupNames { get; } = new();

    public RemoteConnection? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            if (ReferenceEquals(_selectedConnection, value))
            {
                return;
            }

            _selectedConnection = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedLastConnectedText));
            OnPropertyChanged(nameof(SelectedLastConnectedCompact));
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value)
            {
                return;
            }

            _searchText = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    public string DatabasePath => _repository.DatabasePath;

    public int TotalConnectionCount => _allConnections.Count;

    public int FavoriteConnectionCount => _allConnections.Count(x => x.IsFavorite);

    public string SelectedLastConnectedText => SelectedConnection?.LastConnectedText ?? "尚未连接";

    public string SelectedLastConnectedCompact => SelectedConnection?.LastConnectedAt?.ToString("yyyy年M月d日") ?? "尚未连接";

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _currentTheme = _themeService.LoadTheme();
        LoadConnections();
    }

    private void LoadConnections()
    {
        var selectedId = SelectedConnection?.Id;
        _allConnections = _repository.GetAll().ToList();

        GroupNames.Clear();
        foreach (var groupName in _repository.GetGroupNames())
        {
            GroupNames.Add(groupName);
        }

        ApplyFilter(selectedId);
        OnPropertyChanged(nameof(DatabasePath));
        OnPropertyChanged(nameof(TotalConnectionCount));
        OnPropertyChanged(nameof(FavoriteConnectionCount));
    }

    private void ApplyFilter(int? preferredSelectedId = null)
    {
        IEnumerable<RemoteConnection> filtered = _allConnections;

        filtered = _currentFilterMode switch
        {
            ConnectionFilterMode.Favorites => filtered.Where(x => x.IsFavorite),
            ConnectionFilterMode.Recent => filtered.Where(x => x.LastConnectedAt.HasValue).OrderByDescending(x => x.LastConnectedAt),
            ConnectionFilterMode.Group when !string.IsNullOrWhiteSpace(_selectedGroupName) => filtered.Where(x => string.Equals(x.GroupName, _selectedGroupName, StringComparison.OrdinalIgnoreCase)),
            _ => filtered
        };

        var keyword = SearchText.Trim();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            filtered = filtered.Where(x => MatchesKeyword(x, keyword));
        }

        var finalItems = filtered.ToList();

        Connections.Clear();
        foreach (var item in finalItems)
        {
            Connections.Add(item);
        }

        var selectedId = preferredSelectedId ?? SelectedConnection?.Id;
        SelectedConnection = selectedId is null
            ? Connections.FirstOrDefault()
            : Connections.FirstOrDefault(x => x.Id == selectedId.Value) ?? Connections.FirstOrDefault();
    }

    private static bool MatchesKeyword(RemoteConnection connection, string keyword)
    {
        return Contains(connection.Name, keyword)
            || Contains(connection.Host, keyword)
            || Contains(connection.UserName, keyword)
            || Contains(connection.GroupName, keyword)
            || Contains(connection.Tags, keyword)
            || Contains(connection.Remark, keyword);
    }

    private static bool Contains(string source, string keyword)
    {
        return source.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    private void ShowAllButton_Click(object sender, RoutedEventArgs e)
    {
        _currentFilterMode = ConnectionFilterMode.All;
        _selectedGroupName = null;
        if (GroupListBox.SelectedItem is not null)
        {
            GroupListBox.SelectedItem = null;
        }
        ApplyFilter();
    }

    private void ShowFavoritesButton_Click(object sender, RoutedEventArgs e)
    {
        _currentFilterMode = ConnectionFilterMode.Favorites;
        _selectedGroupName = null;
        if (GroupListBox.SelectedItem is not null)
        {
            GroupListBox.SelectedItem = null;
        }
        ApplyFilter();
    }

    private void ShowRecentButton_Click(object sender, RoutedEventArgs e)
    {
        _currentFilterMode = ConnectionFilterMode.Recent;
        _selectedGroupName = null;
        if (GroupListBox.SelectedItem is not null)
        {
            GroupListBox.SelectedItem = null;
        }
        ApplyFilter();
    }

    private void GroupListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (GroupListBox.SelectedItem is not string groupName)
        {
            return;
        }

        _currentFilterMode = ConnectionFilterMode.Group;
        _selectedGroupName = groupName;
        ApplyFilter();
    }

    private void NewConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ConnectionEditDialog(groupNames: GroupNames) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.EditedConnection is null)
        {
            return;
        }

        PersistConnection(dialog.EditedConnection, dialog.PlainTextPassword, dialog.SavePasswordRequested, dialog.PasswordChanged, null);
    }

    private void ImportConnectionsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var historyEntries = _mstscHistoryReader.Read();
            if (historyEntries.Count == 0)
            {
                MessageBox.Show(
                    "当前 Windows 用户下没有发现可导入的远程桌面历史记录。",
                    "没有可导入数据",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var importedCount = _repository.ImportMstscHistory(historyEntries);
            LoadConnections();

            MessageBox.Show(
                $"已从 mstsc 历史中读取 {historyEntries.Count} 条记录，成功导入 {importedCount} 条新连接。\n\n说明：mstsc 历史只能拿到主机和部分用户名提示，无法恢复密码。",
                "导入完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"导入 mstsc 历史失败：{ex.Message}",
                "导入失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ImportJsonButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入连接记录",
                Filter = "JSON 文件 (*.json)|*.json"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            var connections = _importExportService.Import(dialog.FileName);
            var importedCount = _repository.ImportConnections(connections, "从 JSON 导入。密码不会随 JSON 恢复，需要重新补录。");
            LoadConnections();

            MessageBox.Show(this, $"读取到 {connections.Count} 条 JSON 记录，成功导入 {importedCount} 条新连接。", "导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"JSON 导入失败：{ex.Message}", "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportConnectionsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出连接记录",
                Filter = "JSON 文件 (*.json)|*.json",
                FileName = $"DeskLink-connections-{DateTime.Now:yyyyMMdd-HHmmss}.json"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            _importExportService.Export(dialog.FileName, _allConnections);
            MessageBox.Show(this, "导出完成。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导出失败：{ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_currentTheme) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _currentTheme = dialog.SelectedTheme;
        _themeService.SaveTheme(_currentTheme);
        _themeService.ApplyTheme(_currentTheme);
    }

    private void ManageGroupsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new GroupManageDialog(GroupNames) { Owner = this };

        dialog.AddRequested += groupName =>
        {
            if (GroupNames.Contains(groupName))
            {
                MessageBox.Show(this, "分组已存在。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _repository.AddGroup(groupName);
            LoadConnections();
        };

        dialog.RenameRequested += (oldName, newName) =>
        {
            if (GroupNames.Contains(newName))
            {
                MessageBox.Show(this, "新的分组名称已存在。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _repository.RenameGroup(oldName, newName);
            LoadConnections();
        };

        dialog.DeleteRequested += groupName =>
        {
            _repository.ClearGroup(groupName);
            LoadConnections();
        };

        dialog.ShowDialog();
        LoadConnections();
    }

    private void EditConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        var dialog = new ConnectionEditDialog(SelectedConnection, GroupNames) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.EditedConnection is null)
        {
            return;
        }

        PersistConnection(
            dialog.EditedConnection,
            dialog.PlainTextPassword,
            dialog.SavePasswordRequested,
            dialog.PasswordChanged,
            SelectedConnection.PasswordEncrypted);
    }

    private void DeleteConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        var result = MessageBox.Show(
            $"确认删除连接“{SelectedConnection.Name}”吗？此操作只会删除 DeskLink 中保存的记录。",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _repository.Delete(SelectedConnection.Id);
        LoadConnections();
    }

    private void DeleteAllConnectionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_allConnections.Count == 0)
        {
            return;
        }

        var firstConfirm = MessageBox.Show(
            $"确认删除全部 {_allConnections.Count} 条连接记录吗？此操作不可恢复。",
            "删除所有连接",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (firstConfirm != MessageBoxResult.Yes)
        {
            return;
        }

        var secondConfirm = MessageBox.Show(
            "请再次确认：是否真的要清空所有连接记录？",
            "二次确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (secondConfirm != MessageBoxResult.Yes)
        {
            return;
        }

        _repository.DeleteAll();
        LoadConnections();
    }

    private void ConnectionsListBox_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        ConnectSelectedConnection();
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        ConnectSelectedConnection();
    }

    private void ConnectSelectedConnection()
    {
        if (SelectedConnection is null)
        {
            return;
        }

        try
        {
            var plainTextPassword = SelectedConnection.HasSavedPassword
                ? _passwordProtector.Unprotect(SelectedConnection.PasswordEncrypted)
                : string.Empty;

            _remoteDesktopLauncher.Launch(SelectedConnection, plainTextPassword);
            UpdateHostConfiguration(SelectedConnection, plainTextPassword);
            SelectedConnection.LastConnectedAt = DateTime.Now;
            SelectedConnection.ConnectCount += 1;
            _repository.Save(SelectedConnection);
            LoadConnections();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"远程桌面启动失败：{ex.Message}",
                "连接失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void UpdateHostConfiguration(RemoteConnection connection, string plainTextPassword)
    {
        var snapshot = _hostConfigurationReader.TryRead(connection, plainTextPassword);
        if (snapshot is null)
        {
            connection.HostComputerName = string.Empty;
            connection.HostCpuName = string.Empty;
            connection.HostCpuCores = string.Empty;
            connection.HostLogicalProcessors = string.Empty;
            connection.HostTotalMemory = string.Empty;
            connection.HostOperatingSystem = string.Empty;
            return;
        }

        connection.HostComputerName = snapshot.ComputerName;
        connection.HostCpuName = snapshot.CpuName;
        connection.HostCpuCores = snapshot.CpuCores;
        connection.HostLogicalProcessors = snapshot.LogicalProcessors;
        connection.HostTotalMemory = snapshot.TotalMemory;
        connection.HostOperatingSystem = snapshot.OperatingSystem;
    }

    private void PersistConnection(
        RemoteConnection connection,
        string? plainTextPassword,
        bool savePasswordRequested,
        bool passwordChanged,
        string? existingEncryptedPassword)
    {
        if (savePasswordRequested)
        {
            if (passwordChanged)
            {
                connection.PasswordEncrypted = _passwordProtector.Protect(plainTextPassword ?? string.Empty);
            }
            else
            {
                connection.PasswordEncrypted = existingEncryptedPassword ?? connection.PasswordEncrypted;
            }

            connection.HasSavedPassword = !string.IsNullOrWhiteSpace(connection.PasswordEncrypted);
        }
        else
        {
            connection.PasswordEncrypted = string.Empty;
            connection.HasSavedPassword = false;
        }

        var saved = _repository.Save(connection);
        LoadConnections();
        SelectedConnection = Connections.FirstOrDefault(x => x.Id == saved.Id);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
