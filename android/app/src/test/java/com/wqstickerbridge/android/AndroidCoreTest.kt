package com.wqstickerbridge.android

import com.wqstickerbridge.android.data.CommonEmojiCatalog
import com.wqstickerbridge.android.data.PairingQrParser
import com.wqstickerbridge.android.data.QrParseResult
import com.wqstickerbridge.android.data.S3Config
import com.wqstickerbridge.android.data.S3SigV4Signer
import com.wqstickerbridge.android.data.StickerRepository
import com.wqstickerbridge.android.data.WebDavConfig
import com.wqstickerbridge.android.data.WebDavSyncEngine
import com.wqstickerbridge.android.update.AppUpdateManager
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
    fun emojiCatalog_matchesDesktop143WithChickenAndCongrats() {
        assertEquals(143, CommonEmojiCatalog.all.size)
        assertEquals(143, CommonEmojiCatalog.all.map { it.glyph }.distinct().size)
        assertTrue(CommonEmojiCatalog.filter("全部", "小鸡", emptyList()).any { it.glyph == "🐔" })
        assertTrue(CommonEmojiCatalog.filter("氛围", "祝", emptyList()).any { it.glyph == "㊗️" })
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

    @Test
    fun appUpdater_semVerAndMirrorChainWorkCleanly() {
        assertTrue(AppUpdateManager.isNewerVersion("v1.8.0", "1.7.0"))
        assertTrue(AppUpdateManager.isNewerVersion("v1.7.1", "1.7.0"))
        assertFalse(AppUpdateManager.isNewerVersion("v1.7.0", "1.7.0"))
        assertFalse(AppUpdateManager.isNewerVersion("v1.6.9", "1.7.0"))

        val urls = AppUpdateManager.buildDownloadCandidates("https://github.com/Kagari22/WQStickerBridge/releases/download/v1.7.0/WQStickerBridge-Android.apk")
        assertEquals(3, urls.size)
        assertTrue(urls[1].second.contains("ghfast.top"))

        val sampleJson = """{"tag_name":"v1.8.0","body":"new stuff","html_url":"https://github.com/x","assets":[{"name":"WQStickerBridge-Android.apk","browser_download_url":"https://github.com/a.apk","size":12000000}]}"""
        val parsed = AppUpdateManager.parseReleaseJson(sampleJson)
        assertNotNull(parsed)
        assertEquals("1.8.0", parsed!!.versionName)
        assertEquals("https://github.com/a.apk", parsed.apkDownloadUrl)
    }

    @Test
    fun lwwTombstones_resistLegacyReuploadAndSupportReaddCycle() {
        // 1) Local delete survives legacy remote manifest with empty deletedIds/readdedIds
        val (del1, readd1) = WebDavSyncEngine.reconcileTombstones(
            localDeleted = mapOf("abc123" to 1000L),
            remoteDeleted = emptyMap(),
            localReadded = emptyMap(),
            remoteReadded = emptyMap()
        )
        assertEquals(1000L, del1["abc123"])
        assertFalse(readd1.containsKey("abc123"))

        // 2) Explicit causal re-add (ts > delTs) clears tombstone
        val (del2, readd2) = WebDavSyncEngine.reconcileTombstones(
            localDeleted = mapOf("abc123" to 1000L),
            remoteDeleted = emptyMap(),
            localReadded = emptyMap(),
            remoteReadded = mapOf("abc123" to 1001L)
        )
        assertFalse(del2.containsKey("abc123"))
        assertEquals(1001L, readd2["abc123"])

        // 3) Second deletion (ts >= readdTs) wins again
        val (del3, readd3) = WebDavSyncEngine.reconcileTombstones(
            localDeleted = emptyMap(),
            remoteDeleted = mapOf("abc123" to 1002L),
            localReadded = mapOf("abc123" to 1001L),
            remoteReadded = emptyMap()
        )
        assertEquals(1002L, del3["abc123"])
        assertFalse(readd3.containsKey("abc123"))
    }

    @Test
    fun s3QrParserAndSigV4Signer_matchDesktopProtocolExactly() {
        val rawS3 = """{"v":1,"type":"s3","ep":"https://acct123.r2.cloudflarestorage.com","bucket":"my-stickers","region":"auto","prefix":"WQStickerBridge","ak":"AKIAEXAMPLE","sk":"SECRETKEY123","pathStyle":true}"""
        val parsed = PairingQrParser.parseAny(rawS3) as? QrParseResult.S3
        assertNotNull(parsed)
        val cfg = parsed!!.config
        assertEquals("https://acct123.r2.cloudflarestorage.com", cfg.endpoint)
        assertEquals("my-stickers", cfg.bucket)
        assertEquals("auto", cfg.region)
        assertEquals("WQStickerBridge", cfg.keyPrefix)
        assertEquals("AKIAEXAMPLE", cfg.accessKeyId)
        assertEquals("SECRETKEY123", cfg.secretAccessKey)
        assertTrue(cfg.forcePathStyle)

        val r2Target = S3SigV4Signer.buildTarget(cfg, "WQStickerBridge/manifest.json")
        assertEquals("https://acct123.r2.cloudflarestorage.com/my-stickers/WQStickerBridge/manifest.json", r2Target.fullUrl)

        val ossCfg = S3Config("https://oss-cn-hangzhou.aliyuncs.com", "my-stickers", "cn-hangzhou", "WQStickerBridge", "AK", "SK", forcePathStyle = false)
        val ossTarget = S3SigV4Signer.buildTarget(ossCfg, "WQStickerBridge/manifest.json")
        assertEquals("https://my-stickers.oss-cn-hangzhou.aliyuncs.com/WQStickerBridge/manifest.json", ossTarget.fullUrl)

        val req = S3SigV4Signer.buildSignedRequest("GET", cfg, "WQStickerBridge/manifest.json", utcEpochMs = 1798761600000L)
        val auth = req.header("Authorization") ?: ""
        assertTrue(auth.startsWith("AWS4-HMAC-SHA256 Credential=AKIAEXAMPLE/20270101/auto/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature="))
    }
}
