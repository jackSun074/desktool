using DeskTool.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace DeskTool.Services;

public sealed class RemoteDesktopLauncher
{
    public void Launch(RemoteConnection connection, string? plainTextPassword)
    {
        if (connection is null)
        {
            throw new ArgumentNullException(nameof(connection));
        }

        var target = $"TERMSRV/{connection.Host}";
        if (!string.IsNullOrWhiteSpace(plainTextPassword))
        {
            RunProcess(
                "cmdkey.exe",
                $"/generic:{Quote(target)} /user:{Quote(connection.UserName)} /pass:{Quote(plainTextPassword)}");
        }

        var rdpFilePath = CreateTempRdpFile(connection);
        RunProcess("mstsc.exe", Quote(rdpFilePath));
    }

    private static string CreateTempRdpFile(RemoteConnection connection)
    {
        var directory = Path.Combine(Path.GetTempPath(), "DeskLink", "rdp");
        Directory.CreateDirectory(directory);

        var safeName = string.Join("_", connection.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "connection";
        }

        var filePath = Path.Combine(directory, $"{safeName}-{connection.Id}.rdp");
        var content = new StringBuilder()
            .AppendLine($"full address:s:{connection.Endpoint}")
            .AppendLine($"username:s:{connection.UserName}")
            .AppendLine("prompt for credentials:i:0")
            .AppendLine("administrative session:i:0")
            .AppendLine("screen mode id:i:2")
            .AppendLine("use multimon:i:0")
            .AppendLine("desktopwidth:i:1920")
            .AppendLine("desktopheight:i:1080")
            .AppendLine("session bpp:i:32")
            .AppendLine("compression:i:1")
            .AppendLine("keyboardhook:i:2")
            .AppendLine("audiocapturemode:i:0")
            .AppendLine("videoplaybackmode:i:1")
            .AppendLine("connection type:i:7")
            .AppendLine("networkautodetect:i:1")
            .AppendLine("bandwidthautodetect:i:1")
            .AppendLine("displayconnectionbar:i:1")
            .AppendLine("redirectclipboard:i:1")
            .AppendLine("redirectprinters:i:0")
            .AppendLine("redirectcomports:i:0")
            .AppendLine("redirectsmartcards:i:0")
            .AppendLine("redirectwebauthn:i:0")
            .AppendLine("redirectdrives:i:0")
            .AppendLine("redirectposdevices:i:0")
            .AppendLine("autoreconnection enabled:i:1")
            .AppendLine("authentication level:i:2")
            .AppendLine("enablecredsspsupport:i:1")
            .ToString();

        File.WriteAllText(filePath, content, Encoding.Unicode);
        return filePath;
    }

    private static void RunProcess(string fileName, string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException($"无法启动进程：{fileName}");
        }

        if (!fileName.EndsWith("mstsc.exe", StringComparison.OrdinalIgnoreCase))
        {
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"命令执行失败：{fileName}，退出码：{process.ExitCode}");
            }
        }
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"")}\"";
    }
}
