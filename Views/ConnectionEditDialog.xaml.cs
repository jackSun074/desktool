using DeskTool.Models;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;

namespace DeskTool.Views;

public partial class ConnectionEditDialog : Window
{
    private readonly RemoteConnection? _sourceConnection;
    private readonly bool _hasExistingSavedPassword;

    public ConnectionEditDialog(RemoteConnection? connection = null, IEnumerable<string>? groupNames = null)
    {
        InitializeComponent();

        foreach (var groupName in groupNames ?? [])
        {
            GroupComboBox.Items.Add(groupName);
        }

        _sourceConnection = connection;
        _hasExistingSavedPassword = connection?.HasSavedPassword == true;

        if (connection is null)
        {
            return;
        }

        DialogTitle.Text = "编辑连接";
        NameBox.Text = connection.Name;
        HostBox.Text = connection.Host;
        PortBox.Text = connection.Port.ToString();
        UserNameBox.Text = connection.UserName;
        SavePasswordCheckBox.IsChecked = connection.HasSavedPassword;
        GroupComboBox.Text = connection.GroupName;
        TagsBox.Text = connection.Tags;
        FavoriteCheckBox.IsChecked = connection.IsFavorite;
        RemarkBox.Text = connection.Remark;

        if (_hasExistingSavedPassword)
        {
            PasswordHintTextBlock.Text = "当前已保存密码。若本次不输入新密码，将继续保留原密码。";
            PasswordHintTextBlock.Visibility = Visibility.Visible;
        }
    }

    public RemoteConnection? EditedConnection { get; private set; }

    public string? PlainTextPassword { get; private set; }

    public bool SavePasswordRequested => SavePasswordCheckBox.IsChecked == true;

    public bool PasswordChanged => !string.IsNullOrWhiteSpace(PasswordBox.Password);

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateForm(out var port))
        {
            return;
        }

        EditedConnection = (_sourceConnection?.Clone()) ?? new RemoteConnection();
        EditedConnection.Name = NameBox.Text.Trim();
        EditedConnection.Host = HostBox.Text.Trim();
        EditedConnection.Port = port;
        EditedConnection.UserName = UserNameBox.Text.Trim();
        EditedConnection.GroupName = GroupComboBox.Text.Trim();
        EditedConnection.Tags = TagsBox.Text.Trim();
        EditedConnection.IsFavorite = FavoriteCheckBox.IsChecked == true;
        EditedConnection.Remark = RemarkBox.Text.Trim();
        PlainTextPassword = PasswordBox.Password.Trim();

        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private bool ValidateForm(out int port)
    {
        port = 0;

        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ShowValidationError("请填写连接名称。", NameBox);
            return false;
        }

        if (string.IsNullOrWhiteSpace(HostBox.Text))
        {
            ShowValidationError("请填写 IP 或主机名。", HostBox);
            return false;
        }

        if (!int.TryParse(PortBox.Text.Trim(), out port) || port <= 0 || port > 65535)
        {
            ShowValidationError("请输入有效端口，范围 1 - 65535。", PortBox);
            return false;
        }

        if (string.IsNullOrWhiteSpace(UserNameBox.Text))
        {
            ShowValidationError("请填写用户名。", UserNameBox);
            return false;
        }

        if (SavePasswordRequested && string.IsNullOrWhiteSpace(PasswordBox.Password) && !_hasExistingSavedPassword)
        {
            ShowValidationError("已勾选保存密码，请输入密码。", PasswordBox);
            return false;
        }

        return true;
    }

    private void ShowValidationError(string message, IInputElement focusTarget)
    {
        MessageBox.Show(this, message, "输入不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
        Keyboard.Focus(focusTarget);
    }
}
