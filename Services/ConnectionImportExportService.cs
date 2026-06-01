using DeskTool.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DeskTool.Services;

public sealed class ConnectionImportExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public void Export(string filePath, IEnumerable<RemoteConnection> connections)
    {
        var exportItems = connections.Select(x => new ExportConnectionItem
        {
            Name = x.Name,
            Host = x.Host,
            Port = x.Port,
            UserName = x.UserName,
            GroupName = x.GroupName,
            Tags = x.Tags,
            Remark = x.Remark,
            IsFavorite = x.IsFavorite,
            HasSavedPassword = x.HasSavedPassword,
            LastConnectedAt = x.LastConnectedAt,
            ConnectCount = x.ConnectCount
        }).ToList();

        var json = JsonSerializer.Serialize(exportItems, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public IReadOnlyList<RemoteConnection> Import(string filePath)
    {
        var json = File.ReadAllText(filePath);
        var items = JsonSerializer.Deserialize<List<ExportConnectionItem>>(json, JsonOptions) ?? new List<ExportConnectionItem>();

        return items
            .Where(x => !string.IsNullOrWhiteSpace(x.Host))
            .Select(x => new RemoteConnection
            {
                Name = string.IsNullOrWhiteSpace(x.Name) ? x.Host : x.Name,
                Host = x.Host.Trim(),
                Port = x.Port <= 0 ? 3389 : x.Port,
                UserName = string.IsNullOrWhiteSpace(x.UserName) ? "Administrator" : x.UserName.Trim(),
                GroupName = x.GroupName?.Trim() ?? string.Empty,
                Tags = x.Tags?.Trim() ?? string.Empty,
                Remark = x.Remark?.Trim() ?? "从 JSON 导入。",
                IsFavorite = x.IsFavorite,
                HasSavedPassword = false,
                LastConnectedAt = x.LastConnectedAt,
                ConnectCount = Math.Max(0, x.ConnectCount)
            })
            .ToList();
    }

    private sealed class ExportConnectionItem
    {
        public string Name { get; set; } = string.Empty;

        public string Host { get; set; } = string.Empty;

        public int Port { get; set; }

        public string UserName { get; set; } = string.Empty;

        public string GroupName { get; set; } = string.Empty;

        public string Tags { get; set; } = string.Empty;

        public string Remark { get; set; } = string.Empty;

        public bool IsFavorite { get; set; }

        public bool HasSavedPassword { get; set; }

        public System.DateTime? LastConnectedAt { get; set; }

        public int ConnectCount { get; set; }
    }
}
