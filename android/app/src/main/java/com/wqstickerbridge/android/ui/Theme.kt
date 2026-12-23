package com.wqstickerbridge.android.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

object WQColors {
    val BgCanvas = Color(0xFF0D1118)
    val BgSurface = Color(0xFF131924)
    val BgCard = Color(0xFF192131)
    val BgElevated = Color(0xFF222D42)
    val BgRecessed = Color(0xFF10151F)
    val BorderSubtle = Color(0xFF263248)
    val BorderBright = Color(0xFF354764)
    val AccentEmerald = Color(0xFF10B981)
    val AccentCyan = Color(0xFF06B6D4)
    val AccentSky = Color(0xFF38BDF8)
    val AccentAmber = Color(0xFFFBBF24)
    val AccentRose = Color(0xFFFB7185)
    val WeChatGreen = Color(0xFF07C160)
    val WeChatGreenDeep = Color(0xFF059669)
    val QQBlue = Color(0xFF12B7F5)
    val QQBlueDeep = Color(0xFF0284C7)
    val TextPrimary = Color(0xFFF1F5FB)
    val TextSecondary = Color(0xFF94A6C0)
    val TextMuted = Color(0xFF64748B)
}

private val WQDarkScheme = darkColorScheme(
    primary = WQColors.AccentEmerald,
    onPrimary = Color.White,
    secondary = WQColors.AccentSky,
    onSecondary = Color(0xFF062030),
    tertiary = WQColors.AccentCyan,
    background = WQColors.BgCanvas,
    onBackground = WQColors.TextPrimary,
    surface = WQColors.BgSurface,
    onSurface = WQColors.TextPrimary,
    surfaceVariant = WQColors.BgCard,
    onSurfaceVariant = WQColors.TextSecondary,
    outline = WQColors.BorderSubtle
)

@Composable
fun WQTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = WQDarkScheme,
        content = content
    )
}
