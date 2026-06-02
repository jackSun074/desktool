using DeskTool.Models;
using DeskTool.Services;
using DeskTool.Views;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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
    private readonly BackgroundTransferService _transferService = new();
    private readonly FileTransferService _fileTransferService = new();
    private readonly string _logFilePath;
    private AppTheme _currentTheme;
    private bool _closeToTray;
    private bool _isFileTransferMode;
    private int? _fileTransferConnectionId;
    private int? _activeTransferConnectionId;
    private List<RemoteConnection> _allConnections = new();
    private RemoteConnection? _selectedConnection;
    private string _searchText = string.Empty;
    private ConnectionFilterMode _currentFilterMode = ConnectionFilterMode.All;
    private string? _selectedGroupName;

    public ObservableCollection<RemoteConnection> Connections { get; } = new();
    public ObservableCollection<string> GroupNames { get; } = new();
    public ObservableCollection<TransferTaskInfo> TransferTasks => _transferService.AllTasks;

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
            UpdateFavoriteButtonState();
            
            if (_isFileTransferMode)
            {
                if (value?.Id == _fileTransferConnectionId)
                {
                    _ = LoadRemoteFilesAsync();
                }
                else
                {
                    ExitFileTransferMode();
                }
            }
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
        _closeToTray = _themeService.LoadCloseToTray();
        
        // 初始化 UI 线程 Dispatcher
        TransferTaskInfo.SetDispatcher(Dispatcher);
        
        // 初始化日志文件路径
        var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskLink", "logs");
        Directory.CreateDirectory(logDir);
        _logFilePath = Path.Combine(logDir, $"desklink-{DateTime.Now:yyyyMMdd}.log");
        
        // 订阅传输服务日志
        _transferService.LogMessage += msg => Log(msg);
        _transferService.AllTasks.CollectionChanged += TransferTasks_CollectionChanged;

        LocalFileTree.FileDropped += LocalFileTree_FileDropped;
        RemoteFileTree.FileDropped += RemoteFileTree_FileDropped;
        RemoteFileTree.DirectoryExpandRequested += RemoteFileTree_DirectoryExpandRequested;
        RemoteFileTree.PathChanged += RemoteFileTree_PathChanged;
        
        LoadConnections();
        UpdateFavoriteButtonState();
        RefreshActiveTransferButton();
        
        var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        LocalFileTree.LoadDirectory(desktopPath);
        
        Log("应用程序已启动");
    }

    private void Log(string message)
    {
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var logLine = $"[{timestamp}] {message}";
        
        // 写入日志文件
        try
        {
            File.AppendAllText(_logFilePath, logLine + Environment.NewLine, System.Text.Encoding.UTF8);
        }
        catch { }
        
        // 显示在UI
        if (Dispatcher.CheckAccess())
        {
            LogTextBox.AppendText(logLine + Environment.NewLine);
            LogTextBox.ScrollToEnd();
        }
        else
        {
            Dispatcher.Invoke(() =>
            {
                LogTextBox.AppendText(logLine + Environment.NewLine);
                LogTextBox.ScrollToEnd();
            });
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closeToTray)
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
            return;
        }
        
        base.OnClosing(e);
    }

    private void UpdateFavoriteButtonState()
    {
        if (SelectedConnection is null || FavoriteIcon is null)
        {
            return;
        }

        FavoriteIcon.Text = SelectedConnection.IsFavorite ? "★" : "☆";
    }

    private async void ToggleViewButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isFileTransferMode || _fileTransferConnectionId != SelectedConnection?.Id)
        {
            await EnterFileTransferModeAsync();
        }
        else
        {
            ExitFileTransferMode();
            Log("切换到详情模式");
        }
    }

    private async System.Threading.Tasks.Task EnterFileTransferModeAsync()
    {
        if (SelectedConnection is null)
        {
            return;
        }

        _isFileTransferMode = true;
        _fileTransferConnectionId = SelectedConnection.Id;
        DetailPanel.Visibility = Visibility.Collapsed;
        FileTransferPanel.Visibility = Visibility.Visible;
        ToggleViewButton.Content = "返回详情";
        ViewModeLabel.Text = "文件传输模式";
        Log($"切换到文件传输模式: {SelectedConnection.Name}");
        await LoadRemoteFilesAsync();
    }

    private void ExitFileTransferMode()
    {
        _isFileTransferMode = false;
        _fileTransferConnectionId = null;
        DetailPanel.Visibility = Visibility.Visible;
        FileTransferPanel.Visibility = Visibility.Collapsed;
        ToggleViewButton.Content = "文件传输";
        ViewModeLabel.Text = "选中连接的详细信息";
    }

    private async System.Threading.Tasks.Task LoadRemoteFilesAsync()
    {
        if (SelectedConnection is null)
        {
            RemoteFileTree.RootNodes.Clear();
            RemoteFileTree.RootNodes.Add(new FileNode
            {
                Name = "请先选择一个连接",
                Icon = "ℹ",
                IsDirectory = false
            });
            Log("未选择连接，无法加载远程文件");
            return;
        }

        if (!SelectedConnection.HasSavedPassword)
        {
            RemoteFileTree.RootNodes.Clear();
            RemoteFileTree.RootNodes.Add(new FileNode
            {
                Name = "该连接没有保存密码，无法浏览远程文件",
                Icon = "⚠",
                IsDirectory = false
            });
            Log($"连接 {SelectedConnection.Name} 没有保存密码");
            return;
        }

        try
        {
            RemoteFileTree.RootNodes.Clear();
            RemoteFileTree.RootNodes.Add(new FileNode
            {
                Name = "正在连接远程主机...",
                Icon = "⏳",
                IsDirectory = false
            });

            Log($"正在连接到 {SelectedConnection.Host}...");
            var password = _passwordProtector.Unprotect(SelectedConnection.PasswordEncrypted);
            if (!await EnsureWinRmReadyAsync(SelectedConnection, password))
            {
                RemoteFileTree.RootNodes.Clear();
                RemoteFileTree.RootNodes.Add(new FileNode
                {
                    Name = "WinRM 未就绪，无法浏览远程文件",
                    Icon = "⚠",
                    IsDirectory = false
                });
                return;
            }

            var files = await _fileTransferService.ListRemoteDirectoryAsync(SelectedConnection, password, "C:\\");
            
            if (files.Count == 1 && files[0].Name.StartsWith("ERROR|"))
            {
                var errorMsg = files[0].Name.Substring(6);
                RemoteFileTree.RootNodes.Clear();
                RemoteFileTree.RootNodes.Add(new FileNode
                {
                    Name = $"连接失败: {errorMsg}",
                    Icon = "⚠",
                    IsDirectory = false
                });
                Log($"连接失败: {errorMsg}");
            }
            else
            {
                RemoteFileTree.LoadRemoteFiles(files, "C:\\");
                Log($"成功加载 {files.Count} 个远程文件/目录");
            }
        }
        catch (Exception ex)
        {
            RemoteFileTree.RootNodes.Clear();
            RemoteFileTree.RootNodes.Add(new FileNode
            {
                Name = $"加载失败: {ex.Message}",
                Icon = "⚠",
                IsDirectory = false
            });
            Log($"加载远程文件失败: {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task<bool> EnsureWinRmReadyAsync(RemoteConnection connection, string password)
    {
        try
        {
            var status = await _fileTransferService.CheckWinRmStatusAsync(connection);
            if (!status.NeedsPreparation)
            {
                return true;
            }

            if (!status.IsTrusted)
            {
                var message = $"文件传输需要将目标主机加入本机 TrustedHosts。\n\n" +
                    $"目标主机：{connection.Host}\n\n" +
                    "是否信任该主机？\n\n" +
                    "注意：此操作只修改本机 TrustedHosts，不会远程修改服务器配置。";

                var result = MessageBox.Show(message, "信任远程主机", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result != MessageBoxResult.Yes)
                {
                    Log($"用户取消加入 TrustedHosts: {connection.Host}");
                    return false;
                }

                Log($"开始加入 TrustedHosts: {connection.Host}");
                var preparation = await _fileTransferService.PrepareWinRmAsync(connection, password);
                if (!string.IsNullOrWhiteSpace(preparation.Message))
                {
                    Log(preparation.Message);
                }

                if (!preparation.IsReady)
                {
                    MessageBox.Show($"本机 TrustedHosts 配置失败，暂时无法浏览远程文件。\n\n{preparation.Message}", "信任配置失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }

            status = await _fileTransferService.CheckWinRmStatusAsync(connection);
            if (status.IsWsManAvailable)
            {
                Log($"WinRM 已就绪: {connection.Host}");
                return true;
            }

            Log($"目标主机 WinRM 无响应: {connection.Host}");
            var dialog = new WinRmInstructionDialog(connection.Host, status.Message)
            {
                Owner = this
            };
            dialog.ShowDialog();
            return false;
        }
        catch (Exception ex)
        {
            Log($"WinRM 检测或配置失败: {ex.Message}");
            MessageBox.Show($"WinRM 检测或配置失败：{ex.Message}", "WinRM 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async void RefreshRemote_Click(object sender, RoutedEventArgs e)
    {
        Log("刷新远程目录");
        await LoadRemoteFilesAsync();
    }

    private void OpenLocalFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择本地目录中的任意文件",
            ValidateNames = false,
            CheckFileExists = false,
            CheckPathExists = true,
            FileName = "选择文件夹"
        };

        if (dialog.ShowDialog(this) == true)
        {
            var dir = Path.GetDirectoryName(dialog.FileName);
            if (!string.IsNullOrEmpty(dir))
            {
                LocalFileTree.LoadDirectory(dir);
                Log($"打开本地目录: {dir}");
            }
        }
    }

    private void UploadSelected_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            MessageBox.Show("请先选择一个连接。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedNode = LocalFileTree.SelectedNode;
        if (selectedNode == null)
        {
            MessageBox.Show("请先在左侧选择要上传的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selectedNode.IsDirectory)
        {
            MessageBox.Show("暂不支持上传文件夹，请选择文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var items = new List<FileTransferItem>
        {
            new FileTransferItem
            {
                LocalPath = selectedNode.FullPath,
                RemotePath = CombineRemotePath(GetUploadTargetDirectory(), selectedNode.Name),
                Direction = TransferDirection.Upload,
                FileSize = selectedNode.Size
            }
        };

        Log($"开始上传: {selectedNode.Name}");
        var error = _transferService.StartTransfer(SelectedConnection, items);
        if (error != null)
        {
            MessageBox.Show(error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"上传失败: {error}");
        }
        else
        {
            Log($"上传任务已添加: {selectedNode.Name}");
        }
    }

    private void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            MessageBox.Show("请先选择一个连接。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedNode = RemoteFileTree.SelectedNode;
        if (selectedNode == null)
        {
            MessageBox.Show("请先在右侧选择要下载的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selectedNode.IsDirectory)
        {
            MessageBox.Show("暂不支持下载文件夹，请选择文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var downloadPath = LocalFileTree.RootPath;
        if (string.IsNullOrWhiteSpace(downloadPath))
        {
            downloadPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        }

        var items = new List<FileTransferItem>
        {
            new FileTransferItem
            {
                LocalPath = Path.Combine(downloadPath, selectedNode.Name),
                RemotePath = selectedNode.FullPath,
                Direction = TransferDirection.Download,
                FileSize = selectedNode.Size
            }
        };

        Log($"开始下载: {selectedNode.Name}");
        var error = _transferService.StartTransfer(SelectedConnection, items);
        if (error != null)
        {
            MessageBox.Show(error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"下载失败: {error}");
        }
        else
        {
            Log($"下载任务已添加: {selectedNode.Name}");
        }
    }

    private void CancelAllTransfers_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _transferService.CancelAll();
            Log("已取消所有传输任务");
        }
        catch (Exception ex)
        {
            Log($"取消所有传输任务失败: {ex.Message}");
            MessageBox.Show(this, $"取消所有传输任务失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PauseTransferTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TransferTaskInfo task)
        {
            return;
        }

        _transferService.PauseTask(task);
    }

    private async void ResumeTransferTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TransferTaskInfo task)
        {
            return;
        }

        var error = await _transferService.ResumeTaskAsync(task);
        if (!string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(this, error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"继续传输失败: {error}");
            return;
        }

        Log($"继续传输: {task.FileName}");
    }

    private async void RestartTransferTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TransferTaskInfo task)
        {
            return;
        }

        var error = await _transferService.RestartTaskAsync(task);
        if (!string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(this, error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"重传失败: {error}");
            return;
        }

        Log($"开始重传: {task.FileName}");
    }

    private async void ClearBreakpointTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TransferTaskInfo task)
        {
            return;
        }

        var error = await _transferService.ClearBreakpointAsync(task);
        if (!string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(this, error, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"清理断点失败: {error}");
            return;
        }

        Log($"已清理断点: {task.FileName}");
    }

    private async void CancelTransferTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TransferTaskInfo task)
        {
            return;
        }

        var error = await _transferService.ClearBreakpointAsync(task);
        if (!string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(this, error, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Log($"取消传输失败: {error}");
            return;
        }

        _transferService.AllTasks.Remove(task);
        Log($"已取消并移除传输任务: {task.FileName}");
    }

    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        var completed = _transferService.AllTasks
            .Where(t => t.Status == TransferStatus.Completed || t.Status == TransferStatus.Failed || t.Status == TransferStatus.Cancelled || t.Status == TransferStatus.Conflict)
            .ToList();
        
        foreach (var task in completed)
        {
            _transferService.AllTasks.Remove(task);
        }
        Log($"已清空 {completed.Count} 个已完成任务");
    }

    private void LocalFileTree_FileDropped(object? sender, FileTransferEventArgs e)
    {
        if (!e.SourceIsRemote || e.TargetIsRemote)
        {
            return;
        }

        if (SelectedConnection is null || e.Node.IsDirectory) return;

        var downloadPath = LocalFileTree.RootPath;
        if (string.IsNullOrWhiteSpace(downloadPath))
        {
            downloadPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        }

        var items = new List<FileTransferItem>
        {
            new FileTransferItem
            {
                LocalPath = Path.Combine(downloadPath, e.Node.Name),
                RemotePath = e.Node.FullPath,
                Direction = TransferDirection.Download,
                FileSize = e.Node.Size
            }
        };

        Log($"拖拽下载: {e.Node.Name}");
        var error = _transferService.StartTransfer(SelectedConnection, items);
        if (error != null)
        {
            MessageBox.Show(error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RemoteFileTree_FileDropped(object? sender, FileTransferEventArgs e)
    {
        if (e.SourceIsRemote || !e.TargetIsRemote)
        {
            return;
        }

        if (SelectedConnection is null || e.Node.IsDirectory) return;

        var items = new List<FileTransferItem>
        {
            new FileTransferItem
            {
                LocalPath = e.Node.FullPath,
                RemotePath = CombineRemotePath(GetUploadTargetDirectory(e.TargetPath), e.Node.Name),
                Direction = TransferDirection.Upload,
                FileSize = e.Node.Size
            }
        };

        Log($"拖拽上传: {e.Node.Name}");
        var error = _transferService.StartTransfer(SelectedConnection, items);
        if (error != null)
        {
            MessageBox.Show(error, "传输失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string GetUploadTargetDirectory(string? preferredTargetPath = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredTargetPath))
        {
            return preferredTargetPath;
        }

        var selectedRemoteNode = RemoteFileTree.SelectedNode;
        if (selectedRemoteNode is { IsDirectory: true } && !string.IsNullOrWhiteSpace(selectedRemoteNode.FullPath))
        {
            return selectedRemoteNode.FullPath;
        }

        if (!string.IsNullOrWhiteSpace(RemoteFileTree.CurrentPath) && RemoteFileTree.CurrentPath != "远程文件")
        {
            return RemoteFileTree.CurrentPath;
        }

        return "C:\\";
    }

    private static string CombineRemotePath(string directory, string fileName)
    {
        directory = string.IsNullOrWhiteSpace(directory) ? "C:\\" : directory.Trim();
        return directory.TrimEnd('\\') + "\\" + fileName;
    }

    private async void RemoteFileTree_DirectoryExpandRequested(object? sender, DirectoryExpandEventArgs e)
    {
        if (SelectedConnection is null || !SelectedConnection.HasSavedPassword)
        {
            return;
        }

        try
        {
            Log($"加载远程子目录: {e.Node.FullPath}");
            var password = _passwordProtector.Unprotect(SelectedConnection.PasswordEncrypted);
            var files = await _fileTransferService.ListRemoteDirectoryAsync(SelectedConnection, password, e.Node.FullPath);
            
            if (files.Count == 1 && files[0].Name.StartsWith("ERROR|"))
            {
                Log($"加载远程子目录失败: {files[0].Name.Substring(6)}");
            }
            else
            {
                RemoteFileTree.AddRemoteFilesToNode(e.Node, files);
                Log($"成功加载 {files.Count} 个远程子项");
            }
        }
        catch (Exception ex)
        {
            Log($"加载远程子目录异常: {ex.Message}");
        }
    }

    private async void RemoteFileTree_PathChanged(object? sender, PathChangedEventArgs e)
    {
        if (SelectedConnection is null || !SelectedConnection.HasSavedPassword)
        {
            return;
        }

        try
        {
            Log($"跳转到远程目录: {e.NewPath}");
            var password = _passwordProtector.Unprotect(SelectedConnection.PasswordEncrypted);
            var files = await _fileTransferService.ListRemoteDirectoryAsync(SelectedConnection, password, e.NewPath);
            
            if (files.Count == 1 && files[0].Name.StartsWith("ERROR|"))
            {
                Log($"跳转失败: {files[0].Name.Substring(6)}");
                MessageBox.Show($"无法访问目录: {files[0].Name.Substring(6)}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                RemoteFileTree.LoadRemoteFiles(files, e.NewPath);
                Log($"成功加载 {files.Count} 个远程文件/目录");
            }
        }
        catch (Exception ex)
        {
            Log($"跳转远程目录异常: {ex.Message}");
            MessageBox.Show($"跳转失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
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
        RefreshActiveTransferButton();
    }

    private void TransferTasks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (TransferTaskInfo task in e.NewItems)
            {
                task.PropertyChanged += TransferTaskInfo_PropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (TransferTaskInfo task in e.OldItems)
            {
                task.PropertyChanged -= TransferTaskInfo_PropertyChanged;
            }
        }

        RefreshActiveTransferButton();
    }

    private void TransferTaskInfo_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TransferTaskInfo.Status) or nameof(TransferTaskInfo.ConnectionName))
        {
            RefreshActiveTransferButton();
        }
    }

    private void RefreshActiveTransferButton()
    {
        if (ActiveTransferButton is null)
        {
            return;
        }

        var activeTask = _transferService.AllTasks
            .Where(t => t.IsInProgress)
            .OrderBy(t => t.StartTime ?? DateTime.MaxValue)
            .FirstOrDefault();

        if (activeTask is null)
        {
            _activeTransferConnectionId = null;
            ActiveTransferButton.Visibility = Visibility.Collapsed;
            ActiveTransferButton.Content = null;
            return;
        }

        _activeTransferConnectionId = activeTask.ConnectionId;
        ActiveTransferButton.Content = $"进入传输：{activeTask.ConnectionName}";
        ActiveTransferButton.Visibility = Visibility.Visible;
    }

    private async void ActiveTransferButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTransferConnectionId is null)
        {
            return;
        }

        var targetConnection = Connections.FirstOrDefault(x => x.Id == _activeTransferConnectionId.Value)
            ?? _allConnections.FirstOrDefault(x => x.Id == _activeTransferConnectionId.Value);
        if (targetConnection is null)
        {
            return;
        }

        SelectedConnection = targetConnection;
        await EnterFileTransferModeAsync();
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

    private void GroupListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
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
        var dialog = new SettingsDialog(_currentTheme, _closeToTray) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _currentTheme = dialog.SelectedTheme;
        _closeToTray = dialog.CloseToTray;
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

    private void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        SelectedConnection.IsFavorite = !SelectedConnection.IsFavorite;
        _repository.Save(SelectedConnection);
        LoadConnections();
        UpdateFavoriteButtonState();
    }

    private void CopyConfigButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        var config = $"连接名称：{SelectedConnection.Name}\n" +
                     $"主机：{SelectedConnection.Host}\n" +
                     $"端口：{SelectedConnection.Port}\n" +
                     $"用户名：{SelectedConnection.UserName}\n" +
                     $"分组：{SelectedConnection.GroupName}\n" +
                     $"标签：{SelectedConnection.Tags}";

        Clipboard.SetText(config);
        MessageBox.Show("配置已复制到剪贴板。", "复制成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void DetailNameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveDetailField();
    }

    private void DetailRemarkTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveDetailField();
    }

    private void SaveDetailField()
    {
        if (SelectedConnection is null)
        {
            return;
        }

        _repository.Save(SelectedConnection);
        LoadConnections();
    }

    private void DeleteConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedConnection is null)
        {
            return;
        }

        var result = MessageBox.Show(
            $"确认删除连接'{SelectedConnection.Name}'吗？此操作只会删除 DeskLink 中保存的记录。",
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
