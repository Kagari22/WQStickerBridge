package com.wqstickerbridge.android

import android.app.Application
import android.os.Build
import coil.ImageLoader
import coil.ImageLoaderFactory
import coil.decode.GifDecoder
import coil.decode.ImageDecoderDecoder
import com.wqstickerbridge.android.data.StickerRepository

class WQApp : Application(), ImageLoaderFactory {

    lateinit var repository: StickerRepository
        private set

    override fun onCreate() {
        super.onCreate()
        repository = StickerRepository(this)
    }

    override fun newImageLoader(): ImageLoader {
        return ImageLoader.Builder(this)
            .components {
                if (Build.VERSION.SDK_INT >= 28) {
                    add(ImageDecoderDecoder.Factory())
                } else {
                    add(GifDecoder.Factory())
                }
            }
            .crossfade(false)
            .build()
    }
}
