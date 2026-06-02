using DeskTool.Models;
using DeskTool.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DeskTool.Views;

public partial class FileTransferDialog : Window
{
    private readonly RemoteConnection _connection;
    private readonly PasswordProtector _passwordProtector;
    private readonly FileTransferService _fileTransferService = new();
    private readonly ObservableCollection<TransferQueueItem> _transferQueue = new();
    private CancellationTokenSource? _cancellationTokenSource;
    private bool _isTransferring;

    public FileTransferDialog(RemoteConnection connection, PasswordProtector passwordProtector)
    {
        InitializeComponent();
        _connection = connection;
        _passwordProtector = passwordProtector;
        TransferQueueListBox.ItemsSource = _transferQueue;
        
        Title = $"文件传输 - {connection.Name} ({connection.Host})";
        
        UploadRadio.Checked += (s, e) => UpdateUIForDirection();
        DownloadRadio.Checked += (s, e) => UpdateUIForDirection();
        UpdateUIForDirection();
    }

    private void UpdateUIForDirection()
    {
        var isUpload = UploadRadio.IsChecked == true;
        LocalPathTextBox.IsReadOnly = isUpload;
        RemotePathTextBox.IsReadOnly = !isUpload;
    }

    private void BrowseLocalButton_Click(object sender, RoutedEventArgs e)
    {
        if (UploadRadio.IsChecked == true)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要上传的文件",
                Multiselect = true
            };

            if (dialog.ShowDialog(this) == true)
            {
                LocalPathTextBox.Text = string.Join(";", dialog.FileNames);
            }
        }
        else
        {
            var dialog = new SaveFileDialog
            {
                Title = "选择下载保存位置",
                FileName = "选择文件夹",
                ValidateNames = false,
                CheckFileExists = false,
                CheckPathExists = true
            };

            if (dialog.ShowDialog(this) == true)
            {
                LocalPathTextBox.Text = Path.GetDirectoryName(dialog.FileName);
            }
        }
    }

    private async void BrowseRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var password = GetPassword();
            if (string.IsNullOrEmpty(password))
            {
                MessageBox.Show(this, "该连接没有保存密码，无法浏览远程目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var remotePath = RemotePathTextBox.Text;
            if (string.IsNullOrWhiteSpace(remotePath))
            {
                remotePath = "C:\\";
            }

            var items = await _fileTransferService.ListRemoteDirectoryAsync(_connection, password, remotePath);
            
            var dialog = new RemoteBrowserDialog(items, remotePath) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                RemotePathTextBox.Text = dialog.SelectedPath;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法浏览远程目录：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AddToQueueButton_Click(object sender, RoutedEventArgs e)
    {
        var localPath = LocalPathTextBox.Text;
        var remotePath = RemotePathTextBox.Text;

        if (string.IsNullOrWhiteSpace(localPath) || string.IsNullOrWhiteSpace(remotePath))
        {
            MessageBox.Show(this, "请填写本地路径和远程路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var direction = UploadRadio.IsChecked == true ? TransferDirection.Upload : TransferDirection.Download;

        if (direction == TransferDirection.Upload)
        {
            var files = localPath.Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var file in files)
            {
                var fileInfo = new FileInfo(file);
                if (fileInfo.Exists)
                {
                    var remoteFilePath = Path.Combine(remotePath, fileInfo.Name).Replace('\\', '/');
                    _transferQueue.Add(new TransferQueueItem
                    {
                        LocalPath = file,
                        RemotePath = remoteFilePath,
                        Direction = direction,
                        FileSize = fileInfo.Length,
                        FileName = fileInfo.Name,
                        FileSizeText = FormatFileSize(fileInfo.Length)
                    });
                }
            }
        }
        else
        {
            if (Directory.Exists(localPath))
            {
                _transferQueue.Add(new TransferQueueItem
                {
                    LocalPath = Path.Combine(localPath, Path.GetFileName(remotePath)),
                    RemotePath = remotePath,
                    Direction = direction,
                    FileSize = 0,
                    FileName = Path.GetFileName(remotePath),
                    FileSizeText = "未知"
                });
            }
        }

        LocalPathTextBox.Text = string.Empty;
        RemotePathTextBox.Text = string.Empty;
    }

    private void ClearQueueButton_Click(object sender, RoutedEventArgs e)
    {
        _transferQueue.Clear();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_transferQueue.Count == 0)
        {
            MessageBox.Show(this, "传输队列为空，请先添加文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_isTransferring) return;

        _isTransferring = true;
        _cancellationTokenSource = new CancellationTokenSource();
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = true;

        try
        {
            var password = GetPassword();
            if (string.IsNullOrEmpty(password))
            {
                MessageBox.Show(this, "该连接没有保存密码，无法进行文件传输。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var items = _transferQueue.Select(q => new FileTransferItem
            {
                LocalPath = q.LocalPath,
                RemotePath = q.RemotePath,
                Direction = q.Direction,
                FileSize = q.FileSize
            }).ToList();

            var totalItems = items.Count;
            var completedItems = 0;

            foreach (var item in items)
            {
                if (_cancellationTokenSource.Token.IsCancellationRequested)
                    break;

                completedItems++;
                var progress = new Progress<long>(bytes =>
                {
                    UpdateProgress(new FileTransferProgress
                    {
                        CurrentFileName = item.FileName,
                        BytesTransferred = bytes,
                        TotalBytes = item.FileSize,
                        FilesCompleted = completedItems - 1,
                        TotalFiles = totalItems,
                        StatusText = $"正在传输: {item.FileName}",
                        SpeedText = ""
                    });
                });

                try
                {
                    if (item.Direction == TransferDirection.Upload)
                    {
                        await _fileTransferService.UploadFileAsync(_connection, password, item.LocalPath, item.RemotePath, 0, progress, _cancellationTokenSource.Token);
                    }
                    else
                    {
                        await _fileTransferService.DownloadFileAsync(_connection, password, item.RemotePath, item.LocalPath, 0, progress, _cancellationTokenSource.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"传输 {item.FileName} 失败：{ex.Message}", "传输错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            UpdateProgress(new FileTransferProgress
            {
                StatusText = "传输完成",
                FilesCompleted = completedItems,
                TotalFiles = totalItems,
                BytesTransferred = items.Sum(i => i.FileSize),
                TotalBytes = items.Sum(i => i.FileSize)
            });

            MessageBox.Show(this, "文件传输完成！", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
            _transferQueue.Clear();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "传输已取消";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"传输失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isTransferring = false;
            StartButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTransferring)
        {
            _cancellationTokenSource?.Cancel();
        }
        else
        {
            DialogResult = false;
        }
    }

    private void UpdateProgress(FileTransferProgress progress)
    {
        Dispatcher.Invoke(() =>
        {
            StatusText.Text = progress.StatusText;
            ProgressBar.Value = progress.PercentComplete;
            SpeedText.Text = progress.SpeedText;
            ProgressText.Text = $"{FormatFileSize(progress.BytesTransferred)} / {FormatFileSize(progress.TotalBytes)}";
            OverallProgressText.Text = $"文件进度：{progress.FilesCompleted}/{progress.TotalFiles}";
        });
    }

    private string? GetPassword()
    {
        if (!_connection.HasSavedPassword) return null;
        try
        {
            return _passwordProtector.Unprotect(_connection.PasswordEncrypted);
        }
        catch
        {
            return null;
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:N1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):N1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):N1} GB";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isTransferring)
        {
            var result = MessageBox.Show(this, "正在传输文件，确定要关闭吗？", "确认关闭", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _cancellationTokenSource?.Cancel();
        }
        base.OnClosing(e);
    }
}

public class TransferQueueItem
{
    public string LocalPath { get; set; } = string.Empty;
    public string RemotePath { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public long FileSize { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FileSizeText { get; set; } = string.Empty;
}

public class RemoteBrowserDialog : Window
{
    public string SelectedPath { get; private set; } = string.Empty;

    public RemoteBrowserDialog(List<RemoteFileInfo> items, string currentPath)
    {
        Title = "浏览远程目录";
        Width = 500;
        Height = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("AppBackgroundBrush");
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("TextBrush");

        var grid = new Grid();
        grid.Margin = new Thickness(16);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pathBlock = new TextBlock
        {
            Text = $"当前路径：{currentPath}",
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(pathBlock, 0);

        var listBox = new ListBox
        {
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };

        foreach (var item in items.Where(x => x.IsDirectory))
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
            panel.Children.Add(new TextBlock { Text = "📁", Margin = new Thickness(0, 0, 8, 0) });
            panel.Children.Add(new TextBlock { Text = item.Name });
            listBox.Items.Add(panel);
        }

        listBox.MouseDoubleClick += (s, e) =>
        {
            if (listBox.SelectedIndex >= 0)
            {
                var selectedDir = items.Where(x => x.IsDirectory).ElementAtOrDefault(listBox.SelectedIndex);
                if (selectedDir != null)
                {
                    SelectedPath = selectedDir.FullPath;
                    DialogResult = true;
                }
            }
        };

        Grid.SetRow(listBox, 1);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var selectButton = new Button
        {
            Content = "选择当前目录",
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(12, 4, 12, 4)
        };
        selectButton.Click += (s, e) =>
        {
            SelectedPath = currentPath;
            DialogResult = true;
        };

        var cancelButton = new Button
        {
            Content = "取消",
            Padding = new Thickness(12, 4, 12, 4)
        };
        cancelButton.Click += (s, e) => DialogResult = false;

        buttonPanel.Children.Add(selectButton);
        buttonPanel.Children.Add(cancelButton);
        Grid.SetRow(buttonPanel, 2);

        grid.Children.Add(pathBlock);
        grid.Children.Add(listBox);
        grid.Children.Add(buttonPanel);

        Content = grid;
    }
}
