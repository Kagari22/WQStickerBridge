package com.wqstickerbridge.android.ui

import android.app.Application
import android.content.Context
import android.net.Uri
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.wqstickerbridge.android.BuildConfig
import com.wqstickerbridge.android.WQApp
import com.wqstickerbridge.android.data.LanSyncEngine
import com.wqstickerbridge.android.data.PairingConfig
import com.wqstickerbridge.android.data.PairingQrParser
import com.wqstickerbridge.android.data.PingResult
import com.wqstickerbridge.android.data.QrParseResult
import com.wqstickerbridge.android.data.S3Config
import com.wqstickerbridge.android.data.S3SyncEngine
import com.wqstickerbridge.android.data.StickerItem
import com.wqstickerbridge.android.data.SyncProgress
import com.wqstickerbridge.android.data.SyncSummary
import com.wqstickerbridge.android.data.WebDavConfig
import com.wqstickerbridge.android.data.WebDavSyncEngine
import com.wqstickerbridge.android.update.AppUpdateManager
import com.wqstickerbridge.android.update.DownloadProgress
import com.wqstickerbridge.android.update.ReleaseUpdateInfo
import com.wqstickerbridge.android.util.StickerShareHelper
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.io.File

enum class StickerFilterTab(val label: String) {
    ALL("全部"),
    GIF("动图 GIF"),
    FAVORITE("收藏"),
    RECENT("常用")
}

class MainViewModel(application: Application) : AndroidViewModel(application) {

    private val app = application as WQApp
    private val repo = app.repository
    private val lanSyncEngine = LanSyncEngine()
    private val webDavSyncEngine = WebDavSyncEngine()
    private val s3SyncEngine = S3SyncEngine()
    val updateManager = AppUpdateManager()

    val stickers: StateFlow<List<StickerItem>> = repo.stickers
    val recentEmojis: StateFlow<List<String>> = repo.recentEmojis
    val pairingConfig: StateFlow<PairingConfig> = repo.pairingConfig
    val webDavConfig: StateFlow<WebDavConfig> = repo.webDavConfig
    val s3Config: StateFlow<S3Config> = repo.s3Config
    val preferredSyncMode: StateFlow<String> = repo.preferredSyncMode
    val autoRealtimeSync: StateFlow<Boolean> = repo.autoRealtimeSync

    private val _searchQuery = MutableStateFlow("")
    val searchQuery: StateFlow<String> = _searchQuery.asStateFlow()

    private val _selectedFilter = MutableStateFlow(StickerFilterTab.ALL)
    val selectedFilter: StateFlow<StickerFilterTab> = _selectedFilter.asStateFlow()

    private val _emojiSearch = MutableStateFlow("")
    val emojiSearch: StateFlow<String> = _emojiSearch.asStateFlow()

    private val _emojiCategory = MutableStateFlow("全部")
    val emojiCategory: StateFlow<String> = _emojiCategory.asStateFlow()

    private val _isSyncing = MutableStateFlow(false)
    val isSyncing: StateFlow<Boolean> = _isSyncing.asStateFlow()

    private val _syncProgress = MutableStateFlow<SyncProgress?>(null)
    val syncProgress: StateFlow<SyncProgress?> = _syncProgress.asStateFlow()

    private val _lastSyncSummary = MutableStateFlow<SyncSummary?>(null)
    val lastSyncSummary: StateFlow<SyncSummary?> = _lastSyncSummary.asStateFlow()

    private val _pingResult = MutableStateFlow<PingResult?>(null)
    val pingResult: StateFlow<PingResult?> = _pingResult.asStateFlow()

    private val _toastMessage = MutableStateFlow<String?>(null)
    val toastMessage: StateFlow<String?> = _toastMessage.asStateFlow()

    // --- Self-Update State ---
    private val _availableUpdate = MutableStateFlow<ReleaseUpdateInfo?>(null)
    val availableUpdate: StateFlow<ReleaseUpdateInfo?> = _availableUpdate.asStateFlow()

    private val _showUpdateDialog = MutableStateFlow(false)
    val showUpdateDialog: StateFlow<Boolean> = _showUpdateDialog.asStateFlow()

    private val _isCheckingUpdate = MutableStateFlow(false)
    val isCheckingUpdate: StateFlow<Boolean> = _isCheckingUpdate.asStateFlow()

    private val _updateDownloadProgress = MutableStateFlow<DownloadProgress?>(null)
    val updateDownloadProgress: StateFlow<DownloadProgress?> = _updateDownloadProgress.asStateFlow()

    private val _downloadedApk = MutableStateFlow<File?>(null)
    val downloadedApk: StateFlow<File?> = _downloadedApk.asStateFlow()

    private val _updateStatusText = MutableStateFlow("当前版本 v${BuildConfig.VERSION_NAME}")
    val updateStatusText: StateFlow<String> = _updateStatusText.asStateFlow()

    private var debouncedPushJob: Job? = null
    private var lastAutoCheckMs = 0L

    init {
        // Silent startup update check + gentle foreground 60s HEAD cloud poll
        checkForUpdate(silent = true)
        startForegroundPollLoop()
    }

    private fun startForegroundPollLoop() {
        viewModelScope.launch {
            while (isActive) {
                delay(60_000L)
                triggerLightweightRemoteCheck(silent = true)
            }
        }
    }

    fun onAppResumed() {
        val now = System.currentTimeMillis()
        if (now - lastAutoCheckMs < 5_000L) return
        lastAutoCheckMs = now
        triggerLightweightRemoteCheck(silent = true)
    }

    private fun triggerLightweightRemoteCheck(silent: Boolean) {
        if (_isSyncing.value) return
        if (!repo.autoRealtimeSync.value) return
        val mode = repo.preferredSyncMode.value
        val s3 = repo.s3Config.value
        val dav = repo.webDavConfig.value
        val useS3 = (mode == "s3" && s3.isConfigured) || (mode != "webdav" && s3.isConfigured)
        if (!useS3 && !dav.isConfigured) return

        viewModelScope.launch {
            val res = if (useS3) {
                s3SyncEngine.syncIfRemoteChanged(s3, repo, forcePushLocal = false)
            } else {
                webDavSyncEngine.syncIfRemoteChanged(dav, repo, forcePushLocal = false)
            }
            if (res != null && res.success) {
                _lastSyncSummary.value = res
                if (res.downloadedCount > 0 || res.uploadedCount > 0 || res.deletedCount > 0) {
                    val delStr = if (res.deletedCount > 0) " · 同步删除 ${res.deletedCount} 个" else ""
                    _toastMessage.value = "☁️ 自动同步完成：下载 ${res.downloadedCount} · 上传 ${res.uploadedCount}$delStr"
                } else if (!silent) {
                    _toastMessage.value = "云端已是最新"
                }
            }
        }
    }

    private fun scheduleDebouncedCloudPush() {
        if (!repo.autoRealtimeSync.value) return
        val mode = repo.preferredSyncMode.value
        val s3 = repo.s3Config.value
        val dav = repo.webDavConfig.value
        val hasCloud = (mode == "s3" && s3.isConfigured) || (mode == "webdav" && dav.isConfigured) || s3.isConfigured || dav.isConfigured
        if (!hasCloud) return

        debouncedPushJob?.cancel()
        debouncedPushJob = viewModelScope.launch {
            delay(2_500L)
            // Wait briefly if another sync is currently in-flight instead of dropping the user's deletion/edit!
            var waits = 0
            while (_isSyncing.value && waits < 15) {
                delay(1_000L)
                waits++
            }
            if (!repo.autoRealtimeSync.value) return@launch
            val curMode = repo.preferredSyncMode.value
            val curS3 = repo.s3Config.value
            val curDav = repo.webDavConfig.value
            val useS3 = (curMode == "s3" && curS3.isConfigured) || (curMode != "webdav" && curS3.isConfigured)
            if (!useS3 && !curDav.isConfigured) return@launch

            val res = if (useS3) {
                s3SyncEngine.syncBidirectional(curS3, repo)
            } else {
                webDavSyncEngine.syncBidirectional(curDav, repo)
            }
            if (res.success) {
                _lastSyncSummary.value = res
                if (res.uploadedCount > 0 || res.downloadedCount > 0 || res.deletedCount > 0) {
                    val delStr = if (res.deletedCount > 0) " · 删除 ${res.deletedCount}" else ""
                    _toastMessage.value = "☁️ 已自动云同步（上传 ${res.uploadedCount} · 下载 ${res.downloadedCount}$delStr）"
                }
            }
        }
    }

    fun setSearchQuery(q: String) { _searchQuery.value = q }
    fun setFilter(tab: StickerFilterTab) { _selectedFilter.value = tab }
    fun setEmojiSearch(q: String) { _emojiSearch.value = q }
    fun setEmojiCategory(cat: String) { _emojiCategory.value = cat }
    fun setPreferredSyncMode(mode: String) { repo.setPreferredSyncMode(mode) }
    fun setAutoRealtimeSync(enabled: Boolean) {
        repo.setAutoRealtimeSync(enabled)
        _toastMessage.value = if (enabled) "已开启自动实时云同步" else "已关闭自动实时云同步"
        if (enabled) triggerLightweightRemoteCheck(silent = true)
    }

    fun consumeToast() { _toastMessage.value = null }
    fun showToast(msg: String) { _toastMessage.value = msg }
    fun dismissUpdateDialog() { _showUpdateDialog.value = false }
    fun openUpdateDialog() { if (_availableUpdate.value != null) _showUpdateDialog.value = true }

    // --- Self-Update Actions ---

    fun checkForUpdate(silent: Boolean) {
        if (_isCheckingUpdate.value) return
        viewModelScope.launch {
            _isCheckingUpdate.value = true
            if (!silent) _updateStatusText.value = "正在检查 GitHub 最新版本..."

            val res = updateManager.checkForUpdate(BuildConfig.VERSION_NAME)
            _isCheckingUpdate.value = false

            res.onSuccess { info ->
                if (info != null) {
                    _availableUpdate.value = info
                    _showUpdateDialog.value = true
                    _updateStatusText.value = "发现新版本 ${info.tagName}（${info.sizeText}）"
                } else {
                    _availableUpdate.value = null
                    _updateStatusText.value = "已是最新版本 v${BuildConfig.VERSION_NAME}"
                    if (!silent) _toastMessage.value = "✅ 当前已是最新版本 v${BuildConfig.VERSION_NAME}"
                }
            }.onFailure { err ->
                _updateStatusText.value = "当前版本 v${BuildConfig.VERSION_NAME}（检查更新失败）"
                if (!silent) _toastMessage.value = "检查更新失败：${err.localizedMessage ?: "网络不可达"}"
            }
        }
    }

    fun downloadAndInstallUpdate(context: Context) {
        val info = _availableUpdate.value ?: return
        if (_updateDownloadProgress.value != null) return

        // If already downloaded this session, launch installer immediately
        val readyApk = _downloadedApk.value
        if (readyApk != null && readyApk.exists()) {
            triggerInstall(context, readyApk)
            return
        }

        viewModelScope.launch {
            _updateDownloadProgress.value = DownloadProgress(0L, info.apkSizeBytes, "连接中")
            val res = updateManager.downloadApk(context, info) { prog ->
                _updateDownloadProgress.value = prog
            }
            _updateDownloadProgress.value = null

            res.onSuccess { apkFile ->
                _downloadedApk.value = apkFile
                triggerInstall(context, apkFile)
            }.onFailure { err ->
                _toastMessage.value = "下载更新失败：${err.localizedMessage ?: "请稍后重试"}"
            }
        }
    }

    fun triggerInstall(context: Context, apkFile: File) {
        if (!updateManager.canInstallPackages(context)) {
            _toastMessage.value = "请先在系统设置中允许「WQ表情桥」安装未知应用，返回后再点安装"
            updateManager.openInstallPermissionSettings(context)
            return
        }
        updateManager.launchApkInstaller(context, apkFile)
    }

    // --- Sticker & Emoji Actions ---

    fun copyEmoji(glyph: String) {
        if (StickerShareHelper.copyEmojiToClipboard(app, glyph)) {
            repo.recordRecentEmoji(glyph)
            _toastMessage.value = "已复制 $glyph — 直接粘贴到 QQ / 微信"
            scheduleDebouncedCloudPush()
        }
    }

    fun importUris(uris: List<Uri>) {
        if (uris.isEmpty()) return
        viewModelScope.launch {
            var count = 0
            for (uri in uris) {
                if (repo.importUri(uri) != null) count++
            }
            _toastMessage.value = if (count > 0) {
                if (repo.autoRealtimeSync.value && repo.webDavConfig.value.isConfigured) {
                    "已导入 $count 个表情，正在自动同步到云端与电脑..."
                } else {
                    "已导入 $count 个表情到本地库，点「同步」可回传电脑！"
                }
            } else {
                "未能识别所选图片，请重试"
            }
            if (count > 0) scheduleDebouncedCloudPush()
        }
    }

    fun recordStickerUse(item: StickerItem) {
        repo.recordUse(item.id)
    }

    fun toggleFavorite(item: StickerItem) {
        val updated = repo.toggleFavorite(item.id) ?: return
        _toastMessage.value = if (updated.isFavorite) "已收藏「${updated.displayName}」" else "已取消收藏"
        pushMetaIfLanPaired(updated)
        scheduleDebouncedCloudPush()
    }

    fun renameSticker(item: StickerItem, newName: String, newTags: String) {
        val updated = repo.rename(item.id, newName, newTags) ?: return
        _toastMessage.value = "已更新「${updated.displayName}」"
        pushMetaIfLanPaired(updated)
        scheduleDebouncedCloudPush()
    }

    fun moveStickerToFront(item: StickerItem) {
        repo.moveToFront(item.id)
        _toastMessage.value = "已将「${item.displayName}」移到最前"
        pushMetaIfLanPaired(item, moveToFront = true)
        scheduleDebouncedCloudPush()
    }

    fun deleteSticker(item: StickerItem) {
        repo.delete(item.id)
        _toastMessage.value = "已删除「${item.displayName}」"
        scheduleDebouncedCloudPush()
    }

    fun handleQrScanResult(rawQr: String) {
        when (val parsed = PairingQrParser.parseAny(rawQr)) {
            is QrParseResult.S3 -> {
                repo.saveS3Config(parsed.config)
                repo.setPreferredSyncMode("s3")
                _toastMessage.value = "已扫码导入 S3 配置（${parsed.config.bucket}），正在双向同步..."
                startS3Sync(parsed.config)
            }
            is QrParseResult.WebDav -> {
                repo.saveWebDavConfig(parsed.config)
                repo.setPreferredSyncMode("webdav")
                _toastMessage.value = "已扫码导入 WebDAV 配置，正在通过云端双向同步..."
                startWebDavSync(parsed.config)
            }
            is QrParseResult.Lan -> {
                repo.savePairingConfig(parsed.config)
                repo.setPreferredSyncMode("lan")
                _toastMessage.value = "已识别电脑「${parsed.config.pcName.ifBlank { parsed.config.host }}」，正在局域网同步..."
                startLanSync(parsed.config)
            }
            null -> {
                _toastMessage.value = "未识别为 WQ表情桥 同步二维码，请扫描电脑端「📱 同步中心」里的二维码"
            }
        }
    }

    // --- S3-Compatible Object Storage Sync ---

    fun updateS3Config(
        endpoint: String,
        bucket: String,
        region: String,
        prefix: String,
        accessKey: String,
        secretKey: String,
        forcePathStyle: Boolean
    ) {
        val cur = repo.s3Config.value
        repo.saveS3Config(
            cur.copy(
                endpoint = endpoint.trim(),
                bucket = bucket.trim(),
                region = region.trim().ifBlank { "auto" },
                keyPrefix = prefix.trim(),
                accessKeyId = accessKey.trim(),
                secretAccessKey = secretKey,
                forcePathStyle = forcePathStyle
            )
        )
    }

    fun testS3Connection(
        endpoint: String,
        bucket: String,
        region: String,
        prefix: String,
        accessKey: String,
        secretKey: String,
        forcePathStyle: Boolean
    ) {
        updateS3Config(endpoint, bucket, region, prefix, accessKey, secretKey, forcePathStyle)
        val cfg = repo.s3Config.value
        viewModelScope.launch {
            _pingResult.value = null
            val res = s3SyncEngine.testConnection(cfg)
            _pingResult.value = res
            _toastMessage.value = if (res.reachable) {
                "✅ S3 存储桶连接成功（${cfg.bucket}），可直接同步！"
            } else {
                res.error ?: "S3 连接失败"
            }
        }
    }

    fun startS3Sync(explicitConfig: S3Config? = null) {
        if (_isSyncing.value) return
        val cfg = explicitConfig ?: repo.s3Config.value
        repo.setPreferredSyncMode("s3")
        viewModelScope.launch {
            _isSyncing.value = true
            _syncProgress.value = SyncProgress("准备连接 S3 对象存储...")
            val summary = s3SyncEngine.syncBidirectional(cfg, repo) { progress ->
                _syncProgress.value = progress
            }
            _lastSyncSummary.value = summary
            _isSyncing.value = false
            _syncProgress.value = null
            _toastMessage.value = if (summary.success) {
                val delStr = if (summary.deletedCount > 0) "，同步删除 ${summary.deletedCount} 个" else ""
                "S3 同步完成：下载 ${summary.downloadedCount} 个，上传 ${summary.uploadedCount} 个$delStr"
            } else {
                summary.errorMessage ?: "S3 同步失败"
            }
        }
    }

    // --- WebDAV Cloud Sync ---

    fun updateWebDavConfig(url: String, folder: String, user: String, pass: String) {
        val cur = repo.webDavConfig.value
        repo.saveWebDavConfig(
            cur.copy(
                baseUrl = url.trim(),
                remoteFolder = folder.trim().ifBlank { "WQStickerBridge" },
                username = user.trim(),
                password = pass
            )
        )
    }

    fun testWebDavConnection(url: String, folder: String, user: String, pass: String) {
        updateWebDavConfig(url, folder, user, pass)
        val cfg = repo.webDavConfig.value
        viewModelScope.launch {
            _pingResult.value = null
            val res = webDavSyncEngine.testConnection(cfg)
            _pingResult.value = res
            _toastMessage.value = if (res.reachable) {
                "✅ WebDAV 云盘连接成功，可直接点击「立即云同步」！"
            } else {
                res.error ?: "WebDAV 连接失败"
            }
        }
    }

    fun startWebDavSync(explicitConfig: WebDavConfig? = null) {
        if (_isSyncing.value) return
        val cfg = explicitConfig ?: repo.webDavConfig.value
        repo.setPreferredSyncMode("webdav")
        viewModelScope.launch {
            _isSyncing.value = true
            _syncProgress.value = SyncProgress("准备连接 WebDAV 云盘...")
            val summary = webDavSyncEngine.syncBidirectional(cfg, repo) { progress ->
                _syncProgress.value = progress
            }
            _lastSyncSummary.value = summary
            _isSyncing.value = false
            _syncProgress.value = null
            _toastMessage.value = if (summary.success) {
                val delStr = if (summary.deletedCount > 0) "，同步删除 ${summary.deletedCount} 个" else ""
                "云同步完成：下载 ${summary.downloadedCount} 个，上传 ${summary.uploadedCount} 个$delStr"
            } else {
                summary.errorMessage ?: "云同步失败"
            }
        }
    }

    // --- LAN Wi-Fi Sync ---

    fun updateManualPairing(host: String, portText: String, token: String) {
        val port = portText.trim().toIntOrNull()?.coerceIn(1, 65535) ?: 19527
        val cur = repo.pairingConfig.value
        repo.savePairingConfig(cur.copy(host = host.trim(), port = port, token = token.trim()))
    }

    fun testConnection(host: String, portText: String, token: String) {
        updateManualPairing(host, portText, token)
        val cfg = repo.pairingConfig.value
        viewModelScope.launch {
            _pingResult.value = null
            val res = lanSyncEngine.ping(cfg)
            _pingResult.value = res
            _toastMessage.value = when {
                res.reachable && res.tokenValid -> "连接成功：${res.deviceName}（电脑端共 ${res.stickerCount} 个表情）"
                res.reachable -> "已找到电脑「${res.deviceName}」，但 6 位同步码不匹配"
                else -> res.error ?: "无法连接到电脑"
            }
        }
    }

    fun startLanSync(explicitConfig: PairingConfig? = null) {
        if (_isSyncing.value) return
        val cfg = explicitConfig ?: repo.pairingConfig.value
        repo.setPreferredSyncMode("lan")
        viewModelScope.launch {
            _isSyncing.value = true
            _syncProgress.value = SyncProgress("准备连接局域网电脑...")
            val summary = lanSyncEngine.syncBidirectional(cfg, repo) { progress ->
                _syncProgress.value = progress
            }
            _lastSyncSummary.value = summary
            _isSyncing.value = false
            _syncProgress.value = null
            _toastMessage.value = if (summary.success) {
                "同步完成：下载 ${summary.downloadedCount} 个，回传 ${summary.uploadedCount} 个"
            } else {
                summary.errorMessage ?: "同步失败"
            }
        }
    }

    fun startPreferredSync(): Boolean {
        val mode = repo.preferredSyncMode.value
        val s3 = repo.s3Config.value
        val dav = repo.webDavConfig.value
        val lan = repo.pairingConfig.value
        return when {
            mode == "s3" && s3.isConfigured -> { startS3Sync(s3); true }
            mode == "webdav" && dav.isConfigured -> { startWebDavSync(dav); true }
            mode == "lan" && lan.isConfigured -> { startLanSync(lan); true }
            s3.isConfigured -> { startS3Sync(s3); true }
            dav.isConfigured -> { startWebDavSync(dav); true }
            lan.isConfigured -> { startLanSync(lan); true }
            else -> false
        }
    }

    private fun pushMetaIfLanPaired(item: StickerItem, moveToFront: Boolean = false) {
        if (repo.preferredSyncMode.value != "lan") return
        val cfg = repo.pairingConfig.value
        if (!cfg.isConfigured) return
        viewModelScope.launch {
            lanSyncEngine.pushMetaChange(cfg, item, moveToFront)
        }
    }
}
