package com.ashare.app

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.ashare.app.ui.theme.AShareTheme
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors

class MainActivity : ComponentActivity() {
  private val io = Executors.newSingleThreadExecutor()
  @Volatile private var serverSocket: ServerSocket? = null
  @Volatile private var sessionSocket: Socket? = null
  @Volatile private var stopping = false
  private var connectionStatus by mutableStateOf("Waiting for USB connection")

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)

    enableEdgeToEdge()
    setContent {
      AShareTheme {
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
    try {
      val reader = socket.getInputStream().bufferedReader(StandardCharsets.UTF_8)
      val writer = socket.getOutputStream().bufferedWriter(StandardCharsets.UTF_8)
      if (reader.readLine() != HELLO) return

      writer.write(HELLO)
      writer.newLine()
      writer.flush()
      writer.write(CONNECTED)
      writer.newLine()
      writer.flush()
      showStatus("Connected to Windows over USB")

      while (!stopping) {
        if (reader.readLine() != PING) return
        writer.write(PONG)
        writer.newLine()
        writer.flush()
        Thread.sleep(2000)
      }
    } catch (_: IOException) {
      // The Windows app or USB link closed the session.
    } catch (_: InterruptedException) {
      Thread.currentThread().interrupt()
    } finally {
      if (sessionSocket === socket) sessionSocket = null
      if (!stopping) showStatus("Waiting for AShare on Windows")
    }
  }

  private fun showStatus(status: String) {
    runOnUiThread { connectionStatus = status }
  }

  override fun onDestroy() {
    stopping = true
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
    const val PING = "PING"
    const val PONG = "PONG"
  }
}
