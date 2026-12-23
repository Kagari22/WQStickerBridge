package com.wqstickerbridge.android.update

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import com.wqstickerbridge.android.BuildConfig
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.TimeUnit

data class ReleaseUpdateInfo(
    val tagName: String,
    val versionName: String,
    val releaseNotes: String,
    val htmlUrl: String,
    val apkDownloadUrl: String,
    val apkFileName: String,
    val apkSizeBytes: Long
) {
    val sizeText: String
        get() = if (apkSizeBytes > 0L) {
            String.format("%.1f MB", apkSizeBytes / (1024.0 * 1024.0))
        } else {
            "未知大小"
        }
}

data class DownloadProgress(
    val downloadedBytes: Long,
    val totalBytes: Long,
    val sourceLabel: String
) {
    val percent: Int
        get() = if (totalBytes > 0L) ((downloadedBytes * 100L) / totalBytes).toInt().coerceIn(0, 100) else -1
}

/**
 * Checks GitHub Releases for newer WQStickerBridge Android builds, downloads the APK with
 * automatic domestic 5G mirror fallback, validates the APK signature/header, and launches
 * Android's native in-place package installer.
 */
class AppUpdateManager(
    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(35, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()
) {

    suspend fun checkForUpdate(currentVersion: String = BuildConfig.VERSION_NAME): Result<ReleaseUpdateInfo?> =
        withContext(Dispatchers.IO) {
            val apiEndpoints = listOf(
                LATEST_RELEASE_API,
                "https://ghfast.top/$LATEST_RELEASE_API",
                "https://gh-proxy.com/$LATEST_RELEASE_API"
            )

            var lastError: Exception? = null
            for (url in apiEndpoints) {
                try {
                    val req = Request.Builder()
                        .url(url)
                        .header("User-Agent", "WQStickerBridge-Android/$currentVersion")
                        .header("Accept", "application/vnd.github+json")
                        .get()
                        .build()

                    client.newCall(req).execute().use { resp ->
                        if (!resp.isSuccessful) {
                            lastError = IllegalStateException("HTTP ${resp.code}")
                            return@use
                        }
                        val body = resp.body?.string().orEmpty()
                        val info = parseReleaseJson(body) ?: return@use
                        return@withContext if (isNewerVersion(info.versionName, currentVersion)) {
                            Result.success(info)
                        } else {
                            Result.success(null)
                        }
                    }
                } catch (e: Exception) {
                    lastError = e
                }
            }
            Result.failure(lastError ?: IllegalStateException("无法连接更新服务器，请检查网络"))
        }

    suspend fun downloadApk(
        context: Context,
        update: ReleaseUpdateInfo,
        onProgress: (DownloadProgress) -> Unit
    ): Result<File> = withContext(Dispatchers.IO) {
        val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
        // Clean stale APKs first
        updatesDir.listFiles()?.forEach { runCatching { it.delete() } }

        val targetFile = File(updatesDir, "WQStickerBridge-${update.versionName}.apk")
        val tmpFile = File(updatesDir, "downloading.apk.tmp")

        val candidates = buildDownloadCandidates(update.apkDownloadUrl)
        var lastErr: Exception? = null

        for ((label, url) in candidates) {
            try {
                if (tmpFile.exists()) tmpFile.delete()
                val req = Request.Builder()
                    .url(url)
                    .header("User-Agent", "WQStickerBridge-Android/${BuildConfig.VERSION_NAME}")
                    .get()
                    .build()

                client.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) {
                        lastErr = IllegalStateException("$label 返回 HTTP ${resp.code}")
                        return@use
                    }
                    val respBody = resp.body ?: return@use
                    val total = respBody.contentLength().takeIf { it > 0 } ?: update.apkSizeBytes

                    var downloaded = 0L
                    var lastReportMs = 0L
                    respBody.byteStream().use { input ->
                        FileOutputStream(tmpFile).use { output ->
                            val buf = ByteArray(16 * 1024)
                            while (true) {
                                val read = input.read(buf)
                                if (read <= 0) break
                                output.write(buf, 0, read)
                                downloaded += read
                                val now = System.currentTimeMillis()
                                if (now - lastReportMs >= 120 || downloaded == total) {
                                    lastReportMs = now
                                    onProgress(DownloadProgress(downloaded, total, label))
                                }
                            }
                            output.flush()
                        }
                    }

                    // Verify valid ZIP/APK magic header ("PK\x03\x04") and reasonable size (> 1 MB)
                    if (!isValidApkFile(tmpFile)) {
                        tmpFile.delete()
                        lastErr = IllegalStateException("$label 下载的安装包校验失败，尝试备用节点...")
                        return@use
                    }

                    if (!tmpFile.renameTo(targetFile)) {
                        tmpFile.copyTo(targetFile, overwrite = true)
                        tmpFile.delete()
                    }
                    onProgress(DownloadProgress(targetFile.length(), targetFile.length(), label))
                    return@withContext Result.success(targetFile)
                }
            } catch (e: Exception) {
                lastErr = e
            }
        }

        Result.failure(lastErr ?: IllegalStateException("APK 下载失败，请稍后重试"))
    }

    fun canInstallPackages(context: Context): Boolean {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            context.packageManager.canRequestPackageInstalls()
        } else {
            true
        }
    }

    fun openInstallPermissionSettings(context: Context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val intent = Intent(
                Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:${context.packageName}")
            ).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            context.startActivity(intent)
        }
    }

    fun launchApkInstaller(context: Context, apkFile: File): Boolean {
        if (!apkFile.exists()) return false
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", apkFile)
        val intent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        context.startActivity(intent)
        return true
    }

    companion object {
        const val LATEST_RELEASE_API = "https://api.github.com/repos/Kagari22/WQStickerBridge/releases/latest"

        fun normalizeVersion(raw: String): String {
            var s = raw.trim()
            if (s.startsWith("v", ignoreCase = true)) s = s.substring(1)
            val dash = s.indexOf('-')
            if (dash > 0) s = s.substring(0, dash)
            return s.trim().ifEmpty { "0.0.0" }
        }

        fun isNewerVersion(remoteTagOrVer: String, currentVer: String): Boolean {
            val rParts = normalizeVersion(remoteTagOrVer).split('.').map { it.toIntOrNull() ?: 0 }
            val cParts = normalizeVersion(currentVer).split('.').map { it.toIntOrNull() ?: 0 }
            val maxLen = maxOf(rParts.size, cParts.size)
            for (i in 0 until maxLen) {
                val rv = rParts.getOrElse(i) { 0 }
                val cv = cParts.getOrElse(i) { 0 }
                if (rv != cv) return rv > cv
            }
            return false
        }

        fun buildDownloadCandidates(originalGithubUrl: String): List<Pair<String, String>> {
            val clean = originalGithubUrl.trim()
            if (clean.isEmpty()) return emptyList()
            return listOf(
                "GitHub 直连" to clean,
                "国内加速节点 1" to "https://ghfast.top/$clean",
                "国内加速节点 2" to "https://gh-proxy.com/$clean"
            )
        }

        fun parseReleaseJson(json: String): ReleaseUpdateInfo? {
            return runCatching {
                val obj = JSONObject(json)
                val tag = obj.optString("tag_name", "").trim()
                if (tag.isEmpty()) return null
                val body = obj.optString("body", "")
                val htmlUrl = obj.optString("html_url", "https://github.com/Kagari22/WQStickerBridge/releases/latest")
                val assets = obj.optJSONArray("assets") ?: return null

                var apkUrl = ""
                var apkName = ""
                var apkSize = 0L
                for (i in 0 until assets.length()) {
                    val a = assets.getJSONObject(i)
                    val name = a.optString("name", "")
                    if (name.endsWith(".apk", ignoreCase = true)) {
                        apkName = name
                        apkUrl = a.optString("browser_download_url", "")
                        apkSize = a.optLong("size", 0L)
                        break
                    }
                }
                if (apkUrl.isEmpty()) return null

                ReleaseUpdateInfo(
                    tagName = tag,
                    versionName = normalizeVersion(tag),
                    releaseNotes = body,
                    htmlUrl = htmlUrl,
                    apkDownloadUrl = apkUrl,
                    apkFileName = apkName,
                    apkSizeBytes = apkSize
                )
            }.getOrNull()
        }

        private fun isValidApkFile(file: File): Boolean {
            if (!file.exists() || file.length() < 1024 * 1024) return false
            val head = ByteArray(4)
            file.inputStream().use { if (it.read(head) < 4) return false }
            return head[0] == 0x50.toByte() && head[1] == 0x4B.toByte() &&
                head[2] == 0x03.toByte() && head[3] == 0x04.toByte()
        }
    }
}
