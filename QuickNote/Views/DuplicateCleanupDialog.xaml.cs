using System.Windows;
using QuickNote.Services;

namespace QuickNote.Views;

/// <summary>
/// Shows what a duplicate cleanup is about to delete. It is a confirmation,
/// not a picker: every group keeps its newest member, and the only decision
/// here is whether to go ahead.
/// </summary>
public partial class DuplicateCleanupDialog : Window
{
    public DuplicateCleanupDialog(IReadOnlyList<DuplicateGroup> groups)
    {
        InitializeComponent();

        var extra = groups.Sum(g => g.Extra.Count);
        Heading.Text = $"重复话术：{groups.Count} 组，将删除 {extra} 条";
        ConfirmButton.Content = $"删除 {extra} 条";
        GroupList.ItemsSource = groups;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
