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
import androidx.compose.material.icons.filled.VerticalAlignTop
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
    val isSyncing by viewModel.isSyncing.collectAsState()
    val syncProgress by viewModel.syncProgress.collectAsState()
    val lastSummary by viewModel.lastSyncSummary.collectAsState()
    val toastMsg by viewModel.toastMessage.collectAsState()
    val overlayRunning by FloatingStickerService.isRunning.collectAsState()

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
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(WQColors.BgSurface)
                    .padding(horizontal = 16.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Image(
                    painter = painterResource(R.drawable.ic_wq_logo),
                    contentDescription = "WQ表情桥",
                    modifier = Modifier
                        .size(30.dp)
                        .clip(RoundedCornerShape(8.dp))
                )
                Spacer(Modifier.width(10.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "WQ表情桥",
                        color = WQColors.TextPrimary,
                        fontSize = 16.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Text(
                        text = if (pairing.isConfigured) {
                            "已配对 ${pairing.pcName.ifBlank { pairing.host }} · 共 ${stickers.size} 个表情"
                        } else {
                            "安卓伴侣版 · 共 ${stickers.size} 个表情"
                        },
                        color = WQColors.TextSecondary,
                        fontSize = 11.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }

                // Quick floating overlay pill
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(if (overlayRunning) Color(0xFF143C2E) else WQColors.BgCard)
                        .border(
                            1.dp,
                            if (overlayRunning) WQColors.AccentEmerald else WQColors.BorderSubtle,
                            RoundedCornerShape(10.dp)
                        )
                        .clickable { onToggleOverlay(!overlayRunning) }
                        .padding(horizontal = 10.dp, vertical = 6.dp)
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(
                            Icons.Default.Widgets,
                            contentDescription = "悬浮球",
                            tint = if (overlayRunning) WQColors.AccentEmerald else WQColors.TextSecondary,
                            modifier = Modifier.size(15.dp)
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

                // Quick Import button
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(
                            Brush.horizontalGradient(listOf(WQColors.AccentEmerald, WQColors.AccentCyan))
                        )
                        .clickable { onPickImages() }
                        .padding(horizontal = 11.dp, vertical = 6.dp)
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Default.Add, contentDescription = "导入", tint = Color.White, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(2.dp))
                        Text("导入", color = Color.White, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
            }
        },
        bottomBar = {
            NavigationBar(
                containerColor = WQColors.BgSurface,
                tonalElevation = 0.dp
            ) {
                NavigationBarItem(
                    selected = currentTab == 0,
                    onClick = { currentTab = 0 },
                    icon = { Icon(Icons.Default.PhotoLibrary, contentDescription = "表情库") },
                    label = { Text("表情库") },
                    colors = navItemColors()
                )
                NavigationBarItem(
                    selected = currentTab == 1,
                    onClick = { currentTab = 1 },
                    icon = { Icon(Icons.Default.EmojiEmotions, contentDescription = "Emoji") },
                    label = { Text("Emoji") },
                    colors = navItemColors()
                )
                NavigationBarItem(
                    selected = currentTab == 2,
                    onClick = { currentTab = 2 },
                    icon = { Icon(Icons.Default.Sync, contentDescription = "电脑同步") },
                    label = { Text("电脑同步") },
                    colors = navItemColors()
                )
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
                    isPaired = pairing.isConfigured,
                    isSyncing = isSyncing,
                    onStickerClick = { previewSticker = it },
                    onQuickSync = {
                        if (pairing.isConfigured) viewModel.startBidirectionalSync()
                        else currentTab = 2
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
            title = { Text("编辑表情名称与标签", color = WQColors.TextPrimary, fontSize = 16.sp) },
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
                shape = RoundedCornerShape(12.dp),
                colors = darkFieldColors(),
                modifier = Modifier.weight(1f)
            )
            Spacer(Modifier.width(8.dp))
            Box(
                modifier = Modifier
                    .size(50.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(if (isPaired) Color(0xFF153447) else WQColors.BgCard)
                    .border(1.dp, if (isPaired) WQColors.AccentSky else WQColors.BorderSubtle, RoundedCornerShape(12.dp))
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

        // Filter Chips
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 14.dp, vertical = 2.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            StickerFilterTab.entries.forEach { tab ->
                val selected = filter == tab
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(if (selected) Color(0xFF1D3448) else WQColors.BgCard)
                        .border(
                            1.dp,
                            if (selected) WQColors.AccentSky else WQColors.BorderSubtle,
                            RoundedCornerShape(10.dp)
                        )
                        .clickable { viewModel.setFilter(tab) }
                        .padding(horizontal = 14.dp, vertical = 6.dp)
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

        Spacer(Modifier.height(8.dp))

        if (filtered.isEmpty()) {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.padding(32.dp)
                ) {
                    Text(
                        text = if (stickers.isEmpty()) "还没有表情包" else "没有匹配的表情",
                        color = WQColors.TextPrimary,
                        fontSize = 16.sp,
                        fontWeight = FontWeight.SemiBold
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = if (stickers.isEmpty()) {
                            "打开电脑端 WQ表情桥 → 点击右上角 📱 手机同步，扫码即可把电脑表情全部同步到手机！"
                        } else {
                            "试试换个关键词或切换分类标签"
                        },
                        color = WQColors.TextSecondary,
                        fontSize = 13.sp,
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
                                Text("扫码同步电脑")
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
                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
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
            .clip(RoundedCornerShape(14.dp))
            .background(WQColors.BgCard)
            .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(14.dp))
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
                    .clip(RoundedCornerShape(5.dp))
                    .background(Color(0xD910B981))
                    .padding(horizontal = 5.dp, vertical = 1.dp)
            ) {
                Text("GIF", color = Color.White, fontSize = 9.sp, fontWeight = FontWeight.Bold)
            }
        }

        if (item.isFavorite) {
            Icon(
                Icons.Default.Favorite,
                contentDescription = "已收藏",
                tint = WQColors.AccentRose,
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .size(16.dp)
            )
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
            .padding(horizontal = 20.dp, vertical = 8.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        Box(
            modifier = Modifier
                .size(170.dp)
                .clip(RoundedCornerShape(18.dp))
                .background(WQColors.BgCard)
                .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(18.dp))
                .padding(10.dp),
            contentAlignment = Alignment.Center
        ) {
            AsyncImage(
                model = File(item.filePath),
                contentDescription = item.displayName,
                contentScale = ContentScale.Fit,
                modifier = Modifier.fillMaxSize()
            )
        }

        Spacer(Modifier.height(10.dp))
        Text(item.displayName, color = WQColors.TextPrimary, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        Text(
            text = "${item.format} · ${item.fileSizeText}" +
                (if (item.width > 0) " · ${item.width}×${item.height}" else "") +
                (if (item.tags.isNotBlank()) " · #${item.tags}" else ""),
            color = WQColors.TextSecondary,
            fontSize = 12.sp
        )

        Spacer(Modifier.height(16.dp))

        // Primary one-tap send buttons
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Button(
                onClick = onSendQQ,
                modifier = Modifier.weight(1f).height(46.dp),
                shape = RoundedCornerShape(12.dp),
                colors = ButtonDefaults.buttonColors(containerColor = WQColors.QQBlue)
            ) {
                Text("发给 QQ", fontWeight = FontWeight.Bold, color = Color.White)
            }
            Button(
                onClick = onSendWeChat,
                modifier = Modifier.weight(1f).height(46.dp),
                shape = RoundedCornerShape(12.dp),
                colors = ButtonDefaults.buttonColors(containerColor = WQColors.WeChatGreen)
            ) {
                Text("发给微信", fontWeight = FontWeight.Bold, color = Color.White)
            }
        }

        Spacer(Modifier.height(10.dp))

        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            OutlinedButton(
                onClick = onSaveGallery,
                modifier = Modifier.weight(1f).height(42.dp),
                shape = RoundedCornerShape(12.dp)
            ) {
                Icon(Icons.Default.Download, contentDescription = null, modifier = Modifier.size(16.dp), tint = WQColors.TextPrimary)
                Spacer(Modifier.width(5.dp))
                Text("存相册(保GIF)", color = WQColors.TextPrimary, fontSize = 12.5.sp)
            }
            OutlinedButton(
                onClick = onShareMore,
                modifier = Modifier.weight(1f).height(42.dp),
                shape = RoundedCornerShape(12.dp)
            ) {
                Icon(Icons.Default.Share, contentDescription = null, modifier = Modifier.size(16.dp), tint = WQColors.TextPrimary)
                Spacer(Modifier.width(5.dp))
                Text("更多分享", color = WQColors.TextPrimary, fontSize = 12.5.sp)
            }
        }

        Spacer(Modifier.height(14.dp))

        // Management actions
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(12.dp))
                .background(WQColors.BgCard)
                .padding(vertical = 6.dp),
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
private fun SheetMiniAction(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    tint: Color,
    onClick: () -> Unit
) {
    Column(
        horizontalAlignment = Alignment.CenterHorizontally,
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 6.dp)
    ) {
        Icon(icon, contentDescription = label, tint = tint, modifier = Modifier.size(20.dp))
        Spacer(Modifier.height(2.dp))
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
            shape = RoundedCornerShape(12.dp),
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
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            CommonEmojiCatalog.categories.forEach { cat ->
                val selected = category == cat
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(if (selected) Color(0xFF143C2E) else WQColors.BgCard)
                        .border(
                            1.dp,
                            if (selected) WQColors.AccentEmerald else WQColors.BorderSubtle,
                            RoundedCornerShape(10.dp)
                        )
                        .clickable { viewModel.setEmojiCategory(cat) }
                        .padding(horizontal = 13.dp, vertical = 6.dp)
                ) {
                    Text(
                        text = cat,
                        color = if (selected) Color(0xFF6EE7B7) else WQColors.TextSecondary,
                        fontSize = 12.5.sp
                    )
                }
            }
        }

        Text(
            text = "点击任意 Emoji 一键复制（与桌面端 142 个 Emoji 同步）",
            color = WQColors.TextMuted,
            fontSize = 11.5.sp,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
        )

        LazyVerticalGrid(
            columns = GridCells.Fixed(6),
            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp),
            modifier = Modifier.fillMaxSize()
        ) {
            items(entries, key = { it.glyph }) { entry ->
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                    modifier = Modifier
                        .clip(RoundedCornerShape(12.dp))
                        .background(WQColors.BgCard)
                        .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(12.dp))
                        .clickable { viewModel.copyEmoji(entry.glyph) }
                        .padding(vertical = 8.dp, horizontal = 2.dp)
                ) {
                    Text(entry.glyph, fontSize = 24.sp)
                    Text(
                        text = entry.name,
                        color = WQColors.TextMuted,
                        fontSize = 9.sp,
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
        // 1. Primary QR Scan Card
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .background(
                    Brush.linearGradient(listOf(Color(0xFF0E4435), Color(0xFF0E394E)))
                )
                .border(1.dp, Color(0xFF1E6E5D), RoundedCornerShape(16.dp))
                .clickable(enabled = !isSyncing) { onScanQr() }
                .padding(18.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(48.dp)
                        .clip(CircleShape)
                        .background(Color(0x33FFFFFF)),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(Icons.Default.QrCodeScanner, contentDescription = "扫码", tint = Color.White, modifier = Modifier.size(26.dp))
                }
                Spacer(Modifier.width(14.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text("扫码连接电脑同步", color = Color.White, fontSize = 16.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(3.dp))
                    Text(
                        "在电脑端 WQ表情桥点击右上角「📱」，用手机扫描二维码即可自动配对并双向同步表情",
                        color = Color(0xFFD1FAE5),
                        fontSize = 12.sp,
                        lineHeight = 17.sp
                    )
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
                    .background(if (sum.success) Color(0xFF122B22) else Color(0xFF2D161A))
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
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 13.5.sp
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = if (sum.success) {
                            "电脑 → 手机下载 ${sum.downloadedCount} 个 · 手机 → 电脑回传 ${sum.uploadedCount} 个 · 已有 ${sum.skippedCount} 个"
                        } else {
                            sum.errorMessage ?: "请检查网络"
                        },
                        color = WQColors.TextSecondary,
                        fontSize = 12.sp
                    )
                }
            }
        }

        // 2. Manual Pairing & One-Tap Sync Card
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
                Text("局域网配对信息", color = WQColors.TextPrimary, fontSize = 14.5.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                if (pairing.lastSyncEpochMs > 0L) {
                    val timeStr = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(Date(pairing.lastSyncEpochMs))
                    Text("上次同步 $timeStr", color = WQColors.TextMuted, fontSize = 11.sp)
                }
            }

            OutlinedTextField(
                value = hostInput,
                onValueChange = { hostInput = it },
                label = { Text("电脑局域网 IP（如 192.168.1.5）") },
                singleLine = true,
                colors = darkFieldColors(),
                modifier = Modifier.fillMaxWidth()
            )

            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = portInput,
                    onValueChange = { portInput = it.filter(Char::isDigit).take(5) },
                    label = { Text("端口") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    colors = darkFieldColors(),
                    modifier = Modifier.weight(1f)
                )
                OutlinedTextField(
                    value = tokenInput,
                    onValueChange = { tokenInput = it.filter(Char::isDigit).take(6) },
                    label = { Text("6 位同步码") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    colors = darkFieldColors(),
                    modifier = Modifier.weight(1.2f)
                )
            }

            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedButton(
                    onClick = { viewModel.testConnection(hostInput, portInput, tokenInput) },
                    enabled = !isSyncing,
                    modifier = Modifier.weight(1f).height(44.dp),
                    shape = RoundedCornerShape(12.dp)
                ) {
                    Text("测试连接", color = WQColors.TextPrimary)
                }
                Button(
                    onClick = {
                        viewModel.updateManualPairing(hostInput, portInput, tokenInput)
                        viewModel.startBidirectionalSync()
                    },
                    enabled = !isSyncing,
                    modifier = Modifier.weight(1.4f).height(44.dp),
                    shape = RoundedCornerShape(12.dp),
                    colors = ButtonDefaults.buttonColors(containerColor = WQColors.AccentEmerald)
                ) {
                    Icon(Icons.Default.Sync, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("立即双向同步", fontWeight = FontWeight.Bold)
                }
            }
        }

        // 3. Floating Bubble Overlay Card
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .background(WQColors.BgCard)
                .border(1.dp, WQColors.BorderSubtle, RoundedCornerShape(16.dp))
                .padding(16.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("聊天悬浮球快捷面板", color = WQColors.TextPrimary, fontSize = 14.5.sp, fontWeight = FontWeight.SemiBold)
                    Spacer(Modifier.height(3.dp))
                    Text(
                        "在 QQ / 微信聊天界面侧边显示悬浮球，点开一键发表情包或复制 Emoji，拖动自动贴边隐藏",
                        color = WQColors.TextSecondary,
                        fontSize = 12.sp,
                        lineHeight = 17.sp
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
    }
}

@Composable
private fun navItemColors() = NavigationBarItemDefaults.colors(
    selectedIconColor = WQColors.AccentEmerald,
    selectedTextColor = WQColors.AccentEmerald,
    unselectedIconColor = WQColors.TextSecondary,
    unselectedTextColor = WQColors.TextSecondary,
    indicatorColor = Color(0xFF183029)
)

@Composable
private fun darkFieldColors() = OutlinedTextFieldDefaults.colors(
    focusedTextColor = WQColors.TextPrimary,
    unfocusedTextColor = WQColors.TextPrimary,
    focusedBorderColor = WQColors.AccentEmerald,
    unfocusedBorderColor = WQColors.BorderSubtle,
    focusedLabelColor = WQColors.AccentEmerald,
    unfocusedLabelColor = WQColors.TextSecondary,
    cursorColor = WQColors.AccentEmerald,
    focusedContainerColor = WQColors.BgSurface,
    unfocusedContainerColor = WQColors.BgSurface
)
