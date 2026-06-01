using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using Microsoft.VisualBasic;

namespace DeskTool.Views;

public partial class GroupManageDialog : Window
{
    public ObservableCollection<string> GroupNames { get; } = new();

    public event Action<string>? AddRequested;

    public event Action<string, string>? RenameRequested;

    public event Action<string>? DeleteRequested;

    public GroupManageDialog(IEnumerable<string> groupNames)
    {
        InitializeComponent();
        foreach (var name in groupNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            GroupNames.Add(name);
        }

        GroupListBox.ItemsSource = GroupNames;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var name = GroupNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "请输入分组名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AddRequested?.Invoke(name);
        if (!GroupNames.Contains(name))
        {
            GroupNames.Add(name);
        }

        GroupNameBox.Clear();
    }

    private void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (GroupListBox.SelectedItem is not string oldName)
        {
            MessageBox.Show(this, "请先选择一个分组。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var newName = Interaction.InputBox("请输入新的分组名称：", "重命名分组", oldName).Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        RenameRequested?.Invoke(oldName, newName);
        var index = GroupNames.IndexOf(oldName);
        if (index >= 0)
        {
            GroupNames[index] = newName;
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (GroupListBox.SelectedItem is not string name)
        {
            MessageBox.Show(this, "请先选择一个分组。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var result = MessageBox.Show(this, $"确认删除分组“{name}”吗？分组下的连接不会被删除，只会清空分组字段。", "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        DeleteRequested?.Invoke(name);
        GroupNames.Remove(name);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
