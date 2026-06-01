using System;

namespace DeskTool.Models;

public sealed class RemoteConnection
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 3389;

    public string UserName { get; set; } = string.Empty;

    public string PasswordEncrypted { get; set; } = string.Empty;

    public string GroupName { get; set; } = string.Empty;

    public string Tags { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }

    public bool HasSavedPassword { get; set; }

    public DateTime? LastConnectedAt { get; set; }

    public int ConnectCount { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public string HostComputerName { get; set; } = string.Empty;

    public string HostCpuName { get; set; } = string.Empty;

    public string HostCpuCores { get; set; } = string.Empty;

    public string HostLogicalProcessors { get; set; } = string.Empty;

    public string HostTotalMemory { get; set; } = string.Empty;

    public string HostOperatingSystem { get; set; } = string.Empty;

    public string LastConnectedText => LastConnectedAt?.ToString("yyyy-MM-dd HH:mm") ?? "尚未连接";

    public string Endpoint => $"{Host}:{Port}";

    public string Summary => string.IsNullOrWhiteSpace(Remark) ? "暂无备注" : Remark;

    public string PasswordStatusText => HasSavedPassword ? "已保存密码" : "未保存密码";

    public RemoteConnection Clone()
    {
        return (RemoteConnection)MemberwiseClone();
    }
}

public sealed class HostConfigurationSnapshot
{
    public string ComputerName { get; set; } = string.Empty;

    public string CpuName { get; set; } = string.Empty;

    public string CpuCores { get; set; } = string.Empty;

    public string LogicalProcessors { get; set; } = string.Empty;

    public string TotalMemory { get; set; } = string.Empty;

    public string OperatingSystem { get; set; } = string.Empty;
}
