using System;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public static class DragDropService
{
    public const string InternalDragFormat = "WQStickerBridge.InternalDrag";

    public static bool LastDragWasInternalReorder { get; set; }

    public static string? GetInternalDraggedStickerId(System.Windows.IDataObject data)
    {
        try
        {
            return data.GetDataPresent(InternalDragFormat)
                ? data.GetData(InternalDragFormat) as string
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsInternalDrag(System.Windows.IDataObject data)
    {
        try
        {
            return data.GetDataPresent(InternalDragFormat);
        }
        catch
        {
            return false;
        }
    }

    public static bool CanAcceptDrop(System.Windows.IDataObject data)
    {
        if (IsInternalDrag(data))
            return false;

        try
        {
            return data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                || data.GetDataPresent(System.Windows.DataFormats.Html)
                || data.GetDataPresent(System.Windows.DataFormats.Bitmap)
                || data.GetDataPresent("GIF")
                || data.GetDataPresent("image/gif")
                || data.GetDataPresent("PNG")
                || data.GetDataPresent("image/png");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Initiates a native Windows OLE FileDrop drag operation so QQNT / TIM / Telegram / Discord
    /// natively receive the sticker as an inline animated GIF or PNG/JPG image.
    /// </summary>
    public static System.Windows.DragDropEffects StartDragToQQ(DependencyObject dragSource, StickerItem sticker)
    {
        if (sticker == null || !File.Exists(sticker.FilePath))
            return System.Windows.DragDropEffects.None;

        var dataObject = new System.Windows.DataObject();

        // Standard CF_HDROP pointing to clean .gif / .png / .jpg file
        var files = new StringCollection { sticker.FilePath };
        dataObject.SetFileDropList(files);

        // Preferred DropEffect = Copy (prevents target apps from moving/deleting library files)
        byte[] dropEffect = BitConverter.GetBytes((int)System.Windows.DragDropEffects.Copy);
        dataObject.SetData("Preferred DropEffect", new MemoryStream(dropEffect));

        // Internal marker so dropping inside our own window triggers reorder instead of file re-import
        dataObject.SetData(InternalDragFormat, sticker.Id);

        LastDragWasInternalReorder = false;
        return DragDrop.DoDragDrop(dragSource, dataObject, System.Windows.DragDropEffects.Copy);
    }
}
