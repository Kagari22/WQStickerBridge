package com.wqstickerbridge.android.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

class LanSyncEngine(
    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(25, TimeUnit.SECONDS)
        .writeTimeout(25, TimeUnit.SECONDS)
        .build()
) {

    suspend fun ping(config: PairingConfig): PingResult = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext PingResult(reachable = false, error = "请先填写电脑 IP 和同步码")
        }
        try {
            val req = Request.Builder()
                .url("${config.baseUrl}/api/ping")
                .header("X-WQ-Token", config.token.trim())
                .get()
                .build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext PingResult(reachable = false, error = "HTTP ${resp.code}")
                }
                val body = resp.body?.string().orEmpty()
                val obj = JSONObject(body)
                PingResult(
                    reachable = obj.optString("app") == "WQStickerBridge",
                    tokenValid = obj.optBoolean("tokenValid", false),
                    deviceName = obj.optString("device", "桌面端"),
                    version = obj.optString("version", ""),
                    stickerCount = obj.optInt("stickerCount", 0)
                )
            }
        } catch (e: Exception) {
            PingResult(
                reachable = false,
                error = "连接失败：${e.localizedMessage ?: "请确认与电脑在同一 Wi-Fi 且电脑端已开启同步"}"
            )
        }
    }

    suspend fun syncBidirectional(
        config: PairingConfig,
        repository: StickerRepository,
        onProgress: (SyncProgress) -> Unit = {}
    ): SyncSummary = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext SyncSummary(success = false, errorMessage = "请先扫码或输入电脑 IP 与 6 位同步码")
        }

        try {
            onProgress(SyncProgress("正在连接电脑拉取表情清单..."))

            val manifestReq = Request.Builder()
                .url("${config.baseUrl}/api/manifest")
                .header("X-WQ-Token", config.token.trim())
                .get()
                .build()

            val manifestJson: JSONObject = client.newCall(manifestReq).execute().use { resp ->
                if (resp.code == 401) {
                    return@withContext SyncSummary(success = false, errorMessage = "同步码错误，请核对电脑端 6 位同步码或重新扫码")
                }
                if (!resp.isSuccessful) {
                    return@withContext SyncSummary(success = false, errorMessage = "电脑端返回异常：HTTP ${resp.code}")
                }
                JSONObject(resp.body?.string().orEmpty())
            }

            val pcDevice = manifestJson.optString("device", config.pcName.ifBlank { "电脑端" })
            val remoteArray = manifestJson.optJSONArray("stickers") ?: JSONArray()

            val remoteIds = mutableListOf<String>()
            val remoteById = LinkedHashMap<String, JSONObject>()
            for (i in 0 until remoteArray.length()) {
                val obj = remoteArray.getJSONObject(i)
                val id = obj.optString("id").lowercase()
                if (id.isNotBlank()) {
                    remoteIds.add(id)
                    remoteById[id] = obj
                }
            }

            // Reconcile LWW-Element-Set tombstones over LAN too so deleted stickers never resurrect
            val remoteDelMap = LinkedHashMap<String, Long>()
            val remoteDelObj = manifestJson.optJSONObject("deletedIds")
            if (remoteDelObj != null) {
                val keys = remoteDelObj.keys()
                while (keys.hasNext()) {
                    val k = keys.next()
                    val ts = remoteDelObj.optLong(k, 0L)
                    if (k.isNotBlank() && ts > 0L) remoteDelMap[k.trim().lowercase()] = ts
                }
            }
            val remoteReaddMap = LinkedHashMap<String, Long>()
            val remoteReaddObj = manifestJson.optJSONObject("readdedIds")
            if (remoteReaddObj != null) {
                val keys = remoteReaddObj.keys()
                while (keys.hasNext()) {
                    val k = keys.next()
                    val ts = remoteReaddObj.optLong(k, 0L)
                    if (k.isNotBlank() && ts > 0L) remoteReaddMap[k.trim().lowercase()] = ts
                }
            }

            val (mergedDeleted, mergedReadded) = WebDavSyncEngine.reconcileTombstones(
                localDeleted = repository.getDeletedIdsSnapshot(),
                remoteDeleted = remoteDelMap,
                localReadded = repository.getReaddedIdsSnapshot(),
                remoteReadded = remoteReaddMap
            )

            // Push local tombstones & explicit re-adds to PC
            if (mergedDeleted.isNotEmpty() || mergedReadded.isNotEmpty()) {
                runCatching {
                    val bodyObj = JSONObject().apply {
                        put("deletedIds", JSONObject().apply { mergedDeleted.forEach { (k, v) -> put(k, v) } })
                        put("readdedIds", JSONObject().apply { mergedReadded.forEach { (k, v) -> put(k, v) } })
                    }
                    val delReq = Request.Builder()
                        .url("${config.baseUrl}/api/deleted")
                        .header("X-WQ-Token", config.token.trim())
                        .post(bodyObj.toString().toRequestBody("application/json; charset=utf-8".toMediaType()))
                        .build()
                    client.newCall(delReq).execute().close()
                }
            }

            val preLocal = repository.getSnapshot().associateBy { it.id.lowercase() }
            var deletedCount = 0
            for ((id, delTs) in mergedDeleted) {
                if (preLocal.containsKey(id)) {
                    if (repository.deleteFromRemoteSync(id, delTs)) deletedCount++
                }
                remoteById.remove(id)
                remoteIds.remove(id)
            }
            for (id in mergedReadded.keys) {
                repository.clearDeletedTombstone(id)
            }
            repository.mergeDeletedIds(mergedDeleted)
            repository.mergeReaddedIds(mergedReadded)

            val localSnapshot = repository.getSnapshot()
            val localById = localSnapshot.associateBy { it.id.lowercase() }

            // 1. Download missing stickers from PC -> Android
            val toDownload = remoteById.entries.filter { !localById.containsKey(it.key) }
            val toUpload = localSnapshot.filter { !remoteById.containsKey(it.id.lowercase()) }
            val totalOps = toDownload.size + toUpload.size
            var completedOps = 0
            var downloaded = 0
            var uploaded = 0
            var skipped = 0

            for ((id, meta) in toDownload) {
                completedOps++
                val name = meta.optString("displayName", "表情")
                onProgress(SyncProgress("正在下载「$name」($completedOps/$totalOps)", completedOps, totalOps))

                val bytes = downloadBytes("${config.baseUrl}/api/sticker/$id", config.token)
                if (bytes != null && bytes.size >= 64) {
                    val thumb = downloadBytes("${config.baseUrl}/api/thumb/$id", config.token)
                    repository.importBytes(
                        bytes = bytes,
                        displayName = name,
                        source = "pc_sync",
                        forcedId = id,
                        forcedFormat = meta.optString("format", "PNG"),
                        forcedIsAnimated = meta.optBoolean("isAnimated", false),
                        isFavorite = meta.optBoolean("isFavorite", false),
                        sortOrder = meta.optInt("sortOrder", 0),
                        tags = meta.optString("tags", ""),
                        thumbBytes = thumb
                    )
                    downloaded++
                }
            }

            // 2. Merge metadata for stickers already present on both sides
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

            // 3. Upload newly added phone stickers -> PC
            for (localItem in toUpload) {
                completedOps++
                onProgress(SyncProgress("正在回传手机表情「${localItem.displayName}」($completedOps/$totalOps)", completedOps, totalOps))

                val file = File(localItem.filePath)
                if (!file.exists()) continue
                val bytes = file.readBytes()
                val uploadReq = Request.Builder()
                    .url("${config.baseUrl}/api/sticker")
                    .header("X-WQ-Token", config.token.trim())
                    .header("X-WQ-Name", URLEncoder.encode(localItem.displayName, "UTF-8"))
                    .header("X-WQ-Favorite", if (localItem.isFavorite) "1" else "0")
                    .header("X-WQ-Tags", URLEncoder.encode(localItem.tags, "UTF-8"))
                    .post(bytes.toRequestBody(localItem.mimeType.toMediaType()))
                    .build()

                client.newCall(uploadReq).execute().use { resp ->
                    if (resp.isSuccessful) {
                        val resObj = runCatching { JSONObject(resp.body?.string().orEmpty()) }.getOrNull()
                        val serverId = resObj?.optJSONObject("item")?.optString("id").orEmpty()
                        if (serverId.isNotBlank()) {
                            repository.markSyncedWithPc(localItem.id, serverId)
                        }
                        uploaded++
                    }
                }
            }

            // 4. Sync recent Emojis bidirectionally
            onProgress(SyncProgress("正在同步常用 Emoji 与排序...", totalOps, totalOps))
            syncRecentEmojis(config, repository, manifestJson.optJSONArray("recentEmojis"))

            if (remoteIds.isNotEmpty() && uploaded == 0) {
                repository.applyRemoteSortOrder(remoteIds)
            }

            repository.savePairingConfig(
                config.copy(
                    pcName = pcDevice,
                    lastSyncEpochMs = System.currentTimeMillis()
                )
            )

            SyncSummary(
                success = true,
                pcDeviceName = pcDevice,
                downloadedCount = downloaded,
                uploadedCount = uploaded,
                skippedCount = skipped,
                deletedCount = deletedCount
            )
        } catch (e: Exception) {
            SyncSummary(
                success = false,
                errorMessage = "同步中断：${e.localizedMessage ?: "无法连接电脑端，请确认同一 Wi-Fi 与防火墙放行"}"
            )
        }
    }

    suspend fun pushMetaChange(config: PairingConfig, item: StickerItem, moveToFront: Boolean = false) =
        withContext(Dispatchers.IO) {
            if (!config.isConfigured) return@withContext
            runCatching {
                val payload = JSONObject().apply {
                    put("displayName", item.displayName)
                    put("isFavorite", item.isFavorite)
                    put("tags", item.tags)
                    put("moveToFront", moveToFront)
                }
                val req = Request.Builder()
                    .url("${config.baseUrl}/api/meta/${item.id}")
                    .header("X-WQ-Token", config.token.trim())
                    .post(payload.toString().toRequestBody("application/json; charset=utf-8".toMediaType()))
                    .build()
                client.newCall(req).execute().close()
            }
        }

    private fun downloadBytes(url: String, token: String): ByteArray? {
        val req = Request.Builder()
            .url(url)
            .header("X-WQ-Token", token.trim())
            .get()
            .build()
        return runCatching {
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) resp.body?.bytes() else null
            }
        }.getOrNull()
    }

    private fun syncRecentEmojis(
        config: PairingConfig,
        repository: StickerRepository,
        remoteRecent: JSONArray?
    ) {
        val localRecent = repository.recentEmojis.value
        val merged = mutableListOf<String>()
        localRecent.forEach { if (it.isNotBlank() && !merged.contains(it)) merged.add(it) }
        if (remoteRecent != null) {
            for (i in 0 until remoteRecent.length()) {
                val g = remoteRecent.optString(i)
                if (g.isNotBlank() && !merged.contains(g)) merged.add(g)
            }
        }

        val payload = JSONObject().apply {
            val arr = JSONArray()
            merged.take(24).forEach { arr.put(it) }
            put("recentEmojis", arr)
        }

        runCatching {
            val req = Request.Builder()
                .url("${config.baseUrl}/api/emojis/recent")
                .header("X-WQ-Token", config.token.trim())
                .post(payload.toString().toRequestBody("application/json; charset=utf-8".toMediaType()))
                .build()
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) {
                    val obj = JSONObject(resp.body?.string().orEmpty())
                    val serverArr = obj.optJSONArray("recentEmojis")
                    if (serverArr != null) {
                        val finalList = (0 until serverArr.length()).mapNotNull {
                            serverArr.optString(it).takeIf { s -> s.isNotBlank() }
                        }
                        repository.saveRecentEmojis(finalList)
                        return
                    }
                }
            }
        }
        repository.saveRecentEmojis(merged.take(24))
    }
}
