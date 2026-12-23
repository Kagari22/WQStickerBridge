package com.wqstickerbridge.android.data

import org.json.JSONObject
import java.net.URLEncoder

data class StickerItem(
    val id: String,
    val filePath: String,
    val thumbPath: String,
    val displayName: String,
    val format: String, // GIF, PNG, JPG, WEBP
    val isAnimated: Boolean,
    val width: Int,
    val height: Int,
    val fileSize: Long,
    val isFavorite: Boolean = false,
    val sortOrder: Int = 0,
    val tags: String = "",
    val useCount: Int = 0,
    val addedAtEpochMs: Long = System.currentTimeMillis(),
    val lastUsedAtEpochMs: Long = 0L,
    val source: String = "local" // "pc_sync" | "cloud_sync" | "local"
) {
    val mimeType: String
        get() = when (format.uppercase()) {
            "GIF" -> "image/gif"
            "JPG", "JPEG" -> "image/jpeg"
            "WEBP" -> "image/webp"
            else -> "image/png"
        }

    val fileExtension: String
        get() = when (format.uppercase()) {
            "GIF" -> ".gif"
            "JPG", "JPEG" -> ".jpg"
            "WEBP" -> ".webp"
            else -> ".png"
        }

    val fileSizeText: String
        get() = when {
            fileSize < 1024L -> "$fileSize B"
            fileSize < 1024L * 1024L -> String.format("%.1f KB", fileSize / 1024.0)
            else -> String.format("%.2f MB", fileSize / (1024.0 * 1024.0))
        }
}

data class PairingConfig(
    val host: String = "",
    val port: Int = 19527,
    val token: String = "",
    val pcName: String = "",
    val lastSyncEpochMs: Long = 0L
) {
    val isConfigured: Boolean
        get() = host.isNotBlank() && port in 1..65535 && token.isNotBlank()

    val baseUrl: String
        get() = "http://${host.trim()}:$port"
}

data class WebDavConfig(
    val baseUrl: String = "https://dav.jianguoyun.com/dav/",
    val remoteFolder: String = "WQStickerBridge",
    val username: String = "",
    val password: String = "",
    val lastSyncEpochMs: Long = 0L
) {
    val isConfigured: Boolean
        get() = baseUrl.isNotBlank() && username.isNotBlank() && password.isNotBlank()

    fun buildRootUrl(): String {
        val cleanBase = baseUrl.trim().trimEnd('/')
        val cleanFolder = remoteFolder.trim().trim('/')
        if (cleanFolder.isEmpty()) return cleanBase
        if (cleanBase.endsWith("/$cleanFolder", ignoreCase = true)) return cleanBase
        val encoded = URLEncoder.encode(cleanFolder, "UTF-8").replace("+", "%20")
        return "$cleanBase/$encoded"
    }
}

sealed class QrParseResult {
    data class Lan(val config: PairingConfig) : QrParseResult()
    data class WebDav(val config: WebDavConfig) : QrParseResult()
}

data class PingResult(
    val reachable: Boolean,
    val tokenValid: Boolean = false,
    val deviceName: String = "",
    val version: String = "",
    val stickerCount: Int = 0,
    val error: String? = null
)

data class SyncProgress(
    val stage: String,
    val current: Int = 0,
    val total: Int = 0
)

data class SyncSummary(
    val success: Boolean,
    val pcDeviceName: String = "",
    val downloadedCount: Int = 0,
    val uploadedCount: Int = 0,
    val skippedCount: Int = 0,
    val deletedCount: Int = 0,
    val errorMessage: String? = null
)

object PairingQrParser {
    /**
     * Parses BOTH Desktop QR formats:
     * 1) WebDAV QR: {"v":1,"type":"webdav","url":"https://dav.jianguoyun.com/dav/","folder":"WQStickerBridge","user":"...","pass":"..."}
     * 2) LAN QR:    {"v":1,"host":"192.168.1.5","port":19527,"token":"123456","name":"MyPC"}
     */
    fun parseAny(raw: String): QrParseResult? {
        val text = raw.trim()
        if (text.isEmpty()) return null
        return try {
            val obj = JSONObject(text)
            val type = obj.optString("type", "").lowercase()
            if (type == "webdav") {
                val url = obj.optString("url", "").trim()
                val folder = obj.optString("folder", "WQStickerBridge").trim().ifBlank { "WQStickerBridge" }
                val user = obj.optString("user", "").trim()
                val pass = obj.optString("pass", "")
                if (url.isNotEmpty() && user.isNotEmpty() && pass.isNotEmpty()) {
                    QrParseResult.WebDav(WebDavConfig(url, folder, user, pass))
                } else null
            } else {
                val host = obj.optString("host", "").trim()
                val port = obj.optInt("port", 19527)
                val token = obj.optString("token", "").trim()
                val name = obj.optString("name", "").trim()
                if (host.isNotEmpty() && token.isNotEmpty() && port in 1..65535) {
                    QrParseResult.Lan(PairingConfig(host = host, port = port, token = token, pcName = name))
                } else null
            }
        } catch (_: Exception) {
            null
        }
    }

    fun parse(raw: String): PairingConfig? = (parseAny(raw) as? QrParseResult.Lan)?.config
}
