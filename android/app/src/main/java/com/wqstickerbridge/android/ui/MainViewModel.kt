package com.wqstickerbridge.android.ui

import android.app.Application
import android.net.Uri
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.wqstickerbridge.android.WQApp
import com.wqstickerbridge.android.data.LanSyncEngine
import com.wqstickerbridge.android.data.PairingConfig
import com.wqstickerbridge.android.data.PairingQrParser
import com.wqstickerbridge.android.data.PingResult
import com.wqstickerbridge.android.data.StickerItem
import com.wqstickerbridge.android.data.SyncProgress
import com.wqstickerbridge.android.data.SyncSummary
import com.wqstickerbridge.android.util.StickerShareHelper
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

enum class StickerFilterTab(val label: String) {
    ALL("全部"),
    GIF("动图 GIF"),
    FAVORITE("收藏"),
    RECENT("常用")
}

class MainViewModel(application: Application) : AndroidViewModel(application) {

    private val app = application as WQApp
    private val repo = app.repository
    private val syncEngine = LanSyncEngine()

    val stickers: StateFlow<List<StickerItem>> = repo.stickers
    val recentEmojis: StateFlow<List<String>> = repo.recentEmojis
    val pairingConfig: StateFlow<PairingConfig> = repo.pairingConfig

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

    fun setSearchQuery(q: String) {
        _searchQuery.value = q
    }

    fun setFilter(tab: StickerFilterTab) {
        _selectedFilter.value = tab
    }

    fun setEmojiSearch(q: String) {
        _emojiSearch.value = q
    }

    fun setEmojiCategory(cat: String) {
        _emojiCategory.value = cat
    }

    fun consumeToast() {
        _toastMessage.value = null
    }

    fun showToast(msg: String) {
        _toastMessage.value = msg
    }

    fun copyEmoji(glyph: String) {
        if (StickerShareHelper.copyEmojiToClipboard(app, glyph)) {
            repo.recordRecentEmoji(glyph)
            _toastMessage.value = "已复制 $glyph — 直接粘贴到 QQ / 微信"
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
                "已导入 $count 个表情到本地库，点击「同步」可自动回传电脑！"
            } else {
                "未能识别所选图片，请重试"
            }
        }
    }

    fun recordStickerUse(item: StickerItem) {
        repo.recordUse(item.id)
    }

    fun toggleFavorite(item: StickerItem) {
        val updated = repo.toggleFavorite(item.id) ?: return
        _toastMessage.value = if (updated.isFavorite) "已收藏「${updated.displayName}」" else "已取消收藏"
        pushMetaIfPaired(updated)
    }

    fun renameSticker(item: StickerItem, newName: String, newTags: String) {
        val updated = repo.rename(item.id, newName, newTags) ?: return
        _toastMessage.value = "已更新「${updated.displayName}」"
        pushMetaIfPaired(updated)
    }

    fun moveStickerToFront(item: StickerItem) {
        repo.moveToFront(item.id)
        _toastMessage.value = "已将「${item.displayName}」移到最前"
        pushMetaIfPaired(item, moveToFront = true)
    }

    fun deleteSticker(item: StickerItem) {
        repo.delete(item.id)
        _toastMessage.value = "已从手机删除「${item.displayName}」"
    }

    fun handleQrScanResult(rawQr: String) {
        val parsed = PairingQrParser.parse(rawQr)
        if (parsed == null) {
            _toastMessage.value = "未识别为 WQ表情桥 同步二维码，请扫描电脑端「📱 手机同步」中的二维码"
            return
        }
        repo.savePairingConfig(parsed)
        _toastMessage.value = "已识别电脑「${parsed.pcName.ifBlank { parsed.host }}」，正在自动双向同步..."
        startBidirectionalSync(parsed)
    }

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
            val res = syncEngine.ping(cfg)
            _pingResult.value = res
            _toastMessage.value = when {
                res.reachable && res.tokenValid -> "连接成功：${res.deviceName}（电脑端共 ${res.stickerCount} 个表情）"
                res.reachable -> "已找到电脑「${res.deviceName}」，但 6 位同步码不匹配"
                else -> res.error ?: "无法连接到电脑"
            }
        }
    }

    fun startBidirectionalSync(explicitConfig: PairingConfig? = null) {
        if (_isSyncing.value) return
        val cfg = explicitConfig ?: repo.pairingConfig.value
        viewModelScope.launch {
            _isSyncing.value = true
            _syncProgress.value = SyncProgress("准备连接电脑...")
            val summary = syncEngine.syncBidirectional(cfg, repo) { progress ->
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

    private fun pushMetaIfPaired(item: StickerItem, moveToFront: Boolean = false) {
        val cfg = repo.pairingConfig.value
        if (!cfg.isConfigured) return
        viewModelScope.launch {
            syncEngine.pushMetaChange(cfg, item, moveToFront)
        }
    }
}
