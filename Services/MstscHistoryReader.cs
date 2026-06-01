using DeskTool.Models;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeskTool.Services;

public sealed class MstscHistoryReader
{
    private const string DefaultPath = @"Software\Microsoft\Terminal Server Client\Default";
    private const string ServersPath = @"Software\Microsoft\Terminal Server Client\Servers";

    public IReadOnlyList<MstscHistoryEntry> Read()
    {
        var results = new Dictionary<string, MstscHistoryEntry>(StringComparer.OrdinalIgnoreCase);

        using var defaultKey = Registry.CurrentUser.OpenSubKey(DefaultPath);
        if (defaultKey is not null)
        {
            foreach (var name in defaultKey.GetValueNames().Where(x => x.StartsWith("MRU", StringComparison.OrdinalIgnoreCase)))
            {
                var host = defaultKey.GetValue(name)?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(host))
                {
                    continue;
                }

                var mruOrder = TryParseMru(name);
                if (!results.TryGetValue(host, out var item))
                {
                    item = new MstscHistoryEntry { Host = host, MruOrder = mruOrder };
                    results[host] = item;
                }
                else
                {
                    item.MruOrder = Math.Min(item.MruOrder, mruOrder);
                }
            }
        }

        using var serversKey = Registry.CurrentUser.OpenSubKey(ServersPath);
        if (serversKey is not null)
        {
            foreach (var hostName in serversKey.GetSubKeyNames())
            {
                using var hostKey = serversKey.OpenSubKey(hostName);
                if (hostKey is null)
                {
                    continue;
                }

                var userNameHint = hostKey.GetValue("UsernameHint")?.ToString()?.Trim() ?? string.Empty;
                if (!results.TryGetValue(hostName, out var item))
                {
                    item = new MstscHistoryEntry { Host = hostName, MruOrder = int.MaxValue };
                    results[hostName] = item;
                }

                item.UserNameHint = userNameHint;
            }
        }

        return results.Values
            .OrderBy(x => x.MruOrder)
            .ThenBy(x => x.Host, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int TryParseMru(string valueName)
    {
        return int.TryParse(valueName.Replace("MRU", string.Empty, StringComparison.OrdinalIgnoreCase), out var order)
            ? order
            : int.MaxValue;
    }
}
