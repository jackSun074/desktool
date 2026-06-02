using DeskTool.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DeskTool.Views;

public partial class FileTreeBrowser : UserControl
{
    private Point _startPoint;
    private bool _isDragging;
    private FileNode? _draggedItem;
    private string _currentPath = string.Empty;

    public static readonly DependencyProperty RootPathProperty =
        DependencyProperty.Register(nameof(RootPath), typeof(string), typeof(FileTreeBrowser),
            new PropertyMetadata(string.Empty, OnRootPathChanged));

    public static readonly DependencyProperty IsRemoteProperty =
        DependencyProperty.Register(nameof(IsRemote), typeof(bool), typeof(FileTreeBrowser),
            new PropertyMetadata(false));

    public static readonly DependencyProperty BrowserTitleProperty =
        DependencyProperty.Register(nameof(BrowserTitle), typeof(string), typeof(FileTreeBrowser),
            new PropertyMetadata("文件浏览器"));

    public string RootPath
    {
        get => (string)GetValue(RootPathProperty);
        set => SetValue(RootPathProperty, value);
    }

    public bool IsRemote
    {
        get => (bool)GetValue(IsRemoteProperty);
        set => SetValue(IsRemoteProperty, value);
    }

    public string BrowserTitle
    {
        get => (string)GetValue(BrowserTitleProperty);
        set => SetValue(BrowserTitleProperty, value);
    }

    public ObservableCollection<FileNode> RootNodes { get; } = new();

    public FileNode? SelectedNode => FileTree.SelectedItem as FileNode;
    public string CurrentPath => _currentPath;

    public event EventHandler<FileTransferEventArgs>? FileDropped;
    public event EventHandler<DirectoryExpandEventArgs>? DirectoryExpandRequested;
    public event EventHandler<PathChangedEventArgs>? PathChanged;

    public FileTreeBrowser()
    {
        InitializeComponent();
        FileTree.ItemsSource = RootNodes;
        FileTree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(OnTreeViewItemExpanded));
    }

    private void PathTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateToPath(PathTextBox.Text);
            e.Handled = true;
        }
    }

    private void PathTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        // 失去焦点时恢复当前路径显示
        PathTextBox.Text = _currentPath;
    }

    private void GoButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToPath(PathTextBox.Text);
    }

    private void NavigateToPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        path = path.Trim();
        
        if (IsRemote)
        {
            // 远程路径跳转
            _currentPath = path;
            PathTextBox.Text = path;
            PathChanged?.Invoke(this, new PathChangedEventArgs(path));
        }
        else
        {
            // 本地路径跳转
            if (Directory.Exists(path))
            {
                _currentPath = path;
                PathTextBox.Text = path;
                LoadDirectory(path);
            }
            else
            {
                MessageBox.Show($"目录不存在: {path}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                PathTextBox.Text = _currentPath;
            }
        }
    }

    private static void OnRootPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FileTreeBrowser browser)
        {
            browser.LoadDirectory(e.NewValue as string ?? string.Empty);
        }
    }

    private void OnTreeViewItemExpanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem item && item.DataContext is FileNode node)
        {
            // 检查是否是首次展开（只有占位符子节点）
            if (node.IsDirectory && node.Children.Count > 0 && node.Children[0].Name == "加载中...")
            {
                node.Children.Clear();
                
                if (IsRemote)
                {
                    DirectoryExpandRequested?.Invoke(this, new DirectoryExpandEventArgs(node));
                }
                else
                {
                    LoadSubDirectories(node);
                }
            }
        }
    }

    private void LoadSubDirectories(FileNode parentNode)
    {
        try
        {
            var dirInfo = new DirectoryInfo(parentNode.FullPath);
            if (!dirInfo.Exists) return;

            foreach (var dir in dirInfo.GetDirectories().OrderBy(d => d.Name))
            {
                var node = new FileNode
                {
                    Name = dir.Name,
                    FullPath = dir.FullName,
                    IsDirectory = true,
                    Icon = "📁",
                    LastModified = dir.LastWriteTime
                };

                // 为所有目录添加占位符，展开时再实际加载
                node.Children.Add(new FileNode { Name = "加载中...", Icon = "⏳" });
                parentNode.Children.Add(node);
            }

            foreach (var file in dirInfo.GetFiles().OrderBy(f => f.Name))
            {
                parentNode.Children.Add(new FileNode
                {
                    Name = file.Name,
                    FullPath = file.FullName,
                    IsDirectory = false,
                    Size = file.Length,
                    SizeText = FormatSize(file.Length),
                    Icon = GetFileIcon(file.Extension),
                    LastModified = file.LastWriteTime
                });
            }
        }
        catch { }
    }

    public void LoadDirectory(string path)
    {
        RootNodes.Clear();
        
        if (string.IsNullOrWhiteSpace(path))
        {
            _currentPath = IsRemote ? "远程文件" : "本地文件";
            PathTextBox.Text = _currentPath;
            return;
        }

        _currentPath = path;
        PathTextBox.Text = path;

        try
        {
            if (IsRemote)
            {
                LoadRemoteDirectory(path);
            }
            else
            {
                LoadLocalDirectory(path);
            }
        }
        catch (Exception ex)
        {
            RootNodes.Add(new FileNode
            {
                Name = $"加载失败: {ex.Message}",
                Icon = "⚠",
                IsDirectory = false
            });
        }
    }

    private void LoadLocalDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;

        var dirInfo = new DirectoryInfo(path);
        
        foreach (var dir in dirInfo.GetDirectories().OrderBy(d => d.Name))
        {
            var node = new FileNode
            {
                Name = dir.Name,
                FullPath = dir.FullName,
                IsDirectory = true,
                Icon = "📁",
                LastModified = dir.LastWriteTime
            };
            
            // 为所有目录添加占位符，展开时再实际加载
            node.Children.Add(new FileNode { Name = "加载中...", Icon = "⏳" });
            RootNodes.Add(node);
        }

        foreach (var file in dirInfo.GetFiles().OrderBy(f => f.Name))
        {
            RootNodes.Add(new FileNode
            {
                Name = file.Name,
                FullPath = file.FullName,
                IsDirectory = false,
                Size = file.Length,
                SizeText = FormatSize(file.Length),
                Icon = GetFileIcon(file.Extension),
                LastModified = file.LastWriteTime
            });
        }
    }

    private void LoadRemoteDirectory(string path)
    {
        _currentPath = path;
        PathTextBox.Text = path;
    }

    public void LoadRemoteFiles(List<RemoteFileInfo> files, string basePath)
    {
        RootNodes.Clear();
        _currentPath = basePath;
        PathTextBox.Text = basePath;

        foreach (var dir in files.Where(f => f.IsDirectory).OrderBy(f => f.Name))
        {
            var node = new FileNode
            {
                Name = dir.Name,
                FullPath = dir.FullPath,
                IsDirectory = true,
                Icon = "📁",
                LastModified = dir.LastModified
            };
            node.Children.Add(new FileNode { Name = "加载中...", Icon = "⏳" });
            RootNodes.Add(node);
        }

        foreach (var file in files.Where(f => !f.IsDirectory).OrderBy(f => f.Name))
        {
            RootNodes.Add(new FileNode
            {
                Name = file.Name,
                FullPath = file.FullPath,
                IsDirectory = false,
                Size = file.Size,
                SizeText = file.SizeText,
                Icon = GetFileIcon(Path.GetExtension(file.Name)),
                LastModified = file.LastModified
            });
        }
    }

    public void AddRemoteFilesToNode(FileNode parentNode, List<RemoteFileInfo> files)
    {
        foreach (var dir in files.Where(f => f.IsDirectory).OrderBy(f => f.Name))
        {
            var node = new FileNode
            {
                Name = dir.Name,
                FullPath = dir.FullPath,
                IsDirectory = true,
                Icon = "📁",
                LastModified = dir.LastModified
            };
            node.Children.Add(new FileNode { Name = "加载中...", Icon = "⏳" });
            parentNode.Children.Add(node);
        }

        foreach (var file in files.Where(f => !f.IsDirectory).OrderBy(f => f.Name))
        {
            parentNode.Children.Add(new FileNode
            {
                Name = file.Name,
                FullPath = file.FullPath,
                IsDirectory = false,
                Size = file.Size,
                SizeText = file.SizeText,
                Icon = GetFileIcon(Path.GetExtension(file.Name)),
                LastModified = file.LastModified
            });
        }
    }

    private void FileTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(null);
        _draggedItem = GetFileNodeAtPoint(e);
    }

    private void FileTree_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDragging || _draggedItem == null)
            return;

        var pos = e.GetPosition(null);
        var diff = _startPoint - pos;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            _isDragging = true;
            try
            {
                var data = new DataObject();
                data.SetData("DeskTool.FilePath", _draggedItem.FullPath);
                data.SetData("DeskTool.FileName", _draggedItem.Name);
                data.SetData("DeskTool.FileSize", _draggedItem.Size.ToString());
                data.SetData("DeskTool.IsDirectory", _draggedItem.IsDirectory.ToString());
                data.SetData("DeskTool.SourceIsRemote", IsRemote.ToString());
                DragDrop.DoDragDrop(FileTree, data, DragDropEffects.Copy);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"拖拽文件失败: {ex.Message}", "文件传输", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isDragging = false;
                _draggedItem = null;
            }
        }
    }

    private void FileTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;

        try
        {
            if (e.Data.GetDataPresent("DeskTool.FilePath") && e.Data.GetDataPresent("DeskTool.SourceIsRemote"))
            {
                if (TryReadBool(e.Data.GetData("DeskTool.SourceIsRemote"), out var sourceIsRemote) && sourceIsRemote != IsRemote)
                {
                    e.Effects = DragDropEffects.Copy;
                }
            }
        }
        catch
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void FileTree_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (TryCreateDroppedNode(e.Data, out var node, out var sourceIsRemote) && sourceIsRemote != IsRemote)
            {
                var targetNode = GetFileNodeAtPoint(e);
                var targetPath = targetNode is { IsDirectory: true } ? targetNode.FullPath : _currentPath;
                FileDropped?.Invoke(this, new FileTransferEventArgs(node, sourceIsRemote, IsRemote, targetPath));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"拖拽文件失败: {ex.Message}", "文件传输", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            e.Handled = true;
        }
    }

    private FileNode? GetFileNodeAtPoint(MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null)
        {
            if (element is TreeViewItem item)
            {
                return item.DataContext as FileNode;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private FileNode? GetFileNodeAtPoint(DragEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null)
        {
            if (element is TreeViewItem item)
            {
                return item.DataContext as FileNode;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private static bool TryCreateDroppedNode(IDataObject data, out FileNode node, out bool sourceIsRemote)
    {
        node = new FileNode();
        sourceIsRemote = false;

        if (!data.GetDataPresent("DeskTool.FilePath") || !data.GetDataPresent("DeskTool.FileName") || !data.GetDataPresent("DeskTool.SourceIsRemote"))
        {
            return false;
        }

        if (!TryReadBool(data.GetData("DeskTool.SourceIsRemote"), out sourceIsRemote))
        {
            return false;
        }

        var fullPath = data.GetData("DeskTool.FilePath")?.ToString() ?? string.Empty;
        var name = data.GetData("DeskTool.FileName")?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        TryReadBool(data.GetData("DeskTool.IsDirectory"), out var isDirectory);
        long.TryParse(data.GetData("DeskTool.FileSize")?.ToString(), out var size);

        node = new FileNode
        {
            Name = name,
            FullPath = fullPath,
            IsDirectory = isDirectory,
            Size = size,
            SizeText = FormatSize(size),
            Icon = isDirectory ? "📁" : GetFileIcon(Path.GetExtension(name))
        };
        return true;
    }

    private static bool TryReadBool(object? value, out bool result)
    {
        return bool.TryParse(value?.ToString(), out result);
    }

    private static string GetFileIcon(string extension)
    {
        return extension?.ToLower() switch
        {
            ".txt" or ".log" or ".md" => "📄",
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" => "🖼",
            ".mp3" or ".wav" or ".flac" => "🎵",
            ".mp4" or ".avi" or ".mkv" => "🎬",
            ".zip" or ".rar" or ".7z" or ".tar" => "📦",
            ".exe" or ".msi" => "⚙",
            ".doc" or ".docx" or ".pdf" => "📋",
            ".xls" or ".xlsx" => "📊",
            ".ppt" or ".pptx" => "📽",
            ".cs" or ".js" or ".py" or ".java" => "💻",
            ".json" or ".xml" or ".yaml" => "📝",
            _ => "📄"
        };
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:N1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):N1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):N1} GB";
    }
}

public class FileNode
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public string SizeText { get; set; } = string.Empty;
    public string Icon { get; set; } = "📄";
    public DateTime LastModified { get; set; }
    public ObservableCollection<FileNode> Children { get; set; } = new();
}

public class FileTransferEventArgs : EventArgs
{
    public FileNode Node { get; }
    public bool SourceIsRemote { get; }
    public bool TargetIsRemote { get; }
    public string TargetPath { get; }

    public FileTransferEventArgs(FileNode node, bool sourceIsRemote, bool targetIsRemote, string targetPath)
    {
        Node = node;
        SourceIsRemote = sourceIsRemote;
        TargetIsRemote = targetIsRemote;
        TargetPath = targetPath;
    }
}

public class DirectoryExpandEventArgs : EventArgs
{
    public FileNode Node { get; }

    public DirectoryExpandEventArgs(FileNode node)
    {
        Node = node;
    }
}

public class PathChangedEventArgs : EventArgs
{
    public string NewPath { get; }

    public PathChangedEventArgs(string newPath)
    {
        NewPath = newPath;
    }
}
