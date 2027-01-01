package com.wqstickerbridge.android.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.URI
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.TimeUnit
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * Pure-Kotlin AWS Signature Version 4 (AWS4-HMAC-SHA256) signer — zero extra dependencies.
 * Works with Cloudflare R2, Tencent COS, Aliyun OSS, Qiniu Kodo S3, MinIO, Backblaze B2, and AWS S3.
 */
object S3SigV4Signer {
    const val EMPTY_PAYLOAD_SHA256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"

    data class TargetUrl(val fullUrl: String, val hostHeader: String, val canonicalPath: String, val canonicalQuery: String)

    fun buildTarget(config: S3Config, objectKey: String?, queryParams: Map<String, String> = emptyMap()): TargetUrl {
        var rawEp = config.endpoint.trim().trimEnd('/')
        if (!rawEp.startsWith("http://", true) && !rawEp.startsWith("https://", true)) {
            rawEp = "https://$rawEp"
        }
        val uri = URI(rawEp)
        val scheme = uri.scheme ?: "https"
        val host = uri.host ?: ""
        val port = uri.port
        val defaultPort = (scheme.equals("https", true) && (port == -1 || port == 443)) ||
            (scheme.equals("http", true) && (port == -1 || port == 80))
        val portSuffix = if (defaultPort || port == -1) "" else ":$port"

        val bucket = config.bucket.trim().trim('/')
        val basePath = (uri.rawPath ?: "").trimEnd('/')
        val alreadyHasBucketHost = host.startsWith("$bucket.", ignoreCase = true)
        val isIp = host.all { it.isDigit() || it == '.' || it == ':' }
        val usePathStyle = config.forcePathStyle || alreadyHasBucketHost || isIp

        val targetHost: String
        val path: String
        if (!usePathStyle) {
            targetHost = "$bucket.$host"
            path = if (objectKey.isNullOrEmpty()) "/" else "/${encodeObjectPath(objectKey)}"
        } else if (alreadyHasBucketHost) {
            targetHost = host
            val prefix = if (basePath.isEmpty()) "/" else "$basePath/"
            path = if (objectKey.isNullOrEmpty()) prefix else "$prefix${encodeObjectPath(objectKey)}"
        } else {
            targetHost = host
            val bucketPath = if (basePath.isEmpty()) "/${encodeUriSegment(bucket)}" else "$basePath/${encodeUriSegment(bucket)}"
            path = if (objectKey.isNullOrEmpty()) "$bucketPath/" else "$bucketPath/${encodeObjectPath(objectKey)}"
        }

        val canonicalQuery = buildCanonicalQuery(queryParams)
        val fullUrl = if (canonicalQuery.isEmpty()) {
            "$scheme://$targetHost$portSuffix$path"
        } else {
            "$scheme://$targetHost$portSuffix$path?$canonicalQuery"
        }
        return TargetUrl(fullUrl, "$targetHost$portSuffix", path, canonicalQuery)
    }

    fun buildSignedRequest(
        method: String,
        config: S3Config,
        objectKey: String?,
        payload: ByteArray? = null,
        contentType: String? = null,
        queryParams: Map<String, String> = emptyMap(),
        utcEpochMs: Long = System.currentTimeMillis()
    ): Request {
        val target = buildTarget(config, objectKey, queryParams)
        val amzDate = formatUtc(utcEpochMs, "yyyyMMdd'T'HHmmss'Z'")
        val dateStamp = formatUtc(utcEpochMs, "yyyyMMdd")
        val region = config.normalizedRegion

        val payloadHash = if (payload == null || payload.isEmpty()) EMPTY_PAYLOAD_SHA256 else sha256Hex(payload)
        val canonicalHeaders =
            "host:${target.hostHeader}\n" +
                "x-amz-content-sha256:$payloadHash\n" +
                "x-amz-date:$amzDate\n"
        val signedHeaders = "host;x-amz-content-sha256;x-amz-date"

        val canonicalRequest = buildString {
            append(method.uppercase(Locale.US)).append('\n')
            append(target.canonicalPath).append('\n')
            append(target.canonicalQuery).append('\n')
            append(canonicalHeaders).append('\n')
            append(signedHeaders).append('\n')
            append(payloadHash)
        }

        val credentialScope = "$dateStamp/$region/s3/aws4_request"
        val stringToSign =
            "AWS4-HMAC-SHA256\n" +
                "$amzDate\n" +
                "$credentialScope\n" +
                sha256Hex(canonicalRequest.toByteArray(StandardCharsets.UTF_8))

        val signingKey = deriveSigningKey(config.secretAccessKey, dateStamp, region, "s3")
        val signature = toLowerHex(hmacSha256(signingKey, stringToSign.toByteArray(StandardCharsets.UTF_8)))
        val authHeader = "AWS4-HMAC-SHA256 Credential=${config.accessKeyId.trim()}/$credentialScope, " +
            "SignedHeaders=$signedHeaders, Signature=$signature"

        val builder = Request.Builder()
            .url(target.fullUrl)
            .header("Host", target.hostHeader)
            .header("x-amz-date", amzDate)
            .header("x-amz-content-sha256", payloadHash)
            .header("Authorization", authHeader)
            .header("User-Agent", "WQStickerBridge-Android/1.8")

        val body = payload?.toRequestBody(contentType?.toMediaType())
        return when (method.uppercase(Locale.US)) {
            "GET" -> builder.get().build()
            "HEAD" -> builder.head().build()
            "DELETE" -> builder.delete().build()
            "PUT" -> builder.put(body ?: ByteArray(0).toRequestBody(contentType?.toMediaType())).build()
            else -> builder.method(method.uppercase(Locale.US), body).build()
        }
    }

    fun buildCanonicalQuery(params: Map<String, String>): String {
        if (params.isEmpty()) return ""
        return params.entries
            .map { encodeUriSegment(it.key) to encodeUriSegment(it.value) }
            .sortedWith(compareBy<Pair<String, String>> { it.first }.thenBy { it.second })
            .joinToString("&") { "${it.first}=${it.second}" }
    }

    fun encodeObjectPath(key: String): String =
        key.trimStart('/').split('/').filter { it.isNotEmpty() }.joinToString("/") { encodeUriSegment(it) }

    fun encodeUriSegment(value: String): String {
        if (value.isEmpty()) return ""
        val sb = StringBuilder(value.length * 2)
        for (b in value.toByteArray(StandardCharsets.UTF_8)) {
            val c = b.toInt() and 0xFF
            val unreserved = (c in 'A'.code..'Z'.code) ||
                (c in 'a'.code..'z'.code) ||
                (c in '0'.code..'9'.code) ||
                c == '-'.code || c == '_'.code || c == '.'.code || c == '~'.code
            if (unreserved) sb.append(c.toChar()) else sb.append(String.format(Locale.US, "%%%02X", c))
        }
        return sb.toString()
    }

    private fun deriveSigningKey(secretKey: String, dateStamp: String, region: String, service: String): ByteArray {
        val kDate = hmacSha256("AWS4$secretKey".toByteArray(StandardCharsets.UTF_8), dateStamp.toByteArray(StandardCharsets.UTF_8))
        val kRegion = hmacSha256(kDate, region.toByteArray(StandardCharsets.UTF_8))
        val kService = hmacSha256(kRegion, service.toByteArray(StandardCharsets.UTF_8))
        return hmacSha256(kService, "aws4_request".toByteArray(StandardCharsets.UTF_8))
    }

    private fun hmacSha256(key: ByteArray, data: ByteArray): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(key, "HmacSHA256"))
        return mac.doFinal(data)
    }

    fun sha256Hex(data: ByteArray): String = toLowerHex(MessageDigest.getInstance("SHA-256").digest(data))

    private fun toLowerHex(bytes: ByteArray): String {
        val sb = StringBuilder(bytes.size * 2)
        for (b in bytes) sb.append(String.format(Locale.US, "%02x", b))
        return sb.toString()
    }

    private fun formatUtc(epochMs: Long, pattern: String): String {
        val sdf = SimpleDateFormat(pattern, Locale.US)
        sdf.timeZone = TimeZone.getTimeZone("UTC")
        return sdf.format(Date(epochMs))
    }
}

/**
 * S3-compatible object storage bidirectional sync engine for Android (5G / Wi-Fi).
 * 100% protocol-compatible with Desktop S3SyncService.cs (version: 2 LWW-Element-Set causal tombstones).
 */
class S3SyncEngine(
    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(12, TimeUnit.SECONDS)
        .readTimeout(40, TimeUnit.SECONDS)
        .writeTimeout(40, TimeUnit.SECONDS)
        .build()
) {

    suspend fun probeRemoteManifest(config: S3Config): WebDavSyncEngine.ManifestProbe = withContext(Dispatchers.IO) {
        if (!config.isConfigured) return@withContext WebDavSyncEngine.ManifestProbe(false, null, false, false)
        try {
            val req = S3SigV4Signer.buildSignedRequest("HEAD", config, config.buildObjectKey("manifest.json"))
            client.newCall(req).execute().use { resp ->
                if (resp.code == 429 || resp.code == 503) {
                    return@withContext WebDavSyncEngine.ManifestProbe(false, null, rateLimited = true, reachable = true)
                }
                if (resp.code == 404) {
                    return@withContext WebDavSyncEngine.ManifestProbe(false, null, false, reachable = true)
                }
                if (!resp.isSuccessful) {
                    return@withContext WebDavSyncEngine.ManifestProbe(false, null, false, reachable = false)
                }
                val tag = resp.header("ETag")?.trim()?.takeIf { it.isNotEmpty() }
                    ?: resp.header("Last-Modified")?.trim()?.takeIf { it.isNotEmpty() }
                    ?: resp.header("Content-Length")?.let { "len:$it" }
                WebDavSyncEngine.ManifestProbe(exists = true, changeTag = tag, rateLimited = false, reachable = true)
            }
        } catch (_: Exception) {
            WebDavSyncEngine.ManifestProbe(false, null, false, false)
        }
    }

    suspend fun syncIfRemoteChanged(
        config: S3Config,
        repository: StickerRepository,
        forcePushLocal: Boolean = false,
        onProgress: (SyncProgress) -> Unit = {}
    ): SyncSummary? {
        if (!config.isConfigured) return null
        if (!forcePushLocal) {
            val probe = probeRemoteManifest(config)
            if (!probe.reachable || probe.rateLimited) return null
            val lastTag = repository.getLastS3Tag()
            if (probe.exists && !probe.changeTag.isNullOrEmpty() && probe.changeTag == lastTag) {
                return null
            }
        }
        return syncBidirectional(config, repository, onProgress)
    }

    suspend fun testConnection(config: S3Config): PingResult = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext PingResult(reachable = false, error = "请填写完整的 S3 Endpoint、Bucket、AccessKey 和 SecretKey")
        }
        try {
            val listReq = S3SigV4Signer.buildSignedRequest(
                "GET",
                config,
                null,
                queryParams = mapOf("list-type" to "2", "max-keys" to "1")
            )
            client.newCall(listReq).execute().use { resp ->
                if (resp.isSuccessful) {
                    return@withContext PingResult(
                        reachable = true,
                        tokenValid = true,
                        deviceName = "S3 · ${config.bucket.trim()}"
                    )
                }
                if (resp.code == 403 || resp.code == 405) {
                    val headReq = S3SigV4Signer.buildSignedRequest("HEAD", config, config.buildObjectKey("manifest.json"))
                    client.newCall(headReq).execute().use { hr ->
                        if (hr.isSuccessful || hr.code == 404) {
                            return@withContext PingResult(
                                reachable = true,
                                tokenValid = true,
                                deviceName = "S3 · ${config.bucket.trim()}"
                            )
                        }
                    }
                }
                val body = runCatching { resp.body?.string().orEmpty() }.getOrDefault("")
                PingResult(reachable = false, error = formatS3Error(resp.code, body))
            }
        } catch (e: Exception) {
            PingResult(reachable = false, error = "连接 S3 失败：${e.localizedMessage ?: "请检查网络与 Endpoint"}")
        }
    }

    suspend fun syncBidirectional(
        config: S3Config,
        repository: StickerRepository,
        onProgress: (SyncProgress) -> Unit = {}
    ): SyncSummary = withContext(Dispatchers.IO) {
        if (!config.isConfigured) {
            return@withContext SyncSummary(success = false, errorMessage = "请先填写完整的 S3 配置或扫描电脑端二维码")
        }
        if (!sharedSyncMutex.tryLock()) {
            return@withContext SyncSummary(success = false, errorMessage = "已有同步任务正在进行中，请稍候")
        }

        try {
            val manifestKey = config.buildObjectKey("manifest.json")

            // 1. Download remote manifest.json
            onProgress(SyncProgress("正在读取 S3 云端表情清单..."))
            val remoteManifest = downloadManifest(config, manifestKey)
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

            // Reconcile LWW-Element-Set tombstones & explicit re-adds
            val remoteDelMap = parseTimestampMap(remoteManifest?.optJSONObject("deletedIds"))
            val remoteReaddMap = parseTimestampMap(remoteManifest?.optJSONObject("readdedIds"))
            val (mergedDeleted, mergedReadded) = WebDavSyncEngine.reconcileTombstones(
                localDeleted = repository.getDeletedIdsSnapshot(),
                remoteDeleted = remoteDelMap,
                localReadded = repository.getReaddedIdsSnapshot(),
                remoteReadded = remoteReaddMap
            )

            var deletedLocally = 0
            var deletedRemotely = 0

            val preLocalById = repository.getSnapshot().associateBy { it.id.lowercase() }
            for ((id, delTs) in mergedDeleted) {
                if (preLocalById.containsKey(id)) {
                    if (repository.deleteFromRemoteSync(id, delTs)) deletedLocally++
                }
            }

            for ((id, _) in mergedDeleted) {
                val remoteMeta = remoteById[id] ?: continue
                val format = remoteMeta.optString("format", "PNG")
                val fileName = remoteMeta.optString("fileName", "").ifBlank { "$id${formatToExt(format)}" }
                deleteObject(config, config.buildObjectKey("stickers/$fileName"))
                remoteById.remove(id)
                remoteOrderIds.remove(id)
                deletedRemotely++
            }

            for (id in mergedReadded.keys) repository.clearDeletedTombstone(id)
            repository.mergeDeletedIds(mergedDeleted)
            repository.mergeReaddedIds(mergedReadded)

            val localSnapshot = repository.getSnapshot()
            val localById = localSnapshot.associateBy { it.id.lowercase() }

            val toDownload = remoteById.entries.filter { !localById.containsKey(it.key) }
            val toUpload = localSnapshot.filter { !remoteById.containsKey(it.id.lowercase()) && File(it.filePath).exists() }

            val totalOps = toDownload.size + toUpload.size
            var doneOps = 0
            var downloaded = 0
            var uploaded = 0
            var skipped = 0

            // 2. S3 -> Android
            for ((id, meta) in toDownload) {
                doneOps++
                val name = meta.optString("displayName", "表情")
                onProgress(SyncProgress("正在从 S3 下载「$name」($doneOps/$totalOps)", doneOps, totalOps))

                val format = meta.optString("format", "PNG")
                val fileName = meta.optString("fileName", "").ifBlank { "$id${formatToExt(format)}" }
                val bytes = downloadBytes(config, config.buildObjectKey("stickers/$fileName"))
                if (bytes != null && bytes.size >= 64) {
                    val originAddedMs = parseIsoUtcMs(meta.optString("addedAtUtc", ""))
                    repository.importBytes(
                        bytes = bytes,
                        displayName = name,
                        source = "cloud_sync",
                        forcedId = id,
                        forcedFormat = format,
                        forcedIsAnimated = meta.optBoolean("isAnimated", format.equals("GIF", true)),
                        isFavorite = meta.optBoolean("isFavorite", false),
                        sortOrder = meta.optInt("sortOrder", 0),
                        tags = meta.optString("tags", ""),
                        forcedAddedAtEpochMs = originAddedMs.takeIf { it > 0L }
                    )
                    downloaded++
                }
            }

            // 3. Merge metadata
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

            // 4. Android -> S3
            for (localItem in toUpload) {
                doneOps++
                onProgress(SyncProgress("正在上传到 S3「${localItem.displayName}」($doneOps/$totalOps)", doneOps, totalOps))

                val bytes = File(localItem.filePath).readBytes()
                val fileName = "${localItem.id}${localItem.fileExtension}"
                val putRes = putBytes(config, config.buildObjectKey("stickers/$fileName"), bytes, localItem.mimeType)
                if (putRes.ok) {
                    uploaded++
                } else if (putRes.fatalOrRateLimited) {
                    return@withContext SyncSummary(
                        success = false,
                        downloadedCount = downloaded,
                        uploadedCount = uploaded,
                        skippedCount = skipped,
                        deletedCount = deletedLocally + deletedRemotely,
                        errorMessage = putRes.friendlyError ?: "上传到 S3 失败（HTTP ${putRes.statusCode}）"
                    )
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

            // 6. Mid-sync race guard + write compact manifest.json ONLY when changed
            val finalDeleted = LinkedHashMap(mergedDeleted)
            val finalReadded = LinkedHashMap(mergedReadded)
            for ((id, ts) in repository.getDeletedIdsSnapshot()) {
                val readdTs = finalReadded[id] ?: 0L
                if (ts >= readdTs) {
                    val cur = finalDeleted[id]
                    if (cur == null || ts > cur) finalDeleted[id] = ts
                    finalReadded.remove(id)
                    val staleRemote = remoteById.remove(id)
                    if (staleRemote != null) {
                        val fmt = staleRemote.optString("format", "PNG")
                        val fn = staleRemote.optString("fileName", "").ifBlank { "$id${formatToExt(fmt)}" }
                        deleteObject(config, config.buildObjectKey("stickers/$fn"))
                        deletedRemotely++
                    }
                }
            }

            val needManifestWrite = uploaded > 0 ||
                deletedRemotely > 0 ||
                finalDeleted != remoteDelMap ||
                finalReadded != remoteReaddMap ||
                remoteManifest == null
            if (needManifestWrite) {
                onProgress(SyncProgress("正在更新 S3 云端表情清单...", totalOps, totalOps))
                val mergedEntries = LinkedHashMap<String, JSONObject>()
                remoteById.forEach { (k, v) -> if (!finalDeleted.containsKey(k)) mergedEntries[k] = v }

                val nowIso = formatIsoUtc(System.currentTimeMillis())
                repository.getSnapshot().forEach { item ->
                    val key = item.id.lowercase()
                    if (finalDeleted.containsKey(key)) return@forEach
                    mergedEntries[key] = JSONObject().apply {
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

                val outManifest = JSONObject().apply {
                    put("version", 2)
                    put("updatedBy", "Android")
                    put("updatedAtUtc", nowIso)
                    put("recentEmojis", JSONArray().apply { finalEmojis.forEach { put(it) } })
                    put("deletedIds", JSONObject().apply { finalDeleted.forEach { (k, v) -> put(k, v) } })
                    put("readdedIds", JSONObject().apply { finalReadded.forEach { (k, v) -> put(k, v) } })
                    put("stickers", JSONArray().apply { mergedEntries.values.forEach { put(it) } })
                }

                val manifestPut = putBytes(
                    config,
                    manifestKey,
                    outManifest.toString().toByteArray(StandardCharsets.UTF_8),
                    "application/json; charset=utf-8"
                )
                if (!manifestPut.ok) {
                    return@withContext SyncSummary(
                        success = false,
                        downloadedCount = downloaded,
                        uploadedCount = uploaded,
                        skippedCount = skipped,
                        deletedCount = deletedLocally + deletedRemotely,
                        errorMessage = manifestPut.friendlyError ?: "写入 S3 manifest.json 失败（HTTP ${manifestPut.statusCode}）"
                    )
                }
            }

            repository.saveS3Config(config.copy(lastSyncEpochMs = System.currentTimeMillis()))

            val postProbe = probeRemoteManifest(config)
            if (postProbe.exists && !postProbe.changeTag.isNullOrEmpty()) {
                repository.saveLastS3Tag(postProbe.changeTag)
            }

            SyncSummary(
                success = true,
                pcDeviceName = "S3 · ${config.bucket.trim()}",
                downloadedCount = downloaded,
                uploadedCount = uploaded,
                skippedCount = skipped,
                deletedCount = deletedLocally + deletedRemotely
            )
        } catch (e: Exception) {
            SyncSummary(
                success = false,
                errorMessage = "S3 云同步失败：${e.localizedMessage ?: "请检查网络与 S3 配置"}"
            )
        } finally {
            sharedSyncMutex.unlock()
        }
    }

    private data class PutOutcome(
        val ok: Boolean,
        val statusCode: Int,
        val fatalOrRateLimited: Boolean = false,
        val friendlyError: String? = null
    )

    private fun downloadManifest(config: S3Config, key: String): JSONObject? {
        val req = S3SigV4Signer.buildSignedRequest("GET", config, key)
        return client.newCall(req).execute().use { resp ->
            if (resp.code == 404) return@use null
            if (!resp.isSuccessful) {
                val err = runCatching { resp.body?.string().orEmpty() }.getOrDefault("")
                throw IllegalStateException(formatS3Error(resp.code, err))
            }
            runCatching { JSONObject(resp.body?.string().orEmpty()) }.getOrNull()
        }
    }

    private fun downloadBytes(config: S3Config, key: String): ByteArray? {
        return runCatching {
            val req = S3SigV4Signer.buildSignedRequest("GET", config, key)
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) resp.body?.bytes() else null
            }
        }.getOrNull()
    }

    private fun putBytes(config: S3Config, key: String, bytes: ByteArray, mimeType: String): PutOutcome {
        val req = S3SigV4Signer.buildSignedRequest("PUT", config, key, bytes, mimeType)
        return client.newCall(req).execute().use { resp ->
            val code = resp.code
            if (resp.isSuccessful || code == 201 || code == 204) {
                return@use PutOutcome(ok = true, statusCode = code)
            }
            val body = runCatching { resp.body?.string().orEmpty() }.getOrDefault("")
            PutOutcome(
                ok = false,
                statusCode = code,
                fatalOrRateLimited = code == 401 || code == 403 || code == 429 || code == 503 || code == 507,
                friendlyError = formatS3Error(code, body)
            )
        }
    }

    private fun deleteObject(config: S3Config, key: String) {
        runCatching {
            val req = S3SigV4Signer.buildSignedRequest("DELETE", config, key)
            client.newCall(req).execute().close()
        }
    }

    private fun formatS3Error(code: Int, body: String): String = when {
        body.contains("SignatureDoesNotMatch", true) -> "S3 签名失败：请检查 SecretKey、Region 和 Path-Style 设置"
        body.contains("InvalidAccessKeyId", true) -> "S3 AccessKeyId 无效，请核对控制台密钥"
        body.contains("NoSuchBucket", true) -> "Bucket 存储桶不存在，请检查名称与地域 Endpoint"
        body.contains("SecondLevelDomainForbidden", true) -> "该云厂商要求关闭 Path-Style（使用 Virtual-Hosted 域名）"
        body.contains("RequestTimeTooSkewed", true) -> "手机系统时间与服务器偏差过大，请开启自动校准时间"
        code == 403 -> "S3 拒绝访问（HTTP 403）：请检查密钥权限、Bucket 名与 Path-Style 开关"
        code == 429 || code == 503 -> "S3 触发频率限制（HTTP $code），请稍后再试"
        else -> "S3 请求失败（HTTP $code）"
    }

    private fun parseTimestampMap(obj: JSONObject?): LinkedHashMap<String, Long> {
        val out = LinkedHashMap<String, Long>()
        if (obj == null) return out
        val keys = obj.keys()
        while (keys.hasNext()) {
            val k = keys.next()
            val ts = obj.optLong(k, 0L)
            if (k.isNotBlank() && ts > 0L) out[k.trim().lowercase()] = ts
        }
        return out
    }

    private fun formatToExt(format: String): String = when (format.uppercase()) {
        "GIF" -> ".gif"
        "JPG", "JPEG" -> ".jpg"
        "WEBP" -> ".webp"
        else -> ".png"
    }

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

    companion object {
        private val sharedSyncMutex = Mutex()
    }
}
