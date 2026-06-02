using System.Windows;

namespace DeskTool.Views;

public partial class WinRmInstructionDialog : Window
{
    public WinRmInstructionDialog(string host, string detectionMessage)
    {
        InitializeComponent();
        Host = host;
        DetectionMessage = string.IsNullOrWhiteSpace(detectionMessage)
            ? string.Empty
            : $"检测信息：{detectionMessage}";
        DataContext = this;
    }

    public string Host { get; }

    public string CommandText { get; } =
        "Enable-PSRemoting -Force" + "\r\n" +
        "Set-Service WinRM -StartupType Automatic" + "\r\n" +
        "Start-Service WinRM" + "\r\n" +
        "Enable-NetFirewallRule -DisplayGroup \"Windows Remote Management\"";

    public string DetectionMessage { get; }

    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(CommandText);
        MessageBox.Show(this, "命令已复制，请到远程服务器的管理员 PowerShell 中执行。", "已复制", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
