using System;

namespace DeskTool.Models;

public enum TransferDirection
{
    Upload,
    Download
}

public class FileTransferItem
{
    public string LocalPath { get; set; } = string.Empty;
    public string RemotePath { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public long FileSize { get; set; }
    public string FileName => System.IO.Path.GetFileName(Direction == TransferDirection.Upload ? LocalPath : RemotePath);
}

public class FileTransferProgress
{
    public string CurrentFileName { get; set; } = string.Empty;
    public long BytesTransferred { get; set; }
    public long TotalBytes { get; set; }
    public int FilesCompleted { get; set; }
    public int TotalFiles { get; set; }
    public double PercentComplete => TotalBytes > 0 ? (double)BytesTransferred / TotalBytes * 100 : 0;
    public double OverallPercentComplete => TotalFiles > 0 ? (double)FilesCompleted / TotalFiles * 100 : 0;
    public string SpeedText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
}

public class RemoteFileInfo
{
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime LastModified { get; set; }
    public bool IsDirectory { get; set; }
    public string FullPath { get; set; } = string.Empty;
    public string SizeText
    {
        get
        {
            if (IsDirectory) return "<DIR>";
            if (Size < 1024) return $"{Size} B";
            if (Size < 1024 * 1024) return $"{Size / 1024.0:N1} KB";
            if (Size < 1024 * 1024 * 1024) return $"{Size / (1024.0 * 1024):N1} MB";
            return $"{Size / (1024.0 * 1024 * 1024):N1} GB";
        }
    }
}
