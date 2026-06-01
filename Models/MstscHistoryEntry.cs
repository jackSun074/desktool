namespace DeskTool.Models;

public sealed class MstscHistoryEntry
{
    public string Host { get; set; } = string.Empty;

    public string UserNameHint { get; set; } = string.Empty;

    public int MruOrder { get; set; }
}
