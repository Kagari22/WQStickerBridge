using System.Windows;

namespace WQStickerBridge.Views;

public partial class EditStickerDialog : Window
{
    public string StickerName => NameBox.Text.Trim();
    public string StickerTags => TagsBox.Text.Trim();

    public EditStickerDialog(string currentName, string currentTags)
    {
        InitializeComponent();
        NameBox.Text = currentName;
        TagsBox.Text = currentTags;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
