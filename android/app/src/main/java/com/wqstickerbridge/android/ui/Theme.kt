package com.wqstickerbridge.android.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

object WQColors {
    val BgCanvas = Color(0xFF13161C)
    val BgSurface = Color(0xFF181C24)
    val BgCard = Color(0xFF1E2430)
    val BgElevated = Color(0xFF252D3C)
    val BorderSubtle = Color(0xFF2B3345)
    val AccentEmerald = Color(0xFF10B981)
    val AccentCyan = Color(0xFF06B6D4)
    val AccentSky = Color(0xFF38BDF8)
    val AccentAmber = Color(0xFFF59E0B)
    val AccentRose = Color(0xFFF43F5E)
    val WeChatGreen = Color(0xFF07C160)
    val QQBlue = Color(0xFF12B7F5)
    val TextPrimary = Color(0xFFF0F4FA)
    val TextSecondary = Color(0xFF94A3B8)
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
