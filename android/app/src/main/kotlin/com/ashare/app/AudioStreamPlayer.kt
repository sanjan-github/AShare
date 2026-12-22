package com.ashare.app

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit

internal class AudioStreamPlayer {
  private val lock = Any()
  private val queue = ArrayBlockingQueue<ByteArray>(8)
  private var track: AudioTrack? = null
  private var worker: Thread? = null
  @Volatile private var running = false

  private val configLock = Any()

  fun configure(sampleRate: Int, channels: Int, bitsPerSample: Int) {
    synchronized(configLock) {
      if (sampleRate <= 0 || channels !in 1..2 || bitsPerSample != 16) return

      reset()
      val channelMask = if (channels == 1) AudioFormat.CHANNEL_OUT_MONO else AudioFormat.CHANNEL_OUT_STEREO
      val minBytes = AudioTrack.getMinBufferSize(sampleRate, channelMask, AudioFormat.ENCODING_PCM_16BIT)
      if (minBytes <= 0) return

      val bufferBytes = maxOf(minBytes * 2, sampleRate * channels * 2 / 25) // ~40 ms buffer
      val audioTrack = AudioTrack.Builder()
        .setAudioAttributes(
          AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA)
            .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
            .build()
        )
        .setAudioFormat(
          AudioFormat.Builder()
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
            .setSampleRate(sampleRate)
            .setChannelMask(channelMask)
            .build()
        )
        .setTransferMode(AudioTrack.MODE_STREAM)
        .setBufferSizeInBytes(bufferBytes)
        .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
        .build()

      synchronized(lock) {
        track = audioTrack
        running = true
        audioTrack.play()
        worker = Thread(::drainLoop, "AShareAudio").apply { start() }
      }
    }
  }

  fun enqueuePcm(pcmBytes: ByteArray) {
    if (!running || pcmBytes.isEmpty()) return
    while (!queue.offer(pcmBytes)) {
      queue.poll()
    }
  }

  fun reset() {
    val activeWorker: Thread?
    val activeTrack: AudioTrack?
    synchronized(lock) {
      running = false
      activeWorker = worker
      worker = null
      activeTrack = track
      track = null
    }

    queue.clear()
    activeWorker?.interrupt()
    if (activeTrack != null) {
      try {
        activeTrack.pause()
        activeTrack.flush()
      } catch (_: IllegalStateException) {
        // Ignore if already stopped.
      }
    }
    if (activeWorker != null && Thread.currentThread() !== activeWorker) {
      runCatching { activeWorker.join(300) }
    }
    if (activeTrack != null) {
      runCatching { activeTrack.release() }
    }
  }

  private fun drainLoop() {
    while (running) {
      try {
        val chunk = queue.poll(50, TimeUnit.MILLISECONDS) ?: continue
        val activeTrack = track ?: break
        activeTrack.write(chunk, 0, chunk.size, AudioTrack.WRITE_BLOCKING)
      } catch (_: InterruptedException) {
        break
      } catch (_: IllegalStateException) {
        break
      }
    }
  }
}
