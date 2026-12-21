package com.ashare.app

import android.content.pm.ActivityInfo
import android.os.Bundle
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.ashare.app.ui.theme.AShareTheme
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit

class MainActivity : ComponentActivity() {
  private val io = Executors.newSingleThreadExecutor()
  private val player = H264StreamPlayer()
  private val audioPlayer = AudioStreamPlayer()
  @Volatile private var serverSocket: ServerSocket? = null
  @Volatile private var sessionSocket: Socket? = null
  @Volatile private var stopping = false
  private var connectionStatus by mutableStateOf("Waiting for USB connection")
  private var streamingWidth by mutableStateOf(0)
  private var streamingHeight by mutableStateOf(0)

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)

    enableEdgeToEdge()
    setContent {
      val width = streamingWidth
      val height = streamingHeight
      val isStreaming = width > 0 && height > 0

      DisposableEffect(isStreaming) {
        if (isStreaming) {
          requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
          window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
          requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
          window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
        onDispose {
          requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
          window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
      }

      AShareTheme {
        if (isStreaming) {
          Box(
            modifier = Modifier.fillMaxSize().background(Color.Black),
            contentAlignment = Alignment.Center
          ) {
            AndroidView(
              modifier = Modifier.aspectRatio(width.toFloat() / height.toFloat()),
              factory = { context ->
                SurfaceView(context).apply {
                  holder.addCallback(
                    object : SurfaceHolder.Callback {
                      override fun surfaceCreated(holder: SurfaceHolder) {
                        player.onSurfaceAvailable(holder.surface)
                      }

                      override fun surfaceChanged(
                        holder: SurfaceHolder,
                        format: Int,
                        width: Int,
                        height: Int
                      ) {
                        player.onSurfaceAvailable(holder.surface)
                      }

                      override fun surfaceDestroyed(holder: SurfaceHolder) {
                        player.onSurfaceDestroyed()
                      }
                    }
                  )
                }
              }
            )
          }
        } else {
          Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(
              modifier = Modifier.fillMaxSize().padding(28.dp),
              verticalArrangement = Arrangement.Center
            ) {
              Text("AShare", style = MaterialTheme.typography.headlineLarge)
              Spacer(Modifier.height(8.dp))
              Text("Second screen", style = MaterialTheme.typography.titleMedium)
              Spacer(Modifier.height(32.dp))
              Text("USB connection", style = MaterialTheme.typography.titleLarge)
              Spacer(Modifier.height(12.dp))
              Text(connectionStatus, style = MaterialTheme.typography.bodyLarge)
              Spacer(Modifier.height(20.dp))
              Text(
                "Keep AShare open while connecting. Turn on USB debugging and approve this computer if Android asks.",
                style = MaterialTheme.typography.bodyMedium
              )
            }
          }
        }
      }
    }

    io.execute(::serveUsbConnection)
  }

  private fun serveUsbConnection() {
    try {
      ServerSocket().use { server ->
        server.reuseAddress = true
        server.bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), PORT))
        serverSocket = server
        showStatus("Waiting for AShare on Windows")

        while (!stopping) {
          try {
            server.accept().use(::handleConnection)
          } catch (exception: IOException) {
            if (!stopping) showStatus("USB connection stopped: ${exception.message}")
          }
        }
      }
    } catch (exception: IOException) {
      if (!stopping) showStatus("Could not start USB connection: ${exception.message}")
    }
  }

  private fun handleConnection(socket: Socket) {
    sessionSocket = socket
    socket.tcpNoDelay = true
    var pingScheduler: ScheduledExecutorService? = null
    try {
      val input = socket.getInputStream()
      val output = DataOutputStream(socket.getOutputStream())
      if (readLineUtf8(input) != HELLO) return

      output.write((HELLO + "\n").toByteArray(StandardCharsets.UTF_8))
      output.write((CONNECTED + "\n").toByteArray(StandardCharsets.UTF_8))
      output.flush()
      showStatus("Connected to Windows over USB")

      val writeLock = Any()
      pingScheduler = Executors.newSingleThreadScheduledExecutor()
      pingScheduler.scheduleWithFixedDelay(
        {
          try {
            synchronized(writeLock) {
              output.writeByte(FRAME_TYPE_PING)
              output.writeInt(0)
              output.flush()
            }
          } catch (_: IOException) {
            // Connection closed; reader loop exits.
          }
        },
        2,
        2,
        TimeUnit.SECONDS
      )

      val dataInput = DataInputStream(input)
      while (!stopping) {
        val frameType = dataInput.readByte().toInt() and 0xFF
        val payloadLength = dataInput.readInt()
        if (payloadLength < 0 || payloadLength > MAX_FRAME_BYTES) {
          return
        }

        val payload = ByteArray(payloadLength)
        if (payloadLength > 0) {
          dataInput.readFully(payload)
        }

        when (frameType) {
          FRAME_TYPE_VIDEO_CONFIG -> {
            if (payload.size >= 12) {
              val buffer = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
              val videoWidth = buffer.int
              val videoHeight = buffer.int
              val videoFps = buffer.int
              player.configure(videoWidth, videoHeight, videoFps)
              runOnUiThread {
                streamingWidth = videoWidth
                streamingHeight = videoHeight
              }
            }
          }
          FRAME_TYPE_VIDEO_FRAME -> {
            if (payload.isNotEmpty()) {
              player.decodeFrame(payload)
            }
          }
          FRAME_TYPE_AUDIO_CONFIG -> {
            if (payload.size >= 12) {
              val buffer = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
              val sampleRate = buffer.int
              val channels = buffer.int
              val bitsPerSample = buffer.int
              audioPlayer.configure(sampleRate, channels, bitsPerSample)
            }
          }
          FRAME_TYPE_AUDIO_PCM -> {
            if (payload.isNotEmpty()) {
              audioPlayer.enqueuePcm(payload)
            }
          }
          FRAME_TYPE_PONG -> Unit
          FRAME_TYPE_DISCONNECT -> return
        }
      }
    } catch (_: EOFException) {
      // The Windows app closed the session.
    } catch (_: IOException) {
      // The Windows app or USB link closed the session.
    } finally {
      pingScheduler?.shutdownNow()
      audioPlayer.reset()
      player.reset()
      runOnUiThread {
        streamingWidth = 0
        streamingHeight = 0
      }
      if (sessionSocket === socket) sessionSocket = null
      if (!stopping) showStatus("Waiting for AShare on Windows")
    }
  }

  private fun readLineUtf8(input: InputStream): String? {
    val buffer = ByteArrayOutputStream(64)
    while (true) {
      val next = input.read()
      if (next == -1) {
        return if (buffer.size() == 0) null else buffer.toString(StandardCharsets.UTF_8.name())
      }
      if (next == '\n'.code) {
        break
      }
      if (next != '\r'.code) {
        buffer.write(next)
      }
    }
    return buffer.toString(StandardCharsets.UTF_8.name())
  }

  private fun showStatus(status: String) {
    runOnUiThread { connectionStatus = status }
  }

  override fun onDestroy() {
    stopping = true
    audioPlayer.reset()
    player.reset()
    try {
      sessionSocket?.close()
      serverSocket?.close()
    } catch (_: IOException) {
      // Closing the sockets wakes the accept and read calls.
    }
    io.shutdownNow()
    super.onDestroy()
  }

  private companion object {
    const val PORT = 39081
    const val HELLO = "HELLO ASHARE/1"
    const val CONNECTED = "CONNECTED ASHARE/1"
    const val FRAME_TYPE_VIDEO_CONFIG = 0x01
    const val FRAME_TYPE_VIDEO_FRAME = 0x02
    const val FRAME_TYPE_PING = 0x03
    const val FRAME_TYPE_PONG = 0x04
    const val FRAME_TYPE_DISCONNECT = 0x05
    const val FRAME_TYPE_AUDIO_CONFIG = 0x06
    const val FRAME_TYPE_AUDIO_PCM = 0x07
    const val MAX_FRAME_BYTES = 16 * 1024 * 1024
  }
}
