package com.wqstickerbridge.android.data

import android.content.Context
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class StickerRepository(private val context: Context) {

    private val stickersDir = File(context.filesDir, "stickers").apply { mkdirs() }
    private val thumbsDir = File(context.filesDir, "thumbs").apply { mkdirs() }
    private val indexFile = File(context.filesDir, "library.json")
    private val deletedFile = File(context.filesDir, "deleted.json")
    private val readdedFile = File(context.filesDir, "readded.json")
    private val prefs = context.getSharedPreferences("wq_bridge_prefs", Context.MODE_PRIVATE)
    private val lock = Any()

    private val itemsById = LinkedHashMap<String, StickerItem>()
    private val deletedIds = LinkedHashMap<String, Long>()
    private val readdedIds = LinkedHashMap<String, Long>()

    private val _stickers = MutableStateFlow<List<StickerItem>>(emptyList())
    val stickers: StateFlow<List<StickerItem>> = _stickers.asStateFlow()

    private val _recentEmojis = MutableStateFlow<List<String>>(emptyList())
    val recentEmojis: StateFlow<List<String>> = _recentEmojis.asStateFlow()

    private val _pairingConfig = MutableStateFlow(loadPairingConfig())
    val pairingConfig: StateFlow<PairingConfig> = _pairingConfig.asStateFlow()

    private val _webDavConfig = MutableStateFlow(loadWebDavConfig())
    val webDavConfig: StateFlow<WebDavConfig> = _webDavConfig.asStateFlow()

    private val _s3Config = MutableStateFlow(loadS3Config())
    val s3Config: StateFlow<S3Config> = _s3Config.asStateFlow()

    private val _preferredSyncMode = MutableStateFlow(prefs.getString("sync_mode", "s3") ?: "s3")
    val preferredSyncMode: StateFlow<String> = _preferredSyncMode.asStateFlow()

    private val _autoRealtimeSync = MutableStateFlow(prefs.getBoolean("auto_realtime_sync", true))
    val autoRealtimeSync: StateFlow<Boolean> = _autoRealtimeSync.asStateFlow()

    init {
        loadAllFromDisk()
        _recentEmojis.value = loadRecentEmojis()
    }

    fun getSnapshot(): List<StickerItem> = synchronized(lock) {
        getOrderedUnsafe()
    }

    fun getById(id: String): StickerItem? = synchronized(lock) {
        itemsById[id]
    }

    fun savePairingConfig(config: PairingConfig) {
        prefs.edit()
            .putString("host", config.host.trim())
            .putInt("port", config.port)
            .putString("token", config.token.trim())
            .putString("pcName", config.pcName.trim())
            .putLong("lastSync", config.lastSyncEpochMs)
            .apply()
        _pairingConfig.value = config
    }

    private fun loadPairingConfig(): PairingConfig = PairingConfig(
        host = prefs.getString("host", "") ?: "",
        port = prefs.getInt("port", 19527),
        token = prefs.getString("token", "") ?: "",
        pcName = prefs.getString("pcName", "") ?: "",
        lastSyncEpochMs = prefs.getLong("lastSync", 0L)
    )

    fun saveWebDavConfig(config: WebDavConfig) {
        prefs.edit()
            .putString("webdav_url", config.baseUrl.trim())
            .putString("webdav_folder", config.remoteFolder.trim().ifBlank { "WQStickerBridge" })
            .putString("webdav_user", config.username.trim())
            .putString("webdav_pass", config.password)
            .putLong("webdav_lastSync", config.lastSyncEpochMs)
            .apply()
        _webDavConfig.value = config
    }

    private fun loadWebDavConfig(): WebDavConfig = WebDavConfig(
        baseUrl = prefs.getString("webdav_url", "https://dav.jianguoyun.com/dav/") ?: "https://dav.jianguoyun.com/dav/",
        remoteFolder = prefs.getString("webdav_folder", "WQStickerBridge") ?: "WQStickerBridge",
        username = prefs.getString("webdav_user", "") ?: "",
        password = prefs.getString("webdav_pass", "") ?: "",
        lastSyncEpochMs = prefs.getLong("webdav_lastSync", 0L)
    )

    fun saveS3Config(config: S3Config) {
        prefs.edit()
            .putString("s3_ep", config.endpoint.trim())
            .putString("s3_bucket", config.bucket.trim())
            .putString("s3_region", config.normalizedRegion)
            .putString("s3_prefix", config.keyPrefix.trim())
            .putString("s3_ak", config.accessKeyId.trim())
            .putString("s3_sk", config.secretAccessKey)
            .putBoolean("s3_path_style", config.forcePathStyle)
            .putLong("s3_lastSync", config.lastSyncEpochMs)
            .apply()
        _s3Config.value = config
    }

    private fun loadS3Config(): S3Config = S3Config(
        endpoint = prefs.getString("s3_ep", "") ?: "",
        bucket = prefs.getString("s3_bucket", "") ?: "",
        region = prefs.getString("s3_region", "auto") ?: "auto",
        keyPrefix = prefs.getString("s3_prefix", "WQStickerBridge") ?: "WQStickerBridge",
        accessKeyId = prefs.getString("s3_ak", "") ?: "",
        secretAccessKey = prefs.getString("s3_sk", "") ?: "",
        forcePathStyle = prefs.getBoolean("s3_path_style", true),
        lastSyncEpochMs = prefs.getLong("s3_lastSync", 0L)
    )

    fun setPreferredSyncMode(mode: String) {
        val clean = when (mode.lowercase()) {
            "lan" -> "lan"
            "webdav" -> "webdav"
            else -> "s3"
        }
        prefs.edit().putString("sync_mode", clean).apply()
        _preferredSyncMode.value = clean
    }

    fun setAutoRealtimeSync(enabled: Boolean) {
        prefs.edit().putBoolean("auto_realtime_sync", enabled).apply()
        _autoRealtimeSync.value = enabled
    }

    fun getLastCloudTag(): String? = prefs.getString("last_cloud_tag", null)

    fun saveLastCloudTag(tag: String) {
        prefs.edit().putString("last_cloud_tag", tag).apply()
    }

    fun getLastS3Tag(): String? = prefs.getString("last_s3_tag", null)

    fun saveLastS3Tag(tag: String) {
        prefs.edit().putString("last_s3_tag", tag).apply()
    }

    fun recordRecentEmoji(glyph: String) {
        if (glyph.isBlank()) return
        val cur = _recentEmojis.value.toMutableList()
        cur.remove(glyph)
        cur.add(0, glyph)
        val trimmed = cur.take(24)
        saveRecentEmojis(trimmed)
    }

    fun saveRecentEmojis(list: List<String>) {
        val clean = list.filter { it.isNotBlank() }.distinct().take(24)
        val arr = JSONArray()
        clean.forEach { arr.put(it) }
        prefs.edit().putString("recent_emojis", arr.toString()).apply()
        _recentEmojis.value = clean
    }

    private fun loadRecentEmojis(): List<String> {
        val raw = prefs.getString("recent_emojis", null) ?: return emptyList()
        return try {
            val arr = JSONArray(raw)
            (0 until arr.length()).mapNotNull { arr.optString(it).takeIf { s -> s.isNotBlank() } }
        } catch (_: Exception) {
            emptyList()
        }
    }

    suspend fun importUri(uri: Uri): StickerItem? = withContext(Dispatchers.IO) {
        val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
            ?: return@withContext null
        if (bytes.size < 64 || bytes.size > 25 * 1024 * 1024) return@withContext null

        val rawName = queryDisplayName(uri)
            ?.substringBeforeLast('.')
            ?.takeIf { it.isNotBlank() && it.length < 36 }
            ?: "手机表情_${SimpleDateFormat("MMdd_HHmmss", Locale.CHINA).format(Date())}"

        importBytes(bytes, displayName = rawName, source = "local")
    }

    fun importBytes(
        bytes: ByteArray,
        displayName: String,
        source: String = "local",
        forcedId: String? = null,
        forcedFormat: String? = null,
        forcedIsAnimated: Boolean? = null,
        isFavorite: Boolean = false,
        sortOrder: Int = 0,
        tags: String = "",
        thumbBytes: ByteArray? = null,
        forcedAddedAtEpochMs: Long? = null
    ): StickerItem? {
        val detected = detectImageFormat(bytes)
        val format = forcedFormat?.uppercase() ?: detected.first
        val isAnimated = forcedIsAnimated ?: detected.second
        val id = (forcedId?.takeIf { it.isNotBlank() } ?: sha256Prefix24(bytes)).lowercase()

        val ext = when (format) {
            "GIF" -> ".gif"
            "JPG", "JPEG" -> ".jpg"
            "WEBP" -> ".webp"
            else -> ".png"
        }

        val targetFile = File(stickersDir, "$id$ext")
        val thumbFile = File(thumbsDir, "$id.png")

        synchronized(lock) {
            if (source == "local") {
                val prevDel = deletedIds.remove(id)
                if (prevDel != null) {
                    readdedIds[id] = maxOf(System.currentTimeMillis(), prevDel + 1L)
                    saveDeletedUnsafe()
                    saveReaddedUnsafe()
                }
            }

            val existing = itemsById[id]
            if (existing != null && File(existing.filePath).exists()) {
                return existing
            }

            targetFile.writeBytes(bytes)
            if (thumbBytes != null && thumbBytes.size > 32) {
                thumbFile.writeBytes(thumbBytes)
            }

            val opts = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, opts)

            val effectiveAddedMs = forcedAddedAtEpochMs?.takeIf { it > 0L } ?: System.currentTimeMillis()
            val item = StickerItem(
                id = id,
                filePath = targetFile.absolutePath,
                thumbPath = if (thumbFile.exists()) thumbFile.absolutePath else targetFile.absolutePath,
                displayName = displayName.ifBlank { "表情_$id" },
                format = format,
                isAnimated = isAnimated,
                width = opts.outWidth.coerceAtLeast(0),
                height = opts.outHeight.coerceAtLeast(0),
                fileSize = bytes.size.toLong(),
                isFavorite = isFavorite,
                sortOrder = sortOrder,
                tags = tags,
                addedAtEpochMs = effectiveAddedMs,
                source = source
            )

            if (source == "local") {
                // Newly imported local sticker goes to top
                itemsById.values.forEach { old ->
                    itemsById[old.id] = old.copy(sortOrder = old.sortOrder + 1)
                }
            }
            itemsById[id] = item
            normalizeAndPublishUnsafe()
            return item
        }
    }

    fun updateFromRemoteMeta(
        id: String,
        displayName: String,
        isFavorite: Boolean,
        sortOrder: Int,
        tags: String
    ) {
        synchronized(lock) {
            val cur = itemsById[id] ?: return
            itemsById[id] = cur.copy(
                displayName = displayName.ifBlank { cur.displayName },
                isFavorite = isFavorite || cur.isFavorite,
                sortOrder = sortOrder,
                tags = tags.ifBlank { cur.tags },
                source = "pc_sync"
            )
            normalizeAndPublishUnsafe()
        }
    }

    fun markSyncedWithPc(oldId: String, newId: String) {
        synchronized(lock) {
            val cur = itemsById[oldId] ?: return
            if (oldId.equals(newId, ignoreCase = true)) {
                itemsById[oldId] = cur.copy(source = "pc_sync")
            } else {
                // Keep local file, align ID with PC's converted SHA-256 ID to avoid re-uploading!
                val oldFile = File(cur.filePath)
                val newFile = File(stickersDir, "$newId${cur.fileExtension}")
                if (oldFile.exists() && !newFile.exists()) {
                    oldFile.copyTo(newFile, overwrite = true)
                    oldFile.delete()
                }
                itemsById.remove(oldId)
                itemsById[newId.lowercase()] = cur.copy(
                    id = newId.lowercase(),
                    filePath = if (newFile.exists()) newFile.absolutePath else cur.filePath,
                    source = "pc_sync"
                )
            }
            normalizeAndPublishUnsafe()
        }
    }

    fun toggleFavorite(id: String): StickerItem? = synchronized(lock) {
        val cur = itemsById[id] ?: return@synchronized null
        val updated = cur.copy(isFavorite = !cur.isFavorite)
        itemsById[id] = updated
        normalizeAndPublishUnsafe()
        updated
    }

    fun rename(id: String, newName: String, newTags: String): StickerItem? = synchronized(lock) {
        val cur = itemsById[id] ?: return@synchronized null
        val updated = cur.copy(
            displayName = newName.trim().ifBlank { cur.displayName },
            tags = newTags.trim()
        )
        itemsById[id] = updated
        normalizeAndPublishUnsafe()
        updated
    }

    fun moveToFront(id: String) {
        synchronized(lock) {
            val ordered = getOrderedUnsafe().toMutableList()
            val idx = ordered.indexOfFirst { it.id == id }
            if (idx > 0) {
                val item = ordered.removeAt(idx)
                ordered.add(0, item)
                ordered.forEachIndexed { i, it ->
                    itemsById[it.id] = it.copy(sortOrder = i)
                }
                saveIndexUnsafe()
                _stickers.value = getOrderedUnsafe()
            }
        }
    }

    fun recordUse(id: String) {
        synchronized(lock) {
            val cur = itemsById[id] ?: return
            itemsById[id] = cur.copy(
                useCount = cur.useCount + 1,
                lastUsedAtEpochMs = System.currentTimeMillis()
            )
            saveIndexUnsafe()
            _stickers.value = getOrderedUnsafe()
        }
    }

    fun getDeletedIdsSnapshot(): Map<String, Long> = synchronized(lock) {
        HashMap(deletedIds)
    }

    fun getReaddedIdsSnapshot(): Map<String, Long> = synchronized(lock) {
        HashMap(readdedIds)
    }

    fun mergeDeletedIds(incoming: Map<String, Long>) {
        if (incoming.isEmpty()) return
        synchronized(lock) {
            var delChanged = false
            var readdChanged = false
            for ((rawId, ts) in incoming) {
                val id = rawId.trim().lowercase()
                if (id.isEmpty() || ts <= 0L) continue
                val readdTs = readdedIds[id] ?: 0L
                if (readdTs > ts) continue
                val cur = deletedIds[id]
                if (cur == null || ts > cur) {
                    deletedIds[id] = ts
                    delChanged = true
                }
                if (readdedIds.remove(id) != null) {
                    readdChanged = true
                }
            }
            if (delChanged) saveDeletedUnsafe()
            if (readdChanged) saveReaddedUnsafe()
        }
    }

    fun mergeReaddedIds(incoming: Map<String, Long>) {
        if (incoming.isEmpty()) return
        synchronized(lock) {
            var readdChanged = false
            var delChanged = false
            for ((rawId, ts) in incoming) {
                val id = rawId.trim().lowercase()
                if (id.isEmpty() || ts <= 0L) continue
                val delTs = deletedIds[id] ?: 0L
                if (delTs >= ts) continue
                val cur = readdedIds[id]
                if (cur == null || ts > cur) {
                    readdedIds[id] = ts
                    readdChanged = true
                }
                if (deletedIds.remove(id) != null) {
                    delChanged = true
                }
            }
            if (readdChanged) saveReaddedUnsafe()
            if (delChanged) saveDeletedUnsafe()
        }
    }

    fun clearDeletedTombstone(id: String) {
        synchronized(lock) {
            if (deletedIds.remove(id.trim().lowercase()) != null) {
                saveDeletedUnsafe()
            }
        }
    }

    fun deleteFromRemoteSync(id: String, deletedAtMs: Long): Boolean = synchronized(lock) {
        val key = id.trim().lowercase()
        val cur = deletedIds[key]
        if (cur == null || deletedAtMs > cur) {
            deletedIds[key] = deletedAtMs
            saveDeletedUnsafe()
        }
        if (readdedIds.remove(key) != null) {
            saveReaddedUnsafe()
        }
        val removed = itemsById.remove(key) ?: return@synchronized false
        runCatching { File(removed.filePath).delete() }
        if (removed.thumbPath != removed.filePath) {
            runCatching { File(removed.thumbPath).delete() }
        }
        normalizeAndPublishUnsafe()
        true
    }

    fun delete(id: String) {
        synchronized(lock) {
            val key = id.trim().lowercase()
            val prevReadd = readdedIds.remove(key) ?: 0L
            deletedIds[key] = maxOf(System.currentTimeMillis(), prevReadd + 1L)
            saveDeletedUnsafe()
            if (prevReadd > 0L) saveReaddedUnsafe()

            val removed = itemsById.remove(key) ?: itemsById.remove(id) ?: return
            runCatching { File(removed.filePath).delete() }
            if (removed.thumbPath != removed.filePath) {
                runCatching { File(removed.thumbPath).delete() }
            }
            normalizeAndPublishUnsafe()
        }
    }

    fun applyRemoteSortOrder(remoteOrderIds: List<String>) {
        synchronized(lock) {
            val rank = remoteOrderIds.withIndex().associate { it.value.lowercase() to it.index }
            val ordered = itemsById.values.sortedWith(
                compareBy<StickerItem> { rank[it.id.lowercase()] ?: Int.MAX_VALUE }
                    .thenBy { it.sortOrder }
                    .thenByDescending { it.addedAtEpochMs }
            )
            ordered.forEachIndexed { idx, item ->
                itemsById[item.id] = item.copy(sortOrder = idx)
            }
            saveIndexUnsafe()
            _stickers.value = getOrderedUnsafe()
        }
    }

    private fun loadAllFromDisk() {
        synchronized(lock) {
            itemsById.clear()
            loadDeletedUnsafe()
            loadReaddedUnsafe()
            if (indexFile.exists()) {
                runCatching {
                    val arr = JSONArray(indexFile.readText())
                    for (i in 0 until arr.length()) {
                        val o = arr.getJSONObject(i)
                        val filePath = o.optString("filePath")
                        val id = o.optString("id")
                        if (id.isNotBlank() && File(filePath).exists()) {
                            itemsById[id] = StickerItem(
                                id = id,
                                filePath = filePath,
                                thumbPath = o.optString("thumbPath", filePath),
                                displayName = o.optString("displayName", "表情"),
                                format = o.optString("format", "PNG"),
                                isAnimated = o.optBoolean("isAnimated", false),
                                width = o.optInt("width", 0),
                                height = o.optInt("height", 0),
                                fileSize = o.optLong("fileSize", File(filePath).length()),
                                isFavorite = o.optBoolean("isFavorite", false),
                                sortOrder = o.optInt("sortOrder", i),
                                tags = o.optString("tags", ""),
                                useCount = o.optInt("useCount", 0),
                                addedAtEpochMs = o.optLong("addedAtEpochMs", 0L),
                                lastUsedAtEpochMs = o.optLong("lastUsedAtEpochMs", 0L),
                                source = o.optString("source", "local")
                            )
                        }
                    }
                }
            }
            _stickers.value = getOrderedUnsafe()
        }
    }

    private fun getOrderedUnsafe(): List<StickerItem> =
        itemsById.values.sortedWith(
            compareBy<StickerItem> { it.sortOrder }
                .thenByDescending { it.addedAtEpochMs }
        )

    private fun normalizeAndPublishUnsafe() {
        val ordered = getOrderedUnsafe()
        ordered.forEachIndexed { idx, item ->
            itemsById[item.id] = item.copy(sortOrder = idx)
        }
        saveIndexUnsafe()
        _stickers.value = getOrderedUnsafe()
    }

    private fun saveIndexUnsafe() {
        runCatching {
            val arr = JSONArray()
            getOrderedUnsafe().forEach { item ->
                arr.put(
                    JSONObject().apply {
                        put("id", item.id)
                        put("filePath", item.filePath)
                        put("thumbPath", item.thumbPath)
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
                        put("addedAtEpochMs", item.addedAtEpochMs)
                        put("lastUsedAtEpochMs", item.lastUsedAtEpochMs)
                        put("source", item.source)
                    }
                )
            }
            val tmp = File(indexFile.parentFile, "library.json.tmp")
            tmp.writeText(arr.toString())
            if (!tmp.renameTo(indexFile)) {
                indexFile.writeText(arr.toString())
                tmp.delete()
            }
        }
    }

    private fun loadDeletedUnsafe() {
        deletedIds.clear()
        if (!deletedFile.exists()) return
        runCatching {
            val obj = JSONObject(deletedFile.readText())
            val cutoff = System.currentTimeMillis() - 180L * 24 * 3600 * 1000
            val keys = obj.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                val v = obj.optLong(k, 0L)
                if (k.isNotBlank() && v >= cutoff) {
                    deletedIds[k.trim().lowercase()] = v
                }
            }
        }
    }

    private fun saveDeletedUnsafe() {
        runCatching {
            val cutoff = System.currentTimeMillis() - 180L * 24 * 3600 * 1000
            val obj = JSONObject()
            deletedIds.entries
                .filter { it.value >= cutoff }
                .sortedByDescending { it.value }
                .take(5000)
                .forEach { obj.put(it.key, it.value) }
            val tmp = File(deletedFile.parentFile, "deleted.json.tmp")
            tmp.writeText(obj.toString())
            if (!tmp.renameTo(deletedFile)) {
                deletedFile.writeText(obj.toString())
                tmp.delete()
            }
        }
    }

    private fun loadReaddedUnsafe() {
        readdedIds.clear()
        if (!readdedFile.exists()) return
        runCatching {
            val obj = JSONObject(readdedFile.readText())
            val cutoff = System.currentTimeMillis() - 180L * 24 * 3600 * 1000
            val keys = obj.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                val v = obj.optLong(k, 0L)
                if (k.isNotBlank() && v >= cutoff) {
                    readdedIds[k.trim().lowercase()] = v
                }
            }
        }
    }

    private fun saveReaddedUnsafe() {
        runCatching {
            val cutoff = System.currentTimeMillis() - 180L * 24 * 3600 * 1000
            val obj = JSONObject()
            readdedIds.entries
                .filter { it.value >= cutoff }
                .sortedByDescending { it.value }
                .take(5000)
                .forEach { obj.put(it.key, it.value) }
            val tmp = File(readdedFile.parentFile, "readded.json.tmp")
            tmp.writeText(obj.toString())
            if (!tmp.renameTo(readdedFile)) {
                readdedFile.writeText(obj.toString())
                tmp.delete()
            }
        }
    }

    private fun queryDisplayName(uri: Uri): String? {
        return runCatching {
            context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
                ?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
        }.getOrNull()
    }

    companion object {
        fun sha256Prefix24(bytes: ByteArray): String {
            val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
            val sb = StringBuilder(24)
            for (i in 0 until 12) {
                sb.append(String.format("%02x", digest[i]))
            }
            return sb.toString()
        }

        fun detectImageFormat(bytes: ByteArray): Pair<String, Boolean> {
            if (bytes.size >= 6) {
                val h6 = String(bytes, 0, 6, Charsets.US_ASCII)
                if (h6 == "GIF87a" || h6 == "GIF89a") return "GIF" to true
            }
            if (bytes.size >= 8 &&
                bytes[0] == 0x89.toByte() && bytes[1] == 0x50.toByte() &&
                bytes[2] == 0x4E.toByte() && bytes[3] == 0x47.toByte()
            ) {
                return "PNG" to false
            }
            if (bytes.size >= 3 &&
                bytes[0] == 0xFF.toByte() && bytes[1] == 0xD8.toByte() && bytes[2] == 0xFF.toByte()
            ) {
                return "JPG" to false
            }
            if (bytes.size >= 12 &&
                String(bytes, 0, 4, Charsets.US_ASCII) == "RIFF" &&
                String(bytes, 8, 4, Charsets.US_ASCII) == "WEBP"
            ) {
                // Check for ANIM chunk inside WebP
                val headStr = String(bytes, 0, bytes.size.coerceAtMost(256), Charsets.ISO_8859_1)
                return "WEBP" to headStr.contains("ANIM")
            }
            return "PNG" to false
        }
    }
}
