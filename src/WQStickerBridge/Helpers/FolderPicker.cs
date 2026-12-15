using System.Windows.Forms;

namespace WQStickerBridge.Helpers;

internal static class FolderPicker
{
    public static string? PickFolder(string description, string? initialPath = null)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (!string.IsNullOrWhiteSpace(initialPath))
            dialog.InitialDirectory = initialPath;

        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    }
}
