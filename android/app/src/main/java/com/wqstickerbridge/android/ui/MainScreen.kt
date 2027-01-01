package com.wqstickerbridge.android.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.CloudSync
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.EmojiEmotions
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.PhotoLibrary
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Share
import androidx.compose.material.icons.filled.Sync
import androidx.compose.material.icons.filled.SystemUpdate
import androidx.compose.material.icons.filled.VerticalAlignTop
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material.icons.filled.Widgets
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil.compose.AsyncImage
import com.wqstickerbridge.android.R
import com.wqstickerbridge.android.data.CommonEmojiCatalog
import com.wqstickerbridge.android.data.StickerItem
import com.wqstickerbridge.android.overlay.FloatingStickerService
import com.wqstickerbridge.android.util.StickerShareHelper
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(
    viewModel: MainViewModel,
    onPickImages: () -> Unit,
    onScanQr: () -> Unit,
    onToggleOverlay: (Boolean) -> Unit
) {
    val context = LocalContext.current
    val stickers by viewModel.stickers.collectAsState()
    val recentEmojis by viewModel.recentEmojis.collectAsState()
    val pairing by viewModel.pairingConfig.collectAsState()
    val webDav by viewModel.webDavConfig.collectAsState()
    val syncMode by viewModel.preferredSyncMode.collectAsState()
    val isSyncing by viewModel.isSyncing.collectAsState()
    val syncProgress by viewModel.syncProgress.collectAsState()
    val lastSummary by viewModel.lastSyncSummary.collectAsState()
    val toastMsg by viewModel.toastMessage.collectAsState()
    val overlayRunning by FloatingStickerService.isRunning.collectAsState()
    val availableUpdate by viewModel.availableUpdate.collectAsState()
    val showUpdateDialog by viewModel.showUpdateDialog.collectAsState()
    val updateProgress by viewModel.updateDownloadProgress.collectAsState()
    val downloadedApk by viewModel.downloadedApk.collectAsState()

    val anySyncConfigured = webDav.isConfigured || pairing.isConfigured

    var currentTab by remember { mutableIntStateOf(0) }
    var previewSticker by remember { mutableStateOf<StickerItem?>(null) }
    var editingSticker by remember { mutableStateOf<StickerItem?>(null) }

    val snackbarHostState = remember { SnackbarHostState() }
    LaunchedEffect(toastMsg) {
        val m = toastMsg
        if (!m.isNullOrBlank()) {
            snackbarHostState.showSnackbar(m)
            viewModel.consumeToast()
        }
    }

    Scaffold(
        containerColor = WQColors.BgCanvas,
        snackbarHost = { SnackbarHost(snackbarHostState) },
        topBar = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(
                        Brush.verticalGradient(
                            listOf(Color(0xFF141D2B), WQColors.BgSurface)
                        )
                    )
            ) {
                // Aurora top accent line
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(2.dp)
                        .background(
                            Brush.horizontalGradient(
                                listOf(
                                    Color.Transparent,
                                    WQColors.AccentEmerald,
                                    WQColors.AccentCyan,
                                    WQColors.AccentSky,
                                    Color.Transparent
                                )
                            )
                        )
                )

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    // Glowing icon badge
                    Box(
                        modifier = Modifier
                            .size(36.dp)
                            .clip(RoundedCornerShape(10.dp))
                            .background(Color(0xFF182636))
                            .border(
                                1.dp,
                                Brush.linearGradient(listOf(WQColors.AccentEmerald, WQColors.AccentSky)),
                                RoundedCornerShape(10.dp)
                            )
                            .padding(3.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        Image(
                            painter = painterResource(R.drawable.ic_wq_logo),
                            contentDescription = "WQ表情桥",
                            modifier = Modifier
                                .fillMaxSize()
                                .clip(RoundedCornerShape(7.dp))
                        )
                    }

                    Spacer(Modifier.width(10.dp))

                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "WQ表情桥",
                            color = WQColors.TextPrimary,
                            fontSize = 16.5.sp,
                            fontWeight = FontWeight.Bold
                        )
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(
                                modifier = Modifier
                                    .size(6.dp)
                                    .clip(CircleShape)
                                    .background(if (anySyncConfigured) WQColors.AccentEmerald else WQColors.TextMuted)
                            )
                            Spacer(Modifier.width(5.dp))
                            Text(
                                text = when {
                                    syncMode == "webdav" && webDav.isConfigured -> "WebDAV 云同步 · ${stickers.size} 个表情"
                                    pairing.isConfigured -> "${pairing.pcName.ifBlank { pairing.host }} · ${stickers.size} 个表情"
                                    webDav.isConfigured -> "WebDAV 云同步 · ${stickers.size} 个表情"
                                    else -> "共 ${stickers.size} 个本地表情"
                                },
                                color = WQColors.TextSecondary,
                                fontSize = 11.5.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                    }

                    // Quick floating overlay pill
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(10.dp))
                            .background(if (overlayRunning) Color(0xFF12372A) else WQColors.BgCard)
                            .border(
                                1.dp,
                                if (overlayRunning) WQColors.AccentEmerald else WQColors.BorderSubtle,
                                RoundedCornerShape(10.dp)
                            )
                            .clickable { onToggleOverlay(!overlayRunning) }
                            .padding(horizontal = 10.dp, vertical = 7.dp)
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(
                                Icons.Default.Widgets,
                                contentDescription = "悬浮球",
                                tint = if (overlayRunning) WQColors.AccentEmerald else WQColors.TextSecondary,
                                modifier = Modifier.size(14.dp)
                            )
                            Spacer(Modifier.width(4.dp))
                            Text(
                                text = if (overlayRunning) "悬浮中" else "悬浮球",
                                color = if (overlayRunning) Color(0xFF6EE7B7) else WQColors.TextSecondary,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Medium
                            )
                        }
                    }

                    Spacer(Modifier.width(8.dp))

                    // Aurora Import CTA
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(10.dp))
                            .background(
                                Brush.horizontalGradient(listOf(WQColors.AccentEmerald, WQColors.AccentCyan))
                            )
                            .clickable { onPickImages() }
                            .padding(horizontal = 11.dp, vertical = 7.dp)
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(Icons.Default.Add, contentDescription = "导入", tint = Color.White, modifier = Modifier.size(15.dp))
                            Spacer(Modifier.width(2.dp))
                            Text("导入", color = Color.White, fontSize = 12.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }

                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(1.dp)
                        .background(WQColors.BorderSubtle.copy(alpha = 0.7f))
                )
            }
        },
        bottomBar = {
            Column {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(1.dp)
                        .background(WQColors.BorderSubtle.copy(alpha = 0.7f))
                )
                NavigationBar(
                    containerColor = WQColors.BgSurface,
                    tonalElevation = 0.dp
                ) {
                    NavigationBarItem(
                        selected = currentTab == 0,
                        onClick = { currentTab = 0 },
                        icon = { Icon(Icons.Default.PhotoLibrary, contentDescription = "表情库") },
                        label = { Text("表情库", fontSize = 11.5.sp) },
                        colors = navItemColors()
                    )
                    NavigationBarItem(
                        selected = currentTab == 1,
                        onClick = { currentTab = 1 },
                        icon = { Icon(Icons.Default.EmojiEmotions, contentDescription = "Emoji") },
                        label = { Text("Emoji", fontSize = 11.5.sp) },
                        colors = navItemColors()
                    )
                    NavigationBarItem(
                        selected = currentTab == 2,
                        onClick = { currentTab = 2 },
                        icon = { Icon(Icons.Default.Sync, contentDescription = "电脑同步") },
                        label = { Text("电脑同步", fontSize = 11.5.sp) },
                        colors = navItemColors()
                    )
                }
            }
        }
    ) { innerPadding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
        ) {
            when (currentTab) {
                0 -> StickersTab(
                    viewModel = viewModel,
                    stickers = stickers,
                    isPaired = anySyncConfigured,
                    isSyncing = isSyncing,
                    onStickerClick = { previewSticker = it },
                    onQuickSync = {
                        if (!viewModel.startPreferredSync()) currentTab = 2
                    },
                    onScanQr = onScanQr,
                    onPickImages = onPickImages
                )
                1 -> EmojiTab(
                    viewModel = viewModel,
                    recentEmojis = recentEmojis
                )
                2 -> SyncTab(
                    viewModel = viewModel,
                    overlayRunning = overlayRunning,
                    isSyncing = isSyncing,
                    syncProgress = syncProgress,
                    lastSummary = lastSummary,
                    onScanQr = onScanQr,
                    onToggleOverlay = onToggleOverlay
                )
            }
        }
    }

    // Sticker Preview & One-Tap Send Bottom Sheet
    previewSticker?.let { current ->
        val latest = stickers.firstOrNull { it.id == current.id } ?: current
        ModalBottomSheet(
            onDismissRequest = { previewSticker = null },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = WQColors.BgSurface,
            contentColor = WQColors.TextPrimary
        ) {
            StickerDetailSheet(
                item = latest,
                onSendQQ = {
                    viewModel.recordStickerUse(latest)
                    val msg = StickerShareHelper.shareToQQ(context, latest)
                    viewModel.showToast(msg)
                    previewSticker = null
                },
                onSendWeChat = {
                    viewModel.recordStickerUse(latest)
                    val msg = StickerShareHelper.shareToWeChat(context, latest)
                    viewModel.showToast(msg)
                    previewSticker = null
                },
                onSaveGallery = {
                    val res = StickerShareHelper.saveToGallery(context, latest)
                    viewModel.showToast(res.getOrElse { it.message ?: "保存失败" })
                },
                onShareMore = {
                    viewModel.recordStickerUse(latest)
                    StickerShareHelper.shareSystem(context, latest)
                },
                onToggleFav = { viewModel.toggleFavorite(latest) },
                onMoveFront = {
                    viewModel.moveStickerToFront(latest)
                    previewSticker = null
                },
                onEdit = {
                    editingSticker = latest
                    previewSticker = null
                },
                onDelete = {
                    viewModel.deleteSticker(latest)
                    previewSticker = null
                }
            )
        }
    }

    // Rename & Tags Dialog
    editingSticker?.let { item ->
        var nameInput by remember(item.id) { mutableStateOf(item.displayName) }
        var tagsInput by remember(item.id) { mutableStateOf(item.tags) }
        AlertDialog(
            onDismissRequest = { editingSticker = null },
            containerColor = WQColors.BgCard,
            title = { Text("编辑表情名称与标签", color = WQColors.TextPrimary, fontSize = 16.sp, fontWeight = FontWeight.Bold) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedTextField(
                        value = nameInput,
                        onValueChange = { nameInput = it },
                        label = { Text("名称") },
                        singleLine = true,
                        colors = darkFieldColors()
                    )
                    OutlinedTextField(
                        value = tagsInput,
                        onValueChange = { tagsInput = it },
                        label = { Text("标签（空格分隔，方便搜索）") },
                        singleLine = true,
                        colors = darkFieldColors()
                    )
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        viewModel.renameSticker(item, nameInput, tagsInput)
                        editingSticker = null
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                ) { Text("保存") }
            },
            dismissButton = {
                TextButton(onClick = { editingSticker = null }) {
                    Text("取消", color = WQColors.TextSecondary)
                }
            }
        )
    }

    // OTA Auto-Update Dialog
    if (showUpdateDialog && availableUpdate != null) {
        val upd = availableUpdate!!
        val isDownloading = updateProgress != null
        AlertDialog(
            onDismissRequest = { if (!isDownloading) viewModel.dismissUpdateDialog() },
            containerColor = WQColors.BgCard,
            title = {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Default.SystemUpdate, contentDescription = null, tint = WQColors.AccentEmerald, modifier = Modifier.size(22.dp))
                    Spacer(Modifier.width(8.dp))
                    Text("发现新版本 ${upd.tagName}", color = WQColors.TextPrimary, fontSize = 16.5.sp, fontWeight = FontWeight.Bold)
                }
            },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    MetaBadgePill("安装包大小 ${upd.sizeText} · 覆盖升级保留全部表情", WQColors.AccentSky)
                    Text(
                        text = upd.releaseNotes.ifBlank { "包含体验优化与问题修复，建议升级。" }.take(420),
                        color = WQColors.TextSecondary,
                        fontSize = 12.5.sp,
                        lineHeight = 18.sp
                    )
                    updateProgress?.let { prog ->
                        Column {
                            val pctText = if (prog.percent >= 0) "${prog.percent}%" else "下载中..."
                            val mbDone = String.format("%.1f", prog.downloadedBytes / (1024.0 * 1024.0))
                            val mbTotal = String.format("%.1f", prog.totalBytes / (1024.0 * 1024.0))
                            Text(
                                text = "正在下载（${prog.sourceLabel}）：$pctText · $mbDone / $mbTotal MB",
                                color = WQColors.AccentEmerald,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Medium
                            )
                            Spacer(Modifier.height(6.dp))
                            if (prog.percent >= 0) {
                                LinearProgressIndicator(
                                    progress = { prog.percent / 100f },
                                    modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(4.dp)),
                                    color = WQColors.AccentEmerald,
                                    trackColor = WQColors.BgElevated
                                )
                            } else {
                                LinearProgressIndicator(
                                    modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(4.dp)),
                                    color = WQColors.AccentEmerald,
                                    trackColor = WQColors.BgElevated
                                )
                            }
                        }
                    }
                }
            },
            confirmButton = {
                Button(
                    onClick = { viewModel.downloadAndInstallUpdate(context) },
                    enabled = !isDownloading,
                    colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                ) {
                    Text(
                        when {
                            isDownloading -> "下载中..."
                            downloadedApk?.exists() == true -> "立即安装"
                            else -> "立即下载更新"
                        },
                        fontWeight = FontWeight.Bold
                    )
                }
            },
            dismissButton = {
                if (!isDownloading) {
                    TextButton(onClick = { viewModel.dismissUpdateDialog() }) {
                        Text("稍后提醒", color = WQColors.TextSecondary)
                    }
                }
            }
        )
    }
}

@Composable
private fun StickersTab(
    viewModel: MainViewModel,
    stickers: List<StickerItem>,
    isPaired: Boolean,
    isSyncing: Boolean,
    onStickerClick: (StickerItem) -> Unit,
    onQuickSync: () -> Unit,
    onScanQr: () -> Unit,
    onPickImages: () -> Unit
) {
    val search by viewModel.searchQuery.collectAsState()
    val filter by viewModel.selectedFilter.collectAsState()

    val filtered = remember(stickers, search, filter) {
        val kw = search.trim()
        val byKw = if (kw.isEmpty()) stickers else stickers.filter {
            it.displayName.contains(kw, ignoreCase = true) ||
                it.tags.contains(kw, ignoreCase = true) ||
                it.format.contains(kw, ignoreCase = true)
        }
        when (filter) {
            StickerFilterTab.ALL -> byKw
            StickerFilterTab.GIF -> byKw.filter { it.isAnimated }
            StickerFilterTab.FAVORITE -> byKw.filter { it.isFavorite }
            StickerFilterTab.RECENT -> byKw.filter { it.useCount > 0 }.sortedByDescending { it.lastUsedAtEpochMs }
        }
    }

    Column(modifier = Modifier.fillMaxSize()) {
        // Search + Quick Sync Row
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            OutlinedTextField(
                value = search,
                onValueChange = { viewModel.setSearchQuery(it) },
                placeholder = { Text("搜索表情名称 / 标签...", fontSize = 13.sp, color = WQColors.TextMuted) },
                leadingIcon = { Icon(Icons.Default.Search, contentDescription = null, tint = WQColors.TextMuted, modifier = Modifier.size(18.dp)) },
                trailingIcon = {
                    if (search.isNotEmpty()) {
                        IconButton(onClick = { viewModel.setSearchQuery("") }) {
                            Icon(Icons.Default.Close, contentDescription = "清除", tint = WQColors.TextMuted, modifier = Modifier.size(16.dp))
                        }
                    }
                },
                singleLine = true,
                shape = RoundedCornerShape(13.dp),
                colors = darkFieldColors(),
                modifier = Modifier.weight(1f)
            )
            Spacer(Modifier.width(8.dp))
            Box(
                modifier = Modifier
                    .size(52.dp)
                    .clip(RoundedCornerShape(13.dp))
                    .background(
                        if (isPaired) {
                            Brush.linearGradient(listOf(Color(0xFF14354B), Color(0xFF122C3E)))
                        } else {
                            Brush.linearGradient(listOf(WQColors.BgCard, WQColors.BgCard))
                        }
                    )
                    .border(
                        1.dp,
                        if (isPaired) WQColors.AccentSky.copy(alpha = 0.7f) else WQColors.BorderSubtle,
                        RoundedCornerShape(13.dp)
                    )
                    .clickable(enabled = !isSyncing) { onQuickSync() },
                contentAlignment = Alignment.Center
            ) {
                if (isSyncing) {
                    CircularProgressIndicator(modifier = Modifier.size(20.dp), strokeWidth = 2.dp, color = WQColors.AccentSky)
                } else {
                    Icon(Icons.Default.Sync, contentDescription = "一键同步", tint = WQColors.AccentSky)
                }
            }
        }

        // Recessed Segmented Filter Pill Tray
        Box(
            modifier = Modifier
                .padding(horizontal = 14.dp)
                .clip(RoundedCornerShape(12.dp))
                .background(WQColors.BgRecessed)
                .border(1.dp, WQColors.BorderSubtle.copy(alpha = 0.7f), RoundedCornerShape(12.dp))
                .padding(4.dp)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                StickerFilterTab.entries.forEach { tab ->
                    val selected = filter == tab
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(9.dp))
                            .background(
                                if (selected) {
                                    Brush.horizontalGradient(listOf(Color(0xFF1A3A4E), Color(0xFF183146)))
                                } else {
                                    Brush.horizontalGradient(listOf(Color.Transparent, Color.Transparent))
                                }
                            )
                            .border(
                                1.dp,
                                if (selected) Color(0xFF2E648A) else Color.Transparent,
                                RoundedCornerShape(9.dp)
                            )
                            .clickable { viewModel.setFilter(tab) }
                            .padding(horizontal = 14.dp, vertical = 7.dp)
                    ) {
                        Text(
                            text = tab.label,
                            color = if (selected) Color(0xFF7DD3FC) else WQColors.TextSecondary,
                            fontSize = 12.5.sp,
                            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal
                        )
                    }
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        if (filtered.isEmpty()) {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier
                        .padding(24.dp)
                        .clip(RoundedCornerShape(20.dp))
                        .background(WQColors.BgSurface)
                        .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(20.dp))
                        .padding(24.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .size(62.dp)
                            .clip(RoundedCornerShape(18.dp))
                            .background(Color(0xFF182838))
                            .border(
                                1.dp,
                                Brush.linearGradient(listOf(WQColors.AccentEmerald, WQColors.AccentSky)),
                                RoundedCornerShape(18.dp)
                            )
                            .padding(8.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        Image(
                            painter = painterResource(R.drawable.ic_wq_logo),
                            contentDescription = null,
                            modifier = Modifier.fillMaxSize()
                        )
                    }
                    Spacer(Modifier.height(14.dp))
                    Text(
                        text = if (stickers.isEmpty()) "同步你的电脑表情库" else "没有找到匹配的表情",
                        color = WQColors.TextPrimary,
                        fontSize = 16.5.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = if (stickers.isEmpty()) {
                            "打开电脑端 WQ表情桥 → 点击右上角 📱 手机同步，扫码即可把动图与静图一键同步到手机！"
                        } else {
                            "试试换个关键词，或切换到「全部」查看所有表情"
                        },
                        color = WQColors.TextSecondary,
                        fontSize = 12.5.sp,
                        lineHeight = 18.sp,
                        textAlign = TextAlign.Center
                    )
                    if (stickers.isEmpty()) {
                        Spacer(Modifier.height(18.dp))
                        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                            Button(
                                onClick = onScanQr,
                                colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald),
                                shape = RoundedCornerShape(12.dp)
                            ) {
                                Icon(Icons.Default.QrCodeScanner, contentDescription = null, modifier = Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("扫码同步电脑", fontWeight = FontWeight.SemiBold)
                            }
                            OutlinedButton(
                                onClick = onPickImages,
                                shape = RoundedCornerShape(12.dp)
                            ) {
                                Text("相册导入", color = WQColors.TextPrimary)
                            }
                        }
                    }
                }
            }
        } else {
            LazyVerticalGrid(
                columns = GridCells.Adaptive(minSize = 104.dp),
                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
                horizontalArrangement = Arrangement.spacedBy(9.dp),
                verticalArrangement = Arrangement.spacedBy(9.dp),
                modifier = Modifier.fillMaxSize()
            ) {
                items(filtered, key = { it.id }) { item ->
                    StickerTileCard(item = item, onClick = { onStickerClick(item) })
                }
            }
        }
    }
}

@Composable
private fun StickerTileCard(item: StickerItem, onClick: () -> Unit) {
    Box(
        modifier = Modifier
            .aspectRatio(1f)
            .clip(RoundedCornerShape(15.dp))
            .background(
                Brush.verticalGradient(listOf(Color(0xFF1D2638), WQColors.BgCard))
            )
            .border(
                1.dp,
                if (item.isFavorite) WQColors.AccentRose.copy(alpha = 0.45f) else WQColors.BorderSubtle,
                RoundedCornerShape(15.dp)
            )
            .clickable(onClick = onClick)
            .padding(6.dp)
    ) {
        AsyncImage(
            model = File(item.filePath),
            contentDescription = item.displayName,
            contentScale = ContentScale.Fit,
            modifier = Modifier
                .fillMaxSize()
                .clip(RoundedCornerShape(10.dp))
        )

        if (item.isAnimated) {
            Box(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .clip(RoundedCornerShape(6.dp))
                    .background(
                        Brush.horizontalGradient(listOf(Color(0xE610B981), Color(0xE60891B2)))
                    )
                    .padding(horizontal = 5.dp, vertical = 1.5.dp)
            ) {
                Text("GIF", color = Color.White, fontSize = 8.5.sp, fontWeight = FontWeight.Bold)
            }
        }

        if (item.isFavorite) {
            Box(
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .size(20.dp)
                    .clip(CircleShape)
                    .background(Color(0xB80E1219)),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    Icons.Default.Favorite,
                    contentDescription = "已收藏",
                    tint = WQColors.AccentRose,
                    modifier = Modifier.size(12.dp)
                )
            }
        }
    }
}

@Composable
private fun StickerDetailSheet(
    item: StickerItem,
    onSendQQ: () -> Unit,
    onSendWeChat: () -> Unit,
    onSaveGallery: () -> Unit,
    onShareMore: () -> Unit,
    onToggleFav: () -> Unit,
    onMoveFront: () -> Unit,
    onEdit: () -> Unit,
    onDelete: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 20.dp, vertical = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        // Preview showcase with soft aurora halo
        Box(
            modifier = Modifier
                .size(182.dp)
                .clip(RoundedCornerShape(22.dp))
                .background(
                    Brush.radialGradient(listOf(Color(0xFF1F3244), WQColors.BgCard))
                )
                .border(
                    1.dp,
                    Brush.linearGradient(
                        listOf(
                            WQColors.AccentEmerald.copy(alpha = 0.55f),
                            WQColors.AccentSky.copy(alpha = 0.55f)
                        )
                    ),
                    RoundedCornerShape(22.dp)
                )
                .padding(12.dp),
            contentAlignment = Alignment.Center
        ) {
            AsyncImage(
                model = File(item.filePath),
                contentDescription = item.displayName,
                contentScale = ContentScale.Fit,
                modifier = Modifier.fillMaxSize()
            )
        }

        Spacer(Modifier.height(12.dp))
        Text(item.displayName, color = WQColors.TextPrimary, fontSize = 17.sp, fontWeight = FontWeight.Bold)
        Spacer(Modifier.height(6.dp))

        // Crisp metadata pills
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            MetaBadgePill(item.format, if (item.isAnimated) WQColors.AccentEmerald else WQColors.AccentSky)
            MetaBadgePill(item.fileSizeText, WQColors.TextSecondary)
            if (item.width > 0) {
                MetaBadgePill("${item.width}×${item.height}", WQColors.TextSecondary)
            }
        }

        Spacer(Modifier.height(18.dp))

        // Hero Gradient Send Buttons
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Box(
                modifier = Modifier
                    .weight(1f)
                    .height(48.dp)
                    .clip(RoundedCornerShape(13.dp))
                    .background(Brush.horizontalGradient(listOf(WQColors.QQBlue, WQColors.QQBlueDeep)))
                    .clickable(onClick = onSendQQ),
                contentAlignment = Alignment.Center
            ) {
                Text("发给 QQ", fontWeight = FontWeight.Bold, fontSize = 14.5.sp, color = Color.White)
            }
            Box(
                modifier = Modifier
                    .weight(1f)
                    .height(48.dp)
                    .clip(RoundedCornerShape(13.dp))
                    .background(Brush.horizontalGradient(listOf(WQColors.WeChatGreen, WQColors.WeChatGreenDeep)))
                    .clickable(onClick = onSendWeChat),
                contentAlignment = Alignment.Center
            ) {
                Text("发给微信", fontWeight = FontWeight.Bold, fontSize = 14.5.sp, color = Color.White)
            }
        }

        Spacer(Modifier.height(10.dp))

        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            OutlinedButton(
                onClick = onSaveGallery,
                modifier = Modifier.weight(1f).height(43.dp),
                shape = RoundedCornerShape(12.dp)
            ) {
                Icon(Icons.Default.Download, contentDescription = null, modifier = Modifier.size(16.dp), tint = WQColors.TextPrimary)
                Spacer(Modifier.width(5.dp))
                Text("存相册(保GIF)", color = WQColors.TextPrimary, fontSize = 12.5.sp)
            }
            OutlinedButton(
                onClick = onShareMore,
                modifier = Modifier.weight(1f).height(43.dp),
                shape = RoundedCornerShape(12.dp)
            ) {
                Icon(Icons.Default.Share, contentDescription = null, modifier = Modifier.size(16.dp), tint = WQColors.TextPrimary)
                Spacer(Modifier.width(5.dp))
                Text("更多分享", color = WQColors.TextPrimary, fontSize = 12.5.sp)
            }
        }

        Spacer(Modifier.height(14.dp))

        // Management dock
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(14.dp))
                .background(WQColors.BgCard)
                .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(14.dp))
                .padding(vertical = 8.dp),
            horizontalArrangement = Arrangement.SpaceEvenly
        ) {
            SheetMiniAction(
                icon = if (item.isFavorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                label = if (item.isFavorite) "已收藏" else "收藏",
                tint = if (item.isFavorite) WQColors.AccentRose else WQColors.TextSecondary,
                onClick = onToggleFav
            )
            SheetMiniAction(Icons.Default.VerticalAlignTop, "移到最前", WQColors.AccentSky, onMoveFront)
            SheetMiniAction(Icons.Default.Edit, "重命名", WQColors.TextSecondary, onEdit)
            SheetMiniAction(Icons.Default.Delete, "删除", WQColors.AccentRose, onDelete)
        }

        Spacer(Modifier.height(22.dp))
    }
}

@Composable
private fun MetaBadgePill(text: String, tint: Color) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(7.dp))
            .background(WQColors.BgCard)
            .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(7.dp))
            .padding(horizontal = 8.dp, vertical = 3.dp)
    ) {
        Text(text, color = tint, fontSize = 11.sp, fontWeight = FontWeight.Medium)
    }
}

@Composable
private fun SheetMiniAction(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    tint: Color,
    onClick: () -> Unit
) {
    Column(
        horizontalAlignment = Alignment.CenterHorizontally,
        modifier = Modifier
            .clip(RoundedCornerShape(10.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 6.dp)
    ) {
        Icon(icon, contentDescription = label, tint = tint, modifier = Modifier.size(20.dp))
        Spacer(Modifier.height(3.dp))
        Text(label, color = WQColors.TextSecondary, fontSize = 11.sp)
    }
}

@Composable
private fun EmojiTab(
    viewModel: MainViewModel,
    recentEmojis: List<String>
) {
    val search by viewModel.emojiSearch.collectAsState()
    val category by viewModel.emojiCategory.collectAsState()

    val entries = remember(category, search, recentEmojis) {
        CommonEmojiCatalog.filter(category, search, recentEmojis)
    }

    Column(modifier = Modifier.fillMaxSize()) {
        OutlinedTextField(
            value = search,
            onValueChange = { viewModel.setEmojiSearch(it) },
            placeholder = { Text("搜索 Emoji（如：笑、猫、奶茶、小鸡）...", fontSize = 13.sp, color = WQColors.TextMuted) },
            leadingIcon = { Icon(Icons.Default.Search, contentDescription = null, tint = WQColors.TextMuted, modifier = Modifier.size(18.dp)) },
            trailingIcon = {
                if (search.isNotEmpty()) {
                    IconButton(onClick = { viewModel.setEmojiSearch("") }) {
                        Icon(Icons.Default.Close, contentDescription = "清除", tint = WQColors.TextMuted, modifier = Modifier.size(16.dp))
                    }
                }
            },
            singleLine = true,
            shape = RoundedCornerShape(13.dp),
            colors = darkFieldColors(),
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 10.dp)
        )

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 14.dp),
            horizontalArrangement = Arrangement.spacedBy(7.dp)
        ) {
            CommonEmojiCatalog.categories.forEach { cat ->
                val selected = category == cat
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(if (selected) Color(0xFF12392D) else WQColors.BgCard)
                        .border(
                            1.dp,
                            if (selected) WQColors.AccentEmerald else WQColors.BorderSubtle,
                            RoundedCornerShape(10.dp)
                        )
                        .clickable { viewModel.setEmojiCategory(cat) }
                        .padding(horizontal = 13.dp, vertical = 7.dp)
                ) {
                    Text(
                        text = cat,
                        color = if (selected) Color(0xFF6EE7B7) else WQColors.TextSecondary,
                        fontSize = 12.5.sp,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal
                    )
                }
            }
        }

        Text(
            text = "点击任意 Emoji 秒复制到剪贴板（与桌面端 143 个 Emoji 同步）",
            color = WQColors.TextMuted,
            fontSize = 11.5.sp,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
        )

        LazyVerticalGrid(
            columns = GridCells.Fixed(5),
            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
            horizontalArrangement = Arrangement.spacedBy(7.dp),
            verticalArrangement = Arrangement.spacedBy(7.dp),
            modifier = Modifier.fillMaxSize()
        ) {
            items(entries, key = { it.glyph }) { entry ->
                val isRecent = recentEmojis.contains(entry.glyph)
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                    modifier = Modifier
                        .clip(RoundedCornerShape(13.dp))
                        .background(Brush.verticalGradient(listOf(Color(0xFF1D2638), WQColors.BgCard)))
                        .border(
                            1.dp,
                            if (isRecent) WQColors.AccentEmerald.copy(alpha = 0.45f) else WQColors.BorderSubtle,
                            RoundedCornerShape(13.dp)
                        )
                        .clickable { viewModel.copyEmoji(entry.glyph) }
                        .padding(vertical = 10.dp, horizontal = 4.dp)
                ) {
                    Text(entry.glyph, fontSize = 26.sp)
                    Spacer(Modifier.height(2.dp))
                    Text(
                        text = entry.name,
                        color = WQColors.TextSecondary,
                        fontSize = 9.5.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
        }
    }
}

@Composable
private fun SyncTab(
    viewModel: MainViewModel,
    overlayRunning: Boolean,
    isSyncing: Boolean,
    syncProgress: com.wqstickerbridge.android.data.SyncProgress?,
    lastSummary: com.wqstickerbridge.android.data.SyncSummary?,
    onScanQr: () -> Unit,
    onToggleOverlay: (Boolean) -> Unit
) {
    val pairing by viewModel.pairingConfig.collectAsState()
    val webDav by viewModel.webDavConfig.collectAsState()
    val s3 by viewModel.s3Config.collectAsState()
    val syncMode by viewModel.preferredSyncMode.collectAsState()
    val autoRealtime by viewModel.autoRealtimeSync.collectAsState()
    val isCheckingUpdate by viewModel.isCheckingUpdate.collectAsState()
    val updateStatus by viewModel.updateStatusText.collectAsState()
    val availableUpdate by viewModel.availableUpdate.collectAsState()

    var s3EpInput by remember(s3.endpoint) { mutableStateOf(s3.endpoint) }
    var s3BucketInput by remember(s3.bucket) { mutableStateOf(s3.bucket) }
    var s3RegionInput by remember(s3.region) { mutableStateOf(s3.region) }
    var s3PrefixInput by remember(s3.keyPrefix) { mutableStateOf(s3.keyPrefix) }
    var s3AkInput by remember(s3.accessKeyId) { mutableStateOf(s3.accessKeyId) }
    var s3SkInput by remember(s3.secretAccessKey) { mutableStateOf(s3.secretAccessKey) }
    var s3PathStyleInput by remember(s3.forcePathStyle) { mutableStateOf(s3.forcePathStyle) }
    var showS3Sk by remember { mutableStateOf(false) }

    var davUrlInput by remember(webDav.baseUrl) { mutableStateOf(webDav.baseUrl) }
    var davFolderInput by remember(webDav.remoteFolder) { mutableStateOf(webDav.remoteFolder) }
    var davUserInput by remember(webDav.username) { mutableStateOf(webDav.username) }
    var davPassInput by remember(webDav.password) { mutableStateOf(webDav.password) }
    var showDavPass by remember { mutableStateOf(false) }

    var hostInput by remember(pairing.host) { mutableStateOf(pairing.host) }
    var portInput by remember(pairing.port) { mutableStateOf(pairing.port.toString()) }
    var tokenInput by remember(pairing.token) { mutableStateOf(pairing.token) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        // 1. Universal Aurora QR Scan Hero Card (supports BOTH WebDAV QR and LAN QR!)
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(18.dp))
                .background(
                    Brush.linearGradient(listOf(Color(0xFF0E4738), Color(0xFF0D3A52), Color(0xFF122845)))
                )
                .border(
                    1.dp,
                    Brush.linearGradient(listOf(WQColors.AccentEmerald.copy(alpha = 0.8f), WQColors.AccentSky.copy(alpha = 0.8f))),
                    RoundedCornerShape(18.dp)
                )
                .clickable(enabled = !isSyncing) { onScanQr() }
                .padding(18.dp)
        ) {
            Column {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        modifier = Modifier
                            .size(50.dp)
                            .clip(RoundedCornerShape(14.dp))
                            .background(Color(0x2EFFFFFF)),
                        contentAlignment = Alignment.Center
                    ) {
                        Icon(Icons.Default.QrCodeScanner, contentDescription = "扫码", tint = Color.White, modifier = Modifier.size(28.dp))
                    }
                    Spacer(Modifier.width(14.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("扫码一键配置并同步", color = Color.White, fontSize = 17.sp, fontWeight = FontWeight.Bold)
                        Spacer(Modifier.height(3.dp))
                        Text(
                            "自动识别 S3 对象存储 / WebDAV 云盘 / 局域网配对二维码",
                            color = Color(0xFFA7F3D0),
                            fontSize = 12.sp
                        )
                    }
                }
                Spacer(Modifier.height(12.dp))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(0x33091420))
                        .padding(horizontal = 10.dp, vertical = 7.dp),
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text("① 电脑点 📱", color = Color(0xFFE2F8F0), fontSize = 11.5.sp)
                    Text("→", color = Color(0xFF6EE7B7), fontSize = 11.5.sp)
                    Text("② 扫二维码", color = Color(0xFFE2F8F0), fontSize = 11.5.sp)
                    Text("→", color = Color(0xFF6EE7B7), fontSize = 11.5.sp)
                    Text("③ 自动双向同步", color = Color(0xFFE2F8F0), fontSize = 11.5.sp)
                }
            }
        }

        // Sync Progress Banner
        if (isSyncing && syncProgress != null) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(WQColors.BgCard)
                    .border(1.dp, WQColors.AccentSky, RoundedCornerShape(14.dp))
                    .padding(14.dp)
            ) {
                Text(syncProgress.stage, color = WQColors.TextPrimary, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                Spacer(Modifier.height(8.dp))
                if (syncProgress.total > 0) {
                    LinearProgressIndicator(
                        progress = { syncProgress.current.toFloat() / syncProgress.total.toFloat() },
                        modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(4.dp)),
                        color = WQColors.AccentEmerald,
                        trackColor = WQColors.BgElevated
                    )
                } else {
                    LinearProgressIndicator(
                        modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(4.dp)),
                        color = WQColors.AccentEmerald,
                        trackColor = WQColors.BgElevated
                    )
                }
            }
        }

        // Last Sync Result Card
        lastSummary?.let { sum ->
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(if (sum.success) Color(0xFF102A22) else Color(0xFF2D151B))
                    .border(
                        1.dp,
                        if (sum.success) WQColors.AccentEmerald else WQColors.AccentRose,
                        RoundedCornerShape(14.dp)
                    )
                    .padding(14.dp)
            ) {
                Column {
                    Text(
                        text = if (sum.success) "✅ 与「${sum.pcDeviceName}」同步成功" else "⚠️ 同步失败",
                        color = if (sum.success) Color(0xFF6EE7B7) else Color(0xFFFDA4AF),
                        fontWeight = FontWeight.Bold,
                        fontSize = 13.5.sp
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = if (sum.success) {
                            "下载 ${sum.downloadedCount} 个 · 上传 ${sum.uploadedCount} 个 · 已有 ${sum.skippedCount} 个"
                        } else {
                            sum.errorMessage ?: "请检查网络"
                        },
                        color = WQColors.TextSecondary,
                        fontSize = 12.sp
                    )
                }
            }
        }

        // 2. 3-Mode Segmented Toggle (S3 Object Storage vs WebDAV vs LAN Wi-Fi)
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(13.dp))
                .background(WQColors.BgRecessed)
                .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(13.dp))
                .padding(4.dp),
            horizontalArrangement = Arrangement.spacedBy(4.dp)
        ) {
            val isS3 = syncMode == "s3"
            val isWebDav = syncMode == "webdav"
            val isLan = syncMode == "lan"
            Box(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(10.dp))
                    .background(if (isS3) Color(0xFF13392E) else Color.Transparent)
                    .border(1.dp, if (isS3) WQColors.AccentEmerald else Color.Transparent, RoundedCornerShape(10.dp))
                    .clickable { viewModel.setPreferredSyncMode("s3") }
                    .padding(vertical = 9.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = "⚡ S3 存储",
                    color = if (isS3) Color(0xFF6EE7B7) else WQColors.TextSecondary,
                    fontSize = 12.5.sp,
                    fontWeight = if (isS3) FontWeight.Bold else FontWeight.Normal
                )
            }
            Box(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(10.dp))
                    .background(if (isWebDav) Color(0xFF13392E) else Color.Transparent)
                    .border(1.dp, if (isWebDav) WQColors.AccentEmerald else Color.Transparent, RoundedCornerShape(10.dp))
                    .clickable { viewModel.setPreferredSyncMode("webdav") }
                    .padding(vertical = 9.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = "☁️ WebDAV",
                    color = if (isWebDav) Color(0xFF6EE7B7) else WQColors.TextSecondary,
                    fontSize = 12.5.sp,
                    fontWeight = if (isWebDav) FontWeight.Bold else FontWeight.Normal
                )
            }
            Box(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(10.dp))
                    .background(if (isLan) Color(0xFF16324A) else Color.Transparent)
                    .border(1.dp, if (isLan) WQColors.AccentSky else Color.Transparent, RoundedCornerShape(10.dp))
                    .clickable { viewModel.setPreferredSyncMode("lan") }
                    .padding(vertical = 9.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = "📶 局域网",
                    color = if (isLan) Color(0xFF7DD3FC) else WQColors.TextSecondary,
                    fontSize = 12.5.sp,
                    fontWeight = if (isLan) FontWeight.Bold else FontWeight.Normal
                )
            }
        }

        if (syncMode == "s3") {
            // 3S. S3-Compatible Object Storage Sync Card (R2 / COS / OSS / Qiniu / MinIO)
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(WQColors.BgCard)
                    .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(16.dp))
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text("S3 兼容对象存储（5G 极速 · 无月限流）", color = WQColors.TextPrimary, fontSize = 14.5.sp, fontWeight = FontWeight.Bold)

                Row(
                    modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    listOf(
                        Triple("R2", "https://<AccountID>.r2.cloudflarestorage.com", "auto" to true),
                        Triple("腾讯COS", "https://cos.ap-shanghai.myqcloud.com", "ap-shanghai" to false),
                        Triple("阿里OSS", "https://oss-cn-hangzhou.aliyuncs.com", "cn-hangzhou" to false),
                        Triple("七牛云", "https://s3.cn-east-1.qiniucs.com", "cn-east-1" to true),
                        Triple("MinIO", "http://192.168.1.5:9000", "us-east-1" to true)
                    ).forEach { (label, ep, regPath) ->
                        Box(
                            modifier = Modifier
                                .clip(RoundedCornerShape(7.dp))
                                .background(Color(0xFF142A3A))
                                .border(1.dp, Color(0xFF244963), RoundedCornerShape(7.dp))
                                .clickable {
                                    s3EpInput = ep
                                    s3RegionInput = regPath.first
                                    s3PathStyleInput = regPath.second
                                    if (s3PrefixInput.isBlank()) s3PrefixInput = "WQStickerBridge"
                                }
                                .padding(horizontal = 9.dp, vertical = 5.dp)
                        ) {
                            Text(label, color = Color(0xFF7DD3FC), fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }

                if (s3.lastSyncEpochMs > 0L) {
                    val timeStr = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(Date(s3.lastSyncEpochMs))
                    Text("上次 S3 同步：$timeStr", color = WQColors.AccentSky, fontSize = 11.5.sp)
                }

                OutlinedTextField(
                    value = s3EpInput,
                    onValueChange = { s3EpInput = it },
                    label = { Text("Endpoint（如 https://xxx.r2.cloudflarestorage.com）") },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = darkFieldColors(),
                    modifier = Modifier.fillMaxWidth()
                )

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = s3BucketInput,
                        onValueChange = { s3BucketInput = it },
                        label = { Text("Bucket") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1.2f)
                    )
                    OutlinedTextField(
                        value = s3RegionInput,
                        onValueChange = { s3RegionInput = it },
                        label = { Text("Region") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1f)
                    )
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = s3AkInput,
                        onValueChange = { s3AkInput = it },
                        label = { Text("Access Key ID") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1.4f)
                    )
                    OutlinedTextField(
                        value = s3PrefixInput,
                        onValueChange = { s3PrefixInput = it },
                        label = { Text("前缀目录") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1f)
                    )
                }

                OutlinedTextField(
                    value = s3SkInput,
                    onValueChange = { s3SkInput = it },
                    label = { Text("Secret Access Key") },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    visualTransformation = if (showS3Sk) VisualTransformation.None else PasswordVisualTransformation(),
                    trailingIcon = {
                        IconButton(onClick = { showS3Sk = !showS3Sk }) {
                            Icon(
                                if (showS3Sk) Icons.Default.VisibilityOff else Icons.Default.Visibility,
                                contentDescription = "显示密钥",
                                tint = WQColors.TextSecondary,
                                modifier = Modifier.size(18.dp)
                            )
                        }
                    },
                    colors = darkFieldColors(),
                    modifier = Modifier.fillMaxWidth()
                )

                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Path-Style 路径模式", color = WQColors.TextPrimary, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                        Text("R2/MinIO/七牛开启；腾讯COS/阿里OSS关闭", color = WQColors.TextMuted, fontSize = 11.sp)
                    }
                    Switch(
                        checked = s3PathStyleInput,
                        onCheckedChange = { s3PathStyleInput = it },
                        colors = SwitchDefaults.colors(checkedThumbColor = Color.White, checkedTrackColor = WQColors.AccentEmerald)
                    )
                }

                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedButton(
                        onClick = {
                            viewModel.testS3Connection(s3EpInput, s3BucketInput, s3RegionInput, s3PrefixInput, s3AkInput, s3SkInput, s3PathStyleInput)
                        },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1f).height(45.dp),
                        shape = RoundedCornerShape(12.dp)
                    ) {
                        Text("测试连接", color = WQColors.TextPrimary)
                    }
                    Button(
                        onClick = {
                            viewModel.updateS3Config(s3EpInput, s3BucketInput, s3RegionInput, s3PrefixInput, s3AkInput, s3SkInput, s3PathStyleInput)
                            viewModel.startS3Sync()
                        },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1.4f).height(45.dp),
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                    ) {
                        Icon(Icons.Default.CloudSync, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("立即 S3 同步", fontWeight = FontWeight.Bold)
                    }
                }

                Text(
                    text = "💡 推荐在电脑端填好 R2 / COS / OSS / 七牛云后点「📱 手机扫码」，扫一下即可自动导入所有 S3 参数！",
                    color = WQColors.TextMuted,
                    fontSize = 11.5.sp,
                    lineHeight = 16.5.sp
                )
            }

            // Shared Realtime Auto-Sync Toggle Card
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(WQColors.BgCard)
                    .border(
                        1.dp,
                        if (autoRealtime) WQColors.AccentEmerald.copy(alpha = 0.55f) else WQColors.BorderSubtle,
                        RoundedCornerShape(16.dp)
                    )
                    .padding(16.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("实时自动云同步", color = WQColors.TextPrimary, fontSize = 15.sp, fontWeight = FontWeight.Bold)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            "打开/切回 App 秒级增量拉取电脑新表情；手机导入/删除 2.5 秒自动上云；悬浮球开启时每 60 秒 0 流量 HEAD 检测",
                            color = WQColors.TextSecondary,
                            fontSize = 12.sp,
                            lineHeight = 17.5.sp
                        )
                    }
                    Spacer(Modifier.width(12.dp))
                    Switch(
                        checked = autoRealtime,
                        onCheckedChange = { viewModel.setAutoRealtimeSync(it) },
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Color.White,
                            checkedTrackColor = WQColors.AccentEmerald
                        )
                    )
                }
            }
        } else if (syncMode == "webdav") {
            // 3A. WebDAV Cloud Sync Card (5G / Any Network)
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(WQColors.BgCard)
                    .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(16.dp))
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("WebDAV 云盘设置（5G 可用）", color = WQColors.TextPrimary, fontSize = 14.5.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(7.dp))
                            .background(Color(0xFF14352B))
                            .border(1.dp, Color(0xFF245B4B), RoundedCornerShape(7.dp))
                            .clickable {
                                davUrlInput = "https://dav.jianguoyun.com/dav/"
                                if (davFolderInput.isBlank()) davFolderInput = "WQStickerBridge"
                            }
                            .padding(horizontal = 8.dp, vertical = 4.dp)
                    ) {
                        Text("坚果云预设", color = Color(0xFF6EE7B7), fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
                    }
                }

                if (webDav.lastSyncEpochMs > 0L) {
                    val timeStr = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(Date(webDav.lastSyncEpochMs))
                    Text("上次云同步：$timeStr", color = WQColors.AccentSky, fontSize = 11.5.sp)
                }

                OutlinedTextField(
                    value = davUrlInput,
                    onValueChange = { davUrlInput = it },
                    label = { Text("WebDAV 地址（如 https://dav.jianguoyun.com/dav/）") },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = darkFieldColors(),
                    modifier = Modifier.fillMaxWidth()
                )

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedTextField(
                        value = davUserInput,
                        onValueChange = { davUserInput = it },
                        label = { Text("账号 / 邮箱") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1.3f)
                    )
                    OutlinedTextField(
                        value = davFolderInput,
                        onValueChange = { davFolderInput = it },
                        label = { Text("云端目录") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1f)
                    )
                }

                OutlinedTextField(
                    value = davPassInput,
                    onValueChange = { davPassInput = it },
                    label = { Text("第三方应用密码（坚果云非登录密码）") },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    visualTransformation = if (showDavPass) VisualTransformation.None else PasswordVisualTransformation(),
                    trailingIcon = {
                        IconButton(onClick = { showDavPass = !showDavPass }) {
                            Icon(
                                if (showDavPass) Icons.Default.VisibilityOff else Icons.Default.Visibility,
                                contentDescription = "显示密码",
                                tint = WQColors.TextSecondary,
                                modifier = Modifier.size(18.dp)
                            )
                        }
                    },
                    colors = darkFieldColors(),
                    modifier = Modifier.fillMaxWidth()
                )

                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedButton(
                        onClick = { viewModel.testWebDavConnection(davUrlInput, davFolderInput, davUserInput, davPassInput) },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1f).height(45.dp),
                        shape = RoundedCornerShape(12.dp)
                    ) {
                        Text("测试连接", color = WQColors.TextPrimary)
                    }
                    Button(
                        onClick = {
                            viewModel.updateWebDavConfig(davUrlInput, davFolderInput, davUserInput, davPassInput)
                            viewModel.startWebDavSync()
                        },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1.4f).height(45.dp),
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                    ) {
                        Icon(Icons.Default.CloudSync, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("立即云同步", fontWeight = FontWeight.Bold)
                    }
                }

                Text(
                    text = "💡 提示：在电脑端填好坚果云或 Alist 后，点「📱 手机扫码」生成的二维码，手机扫一下就会自动填完上面全部配置并立刻同步！",
                    color = WQColors.TextMuted,
                    fontSize = 11.5.sp,
                    lineHeight = 16.5.sp
                )
            }

            // 3A-2. Realtime Auto-Sync Toggle Card
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(WQColors.BgCard)
                    .border(
                        1.dp,
                        if (autoRealtime) WQColors.AccentEmerald.copy(alpha = 0.55f) else WQColors.BorderSubtle,
                        RoundedCornerShape(16.dp)
                    )
                    .padding(16.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("实时自动云同步", color = WQColors.TextPrimary, fontSize = 15.sp, fontWeight = FontWeight.Bold)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            "打开/切回 App 秒级增量拉取电脑新表情；手机导入或收藏 2.5 秒自动上云；悬浮球开启时每 60 秒静默同步（仅查 ETag 几乎 0 流量）",
                            color = WQColors.TextSecondary,
                            fontSize = 12.sp,
                            lineHeight = 17.5.sp
                        )
                    }
                    Spacer(Modifier.width(12.dp))
                    Switch(
                        checked = autoRealtime,
                        onCheckedChange = { viewModel.setAutoRealtimeSync(it) },
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Color.White,
                            checkedTrackColor = WQColors.AccentEmerald
                        )
                    )
                }
            }
        } else {
            // 3B. LAN Manual Pairing & One-Tap Sync Card
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(WQColors.BgCard)
                    .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(16.dp))
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("局域网配对信息（需同 Wi-Fi）", color = WQColors.TextPrimary, fontSize = 14.5.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                    if (pairing.lastSyncEpochMs > 0L) {
                        val timeStr = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(Date(pairing.lastSyncEpochMs))
                        MetaBadgePill("上次 $timeStr", WQColors.AccentSky)
                    }
                }

                OutlinedTextField(
                    value = hostInput,
                    onValueChange = { hostInput = it },
                    label = { Text("电脑局域网 IP（如 192.168.1.5）") },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = darkFieldColors(),
                    modifier = Modifier.fillMaxWidth()
                )

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedTextField(
                        value = portInput,
                        onValueChange = { portInput = it.filter(Char::isDigit).take(5) },
                        label = { Text("端口") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1f)
                    )
                    OutlinedTextField(
                        value = tokenInput,
                        onValueChange = { tokenInput = it.filter(Char::isDigit).take(6) },
                        label = { Text("6 位同步码") },
                        singleLine = true,
                        shape = RoundedCornerShape(11.dp),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        colors = darkFieldColors(),
                        modifier = Modifier.weight(1.2f)
                    )
                }

                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedButton(
                        onClick = { viewModel.testConnection(hostInput, portInput, tokenInput) },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1f).height(45.dp),
                        shape = RoundedCornerShape(12.dp)
                    ) {
                        Text("测试连接", color = WQColors.TextPrimary)
                    }
                    Button(
                        onClick = {
                            viewModel.updateManualPairing(hostInput, portInput, tokenInput)
                            viewModel.startLanSync()
                        },
                        enabled = !isSyncing,
                        modifier = Modifier.weight(1.4f).height(45.dp),
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentSky)
                    ) {
                        Icon(Icons.Default.Sync, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("立即局域网同步", fontWeight = FontWeight.Bold)
                    }
                }
            }
        }

        // 4. Floating Bubble Overlay Card
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .background(WQColors.BgCard)
                .border(
                    1.dp,
                    if (overlayRunning) WQColors.AccentEmerald.copy(alpha = 0.55f) else WQColors.BorderSubtle,
                    RoundedCornerShape(16.dp)
                )
                .padding(16.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("聊天悬浮球快捷面板", color = WQColors.TextPrimary, fontSize = 15.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "在 QQ / 微信聊天侧边显示可拖动贴边悬浮球，点开一键发表情包或秒复制常用 Emoji",
                        color = WQColors.TextSecondary,
                        fontSize = 12.sp,
                        lineHeight = 17.5.sp
                    )
                }
                Spacer(Modifier.width(12.dp))
                Switch(
                    checked = overlayRunning,
                    onCheckedChange = onToggleOverlay,
                    colors = SwitchDefaults.colors(
                        checkedThumbColor = Color.White,
                        checkedTrackColor = WQColors.AccentEmerald
                    )
                )
            }
        }

        // 5. Auto-Update Version Card
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .background(WQColors.BgCard)
                .border(
                    1.dp,
                    if (availableUpdate != null) WQColors.AccentSky.copy(alpha = 0.7f) else WQColors.BorderSubtle,
                    RoundedCornerShape(16.dp)
                )
                .padding(16.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("应用版本与自动更新", color = WQColors.TextPrimary, fontSize = 15.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(3.dp))
                    Text(
                        text = updateStatus,
                        color = if (availableUpdate != null) WQColors.AccentEmerald else WQColors.TextSecondary,
                        fontSize = 12.sp
                    )
                }
                Spacer(Modifier.width(10.dp))
                if (availableUpdate != null) {
                    Button(
                        onClick = { viewModel.openUpdateDialog() },
                        shape = RoundedCornerShape(10.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                    ) {
                        Text("立即更新", fontSize = 12.5.sp, fontWeight = FontWeight.Bold)
                    }
                } else {
                    OutlinedButton(
                        onClick = { viewModel.checkForUpdate(silent = false) },
                        enabled = !isCheckingUpdate,
                        shape = RoundedCornerShape(10.dp)
                    ) {
                        Text(if (isCheckingUpdate) "检查中..." else "检查更新", color = WQColors.TextPrimary, fontSize = 12.5.sp)
                    }
                }
            }
        }
    }
}

@Composable
private fun navItemColors() = NavigationBarItemDefaults.colors(
    selectedIconColor = WQColors.AccentEmerald,
    selectedTextColor = WQColors.AccentEmerald,
    unselectedIconColor = WQColors.TextSecondary,
    unselectedTextColor = WQColors.TextSecondary,
    indicatorColor = Color(0xFF143129)
)

@Composable
private fun darkFieldColors() = OutlinedTextFieldDefaults.colors(
    focusedTextColor = WQColors.TextPrimary,
    unfocusedTextColor = WQColors.TextPrimary,
    focusedBorderColor = WQColors.AccentSky,
    unfocusedBorderColor = WQColors.BorderSubtle,
    focusedLabelColor = WQColors.AccentSky,
    unfocusedLabelColor = WQColors.TextSecondary,
    cursorColor = WQColors.AccentSky,
    focusedContainerColor = WQColors.BgSurface,
    unfocusedContainerColor = WQColors.BgSurface
)
