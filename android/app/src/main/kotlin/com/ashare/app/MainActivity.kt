package com.ashare.app

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.ashare.app.ui.theme.AShareTheme
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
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
  private val usbExecutor = Executors.newSingleThreadExecutor()
  private val wifiExecutor = Executors.newSingleThreadExecutor()
  private val sendExecutor = Executors.newSingleThreadExecutor()
  private val player = H264StreamPlayer()
  private val audioPlayer = AudioStreamPlayer()

  @Volatile private var serverSocket: ServerSocket? = null
  @Volatile private var sessionSocket: Socket? = null
  @Volatile private var sessionOutput: DataOutputStream? = null
  private val sessionWriteLock = Any()
  @Volatile private var activeTransport = "USB"
  @Volatile private var stopping = false
  @Volatile private var wifiDisconnectRequested = false
  private var promptedWifiOnLaunch = false

  private var connectionStatus by mutableStateOf("Waiting for USB connection")
  private var usbDebugState by mutableStateOf<UsbDebuggingState?>(null)
  private var showSettings by mutableStateOf(false)
  private var audioMode by mutableStateOf(0) // 0 = Phone + Laptop, 1 = Laptop only
  private var wifiEnabled by mutableStateOf(true)
  private var wifiStatus by mutableStateOf("Turn on Wi-Fi pairing on Windows, then scan for your laptop.")
  private var discoveredHosts by mutableStateOf<List<DiscoveredHost>>(emptyList())
  private var selectedHostIp by mutableStateOf("")
  private var candidateHostIps by mutableStateOf<List<String>>(emptyList())
  private var selectedHostPort by mutableStateOf("39082")
  private var selectedFingerprint by mutableStateOf("")
  private var pairingCode by mutableStateOf("")
  private var wifiConnecting by mutableStateOf(false)
  private var wifiConnected by mutableStateOf(false)
  private var streamingWidth by mutableStateOf(0)
  private var streamingHeight by mutableStateOf(0)

  private val notificationPermissionLauncher =
    registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
      if (granted && sessionSocket != null) {
        SessionNotification.show(this, activeTransport, audioMode)
      }
    }

  private val qrScannerLauncher =
    registerForActivityResult(ScanContract()) { result ->
      val contents = result.contents?.trim()
      if (contents.isNullOrEmpty()) {
        wifiStatus = "QR scan cancelled."
        return@registerForActivityResult
      }
      val uri = runCatching { Uri.parse(contents) }.getOrNull()
      if (uri != null && uri.scheme.equals("ashare", ignoreCase = true) && uri.host.equals("pair", ignoreCase = true)) {
        handlePairingUri(uri)
      } else {
        wifiStatus = "That QR code is not an AShare pairing code."
      }
    }

  private val notificationReceiver = object : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
      when (intent.action) {
        SessionNotification.ACTION_TOGGLE_AUDIO -> toggleAudioRouteFromPhone()
        SessionNotification.ACTION_DISCONNECT -> disconnectActiveSession()
      }
    }
  }

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)

    refreshWifiState()
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
      checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
    ) {
      notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
    }
    val filter = IntentFilter().apply {
      addAction(SessionNotification.ACTION_TOGGLE_AUDIO)
      addAction(SessionNotification.ACTION_DISCONNECT)
    }
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
      registerReceiver(notificationReceiver, filter, RECEIVER_NOT_EXPORTED)
    } else {
      @Suppress("DEPRECATION")
      registerReceiver(notificationReceiver, filter)
    }

    if (!wifiEnabled && !promptedWifiOnLaunch) {
      promptedWifiOnLaunch = true
      WifiClient.openWifiPrompt(this)
    }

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
          var viewSize = IntSize(1, 1)
          Box(
            modifier = Modifier.fillMaxSize().background(Color.Black),
            contentAlignment = Alignment.Center
          ) {
            AndroidView(
              modifier = Modifier
                .aspectRatio(width.toFloat() / height.toFloat())
                .onSizeChanged { viewSize = it }
                .pointerInput(Unit) {
                  awaitEachGesture {
                    val down = awaitFirstDown(requireUnconsumed = false)
                    sendTouch(0, down.position.x / viewSize.width.coerceAtLeast(1), down.position.y / viewSize.height.coerceAtLeast(1))
                    while (true) {
                      val event = awaitPointerEvent()
                      val change = event.changes.firstOrNull() ?: break
                      val nx = change.position.x / viewSize.width.coerceAtLeast(1)
                      val ny = change.position.y / viewSize.height.coerceAtLeast(1)
                      if (!change.pressed) {
                        sendTouch(2, nx, ny)
                        break
                      } else {
                        sendTouch(1, nx, ny)
                      }
                    }
                  }
                },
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
              modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 32.dp),
              verticalArrangement = Arrangement.Top
            ) {
              Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
              ) {
                Text("AShare", style = MaterialTheme.typography.headlineMedium)
                OutlinedButton(onClick = { showSettings = !showSettings }) {
                  Text(if (showSettings) "Close settings" else "Settings")
                }
              }

              if (showSettings) {
                Spacer(Modifier.height(10.dp))
                Card(modifier = Modifier.fillMaxWidth()) {
                  Column(modifier = Modifier.padding(12.dp)) {
                    Text("Audio output", style = MaterialTheme.typography.titleSmall)
                    Spacer(Modifier.height(6.dp))
                    Row(modifier = Modifier.fillMaxWidth()) {
                      if (audioMode == 0) {
                        Button(onClick = { setAudioRouteFromPhone(0) }) { Text("Phone + Laptop") }
                      } else {
                        OutlinedButton(onClick = { setAudioRouteFromPhone(0) }) { Text("Phone + Laptop") }
                      }
                      Spacer(Modifier.width(10.dp))
                      if (audioMode == 1) {
                        Button(onClick = { setAudioRouteFromPhone(1) }) { Text("Laptop only") }
                      } else {
                        OutlinedButton(onClick = { setAudioRouteFromPhone(1) }) { Text("Laptop only") }
                      }
                    }
                    Spacer(Modifier.height(6.dp))
                    Text(
                      "Phone + Laptop streams Windows sound to your phone. Laptop only keeps sound on the PC.",
                      style = MaterialTheme.typography.bodySmall,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                  }
                }
              }

              Spacer(Modifier.height(10.dp))
              Card(modifier = Modifier.fillMaxWidth()) {
                Column(modifier = Modifier.padding(12.dp)) {
                  Text("USB connection", style = MaterialTheme.typography.titleSmall)
                  Spacer(Modifier.height(4.dp))
                  Text(connectionStatus, style = MaterialTheme.typography.bodyMedium)
                  val debug = usbDebugState
                  if (debug != null && (!debug.developerOptionsEnabled || !debug.usbDebuggingEnabled)) {
                    Spacer(Modifier.height(6.dp))
                    Text(
                      if (!debug.developerOptionsEnabled) {
                        "Developer options & USB debugging are off (${debug.brandLabel}):"
                      } else {
                        "USB debugging is off (${debug.brandLabel}):"
                      },
                      style = MaterialTheme.typography.labelMedium,
                      color = MaterialTheme.colorScheme.error
                    )
                    debug.steps.forEachIndexed { idx, step ->
                      Text("${idx + 1}. $step", style = MaterialTheme.typography.bodySmall)
                    }
                    Spacer(Modifier.height(8.dp))
                    if (debug.developerOptionsEnabled) {
                      Button(onClick = { UsbDebuggingHelper.openDeveloperOptions(this@MainActivity) }) {
                        Text("Open Developer options")
                      }
                    } else {
                      Button(onClick = { UsbDebuggingHelper.openAboutPhone(this@MainActivity) }) {
                        Text("Open About phone")
                      }
                    }
                  } else {
                    Text(
                      "USB debugging is on. Plug in USB, then click Connect phone on Windows.",
                      style = MaterialTheme.typography.bodySmall,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                  }
                }
              }

              Spacer(Modifier.height(14.dp))
              Text("Wi-Fi & QR pairing", style = MaterialTheme.typography.titleMedium)
              Spacer(Modifier.height(6.dp))

              if (!wifiEnabled) {
                Card(modifier = Modifier.fillMaxWidth()) {
                  Column(modifier = Modifier.padding(12.dp)) {
                    Text(
                      "Wi-Fi is off. Turn on Wi-Fi to connect wirelessly (unless using your phone's hotspot).",
                      style = MaterialTheme.typography.bodySmall
                    )
                    Spacer(Modifier.height(8.dp))
                    Button(onClick = { WifiClient.openWifiPrompt(this@MainActivity) }) {
                      Text("Turn on Wi-Fi")
                    }
                  }
                }
                Spacer(Modifier.height(8.dp))
              }

              Text(wifiStatus, style = MaterialTheme.typography.bodySmall)
              Spacer(Modifier.height(10.dp))

              Row(modifier = Modifier.fillMaxWidth()) {
                Button(
                  onClick = ::launchQrScanner,
                  enabled = !wifiConnecting && !wifiConnected
                ) {
                  Text("Scan QR code")
                }
                Spacer(Modifier.width(10.dp))
                OutlinedButton(
                  onClick = ::discoverLaptops,
                  enabled = !wifiConnecting && !wifiConnected
                ) {
                  Text("Find laptop")
                }
              }
              if (wifiConnected) {
                Spacer(Modifier.height(8.dp))
                Button(onClick = ::disconnectWifi, modifier = Modifier.fillMaxWidth()) {
                  Text("Disconnect Wi-Fi")
                }
              }

              if (discoveredHosts.isNotEmpty()) {
                Spacer(Modifier.height(8.dp))
                discoveredHosts.forEach { host ->
                  val isSelected = selectedHostIp == host.ip
                  Card(
                    border = if (isSelected) BorderStroke(2.dp, MaterialTheme.colorScheme.primary) else null,
                    colors = if (isSelected) {
                      CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.primaryContainer)
                    } else {
                      CardDefaults.cardColors()
                    },
                    modifier = Modifier
                      .fillMaxWidth()
                      .padding(vertical = 3.dp)
                      .clickable {
                        selectedHostIp = host.ip
                        candidateHostIps = listOf(host.ip)
                        selectedHostPort = host.port.toString()
                        selectedFingerprint = host.fingerprintHex
                        wifiStatus = "Selected ${host.name}. Enter the 6-digit pairing code from Windows."
                      }
                  ) {
                    Column(modifier = Modifier.padding(10.dp)) {
                      Text(host.name, style = MaterialTheme.typography.titleSmall)
                      Text(
                        if (isSelected) "Selected — enter the 6-digit code below" else "Tap to select",
                        style = MaterialTheme.typography.bodySmall
                      )
                    }
                  }
                }
              }

              Spacer(Modifier.height(10.dp))
              OutlinedTextField(
                value = pairingCode,
                onValueChange = { pairingCode = it.filter(Char::isDigit).take(6) },
                label = { Text("6-digit pairing code") },
                singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                modifier = Modifier.fillMaxWidth()
              )
              Spacer(Modifier.height(10.dp))
              Button(
                onClick = ::connectOverWifi,
                enabled = !wifiConnecting && !wifiConnected && pairingCode.length == 6,
                modifier = Modifier.fillMaxWidth()
              ) {
                Text(if (wifiConnecting) "Connecting over Wi-Fi…" else "Connect over Wi-Fi")
              }

              Spacer(Modifier.height(12.dp))
            }
          }
        }
      }
    }

    usbExecutor.execute(::serveUsbConnection)
    handlePairingIntent(intent)
  }

  override fun onNewIntent(intent: Intent) {
    super.onNewIntent(intent)
    setIntent(intent)
    handlePairingIntent(intent)
  }

  private fun handlePairingIntent(incomingIntent: Intent?) {
    val uri: Uri = incomingIntent?.data ?: return
    if (!uri.scheme.equals("ashare", ignoreCase = true) || !uri.host.equals("pair", ignoreCase = true)) {
      return
    }
    handlePairingUri(uri)
  }

  private fun handlePairingUri(uri: Uri) {
    val ipsParam = uri.getQueryParameter("ips").orEmpty()
    val ips = ipsParam.split(',').map { it.trim() }.filter { it.isNotEmpty() }
    val port = uri.getQueryParameter("port")?.trim().orEmpty()
    val code = uri.getQueryParameter("code")?.filter(Char::isDigit)?.take(6).orEmpty()
    val fp = uri.getQueryParameter("fp")?.trim().orEmpty()

    if (ips.isNotEmpty()) {
      candidateHostIps = ips
      selectedHostIp = ips.first()
    }
    if (port.isNotEmpty()) {
      selectedHostPort = port
    }
    if (fp.isNotEmpty()) {
      selectedFingerprint = fp
    }
    if (code.length == 6) {
      pairingCode = code
    }

    if (ips.isNotEmpty() && code.length == 6 && !wifiConnected && !wifiConnecting) {
      connectOverWifi()
    }
  }

  private fun launchQrScanner() {
    refreshWifiState()
    if (!wifiEnabled) {
      WifiClient.openWifiPrompt(this)
    }
    val options = ScanOptions().apply {
      setDesiredBarcodeFormats(ScanOptions.QR_CODE)
      setPrompt("Scan the AShare QR code on Windows")
      setBeepEnabled(false)
      setOrientationLocked(false)
    }
    qrScannerLauncher.launch(options)
  }

  override fun onResume() {
    super.onResume()
    refreshWifiState()
  }

  private fun refreshWifiState() {
    wifiEnabled = WifiClient.isWifiEnabled(this)
    usbDebugState = UsbDebuggingHelper.inspect(this)
  }

  private fun discoverLaptops() {
    refreshWifiState()
    if (!wifiEnabled) {
      WifiClient.openWifiPrompt(this)
    }

    wifiStatus = "Searching local Wi-Fi for AShare…"
    wifiExecutor.execute {
      val hosts = WifiClient.discoverHosts()
      runOnUiThread {
        discoveredHosts = hosts
        if (hosts.isEmpty()) {
          wifiStatus = "No laptop found yet. Start Wi-Fi pairing on Windows, or type the laptop IP shown there."
        } else {
          val first = hosts.first()
          if (selectedHostIp.isBlank()) {
            selectedHostIp = first.ip
            selectedHostPort = first.port.toString()
            selectedFingerprint = first.fingerprintHex
          }
          wifiStatus = "Found ${hosts.size} laptop(s). Enter the 6-digit pairing code from Windows."
        }
      }
    }
  }

  private fun connectOverWifi() {
    refreshWifiState()
    val code = pairingCode.trim()
    if (code.length != 6) {
      wifiStatus = "Enter the 6-digit pairing code from Windows."
      return
    }

    wifiDisconnectRequested = false
    wifiConnecting = true
    wifiStatus = "Finding laptop and connecting over Wi-Fi…"

    wifiExecutor.execute {
      var primaryHost = selectedHostIp.trim()
      var hostsToTry = buildList {
        if (primaryHost.isNotEmpty()) add(primaryHost)
        for (ip in candidateHostIps) {
          if (ip != primaryHost) add(ip)
        }
      }
      var port = selectedHostPort.trim().toIntOrNull() ?: 39082
      var fingerprint = selectedFingerprint.ifBlank { null }

      if (hostsToTry.isEmpty()) {
        val discovered = WifiClient.discoverHosts()
        if (discovered.isEmpty()) {
          runOnUiThread {
            wifiConnecting = false
            wifiStatus = "Could not find your laptop on Wi-Fi. Make sure Start Wi-Fi pairing is on, or scan the QR code."
          }
          return@execute
        }
        val first = discovered.first()
        primaryHost = first.ip
        hostsToTry = discovered.map { it.ip }
        port = first.port
        fingerprint = first.fingerprintHex
        runOnUiThread {
          discoveredHosts = discovered
          selectedHostIp = first.ip
          candidateHostIps = hostsToTry
          selectedHostPort = first.port.toString()
          selectedFingerprint = first.fingerprintHex
        }
      }

      var attempt = 0
      while (!stopping && !wifiDisconnectRequested) {
        var lastError: Exception? = null
        var connectedSocket: javax.net.ssl.SSLSocket? = null
        var connectedIp = hostsToTry.first()

        for (candidateIp in hostsToTry) {
          if (stopping || wifiDisconnectRequested) break
          try {
            connectedSocket = WifiClient.connectTls(candidateIp, port, fingerprint)
            connectedIp = candidateIp
            break
          } catch (e: Exception) {
            lastError = e
          }
        }

        try {
          val tlsSocket = connectedSocket ?: throw (lastError ?: IOException("Could not reach Windows."))
          sessionSocket = tlsSocket
          val input = tlsSocket.getInputStream()
          val output = DataOutputStream(tlsSocket.getOutputStream())
          output.write(("$HELLO $code\n").toByteArray(StandardCharsets.UTF_8))
          output.flush()

          if (readLineUtf8(input) != HELLO || readLineUtf8(input) != CONNECTED) {
            throw IOException("Windows rejected the pairing code.")
          }

          runOnUiThread {
            selectedHostIp = connectedIp
            wifiConnecting = false
            wifiConnected = true
            wifiStatus = "Connected to Windows ($connectedIp). Waiting for virtual screen… (Ensure Windows AShare is running as administrator.)"
          }

          runBinarySessionLoop(tlsSocket, input, output, "Wi-Fi")
          if (wifiDisconnectRequested || stopping) break

          runOnUiThread {
            wifiConnected = false
            wifiConnecting = true
            wifiStatus = "Wi-Fi connection lost. Reconnecting…"
          }
        } catch (exception: Exception) {
          if (wifiDisconnectRequested || stopping) break
          attempt++
          if (attempt >= 5) {
            runOnUiThread {
              wifiConnecting = false
              wifiConnected = false
              wifiStatus = "Wi-Fi connection failed: ${exception.message ?: "Check Wi-Fi and firewall."}"
            }
            break
          }
          runOnUiThread {
            wifiStatus = "Reconnecting over Wi-Fi ($attempt/5)…"
          }
          try {
            Thread.sleep(2000)
          } catch (_: InterruptedException) {
            break
          }
        }
      }

      runOnUiThread {
        wifiConnecting = false
        wifiConnected = false
      }
    }
  }

  private fun disconnectWifi() {
    wifiDisconnectRequested = true
    try {
      sessionSocket?.close()
    } catch (_: IOException) {
      // Ignore close error.
    }
    wifiConnected = false
    wifiConnecting = false
    wifiStatus = "Wi-Fi disconnected."
  }

  private fun serveUsbConnection() {
    while (!stopping) {
      try {
        ServerSocket().use { server ->
          server.reuseAddress = true
          server.bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), PORT))
          serverSocket = server
          showStatus("Waiting for AShare on Windows")

          while (!stopping) {
            try {
              server.accept().use(::handleUsbConnection)
            } catch (exception: IOException) {
              if (!stopping) showStatus("USB connection stopped: ${exception.message}")
            }
          }
        }
      } catch (exception: IOException) {
        if (!stopping) {
          showStatus("Retrying USB listener: ${exception.message}")
          try {
            Thread.sleep(500)
          } catch (_: InterruptedException) {
            return
          }
        }
      } finally {
        serverSocket = null
      }
    }
  }

  private fun handleUsbConnection(socket: Socket) {
    sessionSocket = socket
    socket.tcpNoDelay = true
    try {
      val input = socket.getInputStream()
      val output = DataOutputStream(socket.getOutputStream())
      if (readLineUtf8(input) != HELLO) return

      output.write((HELLO + "\n").toByteArray(StandardCharsets.UTF_8))
      output.write((CONNECTED + "\n").toByteArray(StandardCharsets.UTF_8))
      output.flush()
      showStatus("Connected to Windows over USB")

      runBinarySessionLoop(socket, input, output, "USB")
    } catch (_: IOException) {
      // The Windows app or USB link closed the session.
    } finally {
      if (sessionSocket === socket) sessionSocket = null
      if (!stopping) showStatus("Waiting for AShare on Windows")
    }
  }

  private fun toggleAudioRouteFromPhone() {
    setAudioRouteFromPhone(if (audioMode == 1) 0 else 1)
  }

  private fun setAudioRouteFromPhone(mode: Int) {
    audioMode = mode
    if (mode == 1) {
      audioPlayer.reset()
    }
    if (sessionSocket != null) {
      SessionNotification.show(this, activeTransport, mode)
      sendBinaryFrame(FRAME_TYPE_AUDIO_ROUTE, byteArrayOf(mode.toByte()))
    }
  }

  private fun disconnectActiveSession() {
    wifiDisconnectRequested = true
    try {
      sessionSocket?.close()
    } catch (_: IOException) {
      // Ignore close error.
    }
    SessionNotification.dismiss(this)
  }

  private fun sendTouch(action: Int, normX: Float, normY: Float) {
    val payload = ByteBuffer.allocate(9).order(ByteOrder.BIG_ENDIAN)
      .put(action.toByte())
      .putFloat(normX.coerceIn(0f, 1f))
      .putFloat(normY.coerceIn(0f, 1f))
      .array()
    sendBinaryFrame(FRAME_TYPE_TOUCH_EVENT, payload)
  }

  private fun sendBinaryFrame(frameType: Int, payload: ByteArray) {
    val output = sessionOutput ?: return
    sendExecutor.execute {
      try {
        synchronized(sessionWriteLock) {
          if (sessionOutput !== output) return@execute
          output.writeByte(frameType)
          output.writeInt(payload.size)
          if (payload.isNotEmpty()) {
            output.write(payload)
          }
          output.flush()
        }
      } catch (_: IOException) {
        // Ignore send errors if session closed.
      }
    }
  }

  private fun runBinarySessionLoop(socket: Socket, input: InputStream, output: DataOutputStream, transport: String) {
    activeTransport = transport
    sessionOutput = output
    SessionNotification.show(this, transport, audioMode)
    var pingScheduler: ScheduledExecutorService? = null
    try {
      pingScheduler = Executors.newSingleThreadScheduledExecutor()
      pingScheduler.scheduleWithFixedDelay(
        {
          try {
            synchronized(sessionWriteLock) {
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
            if (payload.size >= 12 && audioMode != 1) {
              val buffer = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
              val sampleRate = buffer.int
              val channels = buffer.int
              val bitsPerSample = buffer.int
              audioPlayer.configure(sampleRate, channels, bitsPerSample)
            }
          }
          FRAME_TYPE_AUDIO_PCM -> {
            if (payload.isNotEmpty() && audioMode != 1) {
              audioPlayer.enqueuePcm(payload)
            }
          }
          FRAME_TYPE_AUDIO_ROUTE -> {
            if (payload.isNotEmpty()) {
              val mode = payload[0].toInt() and 0xFF
              runOnUiThread {
                audioMode = mode
                if (mode == 1) audioPlayer.reset()
                SessionNotification.show(this, activeTransport, mode)
              }
            }
          }
          FRAME_TYPE_PONG -> Unit
          FRAME_TYPE_DISCONNECT -> return
        }
      }
    } catch (_: EOFException) {
      // Session closed cleanly.
    } finally {
      pingScheduler?.shutdownNow()
      sessionOutput = null
      SessionNotification.dismiss(this)
      audioPlayer.reset()
      player.reset()
      runOnUiThread {
        streamingWidth = 0
        streamingHeight = 0
      }
      try {
        socket.close()
      } catch (_: IOException) {
        // Ignore close error.
      }
      if (sessionSocket === socket) sessionSocket = null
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
    wifiDisconnectRequested = true
    SessionNotification.dismiss(this)
    try {
      unregisterReceiver(notificationReceiver)
    } catch (_: IllegalArgumentException) {
      // Already unregistered.
    }
    audioPlayer.reset()
    player.reset()
    try {
      sessionSocket?.close()
      serverSocket?.close()
    } catch (_: IOException) {
      // Closing the sockets wakes the accept and read calls.
    }
    usbExecutor.shutdownNow()
    wifiExecutor.shutdownNow()
    sendExecutor.shutdownNow()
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
    const val FRAME_TYPE_TOUCH_EVENT = 0x08
    const val FRAME_TYPE_AUDIO_ROUTE = 0x09
    const val MAX_FRAME_BYTES = 16 * 1024 * 1024
  }
}
