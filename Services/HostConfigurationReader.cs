using DeskTool.Models;
using System;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DeskTool.Services;

public sealed class HostConfigurationReader
{
    public HostConfigurationSnapshot? TryRead(RemoteConnection connection, string plainTextPassword)
    {
        if (string.IsNullOrWhiteSpace(connection.Host)
            || string.IsNullOrWhiteSpace(connection.UserName)
            || string.IsNullOrWhiteSpace(plainTextPassword))
        {
            return null;
        }

        var script = BuildScript(connection.Host, connection.UserName, plainTextPassword);
        var output = RunPowerShell(script);
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HostConfigurationSnapshot>(output);
        }
        catch
        {
            return null;
        }
    }

    private static string RunPowerShell(string script)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command {Quote(script)}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return string.Empty;
        }

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : string.Empty;
    }

    private static string BuildScript(string host, string userName, string password)
    {
        return $@"
$OutputEncoding = [System.Text.Encoding]::UTF8;
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8;
$sec = ConvertTo-SecureString {Quote(password)} -AsPlainText -Force;
$cred = New-Object System.Management.Automation.PSCredential({Quote(userName)}, $sec);
try {{
  $cs = Get-CimInstance -ClassName Win32_ComputerSystem -ComputerName {Quote(host)} -Credential $cred -ErrorAction Stop;
  $cpu = Get-CimInstance -ClassName Win32_Processor -ComputerName {Quote(host)} -Credential $cred -ErrorAction Stop | Select-Object -First 1;
  $os = Get-CimInstance -ClassName Win32_OperatingSystem -ComputerName {Quote(host)} -Credential $cred -ErrorAction Stop;
  [pscustomobject]@{{
    ComputerName = $cs.Name;
    CpuName = $cpu.Name;
    CpuCores = [string]$cpu.NumberOfCores;
    LogicalProcessors = [string]$cpu.NumberOfLogicalProcessors;
    TotalMemory = ('{{0:N1}} GB' -f ($cs.TotalPhysicalMemory / 1GB));
    OperatingSystem = $os.Caption;
  }} | ConvertTo-Json -Compress;
}} catch {{
  '';
}}";
    }

    private static string Quote(string value)
    {
        return $"'" + value.Replace("'", "''") + "'";
    }
}
