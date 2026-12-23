package com.wqstickerbridge.android.util

import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import androidx.core.content.FileProvider
import com.wqstickerbridge.android.data.StickerItem
import java.io.File

object StickerShareHelper {

    private const val PKG_QQ = "com.tencent.mobileqq"
    private const val PKG_TIM = "com.tencent.tim"
    private const val PKG_WECHAT = "com.tencent.mm"

    fun shareToQQ(context: Context, item: StickerItem): String {
        val targetPkg = when {
            isAppInstalled(context, PKG_QQ) -> PKG_QQ
            isAppInstalled(context, PKG_TIM) -> PKG_TIM
            else -> null
        }
        return if (targetPkg != null) {
            shareToPackage(context, item, targetPkg, "QQ")
        } else {
            shareSystem(context, item)
            "未检测到 QQ，已打开系统分享面板"
        }
    }

    fun shareToWeChat(context: Context, item: StickerItem): String {
        return if (isAppInstalled(context, PKG_WECHAT)) {
            shareToPackage(context, item, PKG_WECHAT, "微信")
        } else {
            shareSystem(context, item)
            "未检测到微信，已打开系统分享面板"
        }
    }

    fun shareSystem(context: Context, item: StickerItem): Boolean {
        val uri = getShareableUri(context, item) ?: return false
        val sendIntent = Intent(Intent.ACTION_SEND).apply {
            type = item.mimeType
            putExtra(Intent.EXTRA_STREAM, uri)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            clipData = ClipData.newRawUri(item.displayName, uri)
        }
        val chooser = Intent.createChooser(sendIntent, "发送表情「${item.displayName}」到...").apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        context.startActivity(chooser)
        return true
    }

    private fun shareToPackage(context: Context, item: StickerItem, packageName: String, label: String): String {
        val uri = getShareableUri(context, item) ?: return "找不到表情文件"
        val intent = Intent(Intent.ACTION_SEND).apply {
            type = item.mimeType
            putExtra(Intent.EXTRA_STREAM, uri)
            setPackage(packageName)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            clipData = ClipData.newRawUri(item.displayName, uri)
        }

        // Explicitly grant URI read permission to the target package for maximum Android 11-16 compatibility
        runCatching {
            context.grantUriPermission(packageName, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }

        return try {
            context.startActivity(intent)
            "正在调起 $label 发送表情..."
        } catch (_: Exception) {
            shareSystem(context, item)
            "已通过系统分享发送表情"
        }
    }

    /**
     * Saves the sticker to Pictures/WQ表情桥 preserving original GIF/PNG bytes & MIME type
     * so QQ/WeChat gallery picker sends animated GIFs cleanly.
     */
    fun saveToGallery(context: Context, item: StickerItem): Result<String> {
        val src = File(item.filePath)
        if (!src.exists()) return Result.failure(IllegalStateException("表情文件不存在"))

        val safeName = item.displayName.replace(Regex("[\\\\/:*?\"<>|]"), "_").ifBlank { "sticker" }
        val fileName = "${safeName}_${item.id.take(6)}${item.fileExtension}"

        return runCatching {
            val resolver = context.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.Images.Media.DISPLAY_NAME, fileName)
                put(MediaStore.Images.Media.MIME_TYPE, item.mimeType)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    put(MediaStore.Images.Media.RELATIVE_PATH, "${Environment.DIRECTORY_PICTURES}/WQ表情桥")
                    put(MediaStore.Images.Media.IS_PENDING, 1)
                }
            }

            val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values)
                ?: throw IllegalStateException("无法创建相册文件")

            resolver.openOutputStream(uri)?.use { out ->
                src.inputStream().use { input -> input.copyTo(out) }
            } ?: throw IllegalStateException("无法写入相册文件")

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val done = ContentValues().apply { put(MediaStore.Images.Media.IS_PENDING, 0) }
                resolver.update(uri, done, null, null)
            }
            "已保存到相册 Pictures/WQ表情桥/$fileName"
        }
    }

    fun copyEmojiToClipboard(context: Context, glyph: String): Boolean {
        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return false
        cm.setPrimaryClip(ClipData.newPlainText("WQEmoji", glyph))
        return true
    }

    private fun getShareableUri(context: Context, item: StickerItem): Uri? {
        val src = File(item.filePath)
        if (!src.exists()) return null
        // Copy with clean extension into cache/share so target apps recognize .gif/.png cleanly
        val shareDir = File(context.cacheDir, "share").apply { mkdirs() }
        val dst = File(shareDir, "wq_${item.id}${item.fileExtension}")
        if (!dst.exists() || dst.length() != src.length()) {
            src.copyTo(dst, overwrite = true)
        }
        return FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", dst)
    }

    private fun isAppInstalled(context: Context, pkg: String): Boolean {
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                context.packageManager.getPackageInfo(pkg, PackageManager.PackageInfoFlags.of(0))
            } else {
                @Suppress("DEPRECATION")
                context.packageManager.getPackageInfo(pkg, 0)
            }
            true
        } catch (_: Exception) {
            false
        }
    }
}
