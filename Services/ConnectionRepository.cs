using DeskTool.Models;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DeskTool.Services;

public sealed class ConnectionRepository
{
    private readonly string _databasePath;
    private readonly string _connectionString;

    public ConnectionRepository()
    {
        var appDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLink");

        Directory.CreateDirectory(appDirectory);

        _databasePath = Path.Combine(appDirectory, "desktool.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();

        EnsureDatabase();
    }

    public string DatabasePath => _databasePath;

    public IReadOnlyList<RemoteConnection> GetAll()
    {
        var result = new List<RemoteConnection>();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                Id,
                Name,
                Host,
                Port,
                UserName,
                PasswordEncrypted,
                GroupName,
                Tags,
                Remark,
                IsFavorite,
                HasSavedPassword,
                LastConnectedAt,
                ConnectCount,
                HostComputerName,
                HostCpuName,
                HostCpuCores,
                HostLogicalProcessors,
                HostTotalMemory,
                HostOperatingSystem,
                CreatedAt,
                UpdatedAt
            FROM Connections
            ORDER BY IsFavorite DESC, LastConnectedAt DESC, Name COLLATE NOCASE ASC;
            """;

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new RemoteConnection
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Host = reader.GetString(2),
                Port = reader.GetInt32(3),
                UserName = reader.GetString(4),
                PasswordEncrypted = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                GroupName = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                Tags = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                Remark = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                IsFavorite = reader.GetInt32(9) == 1,
                HasSavedPassword = reader.GetInt32(10) == 1,
                LastConnectedAt = ParseNullableDateTime(reader, 11),
                ConnectCount = reader.GetInt32(12),
                HostComputerName = reader.IsDBNull(13) ? string.Empty : reader.GetString(13),
                HostCpuName = reader.IsDBNull(14) ? string.Empty : reader.GetString(14),
                HostCpuCores = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
                HostLogicalProcessors = reader.IsDBNull(16) ? string.Empty : reader.GetString(16),
                HostTotalMemory = reader.IsDBNull(17) ? string.Empty : reader.GetString(17),
                HostOperatingSystem = reader.IsDBNull(18) ? string.Empty : reader.GetString(18),
                CreatedAt = ParseRequiredDateTime(reader, 19),
                UpdatedAt = ParseRequiredDateTime(reader, 20)
            });
        }

        return result;
    }

    public RemoteConnection Save(RemoteConnection connection)
    {
        var now = DateTime.Now;
        connection.UpdatedAt = now;

        using var db = OpenConnection();
        using var command = db.CreateCommand();

        if (connection.Id == 0)
        {
            connection.CreatedAt = now;
            command.CommandText =
                """
                INSERT INTO Connections
                (
                    Name,
                    Host,
                    Port,
                    UserName,
                    PasswordEncrypted,
                    GroupName,
                    Tags,
                    Remark,
                    IsFavorite,
                    HasSavedPassword,
                    LastConnectedAt,
                    ConnectCount,
                    HostComputerName,
                    HostCpuName,
                    HostCpuCores,
                    HostLogicalProcessors,
                    HostTotalMemory,
                    HostOperatingSystem,
                    CreatedAt,
                    UpdatedAt
                )
                VALUES
                (
                    $name,
                    $host,
                    $port,
                    $userName,
                    $passwordEncrypted,
                    $groupName,
                    $tags,
                    $remark,
                    $isFavorite,
                    $hasSavedPassword,
                    $lastConnectedAt,
                    $connectCount,
                    $hostComputerName,
                    $hostCpuName,
                    $hostCpuCores,
                    $hostLogicalProcessors,
                    $hostTotalMemory,
                    $hostOperatingSystem,
                    $createdAt,
                    $updatedAt
                );
                SELECT last_insert_rowid();
                """;

            AddParameters(command, connection);
            connection.Id = Convert.ToInt32((long)command.ExecuteScalar()!);
            return connection;
        }

        command.CommandText =
            """
            UPDATE Connections
            SET
                Name = $name,
                Host = $host,
                Port = $port,
                UserName = $userName,
                PasswordEncrypted = $passwordEncrypted,
                GroupName = $groupName,
                Tags = $tags,
                Remark = $remark,
                IsFavorite = $isFavorite,
                HasSavedPassword = $hasSavedPassword,
                LastConnectedAt = $lastConnectedAt,
                ConnectCount = $connectCount,
                HostComputerName = $hostComputerName,
                HostCpuName = $hostCpuName,
                HostCpuCores = $hostCpuCores,
                HostLogicalProcessors = $hostLogicalProcessors,
                HostTotalMemory = $hostTotalMemory,
                HostOperatingSystem = $hostOperatingSystem,
                UpdatedAt = $updatedAt
            WHERE Id = $id;
            """;

        AddParameters(command, connection);
        command.Parameters.AddWithValue("$id", connection.Id);
        command.ExecuteNonQuery();
        return connection;
    }

    public void Delete(int id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Connections WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void DeleteAll()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Connections;";
        command.ExecuteNonQuery();
    }

    public bool ExistsByHost(string host)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Connections WHERE Host = $host;";
        command.Parameters.AddWithValue("$host", host);
        var count = Convert.ToInt32((long)command.ExecuteScalar()!);
        return count > 0;
    }

    public int ImportConnections(IEnumerable<RemoteConnection> connections, string importRemarkPrefix)
    {
        var importedCount = 0;
        foreach (var connection in connections.Where(x => !string.IsNullOrWhiteSpace(x.Host)))
        {
            if (ExistsByHost(connection.Host))
            {
                continue;
            }

            connection.Id = 0;
            connection.PasswordEncrypted = string.Empty;
            connection.HasSavedPassword = false;
            connection.Remark = string.IsNullOrWhiteSpace(connection.Remark)
                ? importRemarkPrefix
                : $"{importRemarkPrefix}{Environment.NewLine}{connection.Remark}";

            Save(connection);
            importedCount += 1;
        }

        return importedCount;
    }

    public int ImportMstscHistory(IEnumerable<MstscHistoryEntry> entries)
    {
        var importedCount = 0;
        foreach (var entry in entries.Where(x => !string.IsNullOrWhiteSpace(x.Host)))
        {
            if (ExistsByHost(entry.Host))
            {
                continue;
            }

            Save(new RemoteConnection
            {
                Name = entry.Host,
                Host = entry.Host,
                Port = 3389,
                UserName = string.IsNullOrWhiteSpace(entry.UserNameHint) ? "Administrator" : entry.UserNameHint,
                GroupName = "从 mstsc 导入",
                Tags = "mstsc历史导入",
                Remark = "从 Windows 远程桌面历史记录导入。密码无法从 mstsc 历史中恢复，需要在 DeskLink 中重新补录。",
                HasSavedPassword = false,
                IsFavorite = false,
                ConnectCount = 0
            });

            importedCount += 1;
        }

        return importedCount;
    }

    public IReadOnlyList<string> GetGroupNames()
    {
        var connectionGroups = GetAll()
            .Select(x => x.GroupName)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        var savedGroups = new List<string>();
        using (var connection = OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Name FROM AppGroups ORDER BY Name COLLATE NOCASE ASC;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                savedGroups.Add(reader.GetString(0));
            }
        }

        return connectionGroups
            .Concat(savedGroups)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void AddGroup(string groupName)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO AppGroups (Name, CreatedAt) VALUES ($name, $createdAt);";
        command.Parameters.AddWithValue("$name", groupName);
        command.Parameters.AddWithValue("$createdAt", DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public void RenameGroup(string oldGroupName, string newGroupName)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var groupCommand = connection.CreateCommand())
        {
            groupCommand.Transaction = transaction;
            groupCommand.CommandText = "UPDATE AppGroups SET Name = $newGroupName WHERE Name = $oldGroupName;";
            groupCommand.Parameters.AddWithValue("$oldGroupName", oldGroupName);
            groupCommand.Parameters.AddWithValue("$newGroupName", newGroupName);
            groupCommand.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE Connections
            SET GroupName = $newGroupName,
                UpdatedAt = $updatedAt
            WHERE GroupName = $oldGroupName;
            """;
        command.Parameters.AddWithValue("$oldGroupName", oldGroupName);
        command.Parameters.AddWithValue("$newGroupName", newGroupName);
        command.Parameters.AddWithValue("$updatedAt", DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void ClearGroup(string groupName)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var groupCommand = connection.CreateCommand())
        {
            groupCommand.Transaction = transaction;
            groupCommand.CommandText = "DELETE FROM AppGroups WHERE Name = $groupName;";
            groupCommand.Parameters.AddWithValue("$groupName", groupName);
            groupCommand.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE Connections
            SET GroupName = '',
                UpdatedAt = $updatedAt
            WHERE GroupName = $groupName;
            """;
        command.Parameters.AddWithValue("$groupName", groupName);
        command.Parameters.AddWithValue("$updatedAt", DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureDatabase()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS Connections
            (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Host TEXT NOT NULL,
                Port INTEGER NOT NULL,
                UserName TEXT NOT NULL,
                PasswordEncrypted TEXT NULL,
                GroupName TEXT NOT NULL DEFAULT '',
                Tags TEXT NOT NULL DEFAULT '',
                Remark TEXT NOT NULL DEFAULT '',
                IsFavorite INTEGER NOT NULL DEFAULT 0,
                HasSavedPassword INTEGER NOT NULL DEFAULT 0,
                LastConnectedAt TEXT NULL,
                ConnectCount INTEGER NOT NULL DEFAULT 0,
                HostComputerName TEXT NOT NULL DEFAULT '',
                HostCpuName TEXT NOT NULL DEFAULT '',
                HostCpuCores TEXT NOT NULL DEFAULT '',
                HostLogicalProcessors TEXT NOT NULL DEFAULT '',
                HostTotalMemory TEXT NOT NULL DEFAULT '',
                HostOperatingSystem TEXT NOT NULL DEFAULT '',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AppGroups
            (
                Name TEXT PRIMARY KEY,
                CreatedAt TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();

        EnsureColumn("Connections", "HostComputerName", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("Connections", "HostCpuName", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("Connections", "HostCpuCores", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("Connections", "HostLogicalProcessors", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("Connections", "HostTotalMemory", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn("Connections", "HostOperatingSystem", "TEXT NOT NULL DEFAULT ''");
    }

    private static void AddParameters(SqliteCommand command, RemoteConnection connection)
    {
        command.Parameters.AddWithValue("$name", connection.Name);
        command.Parameters.AddWithValue("$host", connection.Host);
        command.Parameters.AddWithValue("$port", connection.Port);
        command.Parameters.AddWithValue("$userName", connection.UserName);
        command.Parameters.AddWithValue("$passwordEncrypted", DbValue(connection.PasswordEncrypted));
        command.Parameters.AddWithValue("$groupName", connection.GroupName);
        command.Parameters.AddWithValue("$tags", connection.Tags);
        command.Parameters.AddWithValue("$remark", connection.Remark);
        command.Parameters.AddWithValue("$isFavorite", connection.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$hasSavedPassword", connection.HasSavedPassword ? 1 : 0);
        command.Parameters.AddWithValue("$lastConnectedAt", DbValue(connection.LastConnectedAt?.ToString("O", CultureInfo.InvariantCulture)));
        command.Parameters.AddWithValue("$connectCount", connection.ConnectCount);
        command.Parameters.AddWithValue("$hostComputerName", connection.HostComputerName);
        command.Parameters.AddWithValue("$hostCpuName", connection.HostCpuName);
        command.Parameters.AddWithValue("$hostCpuCores", connection.HostCpuCores);
        command.Parameters.AddWithValue("$hostLogicalProcessors", connection.HostLogicalProcessors);
        command.Parameters.AddWithValue("$hostTotalMemory", connection.HostTotalMemory);
        command.Parameters.AddWithValue("$hostOperatingSystem", connection.HostOperatingSystem);
        command.Parameters.AddWithValue("$createdAt", connection.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$updatedAt", connection.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
    }

    private void EnsureColumn(string tableName, string columnName, string definition)
    {
        using var connection = OpenConnection();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = $"PRAGMA table_info({tableName});";

        var exists = false;
        using (var reader = pragma.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (exists)
        {
            return;
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {definition};";
        alter.ExecuteNonQuery();
    }

    private static object DbValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? DBNull.Value : value;
    }

    private static DateTime? ParseNullableDateTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var raw = reader.GetString(ordinal);
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    private static DateTime ParseRequiredDateTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return DateTime.MinValue;
        }

        var raw = reader.GetString(ordinal);
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : DateTime.MinValue;
    }
}
