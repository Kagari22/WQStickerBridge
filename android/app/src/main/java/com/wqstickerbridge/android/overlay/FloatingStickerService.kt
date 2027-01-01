package com.wqstickerbridge.android.overlay

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.PixelFormat
import android.graphics.drawable.AnimatedImageDrawable
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.IBinder
import android.util.TypedValue
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.GridLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.core.app.NotificationCompat
import com.wqstickerbridge.android.MainActivity
import com.wqstickerbridge.android.R
import com.wqstickerbridge.android.WQApp
import com.wqstickerbridge.android.data.CommonEmojiCatalog
import com.wqstickerbridge.android.data.S3SyncEngine
import com.wqstickerbridge.android.data.StickerItem
import com.wqstickerbridge.android.data.WebDavSyncEngine
import com.wqstickerbridge.android.util.StickerShareHelper
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.io.File
import kotlin.math.abs

class FloatingStickerService : Service() {

    private lateinit var windowManager: WindowManager
    private var bubbleView: View? = null
    private var bubbleParams: WindowManager.LayoutParams? = null
    private var panelView: View? = null

    private var showingEmojis = false
    private var sendTargetIsWeChat = false // false = QQ (default), true = WeChat
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val webDavSyncEngine = WebDavSyncEngine()
    private val s3SyncEngine = S3SyncEngine()

    override fun onCreate() {
        super.onCreate()
        windowManager = getSystemService(Context.WINDOW_SERVICE) as WindowManager
        startForegroundNotification()
        showBubble()
        startOverlayRealtimeSyncLoop()
        _isRunning.value = true
    }

    private fun startOverlayRealtimeSyncLoop() {
        serviceScope.launch {
            while (isActive) {
                delay(60_000L)
                val repo = (application as WQApp).repository
                if (!repo.autoRealtimeSync.value) continue
                val mode = repo.preferredSyncMode.value
                val s3 = repo.s3Config.value
                val dav = repo.webDavConfig.value
                runCatching {
                    when {
                        mode == "s3" && s3.isConfigured -> s3SyncEngine.syncIfRemoteChanged(s3, repo)
                        mode == "webdav" && dav.isConfigured -> webDavSyncEngine.syncIfRemoteChanged(dav, repo)
                        s3.isConfigured -> s3SyncEngine.syncIfRemoteChanged(s3, repo)
                        dav.isConfigured -> webDavSyncEngine.syncIfRemoteChanged(dav, repo)
                    }
                }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }
        return START_STICKY
    }

    override fun onDestroy() {
        serviceScope.cancel()
        removePanel()
        removeBubble()
        _isRunning.value = false
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun startForegroundNotification() {
        val channelId = "wq_floating_overlay"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                channelId,
                "WQ表情桥悬浮球",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "保持聊天侧边表情悬浮球运行"
            }
            val nm = getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(channel)
        }

        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE
        )
        val stopIntent = PendingIntent.getService(
            this,
            1,
            Intent(this, FloatingStickerService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE
        )

        val notification: Notification = NotificationCompat.Builder(this, channelId)
            .setSmallIcon(R.drawable.ic_wq_logo)
            .setContentTitle("WQ表情桥悬浮球运行中")
            .setContentText("点击悬浮球随时发送表情包或复制常用 Emoji")
            .setOngoing(true)
            .setContentIntent(openIntent)
            .addAction(0, "关闭悬浮球", stopIntent)
            .build()

        startForeground(19527, notification)
    }

    private fun showBubble() {
        if (bubbleView != null) return

        val sizePx = dp(52)
        val container = FrameLayout(this).apply {
            background = GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                intArrayOf(Color.parseColor("#10B981"), Color.parseColor("#06B6D4"))
            ).apply {
                shape = GradientDrawable.OVAL
                setStroke(dp(2), Color.parseColor("#CCFFFFFF"))
            }
            elevation = dp(6).toFloat()
        }

        val icon = ImageView(this).apply {
            setImageResource(R.drawable.ic_wq_logo)
            scaleType = ImageView.ScaleType.FIT_CENTER
            val pad = dp(9)
            setPadding(pad, pad, pad, pad)
        }
        container.addView(icon, FrameLayout.LayoutParams(sizePx, sizePx))

        val dm = resources.displayMetrics
        val params = WindowManager.LayoutParams(
            sizePx,
            sizePx,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
            PixelFormat.TRANSLUCENT
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            x = dm.widthPixels - sizePx - dp(10)
            y = dm.heightPixels / 3
        }

        var initialX = 0
        var initialY = 0
        var touchStartX = 0f
        var touchStartY = 0f
        var moved = false

        container.setOnTouchListener { _, event ->
            when (event.action) {
                MotionEvent.ACTION_DOWN -> {
                    initialX = params.x
                    initialY = params.y
                    touchStartX = event.rawX
                    touchStartY = event.rawY
                    moved = false
                    true
                }
                MotionEvent.ACTION_MOVE -> {
                    val dx = (event.rawX - touchStartX).toInt()
                    val dy = (event.rawY - touchStartY).toInt()
                    if (abs(dx) > dp(5) || abs(dy) > dp(5)) moved = true
                    params.x = (initialX + dx).coerceIn(0, dm.widthPixels - sizePx)
                    params.y = (initialY + dy).coerceIn(dp(36), dm.heightPixels - sizePx - dp(48))
                    runCatching { windowManager.updateViewLayout(container, params) }
                    true
                }
                MotionEvent.ACTION_UP -> {
                    if (!moved) {
                        togglePanel()
                    } else {
                        // Magnetically snap to nearest left/right screen edge
                        params.x = if (params.x + sizePx / 2 < dm.widthPixels / 2) {
                            dp(8)
                        } else {
                            dm.widthPixels - sizePx - dp(8)
                        }
                        runCatching { windowManager.updateViewLayout(container, params) }
                    }
                    true
                }
                else -> false
            }
        }

        bubbleView = container
        bubbleParams = params
        runCatching { windowManager.addView(container, params) }
    }

    private fun togglePanel() {
        if (panelView != null) {
            removePanel()
        } else {
            showPanel()
        }
    }

    private fun showPanel() {
        removePanel()
        val dm = resources.displayMetrics
        val panelWidth = (dm.widthPixels * 0.86f).toInt().coerceAtMost(dp(360))
        val panelHeight = (dm.heightPixels * 0.48f).toInt().coerceIn(dp(300), dp(460))

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#F4161B24"))
                cornerRadius = dp(18).toFloat()
                setStroke(dp(1), Color.parseColor("#334155"))
            }
            setPadding(dp(12), dp(10), dp(12), dp(10))
            elevation = dp(12).toFloat()
        }

        // Top Bar
        val header = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }

        val title = TextView(this).apply {
            text = "WQ表情桥"
            setTextColor(Color.parseColor("#F0F4FA"))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
            typeface = android.graphics.Typeface.DEFAULT_BOLD
        }
        header.addView(title, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))

        // Target toggle (QQ vs WeChat)
        val targetBtn = makePillButton(
            if (sendTargetIsWeChat) "发微信" else "发QQ",
            if (sendTargetIsWeChat) "#07C160" else "#12B7F5"
        ) {
            sendTargetIsWeChat = !sendTargetIsWeChat
            showPanel()
        }
        header.addView(targetBtn, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(28)).apply {
            marginEnd = dp(6)
        })

        // Mode toggle (Stickers vs Emoji)
        val modeBtn = makePillButton(
            if (showingEmojis) "表情包" else "Emoji",
            "#2A3346"
        ) {
            showingEmojis = !showingEmojis
            showPanel()
        }
        header.addView(modeBtn, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(28)).apply {
            marginEnd = dp(6)
        })

        // Collapse button
        val collapseBtn = makePillButton("收起", "#2A3346") {
            removePanel()
        }
        header.addView(collapseBtn, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(28)).apply {
            marginEnd = dp(4)
        })

        // Close overlay button
        val closeBtn = makePillButton("✕", "#7F1D1D") {
            stopSelf()
        }
        header.addView(closeBtn, LinearLayout.LayoutParams(dp(30), dp(28)))

        root.addView(header)

        val hint = TextView(this).apply {
            text = if (showingEmojis) {
                "点击任意 Emoji 秒复制到剪贴板，直接粘贴发送"
            } else {
                "点击表情直接${if (sendTargetIsWeChat) "分享到微信" else "分享到 QQ"} · 长按保存到相册"
            }
            setTextColor(Color.parseColor("#94A3B8"))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f)
            setPadding(0, dp(5), 0, dp(6))
        }
        root.addView(hint)

        val scroll = ScrollView(this).apply {
            isVerticalScrollBarEnabled = true
        }

        val repo = (application as WQApp).repository
        if (showingEmojis) {
            val grid = GridLayout(this).apply { columnCount = 6 }
            val recent = repo.recentEmojis.value
            val list = (recent + CommonEmojiCatalog.all.map { it.glyph }).distinct().take(60)
            val cellSize = (panelWidth - dp(32)) / 6

            list.forEach { glyph ->
                val tv = TextView(this).apply {
                    text = glyph
                    gravity = Gravity.CENTER
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 22f)
                    background = GradientDrawable().apply {
                        setColor(Color.parseColor("#1E2430"))
                        cornerRadius = dp(10).toFloat()
                    }
                    setOnClickListener {
                        StickerShareHelper.copyEmojiToClipboard(this@FloatingStickerService, glyph)
                        repo.recordRecentEmoji(glyph)
                        Toast.makeText(this@FloatingStickerService, "已复制 $glyph", Toast.LENGTH_SHORT).show()
                        removePanel()
                    }
                }
                val lp = GridLayout.LayoutParams().apply {
                    width = cellSize - dp(6)
                    height = dp(44)
                    setMargins(dp(3), dp(3), dp(3), dp(3))
                }
                grid.addView(tv, lp)
            }
            scroll.addView(grid)
        } else {
            val stickers = repo.getSnapshot().take(48)
            if (stickers.isEmpty()) {
                val empty = TextView(this).apply {
                    text = "暂无表情包\n请先打开「WQ表情桥」扫码同步电脑表情"
                    gravity = Gravity.CENTER
                    setTextColor(Color.parseColor("#94A3B8"))
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    setPadding(dp(12), dp(48), dp(12), dp(48))
                }
                scroll.addView(empty)
            } else {
                val grid = GridLayout(this).apply { columnCount = 4 }
                val cellSize = (panelWidth - dp(36)) / 4
                stickers.forEach { sticker ->
                    grid.addView(buildStickerCell(sticker, cellSize - dp(6), repo))
                }
                scroll.addView(grid)
            }
        }

        root.addView(scroll, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))

        val params = WindowManager.LayoutParams(
            panelWidth,
            panelHeight,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or WindowManager.LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH,
            PixelFormat.TRANSLUCENT
        ).apply {
            gravity = Gravity.CENTER
        }

        root.setOnTouchListener { _, event ->
            if (event.action == MotionEvent.ACTION_OUTSIDE) {
                removePanel()
                true
            } else {
                false
            }
        }

        panelView = root
        runCatching { windowManager.addView(root, params) }
    }

    private fun buildStickerCell(item: StickerItem, sizePx: Int, repo: com.wqstickerbridge.android.data.StickerRepository): View {
        val card = FrameLayout(this).apply {
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#1F2633"))
                cornerRadius = dp(10).toFloat()
            }
            val pad = dp(4)
            setPadding(pad, pad, pad, pad)
        }

        val iv = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
        }
        val file = File(item.thumbPath).takeIf { it.exists() } ?: File(item.filePath)
        if (file.exists()) {
            runCatching {
                if (Build.VERSION.SDK_INT >= 28 && item.isAnimated && File(item.filePath).exists()) {
                    val src = ImageDecoder.createSource(File(item.filePath))
                    val drawable = ImageDecoder.decodeDrawable(src)
                    iv.setImageDrawable(drawable)
                    if (drawable is AnimatedImageDrawable) drawable.start()
                } else {
                    val bmp = BitmapFactory.decodeFile(file.absolutePath)
                    if (bmp != null) iv.setImageBitmap(bmp)
                }
            }
        }
        card.addView(iv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        if (item.isAnimated) {
            val badge = TextView(this).apply {
                text = "GIF"
                setTextColor(Color.WHITE)
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 8.5f)
                setPadding(dp(4), dp(1), dp(4), dp(1))
                background = GradientDrawable().apply {
                    setColor(Color.parseColor("#CC10B981"))
                    cornerRadius = dp(4).toFloat()
                }
            }
            card.addView(
                badge,
                FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.START)
            )
        }

        card.setOnClickListener {
            repo.recordUse(item.id)
            removePanel()
            val msg = if (sendTargetIsWeChat) {
                StickerShareHelper.shareToWeChat(this, item)
            } else {
                StickerShareHelper.shareToQQ(this, item)
            }
            Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
        }

        card.setOnLongClickListener {
            val res = StickerShareHelper.saveToGallery(this, item)
            Toast.makeText(this, res.getOrElse { it.message ?: "保存失败" }, Toast.LENGTH_SHORT).show()
            true
        }

        card.layoutParams = GridLayout.LayoutParams().apply {
            width = sizePx
            height = sizePx
            setMargins(dp(3), dp(3), dp(3), dp(3))
        }
        return card
    }

    private fun makePillButton(label: String, bgHex: String, onClick: () -> Unit): TextView {
        return TextView(this).apply {
            text = label
            gravity = Gravity.CENTER
            setTextColor(Color.WHITE)
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f)
            setPadding(dp(9), 0, dp(9), 0)
            background = GradientDrawable().apply {
                setColor(Color.parseColor(bgHex))
                cornerRadius = dp(8).toFloat()
            }
            setOnClickListener { onClick() }
        }
    }

    private fun removeBubble() {
        bubbleView?.let { runCatching { windowManager.removeView(it) } }
        bubbleView = null
        bubbleParams = null
    }

    private fun removePanel() {
        panelView?.let { runCatching { windowManager.removeView(it) } }
        panelView = null
    }

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, value.toFloat(), resources.displayMetrics).toInt()

    companion object {
        const val ACTION_STOP = "com.wqstickerbridge.android.ACTION_STOP_OVERLAY"

        private val _isRunning = MutableStateFlow(false)
        val isRunning: StateFlow<Boolean> = _isRunning.asStateFlow()

        fun start(context: Context) {
            val intent = Intent(context, FloatingStickerService::class.java)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                context.startForegroundService(intent)
            } else {
                context.startService(intent)
            }
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, FloatingStickerService::class.java))
        }
    }
}
