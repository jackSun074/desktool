using DeskTool.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeskTool.Services;

public sealed class FileTransferService : IDisposable
{
    private const int UploadChunkSize = 262144;
    private const int DownloadChunkSize = 65536;

    public async Task<WinRmStatus> CheckWinRmStatusAsync(RemoteConnection connection)
    {
        var script = BuildCheckWinRmStatusScript(connection.Host);
        var output = await RunPowerShellAsync(script);
        return WinRmStatus.Parse(output);
    }

    public async Task<WinRmPreparationResult> PrepareWinRmAsync(RemoteConnection connection, string password)
    {
        var script = BuildPrepareWinRmScript(connection.Host, connection.UserName, password);
        var output = await RunPowerShellAsync(script);
        return WinRmPreparationResult.Parse(output);
    }

    public async Task<List<RemoteFileInfo>> ListRemoteDirectoryAsync(RemoteConnection connection, string password, string remotePath)
    {
        var script = BuildListDirectoryScript(connection.Host, connection.UserName, password, remotePath);
        var output = await RunPowerShellAsync(script);

        var result = new List<RemoteFileInfo>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return result;
        }

        if (output.StartsWith("ERROR|", StringComparison.Ordinal))
        {
            result.Add(new RemoteFileInfo
            {
                Name = output,
                IsDirectory = false,
                Size = 0
            });
            return result;
        }

        foreach (var line in output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('|');
            if (parts.Length < 4)
            {
                continue;
            }

            var fileName = parts[0].Trim();
            if (string.IsNullOrEmpty(fileName))
            {
                continue;
            }

            result.Add(new RemoteFileInfo
            {
                Name = fileName,
                IsDirectory = parts[1].Trim() == "1",
                Size = long.TryParse(parts[2].Trim(), out var size) ? size : 0,
                LastModified = DateTime.TryParse(parts[3].Trim(), out var dt) ? dt : DateTime.MinValue,
                FullPath = remotePath.TrimEnd('\\') + "\\" + fileName
            });
        }

        return result;
    }

    public async Task<bool> TestConnectionAsync(string host, string userName, string password)
    {
        var script = BuildTestConnectionScript(host, userName, password);
        var output = await RunPowerShellAsync(script);
        return output.Trim() == "SUCCESS";
    }

    public async Task<RemoteFileMetadata> GetRemoteFileMetadataAsync(RemoteConnection connection, string password, string remotePath, CancellationToken cancellationToken = default)
    {
        var script = BuildRemoteMetadataScript(connection.Host, connection.UserName, password, remotePath);
        var output = await RunPowerShellAsync(script, cancellationToken);
        ThrowIfPowerShellError(output);
        return RemoteFileMetadata.Parse(output, remotePath);
    }

    public async Task DeleteRemoteFileAsync(RemoteConnection connection, string password, string remotePath, CancellationToken cancellationToken = default)
    {
        var script = BuildDeleteRemoteFileScript(connection.Host, connection.UserName, password, remotePath);
        var output = await RunPowerShellAsync(script, cancellationToken);
        ThrowIfPowerShellError(output);
    }

    public async Task RenameRemoteFileAsync(RemoteConnection connection, string password, string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken = default)
    {
        var script = BuildRenameRemoteFileScript(connection.Host, connection.UserName, password, sourcePath, targetPath, overwrite);
        var output = await RunPowerShellAsync(script, cancellationToken);
        ThrowIfPowerShellError(output);
    }

    public async Task UploadFileAsync(RemoteConnection connection, string password, string localPath, string remoteTempPath, long resumeOffset, IProgress<long> progress, CancellationToken cancellationToken = default)
    {
        var fileInfo = new FileInfo(localPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException($"本地文件不存在: {localPath}");
        }

        var script = BuildUploadScript(connection.Host, connection.UserName, password, localPath, remoteTempPath, resumeOffset);
        var output = await RunPowerShellAsync(script, cancellationToken, line =>
        {
            if (line.StartsWith("PROGRESS|", StringComparison.Ordinal) && long.TryParse(line[9..], out var bytesTransferred))
            {
                progress.Report(bytesTransferred);
            }
        });
        ThrowIfPowerShellError(output);
        progress.Report(fileInfo.Length);
    }

    public async Task DownloadFileAsync(RemoteConnection connection, string password, string remotePath, string localTempPath, long resumeOffset, IProgress<long> progress, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(localTempPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (resumeOffset == 0 && File.Exists(localTempPath))
        {
            File.Delete(localTempPath);
        }

        var script = BuildDownloadScript(connection.Host, connection.UserName, password, remotePath, resumeOffset);
        using var outputStream = new FileStream(localTempPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        var output = await RunPowerShellAsync(script, cancellationToken, line =>
        {
            if (line.StartsWith("CHUNK|", StringComparison.Ordinal))
            {
                var bytes = Convert.FromBase64String(line[6..]);
                outputStream.Write(bytes, 0, bytes.Length);
            }
            else if (line.StartsWith("PROGRESS|", StringComparison.Ordinal) && long.TryParse(line[9..], out var bytesTransferred))
            {
                progress.Report(bytesTransferred);
            }
        });

        outputStream.Flush();
        ThrowIfPowerShellError(output);
    }

    private string BuildTestConnectionScript(string host, string userName, string password)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            "  Remove-PSSession $session\n" +
            "  Write-Output 'SUCCESS'\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "}";
    }

    private string BuildCheckWinRmStatusScript(string host)
    {
        var escapedHost = EscapeSingleQuotes(host);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            "$trustedValue = (Get-Item -Path WSMan:\\localhost\\Client\\TrustedHosts).Value\n" +
            "$trustedItems = @()\n" +
            "if (-not [string]::IsNullOrWhiteSpace($trustedValue)) { $trustedItems = $trustedValue.Split(',') | ForEach-Object { $_.Trim() } }\n" +
            $"$isTrusted = $trustedItems -contains '{escapedHost}' -or $trustedItems -contains '*'\n" +
            "$wsmanAvailable = $false\n" +
            "$wsmanError = ''\n" +
            "try {\n" +
            $"  Test-WSMan -ComputerName '{escapedHost}' -ErrorAction Stop | Out-Null\n" +
            "  $wsmanAvailable = $true\n" +
            "} catch {\n" +
            "  $wsmanError = $_.Exception.Message\n" +
            "}\n" +
            "Write-Output \"TRUSTED|$isTrusted\"\n" +
            "Write-Output \"WSMAN|$wsmanAvailable\"\n" +
            "if ($wsmanError) { Write-Output \"MESSAGE|$wsmanError\" }\n";
    }

    private string BuildPrepareWinRmScript(string host, string userName, string password)
    {
        var escapedHost = EscapeSingleQuotes(host);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            "$messages = New-Object System.Collections.Generic.List[string]\n" +
            "try {\n" +
            "  $trustedPath = 'WSMan:\\localhost\\Client\\TrustedHosts'\n" +
            "  $trustedValue = (Get-Item -Path $trustedPath).Value\n" +
            "  $trustedItems = @()\n" +
            "  if (-not [string]::IsNullOrWhiteSpace($trustedValue)) { $trustedItems = $trustedValue.Split(',') | ForEach-Object { $_.Trim() } }\n" +
            $"  if (($trustedItems -notcontains '{escapedHost}') -and ($trustedItems -notcontains '*')) {{\n" +
            $"    $newTrustedValue = if ([string]::IsNullOrWhiteSpace($trustedValue)) {{ '{escapedHost}' }} else {{ $trustedValue + ',{escapedHost}' }}\n" +
            "    Set-Item -Path $trustedPath -Value $newTrustedValue -Force\n" +
            $"    $messages.Add('已将 {escapedHost} 加入本机 TrustedHosts')\n" +
            "  } else {\n" +
            $"    $messages.Add('{escapedHost} 已在本机 TrustedHosts 中')\n" +
            "  }\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|写入本机 TrustedHosts 失败，请以管理员身份运行 DeskLink。$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}\n" +
            "Write-Output 'READY|true'\n" +
            "foreach ($message in $messages) { Write-Output \"MESSAGE|$message\" }\n";
    }

    private string BuildListDirectoryScript(string host, string userName, string password, string remotePath)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedPath = EscapeSingleQuotes(remotePath);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            "  $items = Invoke-Command -Session $session -ScriptBlock {\n" +
            $"    Get-ChildItem -Path '{escapedPath}' -Force -ErrorAction SilentlyContinue | ForEach-Object {{\n" +
            "      $size = if ($_.PSIsContainer) { 0 } else { $_.Length }\n" +
            "      \"$($_.Name)|$([int]$_.PSIsContainer)|$size|$($_.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))\"\n" +
            "    }\n" +
            "  }\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  if ($items) { $items -join \"`n\" } else { Write-Output '' }\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "}";
    }

    private string BuildRemoteMetadataScript(string host, string userName, string password, string remotePath)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedPath = EscapeSingleQuotes(remotePath);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            $"  $item = Invoke-Command -Session $session -ScriptBlock {{ param($path) if (Test-Path -LiteralPath $path -PathType Leaf) {{ Get-Item -LiteralPath $path | Select-Object FullName, Length, LastWriteTimeUtc }} else {{ $null }} }} -ArgumentList '{escapedPath}'\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  if ($null -eq $item) {\n" +
            "    Write-Output 'EXISTS|false'\n" +
            "  } else {\n" +
            "    Write-Output 'EXISTS|true'\n" +
            "    Write-Output \"SIZE|$($item.Length)\"\n" +
            "    Write-Output \"LASTWRITE|$($item.LastWriteTimeUtc.ToString('O'))\"\n" +
            "  }\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}";
    }

    private string BuildDeleteRemoteFileScript(string host, string userName, string password, string remotePath)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedPath = EscapeSingleQuotes(remotePath);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            $"  Invoke-Command -Session $session -ScriptBlock {{ param($path) if (Test-Path -LiteralPath $path -PathType Leaf) {{ Remove-Item -LiteralPath $path -Force }} }} -ArgumentList '{escapedPath}'\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  Write-Output 'SUCCESS'\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}";
    }

    private string BuildRenameRemoteFileScript(string host, string userName, string password, string sourcePath, string targetPath, bool overwrite)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedSource = EscapeSingleQuotes(sourcePath);
        var escapedTarget = EscapeSingleQuotes(targetPath);
        var overwriteFlag = overwrite ? "$true" : "$false";

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            $"  Invoke-Command -Session $session -ScriptBlock {{ param($source, $target, $overwrite) if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {{ throw '源文件不存在。' }} if ($overwrite -and (Test-Path -LiteralPath $target -PathType Leaf)) {{ Remove-Item -LiteralPath $target -Force }} Move-Item -LiteralPath $source -Destination $target -Force }} -ArgumentList '{escapedSource}', '{escapedTarget}', {overwriteFlag}\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  Write-Output 'SUCCESS'\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}";
    }

    private string BuildUploadScript(string host, string userName, string password, string localPath, string remoteTempPath, long resumeOffset)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedLocal = EscapeSingleQuotes(localPath);
        var escapedRemote = EscapeSingleQuotes(remoteTempPath);
        var escapedRemoteDir = EscapeSingleQuotes(Path.GetDirectoryName(remoteTempPath) ?? string.Empty);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            $"$resumeOffset = {resumeOffset}L\n" +
            $"$bufferSize = {UploadChunkSize}\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            $"  Invoke-Command -Session $session -ScriptBlock {{ param($dir, $path, $offset) if (-not [string]::IsNullOrWhiteSpace($dir) -and -not (Test-Path -LiteralPath $dir)) {{ New-Item -Path $dir -ItemType Directory -Force | Out-Null }} if ($offset -eq 0 -and (Test-Path -LiteralPath $path -PathType Leaf)) {{ Remove-Item -LiteralPath $path -Force }} }} -ArgumentList '{escapedRemoteDir}', '{escapedRemote}', $resumeOffset\n" +
            $"  $inputStream = [System.IO.File]::OpenRead('{escapedLocal}')\n" +
            "  $buffer = New-Object byte[] $bufferSize\n" +
            "  $total = $resumeOffset\n" +
            "  try {\n" +
            "    $inputStream.Seek($resumeOffset, [System.IO.SeekOrigin]::Begin) | Out-Null\n" +
            "    while (($read = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {\n" +
            "      $chunk = New-Object byte[] $read\n" +
            "      [Array]::Copy($buffer, 0, $chunk, 0, $read)\n" +
            $"      Invoke-Command -Session $session -ArgumentList '{escapedRemote}', $chunk -ScriptBlock {{ param($path, [byte[]]$bytes) $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write); try {{ $stream.Write($bytes, 0, $bytes.Length) }} finally {{ $stream.Dispose() }} }}\n" +
            "      $total += $read\n" +
            "      Write-Output \"PROGRESS|$total\"\n" +
            "    }\n" +
            "  } finally {\n" +
            "    $inputStream.Dispose()\n" +
            "  }\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  Write-Output 'SUCCESS'\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}";
    }

    private string BuildDownloadScript(string host, string userName, string password, string remotePath, long resumeOffset)
    {
        var escapedHost = EscapeSingleQuotes(host);
        var escapedUser = EscapeSingleQuotes(userName);
        var escapedPass = EscapeSingleQuotes(password);
        var escapedRemote = EscapeSingleQuotes(remotePath);

        return GetPowerShellEncodingPrefix() +
            "$ErrorActionPreference = 'Stop'\n" +
            $"$sec = ConvertTo-SecureString '{escapedPass}' -AsPlainText -Force\n" +
            $"$cred = New-Object System.Management.Automation.PSCredential('{escapedUser}', $sec)\n" +
            $"$resumeOffset = {resumeOffset}L\n" +
            $"$chunkSize = {DownloadChunkSize}\n" +
            "try {\n" +
            $"  $session = New-PSSession -ComputerName '{escapedHost}' -Credential $cred -ErrorAction Stop\n" +
            $"  Invoke-Command -Session $session -ArgumentList '{escapedRemote}', $resumeOffset, $chunkSize -ScriptBlock {{\n" +
            "    param($path, [long]$offset, [int]$chunkSize)\n" +
            "    $stream = [System.IO.File]::OpenRead($path)\n" +
            "    try {\n" +
            "      $stream.Seek($offset, [System.IO.SeekOrigin]::Begin) | Out-Null\n" +
            "      $buffer = New-Object byte[] $chunkSize\n" +
            "      $total = $offset\n" +
            "      while (($read = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {\n" +
            "        $chunk = New-Object byte[] $read\n" +
            "        [Array]::Copy($buffer, 0, $chunk, 0, $read)\n" +
            "        $base64 = [Convert]::ToBase64String($chunk)\n" +
            "        Write-Output \"CHUNK|$base64\"\n" +
            "        $total += $read\n" +
            "        Write-Output \"PROGRESS|$total\"\n" +
            "      }\n" +
            "    } finally {\n" +
            "      $stream.Dispose()\n" +
            "    }\n" +
            "  }\n" +
            "  Remove-PSSession $session -ErrorAction SilentlyContinue\n" +
            "  Write-Output 'SUCCESS'\n" +
            "} catch {\n" +
            "  Write-Output \"ERROR|$($_.Exception.Message)\"\n" +
            "  exit 1\n" +
            "}";
    }

    private async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken = default, Action<string>? outputLineReceived = null)
    {
        var tcs = new TaskCompletionSource<string>();
        var outputBuffer = new StringBuilder();
        var errorBuffer = new StringBuilder();

        var tempFile = Path.GetTempFileName() + ".ps1";
        try
        {
            File.WriteAllText(tempFile, script, Encoding.UTF8);

            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tempFile}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = new Process { StartInfo = startInfo };

            process.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null)
                {
                    return;
                }

                outputLineReceived?.Invoke(e.Data);
                if (!e.Data.StartsWith("PROGRESS|", StringComparison.Ordinal)
                    && !e.Data.StartsWith("CHUNK|", StringComparison.Ordinal))
                {
                    outputBuffer.AppendLine(e.Data);
                }
            };

            process.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null)
                {
                    errorBuffer.AppendLine(e.Data);
                }
            };

            process.Exited += (s, e) =>
            {
                var output = outputBuffer.ToString().Trim();
                var errors = errorBuffer.ToString().Trim();

                if (process.ExitCode == 0)
                {
                    tcs.TrySetResult(output);
                }
                else if (output.StartsWith("ERROR|", StringComparison.Ordinal))
                {
                    tcs.TrySetResult(output);
                }
                else
                {
                    tcs.TrySetException(new InvalidOperationException(
                        $"PowerShell 执行失败 (ExitCode={process.ExitCode}): {(string.IsNullOrEmpty(errors) ? output : errors)}"));
                }
            };

            process.EnableRaisingEvents = true;

            using (cancellationToken.Register(() =>
            {
                try { process.Kill(); } catch { }
                tcs.TrySetCanceled(cancellationToken);
            }))
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                return await tcs.Task;
            }
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    private static string EscapeSingleQuotes(string value)
    {
        return value?.Replace("'", "''") ?? string.Empty;
    }

    private static string GetPowerShellEncodingPrefix()
    {
        return "$OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n";
    }

    private static void ThrowIfPowerShellError(string output)
    {
        if (output.StartsWith("ERROR|", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(output[6..]);
        }
    }

    public void Dispose()
    {
    }
}

public sealed class RemoteFileMetadata
{
    public bool Exists { get; init; }
    public string FullPath { get; init; } = string.Empty;
    public long Size { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }

    public static RemoteFileMetadata Parse(string output, string fullPath)
    {
        var exists = false;
        long size = 0;
        var lastWriteTimeUtc = DateTime.MinValue;

        foreach (var line in output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("EXISTS|", StringComparison.Ordinal))
            {
                exists = bool.TryParse(line[7..], out var parsedExists) && parsedExists;
            }
            else if (line.StartsWith("SIZE|", StringComparison.Ordinal))
            {
                long.TryParse(line[5..], out size);
            }
            else if (line.StartsWith("LASTWRITE|", StringComparison.Ordinal))
            {
                DateTime.TryParse(line[10..], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out lastWriteTimeUtc);
            }
        }

        return new RemoteFileMetadata
        {
            Exists = exists,
            FullPath = fullPath,
            Size = size,
            LastWriteTimeUtc = lastWriteTimeUtc
        };
    }
}

public sealed class WinRmStatus
{
    public bool IsTrusted { get; init; }
    public bool IsWsManAvailable { get; init; }
    public string Message { get; init; } = string.Empty;
    public bool NeedsPreparation => !IsTrusted || !IsWsManAvailable;

    public static WinRmStatus Parse(string output)
    {
        var status = new WinRmStatusBuilder();
        foreach (var line in output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("TRUSTED|", StringComparison.Ordinal))
            {
                status.IsTrusted = bool.TryParse(line[8..], out var value) && value;
            }
            else if (line.StartsWith("WSMAN|", StringComparison.Ordinal))
            {
                status.IsWsManAvailable = bool.TryParse(line[6..], out var value) && value;
            }
            else if (line.StartsWith("MESSAGE|", StringComparison.Ordinal))
            {
                status.Messages.Add(line[8..]);
            }
        }

        return new WinRmStatus
        {
            IsTrusted = status.IsTrusted,
            IsWsManAvailable = status.IsWsManAvailable,
            Message = string.Join(Environment.NewLine, status.Messages)
        };
    }

    private sealed class WinRmStatusBuilder
    {
        public bool IsTrusted { get; set; }
        public bool IsWsManAvailable { get; set; }
        public List<string> Messages { get; } = new();
    }
}

public sealed class WinRmPreparationResult
{
    public bool IsReady { get; init; }
    public string Message { get; init; } = string.Empty;

    public static WinRmPreparationResult Parse(string output)
    {
        var isReady = false;
        var messages = new List<string>();
        foreach (var line in output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("ERROR|", StringComparison.Ordinal))
            {
                messages.Add(line[6..]);
            }
            else if (line.StartsWith("READY|", StringComparison.Ordinal))
            {
                isReady = bool.TryParse(line[6..], out var value) && value;
            }
            else if (line.StartsWith("MESSAGE|", StringComparison.Ordinal))
            {
                messages.Add(line[8..]);
            }
        }

        return new WinRmPreparationResult
        {
            IsReady = isReady,
            Message = string.Join(Environment.NewLine, messages)
        };
    }
}
