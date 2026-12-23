package com.wqstickerbridge.android.data

import org.json.JSONObject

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
    val source: String = "local" // "pc_sync" | "local"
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
    val errorMessage: String? = null
)

object PairingQrParser {
    /**
     * Parses QR JSON payload emitted by Desktop LanSyncServerService:
     * {"v":1,"host":"192.168.1.5","port":19527,"token":"123456","name":"MyPC"}
     */
    fun parse(raw: String): PairingConfig? {
        val text = raw.trim()
        if (text.isEmpty()) return null
        return try {
            val obj = JSONObject(text)
            val host = obj.optString("host", "").trim()
            val port = obj.optInt("port", 19527)
            val token = obj.optString("token", "").trim()
            val name = obj.optString("name", "").trim()
            if (host.isEmpty() || token.isEmpty() || port !in 1..65535) {
                null
            } else {
                PairingConfig(host = host, port = port, token = token, pcName = name)
            }
        } catch (_: Exception) {
            null
        }
    }
}
