using DeskTool.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DeskTool.Services;

public sealed class BackgroundTransferService : INotifyPropertyChanged
{
    private readonly FileTransferService _fileTransferService = new();
    private readonly PasswordProtector _passwordProtector = new();
    private readonly ConcurrentDictionary<string, TransferExecution> _activeExecutions = new();
    private readonly Dispatcher? _dispatcher;

    public ObservableCollection<TransferTaskInfo> AllTasks { get; } = new();
    public event Action<string>? LogMessage;
    public event PropertyChangedEventHandler? PropertyChanged;

    public BackgroundTransferService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public string? StartTransfer(RemoteConnection connection, IReadOnlyList<FileTransferItem> items)
    {
        var password = GetPassword(connection);
        if (string.IsNullOrEmpty(password))
        {
            return "该连接没有保存密码，无法进行文件传输";
        }

        foreach (var item in items)
        {
            var task = new TransferTaskInfo
            {
                SessionId = Guid.NewGuid().ToString("N"),
                ConnectionId = connection.Id,
                ConnectionName = connection.Name,
                ConnectionSnapshot = connection.Clone(),
                FileName = item.FileName,
                LocalPath = item.LocalPath,
                RemotePath = item.RemotePath,
                LocalTempPath = item.Direction == TransferDirection.Download ? GetTempPath(item.LocalPath) : string.Empty,
                RemoteTempPath = item.Direction == TransferDirection.Upload ? GetTempPath(item.RemotePath) : string.Empty,
                Direction = item.Direction,
                TotalBytes = item.FileSize,
                Status = TransferStatus.Queued,
                StatusText = "等待开始"
            };

            RunOnDispatcher(() => AllTasks.Add(task));
            StartExecution(task, password, restartFromScratch: false);
        }

        return null;
    }

    public void PauseTask(TransferTaskInfo task)
    {
        if (!_activeExecutions.TryGetValue(task.SessionId, out var execution))
        {
            return;
        }

        execution.PauseRequested = true;
        task.StatusText = "正在暂停...";
        TryCancel(execution.CancellationTokenSource);
    }

    public async Task<string?> ResumeTaskAsync(TransferTaskInfo task)
    {
        if (task.Status != TransferStatus.Paused && task.Status != TransferStatus.Cancelled)
        {
            return null;
        }

        var password = GetPassword(task.ConnectionSnapshot);
        if (string.IsNullOrEmpty(password))
        {
            return "该连接没有保存密码，无法继续文件传输";
        }

        if (_activeExecutions.ContainsKey(task.SessionId))
        {
            return null;
        }

        await Task.Yield();
        StartExecution(task, password, restartFromScratch: false);
        return null;
    }

    public async Task<string?> RestartTaskAsync(TransferTaskInfo task)
    {
        var password = GetPassword(task.ConnectionSnapshot);
        if (string.IsNullOrEmpty(password))
        {
            return "该连接没有保存密码，无法重传文件";
        }

        await CleanupBreakpointCoreAsync(task, password);
        ResetTaskForRestart(task);
        StartExecution(task, password, restartFromScratch: true);
        return null;
    }

    public async Task<string?> ClearBreakpointAsync(TransferTaskInfo task)
    {
        var password = GetPassword(task.ConnectionSnapshot);
        if (string.IsNullOrEmpty(password))
        {
            return "该连接没有保存密码，无法清理断点文件";
        }

        await CleanupBreakpointCoreAsync(task, password);
        task.BytesTransferred = 0;
        task.ResumeOffset = 0;
        task.StatusText = "断点已清理";
        return null;
    }

    public void CancelAll()
    {
        foreach (var execution in _activeExecutions.Values.ToList())
        {
            execution.PauseRequested = false;
            TryCancel(execution.CancellationTokenSource);
        }
    }

    public List<TransferTaskInfo> GetTasksForConnection(int connectionId)
    {
        return AllTasks.Where(t => t.ConnectionId == connectionId).ToList();
    }

    public bool HasActiveTransfers(int connectionId)
    {
        return AllTasks.Any(t => t.ConnectionId == connectionId && t.IsInProgress);
    }

    private void StartExecution(TransferTaskInfo task, string password, bool restartFromScratch)
    {
        var execution = new TransferExecution
        {
            CancellationTokenSource = new CancellationTokenSource()
        };

        _activeExecutions[task.SessionId] = execution;
        _ = Task.Run(() => ExecuteTaskAsync(task, password, execution, restartFromScratch));
    }

    private async Task ExecuteTaskAsync(TransferTaskInfo task, string password, TransferExecution execution, bool restartFromScratch)
    {
        try
        {
            task.StartTime = DateTime.Now;
            task.Status = TransferStatus.Probing;
            task.Error = null;
            task.SpeedText = string.Empty;
            task.StatusText = "正在探测断点状态...";

            if (task.Direction == TransferDirection.Upload)
            {
                await ExecuteUploadAsync(task, password, execution.CancellationTokenSource.Token, restartFromScratch);
            }
            else
            {
                await ExecuteDownloadAsync(task, password, execution.CancellationTokenSource.Token, restartFromScratch);
            }
        }
        catch (OperationCanceledException)
        {
            ApplyInterruptedStatus(task, execution.PauseRequested);
        }
        catch (Exception ex)
        {
            SetFailed(task, ex.Message);
        }
        finally
        {
            _activeExecutions.TryRemove(task.SessionId, out _);
            execution.CancellationTokenSource.Dispose();
        }
    }

    private async Task ExecuteUploadAsync(TransferTaskInfo task, string password, CancellationToken cancellationToken, bool restartFromScratch)
    {
        var localInfo = new FileInfo(task.LocalPath);
        if (!localInfo.Exists)
        {
            throw new FileNotFoundException($"本地文件不存在: {task.LocalPath}");
        }

        if (restartFromScratch)
        {
            task.SourceLastWriteTime = DateTime.MinValue;
        }

        if (task.SourceLastWriteTime != DateTime.MinValue && task.SourceLastWriteTime != localInfo.LastWriteTimeUtc)
        {
            SetConflict(task, "本地源文件已变化，无法继续上传，请重传。");
            return;
        }

        task.SourceLastWriteTime = localInfo.LastWriteTimeUtc;
        task.TotalBytes = localInfo.Length;
        task.TargetLastWriteTime = DateTime.MinValue;

        Log($"上传探测: {task.FileName}");
        var remoteFinal = await _fileTransferService.GetRemoteFileMetadataAsync(task.ConnectionSnapshot, password, task.RemotePath, cancellationToken);
        var remoteTemp = await _fileTransferService.GetRemoteFileMetadataAsync(task.ConnectionSnapshot, password, task.RemoteTempPath, cancellationToken);

        if (remoteFinal.Exists && remoteFinal.Size == localInfo.Length && remoteFinal.LastWriteTimeUtc >= localInfo.LastWriteTimeUtc)
        {
            task.BytesTransferred = localInfo.Length;
            task.ResumeOffset = localInfo.Length;
            task.Status = TransferStatus.Completed;
            task.StatusText = "目标文件已存在，已视为完成";
            Log($"上传完成（已存在）: {task.FileName}");
            return;
        }

        if (remoteFinal.Exists && !remoteTemp.Exists)
        {
            SetConflict(task, "远端正式文件已存在且与当前任务不一致，请重传。");
            return;
        }

        if (remoteTemp.Exists && remoteTemp.Size > localInfo.Length)
        {
            SetConflict(task, "远端断点文件大于本地源文件，无法继续上传，请重传。");
            return;
        }

        if (remoteTemp.Exists && remoteTemp.Size == localInfo.Length)
        {
            await _fileTransferService.RenameRemoteFileAsync(task.ConnectionSnapshot, password, task.RemoteTempPath, task.RemotePath, overwrite: true, cancellationToken);
            task.BytesTransferred = localInfo.Length;
            task.ResumeOffset = localInfo.Length;
            task.Status = TransferStatus.Completed;
            task.StatusText = "上传已完成，断点文件已转正";
            Log($"上传收尾完成: {task.FileName}");
            return;
        }

        var resumeOffset = remoteTemp.Exists ? remoteTemp.Size : 0;
        task.ResumeOffset = resumeOffset;
        task.BytesTransferred = resumeOffset;
        task.Status = TransferStatus.Transferring;
        task.StatusText = resumeOffset > 0
            ? $"正在从 {TransferTaskInfo.FormatSize(resumeOffset)} 处继续上传"
            : "正在上传";
        Log(resumeOffset > 0
            ? $"继续上传: 从偏移 {resumeOffset} 开始 - {task.FileName}"
            : $"开始上传: {task.FileName}");

        await _fileTransferService.UploadFileAsync(
            task.ConnectionSnapshot,
            password,
            task.LocalPath,
            task.RemoteTempPath,
            resumeOffset,
            new Progress<long>(bytes => task.BytesTransferred = bytes),
            cancellationToken);

        var uploadedTemp = await _fileTransferService.GetRemoteFileMetadataAsync(task.ConnectionSnapshot, password, task.RemoteTempPath, cancellationToken);
        if (!uploadedTemp.Exists || uploadedTemp.Size != localInfo.Length)
        {
            SetFailed(task, "上传完成后远端断点文件大小校验失败。", false);
            return;
        }

        await _fileTransferService.RenameRemoteFileAsync(task.ConnectionSnapshot, password, task.RemoteTempPath, task.RemotePath, overwrite: true, cancellationToken);
        task.BytesTransferred = localInfo.Length;
        task.ResumeOffset = localInfo.Length;
        task.Status = TransferStatus.Completed;
        task.StatusText = "上传完成";
        task.SpeedText = string.Empty;
        Log($"上传完成: {task.FileName}");
    }

    private async Task ExecuteDownloadAsync(TransferTaskInfo task, string password, CancellationToken cancellationToken, bool restartFromScratch)
    {
        if (restartFromScratch)
        {
            task.SourceLastWriteTime = DateTime.MinValue;
        }

        Log($"下载探测: {task.FileName}");
        var remoteFinal = await _fileTransferService.GetRemoteFileMetadataAsync(task.ConnectionSnapshot, password, task.RemotePath, cancellationToken);
        if (!remoteFinal.Exists)
        {
            SetFailed(task, "远端文件不存在。", false);
            return;
        }

        if (task.SourceLastWriteTime != DateTime.MinValue && task.SourceLastWriteTime != remoteFinal.LastWriteTimeUtc)
        {
            SetConflict(task, "远端源文件已变化，无法继续下载，请重传。");
            return;
        }

        task.SourceLastWriteTime = remoteFinal.LastWriteTimeUtc;
        task.TotalBytes = remoteFinal.Size;
        task.TargetLastWriteTime = remoteFinal.LastWriteTimeUtc;

        var localFinal = new FileInfo(task.LocalPath);
        var localTemp = new FileInfo(task.LocalTempPath);

        if (localFinal.Exists && localFinal.Length == remoteFinal.Size && localFinal.LastWriteTimeUtc >= remoteFinal.LastWriteTimeUtc)
        {
            task.BytesTransferred = remoteFinal.Size;
            task.ResumeOffset = remoteFinal.Size;
            task.Status = TransferStatus.Completed;
            task.StatusText = "本地文件已存在，已视为完成";
            Log($"下载完成（已存在）: {task.FileName}");
            return;
        }

        if (localFinal.Exists && !localTemp.Exists)
        {
            SetConflict(task, "本地正式文件已存在且与远端文件不一致，请重传。");
            return;
        }

        if (localTemp.Exists && localTemp.Length > remoteFinal.Size)
        {
            SetConflict(task, "本地断点文件大于远端源文件，无法继续下载，请重传。");
            return;
        }

        if (localTemp.Exists && localTemp.Length == remoteFinal.Size)
        {
            FinalizeLocalTemp(task, remoteFinal.LastWriteTimeUtc, overwrite: true);
            task.BytesTransferred = remoteFinal.Size;
            task.ResumeOffset = remoteFinal.Size;
            task.Status = TransferStatus.Completed;
            task.StatusText = "下载已完成，断点文件已转正";
            Log($"下载收尾完成: {task.FileName}");
            return;
        }

        var resumeOffset = localTemp.Exists ? localTemp.Length : 0;
        task.ResumeOffset = resumeOffset;
        task.BytesTransferred = resumeOffset;
        task.Status = TransferStatus.Transferring;
        task.StatusText = resumeOffset > 0
            ? $"正在从 {TransferTaskInfo.FormatSize(resumeOffset)} 处继续下载"
            : "正在下载";
        Log(resumeOffset > 0
            ? $"继续下载: 从偏移 {resumeOffset} 开始 - {task.FileName}"
            : $"开始下载: {task.FileName}");

        await _fileTransferService.DownloadFileAsync(
            task.ConnectionSnapshot,
            password,
            task.RemotePath,
            task.LocalTempPath,
            resumeOffset,
            new Progress<long>(bytes => task.BytesTransferred = bytes),
            cancellationToken);

        var completedTemp = new FileInfo(task.LocalTempPath);
        if (!completedTemp.Exists || completedTemp.Length != remoteFinal.Size)
        {
            SetFailed(task, "下载完成后本地断点文件大小校验失败。", false);
            return;
        }

        FinalizeLocalTemp(task, remoteFinal.LastWriteTimeUtc, overwrite: true);
        task.BytesTransferred = remoteFinal.Size;
        task.ResumeOffset = remoteFinal.Size;
        task.Status = TransferStatus.Completed;
        task.StatusText = "下载完成";
        task.SpeedText = string.Empty;
        Log($"下载完成: {task.FileName}");
    }

    private async Task CleanupBreakpointCoreAsync(TransferTaskInfo task, string password)
    {
        if (task.Direction == TransferDirection.Upload)
        {
            if (!string.IsNullOrWhiteSpace(task.RemoteTempPath))
            {
                await _fileTransferService.DeleteRemoteFileAsync(task.ConnectionSnapshot, password, task.RemoteTempPath, CancellationToken.None);
            }
        }
        else if (!string.IsNullOrWhiteSpace(task.LocalTempPath) && File.Exists(task.LocalTempPath))
        {
            File.Delete(task.LocalTempPath);
        }
    }

    private static void FinalizeLocalTemp(TransferTaskInfo task, DateTime remoteLastWriteTimeUtc, bool overwrite)
    {
        var directory = Path.GetDirectoryName(task.LocalPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (overwrite && File.Exists(task.LocalPath))
        {
            File.Delete(task.LocalPath);
        }

        File.Move(task.LocalTempPath, task.LocalPath);
        File.SetLastWriteTimeUtc(task.LocalPath, remoteLastWriteTimeUtc);
    }

    private static string GetTempPath(string path)
    {
        return $"{path}.desklink.part";
    }

    private static void ResetTaskForRestart(TransferTaskInfo task)
    {
        task.BytesTransferred = 0;
        task.ResumeOffset = 0;
        task.Error = null;
        task.SpeedText = string.Empty;
        task.StatusText = "等待重传";
    }

    private void ApplyInterruptedStatus(TransferTaskInfo task, bool paused)
    {
        task.Status = paused ? TransferStatus.Paused : TransferStatus.Cancelled;
        task.StatusText = paused ? "已暂停，保留断点" : "已取消，保留断点";
        task.SpeedText = string.Empty;
        Log($"{(paused ? "已暂停" : "已取消")}: {task.FileName}");
    }

    private void SetConflict(TransferTaskInfo task, string message)
    {
        task.Status = TransferStatus.Conflict;
        task.Error = message;
        task.StatusText = message;
        task.SpeedText = string.Empty;
        Log($"传输冲突: {task.FileName} - {message}");
    }

    private void SetFailed(TransferTaskInfo task, string message, bool log = true)
    {
        task.Status = TransferStatus.Failed;
        task.Error = message;
        task.StatusText = message;
        task.SpeedText = string.Empty;
        if (log)
        {
            Log($"传输失败: {task.FileName} - {message}");
        }
    }

    private string? GetPassword(RemoteConnection connection)
    {
        if (!connection.HasSavedPassword)
        {
            return null;
        }

        try
        {
            return _passwordProtector.Unprotect(connection.PasswordEncrypted);
        }
        catch
        {
            return null;
        }
    }

    private static void TryCancel(CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            cancellationTokenSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Log(string message)
    {
        RunOnDispatcher(() => LogMessage?.Invoke(message));
    }

    private void RunOnDispatcher(Action action)
    {
        if (_dispatcher != null && !_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(action);
            return;
        }

        action();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

internal sealed class TransferExecution
{
    public CancellationTokenSource CancellationTokenSource { get; set; } = new();
    public bool PauseRequested { get; set; }
}

public enum TransferStatus
{
    Queued,
    Probing,
    Transferring,
    Paused,
    Completed,
    Conflict,
    Failed,
    Cancelled
}

public class TransferTaskInfo : INotifyPropertyChanged
{
    private TransferStatus _status;
    private long _bytesTransferred;
    private long _totalBytes;
    private string _speedText = string.Empty;
    private string _statusText = string.Empty;
    private string? _error;
    private long _resumeOffset;
    private static Dispatcher? _dispatcher;

    public static void SetDispatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public string SessionId { get; set; } = string.Empty;
    public int ConnectionId { get; set; }
    public string ConnectionName { get; set; } = string.Empty;
    public RemoteConnection ConnectionSnapshot { get; set; } = new();
    public string FileName { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public string RemotePath { get; set; } = string.Empty;
    public string LocalTempPath { get; set; } = string.Empty;
    public string RemoteTempPath { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime SourceLastWriteTime { get; set; }
    public DateTime TargetLastWriteTime { get; set; }

    public TransferStatus Status
    {
        get => _status;
        set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusIcon));
            OnPropertyChanged(nameof(IsInProgress));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            OnPropertyChanged(nameof(CanRestart));
            OnPropertyChanged(nameof(CanClearBreakpoint));
        }
    }

    public long BytesTransferred
    {
        get => _bytesTransferred;
        set
        {
            _bytesTransferred = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(SizeText));
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            _totalBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(SizeText));
        }
    }

    public long ResumeOffset
    {
        get => _resumeOffset;
        set
        {
            _resumeOffset = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResumeOffsetText));
        }
    }

    public string SpeedText
    {
        get => _speedText;
        set { _speedText = value; OnPropertyChanged(); }
    }

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public string? Error
    {
        get => _error;
        set { _error = value; OnPropertyChanged(); }
    }

    public double ProgressPercent => TotalBytes > 0 ? (double)BytesTransferred / TotalBytes * 100 : 0;
    public bool IsInProgress => Status == TransferStatus.Queued || Status == TransferStatus.Probing || Status == TransferStatus.Transferring;
    public bool CanPause => Status == TransferStatus.Queued || Status == TransferStatus.Probing || Status == TransferStatus.Transferring;
    public bool CanResume => Status == TransferStatus.Paused || Status == TransferStatus.Cancelled;
    public bool CanRestart => Status == TransferStatus.Conflict || Status == TransferStatus.Failed || Status == TransferStatus.Cancelled;
    public bool CanClearBreakpoint => Status == TransferStatus.Conflict || Status == TransferStatus.Failed || Status == TransferStatus.Cancelled || Status == TransferStatus.Paused;
    public string SizeText => $"{FormatSize(BytesTransferred)} / {FormatSize(TotalBytes)}";
    public string ResumeOffsetText => ResumeOffset > 0 ? $"断点：{FormatSize(ResumeOffset)}" : "断点：无";

    public string StatusIcon => Status switch
    {
        TransferStatus.Queued => "⏳",
        TransferStatus.Probing => "🔍",
        TransferStatus.Transferring => Direction == TransferDirection.Upload ? "⬆" : "⬇",
        TransferStatus.Paused => "⏸",
        TransferStatus.Completed => "✓",
        TransferStatus.Conflict => "⚠",
        TransferStatus.Failed => "✕",
        TransferStatus.Cancelled => "⊘",
        _ => string.Empty
    };

    public string DirectionText => Direction == TransferDirection.Upload ? "上传" : "下载";

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:N1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):N1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):N1} GB";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (_dispatcher != null && !_dispatcher.CheckAccess())
        {
            _dispatcher.Invoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)));
        }
        else
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
