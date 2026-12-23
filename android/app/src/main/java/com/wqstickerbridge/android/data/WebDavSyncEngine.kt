package com.wqstickerbridge.android.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext
import okhttp3.Credentials
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.TimeUnit

/**
 * Cross-network bidirectional WebDAV cloud sync engine for Android (5G / Wi-Fi).
 * Compatible with Jianguoyun, Alist, Nextcloud, Synology NAS, and Desktop WebDavSyncService.cs.
 */
class WebDavSyncEngine(
    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .writeTimeout(30, TimeUnit.SECONDS)
        .build()
) {

    data class ManifestProbe(
        val exists: Boolean,
        val changeTag: String?,
        val rateLimited: Boolean,
        val reachable: Boolean
    )

    private fun authHeader(config: WebDavConfig): String =
        Credentials.basic(config.username.trim(), config.password, StandardCharsets.UTF_8)

    /**
     * Ultra-lightweight HEAD check on manifest.json (0 body bytes) to detect PC uploads
     * without wasting 5G data or hitting Jianguoyun rate limits.
     */
    suspend fun probeRemoteManifest(config: WebDavConfig): ManifestProbe = withContext(Dispatchers.IO) {
        if (!config.isConfigured) return@withContext ManifestProbe(false, null, false, false)
        try {
            val req = Request.Builder()
                .url("${config.buildRootUrl()}/manifest.json")
                .header("Authorization", authHeader(config))
                .header("User-Agent", "WQStickerBridge-Android/1.7")
                .head()
                .build()
            client.newCall(req).execute().use { resp ->
                if (resp.code == 429) return@withContext ManifestProbe(false, null, rateLimited = true, reachable = true)
                if (resp.code == 404) return@withContext ManifestProbe(false, null, false, reachable = true)
                if (!resp.isSuccessful) return@withContext ManifestProbe(false, null, false, reachable = false)
                val tag = resp.header("ETag")?.trim()?.takeIf { it.isNotEmpty() }
                    ?: resp.header("Last-Modified")?.trim()?.takeIf { it.isNotEmpty() }
                    ?: resp.header("Content-Length")?.let { "len:$it" }
                ManifestProbe(exists = true, changeTag = tag, rateLimited = false, reachable = true)
            }
        } catch (_: Exception) {
            ManifestProbe(false, null, false, false)
        }
    }

    /**
     * Checks remote ETag via HEAD first; skips full sync cleanly (0 traffic) if nothing changed on cloud.
     */
    suspend fun syncIfRemoteChanged(
        config: WebDavConfig,
        repository: StickerRepository,
        forcePushLocal: Boolean = false,
        onProgress: (SyncProgress) -> Unit = {}
    ): SyncSummary? {
        if (!config.isConfigured) return null
        if (!forcePushLocal) {
            val probe = probeRemoteManifest(config)
            if (!probe.reachable || probe.rateLimited) return null
            val lastTag = repository.getLastCloudTag()
            if (probe.exists && !probe.changeTag.isNullOrEmpty() && probe.changeTag == lastTag) {
                return null
            }
        }
        return syncBidirectional(config, repository, onProgress)
    }

    suspend fun testConnection(config: WebDavConfig): PingResult = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext PingResult(reachable = false, error = "请填写完整的 WebDAV 地址、账号和应用密码")
        }
        val base = config.baseUrl.trim()
        if (!base.startsWith("http://", true) && !base.startsWith("https://", true)) {
            return@withContext PingResult(reachable = false, error = "WebDAV 地址需以 https:// 或 http:// 开头")
        }

        try {
            val auth = authHeader(config)
            val req = Request.Builder()
                .url("${base.trimEnd('/')}/")
                .header("Authorization", auth)
                .header("Depth", "0")
                .header("User-Agent", "WQStickerBridge-Android/1.6")
                .method("PROPFIND", ByteArray(0).toRequestBody(null))
                .build()

            client.newCall(req).execute().use { resp ->
                if (resp.code == 401 || resp.code == 403) {
                    return@withContext PingResult(
                        reachable = false,
                        error = "认证失败（${resp.code}）：请核对账号与第三方应用密码（坚果云不能用登录密码）"
                    )
                }
                if (resp.code in 200..299 || resp.code == 207) {
                    val mkErr = ensureDirectory(config.buildRootUrl(), auth)
                    if (mkErr != null) {
                        return@withContext PingResult(reachable = false, error = "连接成功但创建目录失败：$mkErr")
                    }
                    return@withContext PingResult(
                        reachable = true,
                        tokenValid = true,
                        deviceName = "WebDAV 云盘"
                    )
                }
                PingResult(reachable = false, error = "服务器返回 HTTP ${resp.code}")
            }
        } catch (e: Exception) {
            PingResult(reachable = false, error = "连接失败：${e.localizedMessage ?: "请检查网络与地址"}")
        }
    }

    suspend fun syncBidirectional(
        config: WebDavConfig,
        repository: StickerRepository,
        onProgress: (SyncProgress) -> Unit = {}
    ): SyncSummary = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext SyncSummary(success = false, errorMessage = "请先填写 WebDAV 地址、账号和应用密码")
        }

        if (!sharedSyncMutex.tryLock()) {
            return@withContext SyncSummary(success = false, errorMessage = "已有同步任务正在进行中，请稍候")
        }

        try {
            val auth = authHeader(config)
            val root = config.buildRootUrl()
            val stickersUrl = "$root/stickers"
            val manifestUrl = "$root/manifest.json"

            onProgress(SyncProgress("正在连接 WebDAV 检查同步目录..."))
            ensureDirectory(root, auth)?.let {
                return@withContext SyncSummary(success = false, errorMessage = it)
            }
            ensureDirectory(stickersUrl, auth)?.let {
                return@withContext SyncSummary(success = false, errorMessage = it)
            }

            // 1. Fetch remote manifest.json
            onProgress(SyncProgress("正在读取云端表情清单..."))
            val remoteManifest = downloadManifest(manifestUrl, auth)
            val remoteArr = remoteManifest?.optJSONArray("stickers") ?: JSONArray()

            val remoteOrderIds = mutableListOf<String>()
            val remoteById = LinkedHashMap<String, JSONObject>()
            for (i in 0 until remoteArr.length()) {
                val obj = remoteArr.getJSONObject(i)
                val id = obj.optString("id").lowercase()
                if (id.isNotBlank()) {
                    remoteOrderIds.add(id)
                    remoteById[id] = obj
                }
            }

            // Merge local + remote deletion tombstones (CRDT Last-Write-Wins so deleted stickers NEVER come back!)
            val mergedDeleted = LinkedHashMap<String, Long>(repository.getDeletedIdsSnapshot())
            val remoteDelObj = remoteManifest?.optJSONObject("deletedIds")
            if (remoteDelObj != null) {
                val keys = remoteDelObj.keys()
                while (keys.hasNext()) {
                    val rawKey = keys.next()
                    val key = rawKey.trim().lowercase()
                    val ts = remoteDelObj.optLong(rawKey, 0L)
                    if (key.isNotEmpty() && ts > 0L) {
                        val cur = mergedDeleted[key]
                        if (cur == null || ts > cur) mergedDeleted[key] = ts
                    }
                }
            }

            var deletedLocally = 0
            var deletedRemotely = 0

            // Apply tombstones to local items (unless explicitly re-imported locally AFTER deletion)
            val preLocalById = repository.getSnapshot().associateBy { it.id.lowercase() }
            for ((id, delTs) in mergedDeleted.entries.toList()) {
                val localItem = preLocalById[id] ?: continue
                if (delTs >= localItem.addedAtEpochMs) {
                    if (repository.deleteFromRemoteSync(id, delTs)) deletedLocally++
                } else {
                    mergedDeleted.remove(id)
                    repository.clearDeletedTombstone(id)
                }
            }

            // Apply tombstones to remote items (remove from cloud instead of re-downloading!)
            for ((id, delTs) in mergedDeleted.entries.toList()) {
                val remoteMeta = remoteById[id] ?: continue
                val remoteAddedMs = parseIsoUtcMs(remoteMeta.optString("addedAtUtc", ""))
                if (delTs >= remoteAddedMs) {
                    val format = remoteMeta.optString("format", "PNG")
                    val fileName = remoteMeta.optString("fileName", "").ifBlank { "$id${formatToExt(format)}" }
                    val encodedFile = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20")
                    deleteRemoteFile("$stickersUrl/$encodedFile", auth)
                    remoteById.remove(id)
                    remoteOrderIds.remove(id)
                    deletedRemotely++
                } else {
                    mergedDeleted.remove(id)
                    repository.clearDeletedTombstone(id)
                }
            }

            repository.mergeDeletedIds(mergedDeleted)

            val localSnapshot = repository.getSnapshot()
            val localById = localSnapshot.associateBy { it.id.lowercase() }

            val toDownload = remoteById.entries.filter { !localById.containsKey(it.key) }
            val toUpload = localSnapshot.filter { !remoteById.containsKey(it.id.lowercase()) && File(it.filePath).exists() }

            val totalOps = toDownload.size + toUpload.size
            var doneOps = 0
            var downloaded = 0
            var uploaded = 0
            var skipped = 0

            // 2. Cloud -> Android
            for ((id, meta) in toDownload) {
                doneOps++
                val name = meta.optString("displayName", "表情")
                onProgress(SyncProgress("正在从云端下载「$name」($doneOps/$totalOps)", doneOps, totalOps))

                val format = meta.optString("format", "PNG")
                val fileName = meta.optString("fileName", "").ifBlank { "$id${formatToExt(format)}" }
                val encodedFile = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20")
                val bytes = downloadBytes("$stickersUrl/$encodedFile", auth)
                if (bytes != null && bytes.size >= 64) {
                    repository.importBytes(
                        bytes = bytes,
                        displayName = name,
                        source = "cloud_sync",
                        forcedId = id,
                        forcedFormat = format,
                        forcedIsAnimated = meta.optBoolean("isAnimated", format.equals("GIF", true)),
                        isFavorite = meta.optBoolean("isFavorite", false),
                        sortOrder = meta.optInt("sortOrder", 0),
                        tags = meta.optString("tags", "")
                    )
                    downloaded++
                }
            }

            // 3. Merge metadata for shared stickers
            for ((id, meta) in remoteById) {
                if (localById.containsKey(id)) {
                    skipped++
                    repository.updateFromRemoteMeta(
                        id = id,
                        displayName = meta.optString("displayName", ""),
                        isFavorite = meta.optBoolean("isFavorite", false),
                        sortOrder = meta.optInt("sortOrder", 0),
                        tags = meta.optString("tags", "")
                    )
                }
            }

            // 4. Android -> Cloud
            for (localItem in toUpload) {
                doneOps++
                onProgress(SyncProgress("正在上传到云端「${localItem.displayName}」($doneOps/$totalOps)", doneOps, totalOps))

                val bytes = File(localItem.filePath).readBytes()
                val fileName = "${localItem.id}${localItem.fileExtension}"
                val encodedFile = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20")
                if (putBytes("$stickersUrl/$encodedFile", auth, bytes, localItem.mimeType)) {
                    uploaded++
                }
            }

            // 5. Merge Recent Emojis
            val mergedEmojis = mutableListOf<String>()
            repository.recentEmojis.value.forEach { g ->
                if (g.isNotBlank() && !mergedEmojis.contains(g)) mergedEmojis.add(g)
            }
            val remoteEmojis = remoteManifest?.optJSONArray("recentEmojis")
            if (remoteEmojis != null) {
                for (i in 0 until remoteEmojis.length()) {
                    val g = remoteEmojis.optString(i)
                    if (g.isNotBlank() && !mergedEmojis.contains(g)) mergedEmojis.add(g)
                }
            }
            val finalEmojis = mergedEmojis.take(24)
            repository.saveRecentEmojis(finalEmojis)

            if (remoteOrderIds.isNotEmpty() && uploaded == 0) {
                repository.applyRemoteSortOrder(remoteOrderIds)
            }

            // 6. Save updated manifest.json back to cloud when we uploaded, deleted, or first sync
            val remoteDelCount = remoteDelObj?.length() ?: 0
            if (uploaded > 0 || deletedRemotely > 0 || mergedDeleted.size > remoteDelCount || remoteManifest == null) {
                onProgress(SyncProgress("正在更新云端表情清单...", totalOps, totalOps))
                val mergedEntries = LinkedHashMap<String, JSONObject>()
                remoteById.forEach { (k, v) -> mergedEntries[k] = v }

                val nowIso = isoUtcNow()
                repository.getSnapshot().forEach { item ->
                    mergedEntries[item.id.lowercase()] = JSONObject().apply {
                        put("id", item.id)
                        put("fileName", "${item.id}${item.fileExtension}")
                        put("displayName", item.displayName)
                        put("format", item.format)
                        put("isAnimated", item.isAnimated)
                        put("width", item.width)
                        put("height", item.height)
                        put("fileSize", item.fileSize)
                        put("isFavorite", item.isFavorite)
                        put("sortOrder", item.sortOrder)
                        put("tags", item.tags)
                        put("useCount", item.useCount)
                        put("addedAtUtc", formatIsoUtc(item.addedAtEpochMs))
                    }
                }

                val delJson = JSONObject().apply {
                    mergedDeleted.forEach { (k, v) -> put(k, v) }
                }

                val outManifest = JSONObject().apply {
                    put("version", 1)
                    put("updatedBy", "Android")
                    put("updatedAtUtc", nowIso)
                    put("recentEmojis", JSONArray().apply { finalEmojis.forEach { put(it) } })
                    put("deletedIds", delJson)
                    put("stickers", JSONArray().apply { mergedEntries.values.forEach { put(it) } })
                }

                putBytes(
                    manifestUrl,
                    auth,
                    outManifest.toString(2).toByteArray(StandardCharsets.UTF_8),
                    "application/json; charset=utf-8"
                )
            }

            repository.saveWebDavConfig(config.copy(lastSyncEpochMs = System.currentTimeMillis()))

            // Cache latest remote ETag so subsequent foreground/overlay HEAD checks transfer 0 bytes when unchanged
            val postProbe = probeRemoteManifest(config)
            if (postProbe.exists && !postProbe.changeTag.isNullOrEmpty()) {
                repository.saveLastCloudTag(postProbe.changeTag)
            }

            SyncSummary(
                success = true,
                pcDeviceName = "WebDAV 云盘",
                downloadedCount = downloaded,
                uploadedCount = uploaded,
                skippedCount = skipped
            )
        } catch (e: Exception) {
            SyncSummary(
                success = false,
                errorMessage = "云同步失败：${e.localizedMessage ?: "请检查网络与 WebDAV 配置"}"
            )
        } finally {
            sharedSyncMutex.unlock()
        }
    }

    companion object {
        private val sharedSyncMutex = Mutex()
    }

    private fun ensureDirectory(dirUrl: String, auth: String): String? {
        val req = Request.Builder()
            .url("${dirUrl.trimEnd('/')}/")
            .header("Authorization", auth)
            .header("User-Agent", "WQStickerBridge-Android/1.6")
            .method("MKCOL", ByteArray(0).toRequestBody(null))
            .build()

        return client.newCall(req).execute().use { resp ->
            when {
                resp.code in 200..299 || resp.code == 405 || resp.code == 301 || resp.code == 409 -> null
                resp.code == 401 || resp.code == 403 -> "WebDAV 认证失败（${resp.code}），请检查账号与应用密码"
                else -> "创建云端目录失败（HTTP ${resp.code}）"
            }
        }
    }

    private fun downloadManifest(url: String, auth: String): JSONObject? {
        val req = Request.Builder()
            .url(url)
            .header("Authorization", auth)
            .header("User-Agent", "WQStickerBridge-Android/1.6")
            .get()
            .build()
        return client.newCall(req).execute().use { resp ->
            if (resp.code == 404) return@use null
            if (resp.code == 401 || resp.code == 403) {
                throw IllegalStateException("WebDAV 认证失败（${resp.code}），请检查账号与应用密码")
            }
            if (!resp.isSuccessful) return@use null
            runCatching { JSONObject(resp.body?.string().orEmpty()) }.getOrNull()
        }
    }

    private fun downloadBytes(url: String, auth: String): ByteArray? {
        val req = Request.Builder()
            .url(url)
            .header("Authorization", auth)
            .header("User-Agent", "WQStickerBridge-Android/1.6")
            .get()
            .build()
        return runCatching {
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) resp.body?.bytes() else null
            }
        }.getOrNull()
    }

    private fun putBytes(url: String, auth: String, bytes: ByteArray, mimeType: String): Boolean {
        val req = Request.Builder()
            .url(url)
            .header("Authorization", auth)
            .header("User-Agent", "WQStickerBridge-Android/1.7")
            .put(bytes.toRequestBody(mimeType.toMediaType()))
            .build()
        return client.newCall(req).execute().use { resp ->
            resp.isSuccessful || resp.code == 201 || resp.code == 204
        }
    }

    private fun deleteRemoteFile(url: String, auth: String) {
        runCatching {
            val req = Request.Builder()
                .url(url)
                .header("Authorization", auth)
                .header("User-Agent", "WQStickerBridge-Android/1.7")
                .delete()
                .build()
            client.newCall(req).execute().close()
        }
    }

    private fun formatToExt(format: String): String = when (format.uppercase()) {
        "GIF" -> ".gif"
        "JPG", "JPEG" -> ".jpg"
        "WEBP" -> ".webp"
        else -> ".png"
    }

    private fun isoUtcNow(): String = formatIsoUtc(System.currentTimeMillis())

    private fun formatIsoUtc(epochMs: Long): String {
        val sdf = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US)
        sdf.timeZone = TimeZone.getTimeZone("UTC")
        return sdf.format(Date(if (epochMs > 0L) epochMs else System.currentTimeMillis()))
    }

    private fun parseIsoUtcMs(iso: String): Long {
        if (iso.isBlank()) return 0L
        val clean = iso.trim().replace(Regex("\\.\\d+Z$"), "Z")
        return runCatching {
            val sdf = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US)
            sdf.timeZone = TimeZone.getTimeZone("UTC")
            sdf.parse(clean)?.time ?: 0L
        }.getOrDefault(0L)
    }
}
