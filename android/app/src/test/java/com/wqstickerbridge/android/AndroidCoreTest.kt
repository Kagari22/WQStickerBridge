package com.wqstickerbridge.android

import com.wqstickerbridge.android.data.CommonEmojiCatalog
import com.wqstickerbridge.android.data.PairingQrParser
import com.wqstickerbridge.android.data.StickerRepository
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AndroidCoreTest {

    @Test
    fun qrParser_decodesDesktopPayloadCleanly() {
        val raw = """{"v":1,"host":"192.168.1.42","port":19527,"token":"482910","name":"MY-DESKTOP"}"""
        val cfg = PairingQrParser.parse(raw)
        assertNotNull(cfg)
        assertEquals("192.168.1.42", cfg!!.host)
        assertEquals(19527, cfg.port)
        assertEquals("482910", cfg.token)
        assertEquals("MY-DESKTOP", cfg.pcName)
        assertTrue(cfg.isConfigured)
    }

    @Test
    fun qrParser_rejectsInvalidPayload() {
        assertNull(PairingQrParser.parse("https://example.com"))
        assertNull(PairingQrParser.parse("""{"host":"","port":19527,"token":"123456"}"""))
    }

    @Test
    fun emojiCatalog_matchesDesktop142WithChicken() {
        assertEquals(142, CommonEmojiCatalog.all.size)
        assertEquals(142, CommonEmojiCatalog.all.map { it.glyph }.distinct().size)
        assertTrue(CommonEmojiCatalog.filter("全部", "小鸡", emptyList()).any { it.glyph == "🐔" })
        assertTrue(CommonEmojiCatalog.filter("全部", "奶茶", emptyList()).any { it.glyph == "🧋" })
        val recent = CommonEmojiCatalog.filter("最近", "", listOf("🐔", "😂", "👍")).map { it.glyph }
        assertEquals(listOf("🐔", "😂", "👍"), recent)
    }

    @Test
    fun formatDetector_identifiesGifPngJpgWebp() {
        assertEquals("GIF" to true, StickerRepository.detectImageFormat("GIF89a123456".toByteArray()))
        assertEquals(
            "PNG" to false,
            StickerRepository.detectImageFormat(byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        )
        assertEquals(
            "JPG" to false,
            StickerRepository.detectImageFormat(byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte()))
        )
        assertEquals(
            "WEBP" to true,
            StickerRepository.detectImageFormat("RIFFxxxxWEBP...ANIM...".toByteArray())
        )
        assertFalse(StickerRepository.detectImageFormat("RIFFxxxxWEBPVP8 ".toByteArray()).second)
    }

    @Test
    fun sha256Prefix24_hasExactLength() {
        val id = StickerRepository.sha256Prefix24("hello-wq".toByteArray())
        assertEquals(24, id.length)
        assertTrue(id.all { it in '0'..'9' || it in 'a'..'f' })
    }
}
