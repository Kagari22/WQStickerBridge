package com.wqstickerbridge.android

import com.wqstickerbridge.android.data.CommonEmojiCatalog
import com.wqstickerbridge.android.data.PairingQrParser
import com.wqstickerbridge.android.data.QrParseResult
import com.wqstickerbridge.android.data.StickerRepository
import com.wqstickerbridge.android.data.WebDavConfig
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AndroidCoreTest {

    @Test
    fun qrParser_decodesDesktopLanAndWebDavPayloadsCleanly() {
        val rawLan = """{"v":1,"host":"192.168.1.42","port":19527,"token":"482910","name":"MY-DESKTOP"}"""
        val cfg = PairingQrParser.parse(rawLan)
        assertNotNull(cfg)
        assertEquals("192.168.1.42", cfg!!.host)
        assertEquals(19527, cfg.port)
        assertEquals("482910", cfg.token)
        assertEquals("MY-DESKTOP", cfg.pcName)
        assertTrue(cfg.isConfigured)

        val rawDav = """{"v":1,"type":"webdav","url":"https://dav.jianguoyun.com/dav/","folder":"WQStickerBridge","user":"u@test.com","pass":"abcd1234"}"""
        val parsedDav = PairingQrParser.parseAny(rawDav) as? QrParseResult.WebDav
        assertNotNull(parsedDav)
        assertEquals("https://dav.jianguoyun.com/dav/WQStickerBridge", parsedDav!!.config.buildRootUrl())
        assertEquals("u@test.com", parsedDav.config.username)
        assertEquals("abcd1234", parsedDav.config.password)
    }

    @Test
    fun webDavConfig_normalizesRootUrlCleanly() {
        val c1 = WebDavConfig("https://dav.jianguoyun.com/dav/", "WQStickerBridge", "a", "b")
        val c2 = WebDavConfig("https://dav.jianguoyun.com/dav/WQStickerBridge/", "WQStickerBridge", "a", "b")
        assertEquals("https://dav.jianguoyun.com/dav/WQStickerBridge", c1.buildRootUrl())
        assertEquals("https://dav.jianguoyun.com/dav/WQStickerBridge", c2.buildRootUrl())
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
