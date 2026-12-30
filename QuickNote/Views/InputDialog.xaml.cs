using System.Windows;
using System.Windows.Input;

namespace QuickNote.Views;

public partial class InputDialog : Window
{
    private readonly bool _useSuggestions;

    public string Result { get; private set; } = string.Empty;

    public InputDialog(string prompt, string defaultValue = "", IEnumerable<string>? suggestions = null)
    {
        InitializeComponent();
        PromptText.Text = prompt;

        var list = suggestions?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        _useSuggestions = list is { Count: > 0 };

        if (_useSuggestions)
        {
            InputBox.Visibility = Visibility.Collapsed;
            SuggestionBox.Visibility = Visibility.Visible;
            SuggestionBox.ItemsSource = list;
            SuggestionBox.Text = defaultValue;
            SuggestionBox.Focus();
        }
        else
        {
            InputBox.Text = defaultValue;
            InputBox.SelectAll();
            InputBox.Focus();
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = (_useSuggestions ? SuggestionBox.Text : InputBox.Text).Trim();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
    }
}
