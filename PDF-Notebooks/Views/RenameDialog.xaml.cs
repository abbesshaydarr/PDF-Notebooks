using Microsoft.UI.Xaml.Controls;

namespace PDF_Notebooks.Views;

public sealed partial class RenameDialog : ContentDialog
{
    public string ResultText => NameTextBox.Text;

    public RenameDialog(string title, string prompt, string initialValue)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        NameTextBox.Text = initialValue;
        Loaded += (_, _) =>
        {
            NameTextBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            NameTextBox.SelectAll();
        };
    }
}
