package com.ashare.app

import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import java.io.IOException

internal class H264StreamPlayer {
  private val lock = Any()
  private var codec: MediaCodec? = null
  private var surface: Surface? = null
  private var width = 0
  private var height = 0
  private var fps = 60

  fun onSurfaceAvailable(newSurface: Surface) {
    synchronized(lock) {
      if (surface === newSurface && codec != null) {
        return
      }
      surface = newSurface
      if (width > 0 && height > 0) {
        startDecoderLocked()
      }
    }
  }

  fun onSurfaceDestroyed() {
    synchronized(lock) {
      surface = null
      releaseCodecLocked()
    }
  }

  fun configure(videoWidth: Int, videoHeight: Int, videoFps: Int) {
    synchronized(lock) {
      if (videoWidth <= 0 || videoHeight <= 0) return
      val normalizedFps = videoFps.coerceIn(15, 120)
      if (width == videoWidth && height == videoHeight && fps == normalizedFps && codec != null) return
      width = videoWidth
      height = videoHeight
      fps = normalizedFps
      if (surface != null) {
        startDecoderLocked()
      }
    }
  }

  fun decodeFrame(frameBytes: ByteArray) {
    synchronized(lock) {
      val activeCodec = codec ?: return
      try {
        val inputIndex = activeCodec.dequeueInputBuffer(10_000L)
        if (inputIndex >= 0) {
          val inputBuffer = activeCodec.getInputBuffer(inputIndex)
          if (inputBuffer != null) {
            inputBuffer.clear()
            inputBuffer.put(frameBytes)
            activeCodec.queueInputBuffer(
              inputIndex,
              0,
              frameBytes.size,
              System.nanoTime() / 1_000L,
              0
            )
          }
        }

        val info = MediaCodec.BufferInfo()
        while (true) {
          val outputIndex = activeCodec.dequeueOutputBuffer(info, 0L)
          if (outputIndex >= 0) {
            activeCodec.releaseOutputBuffer(outputIndex, true)
          } else if (outputIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
            continue
          } else {
            break
          }
        }
      } catch (_: IllegalStateException) {
        // Decoder was stopped or reconfigured concurrently.
      }
    }
  }

  fun reset() {
    synchronized(lock) {
      width = 0
      height = 0
      releaseCodecLocked()
    }
  }

  private fun startDecoderLocked() {
    releaseCodecLocked()
    val targetSurface = surface ?: return
    try {
      val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height)
      if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
      }
      format.setInteger(MediaFormat.KEY_OPERATING_RATE, fps)
      val decoder = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
      decoder.configure(format, targetSurface, null, 0)
      decoder.start()
      codec = decoder
    } catch (_: IOException) {
      releaseCodecLocked()
    } catch (_: IllegalStateException) {
      releaseCodecLocked()
    } catch (_: IllegalArgumentException) {
      releaseCodecLocked()
    }
  }

  private fun releaseCodecLocked() {
    val activeCodec = codec
    codec = null
    if (activeCodec != null) {
      try {
        activeCodec.stop()
      } catch (_: IllegalStateException) {
        // Ignore stop errors if already uninitialized.
      }
      try {
        activeCodec.release()
      } catch (_: IllegalStateException) {
        // Ignore release errors.
      }
    }
  }
}
