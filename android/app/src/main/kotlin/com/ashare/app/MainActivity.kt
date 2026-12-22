package com.ashare.app

import android.Manifest
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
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
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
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
import com.ashare.app.ui.theme.AppThemeMode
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
import java.util.concurrent.atomic.AtomicInteger

class MainActivity : ComponentActivity() {
  private val usbExecutor = Executors.newSingleThreadExecutor()
  private val wifiExecutor = Executors.newSingleThreadExecutor()
  private val sendExecutor = Executors.newSingleThreadExecutor()
  private val fileTransferExecutor = Executors.newSingleThreadExecutor()
  private val fileIncomingExecutor = Executors.newSingleThreadExecutor()
  private val player = H264StreamPlayer()
  private val audioPlayer = AudioStreamPlayer()
  private val shareStorage = ShareStorageHelper()
  private val outgoingTransferIdCounter = AtomicInteger(1000)

  @Volatile private var serverSocket: ServerSocket? = null
  @Volatile private var sessionSocket: Socket? = null
  @Volatile private var sessionOutput: DataOutputStream? = null
  private val sessionWriteLock = Any()
  @Volatile private var activeTransport = "USB"
  @Volatile private var stopping = false
  @Volatile private var wifiDisconnectRequested = false
  @Volatile private var shareOnlySession = false
  @Volatile private var pendingClipboardPushFromNotification = false
  @Volatile private var lastClipboardTimestamp = -1L
  @Volatile private var lastRemoteClipText = ""
  @Volatile private var lastRemoteClipTimeMs = 0L
  @Volatile private var lastSentClipText = ""
  @Volatile private var lastSentClipTimeMs = 0L
  private var promptedWifiOnLaunch = false
  private var notificationPermissionAsked = false

  private var connectionStatus by mutableStateOf("Waiting for USB connection")
  private var usbDebugState by mutableStateOf<UsbDebuggingState?>(null)
  private var showSettings by mutableStateOf(false)
  private var themeMode by mutableStateOf(AppThemeMode.SYSTEM)
  private var onboardingSeen by mutableStateOf(false)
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
  private var showCodeOptions by mutableStateOf(false)
  private var showUsbOptions by mutableStateOf(false)
  private var streamingWidth by mutableStateOf(0)
  private var streamingHeight by mutableStateOf(0)
  private var sessionActiveUi by mutableStateOf(false)
  private var shareStatus by mutableStateOf("Ready to sync copied text and share files once connected.")
  private var clipboardPreview by mutableStateOf("")
  private var shareTransferProgress by mutableStateOf<Float?>(null)
  private var shareTransferLabel by mutableStateOf("")
  private var pendingShareUrisState by mutableStateOf<List<Uri>>(emptyList())
  private var pendingSharedText by mutableStateOf<String?>(null)
  private var receivedPhoneFiles by mutableStateOf<List<ReceivedPhoneFile>>(emptyList())

  private val filePickerLauncher =
    registerForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
      if (uris.isNotEmpty()) {
        enqueueOrSendUris(uris)
      }
    }

  private val notificationPermissionLauncher =
    registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
      if (granted && sessionSocket != null) {
        SessionNotification.show(this, activeTransport, audioMode, shareOnlySession)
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

    val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    themeMode = AppThemeMode.fromPref(prefs.getString(PREF_THEME, AppThemeMode.SYSTEM.prefValue))
    onboardingSeen = prefs.getBoolean(PREF_ONBOARDING_SEEN, false)

    refreshWifiState()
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

      AShareTheme(themeMode = themeMode, isStreaming = isStreaming) {
        if (isStreaming) {
          var viewSize by remember { mutableStateOf(IntSize(1, 1)) }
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

            Surface(
              modifier = Modifier
                .align(Alignment.TopEnd)
                .safeDrawingPadding()
                .padding(top = 8.dp, end = 13.dp),
              shape = RoundedCornerShape(13.dp),
              color = MaterialTheme.colorScheme.surface,
              border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
            ) {
              Row(
                modifier = Modifier.padding(horizontal = 8.dp, vertical = 5.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically
              ) {
                OutlinedButton(
                  onClick = ::toggleAudioRouteFromPhone,
                  contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp)
                ) {
                  Text(
                    if (audioMode == 1) "Audio: Laptop" else "Audio: Phone + PC",
                    style = MaterialTheme.typography.labelMedium
                  )
                }
                Button(
                  onClick = ::disconnectActiveSession,
                  contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp)
                ) {
                  Text("Disconnect", style = MaterialTheme.typography.labelMedium)
                }
              }
            }
          }
        } else {
          val cardColors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)
          val cardBorder = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
          val cardShape = RoundedCornerShape(13.dp)

          Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(
              modifier = Modifier
                .fillMaxSize()
                .safeDrawingPadding()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 21.dp, vertical = 21.dp),
              verticalArrangement = Arrangement.spacedBy(13.dp)
            ) {
              Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
              ) {
                Column(modifier = Modifier.weight(1f).padding(end = 13.dp)) {
                  Text("AShare", style = MaterialTheme.typography.headlineLarge)
                  Spacer(Modifier.height(5.dp))
                  Text(
                    "Second screen for your laptop",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                  )
                }
                OutlinedButton(onClick = { showSettings = !showSettings }) {
                  Text(if (showSettings) "Close" else "Settings")
                }
              }

              if (!onboardingSeen) {
                Card(
                  modifier = Modifier.fillMaxWidth(),
                  shape = cardShape,
                  colors = cardColors,
                  border = cardBorder
                ) {
                  Column(modifier = Modifier.padding(21.dp)) {
                    Row(
                      modifier = Modifier.fillMaxWidth(),
                      horizontalArrangement = Arrangement.SpaceBetween,
                      verticalAlignment = Alignment.CenterVertically
                    ) {
                      Text("Quick guide", style = MaterialTheme.typography.titleMedium)
                      OutlinedButton(
                        onClick = {
                          onboardingSeen = true
                          getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                            .edit()
                            .putBoolean(PREF_ONBOARDING_SEEN, true)
                            .apply()
                        },
                        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp)
                      ) {
                        Text("Got it")
                      }
                    }
                    Spacer(Modifier.height(8.dp))
                    Text(
                      "1. On Windows, choose Second Screen and show its QR code. Tap Scan QR code here. Both devices must use the same Wi-Fi or hotspot.",
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(5.dp))
                    Text(
                      "2. If scanning is not convenient, enter the 6-digit code shown on Windows. USB is another option: turn on USB debugging, connect the cable, then tap Connect USB phone on Windows.",
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(5.dp))
                    Text(
                      "Settings has audio output and theme options.",
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                  }
                }
              }

              if (showSettings) {
                Card(
                  modifier = Modifier.fillMaxWidth(),
                  shape = cardShape,
                  colors = cardColors,
                  border = cardBorder
                ) {
                  Column(modifier = Modifier.padding(21.dp)) {
                    Text("Settings", style = MaterialTheme.typography.titleMedium)
                    Spacer(Modifier.height(13.dp))
                    Text("Audio output", style = MaterialTheme.typography.titleSmall)
                    Spacer(Modifier.height(8.dp))
                    Row(
                      modifier = Modifier.fillMaxWidth(),
                      horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                      if (audioMode == 0) {
                        Button(onClick = { setAudioRouteFromPhone(0) }, modifier = Modifier.weight(1f)) {
                          Text("Phone + Laptop")
                        }
                        OutlinedButton(onClick = { setAudioRouteFromPhone(1) }, modifier = Modifier.weight(1f)) {
                          Text("Laptop only")
                        }
                      } else {
                        OutlinedButton(onClick = { setAudioRouteFromPhone(0) }, modifier = Modifier.weight(1f)) {
                          Text("Phone + Laptop")
                        }
                        Button(onClick = { setAudioRouteFromPhone(1) }, modifier = Modifier.weight(1f)) {
                          Text("Laptop only")
                        }
                      }
                    }
                    Spacer(Modifier.height(5.dp))
                    Text(
                      "Phone + Laptop streams Windows sound to your phone. Laptop only keeps sound on the PC.",
                      style = MaterialTheme.typography.labelSmall,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )

                    Spacer(Modifier.height(13.dp))
                    Text("Theme", style = MaterialTheme.typography.titleSmall)
                    Spacer(Modifier.height(8.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                      AppThemeMode.entries.chunked(2).forEach { pair ->
                        Row(
                          modifier = Modifier.fillMaxWidth(),
                          horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                          pair.forEach { option ->
                            val selected = themeMode == option
                            if (selected) {
                              Button(
                                onClick = { updateThemeMode(option) },
                                modifier = Modifier.weight(1f)
                              ) {
                                Text(option.label)
                              }
                            } else {
                              OutlinedButton(
                                onClick = { updateThemeMode(option) },
                                modifier = Modifier.weight(1f)
                              ) {
                                Text(option.label)
                              }
                            }
                          }
                        }
                      }
                    }
                  }
                }
              }

              if (sessionActiveUi) {
                Surface(
                  modifier = Modifier.fillMaxWidth(),
                  shape = cardShape,
                  color = MaterialTheme.colorScheme.primaryContainer,
                  border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary)
                ) {
                  Column(modifier = Modifier.padding(16.dp)) {
                    Text(
                      "Connected to AShare on Windows",
                      style = MaterialTheme.typography.titleMedium
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                      if (shareOnlySession) {
                        "Mode: Send files & text  •  Via: $activeTransport"
                      } else {
                        val audioLabel = if (audioMode == 1) "PC only" else "Phone + PC"
                        "Mode: Second screen  •  Via: $activeTransport  •  Audio: $audioLabel"
                      },
                      style = MaterialTheme.typography.labelMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                      if (shareOnlySession) {
                        "Send files or copy text between your phone and PC."
                      } else {
                        "Move a window past the edge of your PC screen to show it here."
                      },
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(12.dp))
                    Row(
                      modifier = Modifier.fillMaxWidth(),
                      horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                      Button(
                        onClick = { filePickerLauncher.launch(arrayOf("*/*")) },
                        modifier = Modifier.weight(1f)
                      ) {
                        Text("Send a file")
                      }
                      OutlinedButton(
                        onClick = { tryPushLocalClipboard(force = true) },
                        modifier = Modifier.weight(1f)
                      ) {
                        Text("Copy text")
                      }
                    }
                    Spacer(Modifier.height(8.dp))
                    OutlinedButton(
                      onClick = ::disconnectActiveSession,
                      modifier = Modifier.fillMaxWidth()
                    ) {
                      Text("Disconnect")
                    }
                  }
                }
              }

              Card(
                modifier = Modifier.fillMaxWidth(),
                shape = cardShape,
                colors = cardColors,
                border = cardBorder
              ) {
                Column(modifier = Modifier.padding(21.dp)) {
                  Text("Connect to your PC", style = MaterialTheme.typography.titleMedium)
                  Spacer(Modifier.height(5.dp))
                  Text(
                    "Use your phone as a second screen or move files and text.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                  )

                  if (!wifiEnabled) {
                    Spacer(Modifier.height(13.dp))
                    Surface(
                      modifier = Modifier.fillMaxWidth(),
                      shape = RoundedCornerShape(8.dp),
                      color = MaterialTheme.colorScheme.surfaceVariant,
                      border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                    ) {
                      Column(modifier = Modifier.padding(13.dp)) {
                        Text(
                          "Wi-Fi is off. Turn on Wi-Fi to connect wirelessly (unless using your phone's hotspot).",
                          style = MaterialTheme.typography.bodyMedium
                        )
                        Spacer(Modifier.height(8.dp))
                        Button(onClick = { WifiClient.openWifiPrompt(this@MainActivity) }) {
                          Text("Turn on Wi-Fi")
                        }
                      }
                    }
                  }

                  Spacer(Modifier.height(16.dp))
                  Button(
                    onClick = ::launchQrScanner,
                    enabled = !wifiConnecting && !wifiConnected,
                    modifier = Modifier.fillMaxWidth()
                  ) {
                    Text("Scan QR code")
                  }
                  Spacer(Modifier.height(6.dp))
                  Text(
                    "Both devices must be on the same Wi-Fi.",
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                  )

                  Spacer(Modifier.height(14.dp))
                  Text(
                    "Other options",
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                  )
                  Spacer(Modifier.height(8.dp))
                  OutlinedButton(
                    onClick = {
                      showCodeOptions = !showCodeOptions
                      if (showCodeOptions) {
                        discoverLaptops()
                      }
                    },
                    modifier = Modifier.fillMaxWidth()
                  ) {
                    Text(
                      if (showCodeOptions) "Hide 6-digit code option"
                      else "Find laptop with 6-digit code"
                    )
                  }
                  Spacer(Modifier.height(8.dp))
                  OutlinedButton(
                    onClick = { showUsbOptions = !showUsbOptions },
                    modifier = Modifier.fillMaxWidth()
                  ) {
                    Text(if (showUsbOptions) "Hide USB option" else "Connect with USB")
                  }

                  if (showCodeOptions) {
                    Spacer(Modifier.height(14.dp))
                    Text(
                      wifiStatus,
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(8.dp))
                    OutlinedButton(
                      onClick = ::discoverLaptops,
                      enabled = !wifiConnecting && !wifiConnected,
                      modifier = Modifier.fillMaxWidth()
                    ) {
                      Text("Find laptop")
                    }

                    if (discoveredHosts.isNotEmpty()) {
                      Spacer(Modifier.height(13.dp))
                      Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        discoveredHosts.forEach { host ->
                          val isSelected = selectedHostIp == host.ip
                          Surface(
                            shape = RoundedCornerShape(8.dp),
                            color = if (isSelected) {
                              MaterialTheme.colorScheme.primaryContainer
                            } else {
                              MaterialTheme.colorScheme.surfaceVariant
                            },
                            border = BorderStroke(
                              if (isSelected) 2.dp else 1.dp,
                              if (isSelected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outline
                            ),
                            modifier = Modifier
                              .fillMaxWidth()
                              .clickable {
                                selectedHostIp = host.ip
                                candidateHostIps = listOf(host.ip)
                                selectedHostPort = host.port.toString()
                                selectedFingerprint = host.fingerprintHex
                                wifiStatus = "Selected ${host.name}. Enter the 6-digit pairing code from Windows."
                              }
                          ) {
                            Column(modifier = Modifier.padding(13.dp)) {
                              Text(host.name, style = MaterialTheme.typography.titleSmall)
                              Spacer(Modifier.height(2.dp))
                              Text(
                                if (isSelected) "Selected — enter the 6-digit code below" else "Tap to select",
                                style = MaterialTheme.typography.labelSmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                              )
                            }
                          }
                        }
                      }
                    }

                    Spacer(Modifier.height(13.dp))
                    OutlinedTextField(
                      value = pairingCode,
                      onValueChange = { pairingCode = it.filter(Char::isDigit).take(6) },
                      label = { Text("6-digit pairing code") },
                      singleLine = true,
                      keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                      modifier = Modifier.fillMaxWidth()
                    )
                    Spacer(Modifier.height(13.dp))
                    Button(
                      onClick = ::connectOverWifi,
                      enabled = !wifiConnecting && !wifiConnected && pairingCode.length == 6,
                      modifier = Modifier.fillMaxWidth()
                    ) {
                      Text(if (wifiConnecting) "Connecting over Wi-Fi…" else "Connect over Wi-Fi")
                    }
                  }
                  if (wifiConnected && !sessionActiveUi) {
                    Spacer(Modifier.height(8.dp))
                    OutlinedButton(onClick = ::disconnectWifi, modifier = Modifier.fillMaxWidth()) {
                      Text("Disconnect Wi-Fi")
                    }
                  }
                }
              }

              if (showUsbOptions) {
                Card(
                  modifier = Modifier.fillMaxWidth(),
                  shape = cardShape,
                  colors = cardColors,
                  border = cardBorder
                ) {
                  Column(modifier = Modifier.padding(21.dp)) {
                    Text("Connect with USB", style = MaterialTheme.typography.titleMedium)
                    Spacer(Modifier.height(5.dp))
                    Text(
                      "USB debugging is needed only for USB connection and phone control. Only approve your own PC.",
                      style = MaterialTheme.typography.bodyMedium,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(8.dp))
                    Text(connectionStatus, style = MaterialTheme.typography.bodyMedium)
                    Spacer(Modifier.height(8.dp))
                    val debug = usbDebugState
                    if (debug != null && (!debug.developerOptionsEnabled || !debug.usbDebuggingEnabled)) {
                      Text(
                        if (!debug.developerOptionsEnabled) {
                          "Developer options & USB debugging are off (${debug.brandLabel}):"
                        } else {
                          "USB debugging is off (${debug.brandLabel}):"
                        },
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.error
                      )
                      Spacer(Modifier.height(5.dp))
                      debug.steps.forEachIndexed { idx, step ->
                        Text(
                          "${idx + 1}. $step",
                          style = MaterialTheme.typography.bodyMedium,
                          color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                      }
                      Spacer(Modifier.height(13.dp))
                      if (debug.developerOptionsEnabled) {
                        Button(onClick = { UsbDebuggingHelper.openDeveloperOptions(this@MainActivity) }) {
                          Text("Open Android settings")
                        }
                      } else {
                        Button(onClick = { UsbDebuggingHelper.openAboutPhone(this@MainActivity) }) {
                          Text("Open About phone")
                        }
                      }
                    } else {
                      Text(
                        "USB debugging is on. Plug in USB, then click Connect USB phone on Windows.",
                        style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                      )
                    }
                  }
                }
              }

              Card(
                modifier = Modifier.fillMaxWidth(),
                shape = cardShape,
                colors = cardColors,
                border = cardBorder
              ) {
                Column(modifier = Modifier.padding(21.dp)) {
                  Text("Clipboard & files", style = MaterialTheme.typography.titleMedium)
                  Spacer(Modifier.height(5.dp))
                  Text(
                    shareStatus,
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                  )

                  if (pendingShareUrisState.isNotEmpty() || pendingSharedText != null) {
                    Spacer(Modifier.height(10.dp))
                    Surface(
                      modifier = Modifier.fillMaxWidth(),
                      shape = RoundedCornerShape(8.dp),
                      color = MaterialTheme.colorScheme.surfaceVariant,
                      border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                    ) {
                      Row(
                        modifier = Modifier.padding(10.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                      ) {
                        val queuedParts = buildList {
                          if (pendingShareUrisState.isNotEmpty()) add("${pendingShareUrisState.size} file(s)")
                          if (pendingSharedText != null) add("1 text item")
                        }
                        Text(
                          "Queued to send on connect: ${queuedParts.joinToString(", ")}",
                          style = MaterialTheme.typography.labelMedium,
                          modifier = Modifier.weight(1f).padding(end = 8.dp)
                        )
                        OutlinedButton(
                          onClick = {
                            pendingShareUrisState = emptyList()
                            pendingSharedText = null
                            shareStatus = "Cleared pending share queue."
                          },
                          contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)
                        ) {
                          Text("Clear")
                        }
                      }
                    }
                  }

                  Spacer(Modifier.height(13.dp))
                  Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                  ) {
                    Button(
                      onClick = { filePickerLauncher.launch(arrayOf("*/*")) },
                      modifier = Modifier.weight(1f)
                    ) {
                      Text("Send files")
                    }
                    OutlinedButton(
                      onClick = { tryPushLocalClipboard(force = true) },
                      modifier = Modifier.weight(1f)
                    ) {
                      Text("Send clipboard")
                    }
                  }

                  val progress = shareTransferProgress
                  if (progress != null) {
                    Spacer(Modifier.height(13.dp))
                    Text(
                      shareTransferLabel,
                      style = MaterialTheme.typography.labelSmall,
                      color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(5.dp))
                    LinearProgressIndicator(
                      progress = { progress.coerceIn(0f, 1f) },
                      modifier = Modifier.fillMaxWidth()
                    )
                  }

                  if (clipboardPreview.isNotBlank()) {
                    Spacer(Modifier.height(13.dp))
                    Surface(
                      modifier = Modifier.fillMaxWidth(),
                      shape = RoundedCornerShape(8.dp),
                      color = MaterialTheme.colorScheme.surfaceVariant,
                      border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                    ) {
                      Text(
                        clipboardPreview,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(10.dp)
                      )
                    }
                  }

                  if (receivedPhoneFiles.isNotEmpty()) {
                    Spacer(Modifier.height(13.dp))
                    Text("Received from laptop (tap to open)", style = MaterialTheme.typography.titleSmall)
                    Spacer(Modifier.height(8.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                      receivedPhoneFiles.forEach { file ->
                        Surface(
                          shape = RoundedCornerShape(8.dp),
                          color = MaterialTheme.colorScheme.surfaceVariant,
                          border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
                          modifier = Modifier
                            .fillMaxWidth()
                            .clickable { openReceivedPhoneFile(file) }
                        ) {
                          Column(modifier = Modifier.padding(12.dp)) {
                            Text(file.fileName, style = MaterialTheme.typography.titleSmall)
                            Spacer(Modifier.height(2.dp))
                            Text(
                              "${ShareStorageHelper.formatBytes(file.sizeBytes)} • ${file.folderLabel}",
                              style = MaterialTheme.typography.labelSmall,
                              color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
      }
    }

    usbExecutor.execute(::serveUsbConnection)
    handleIncomingIntent(intent)
  }

  override fun onNewIntent(intent: Intent) {
    super.onNewIntent(intent)
    setIntent(intent)
    handleIncomingIntent(intent)
  }

  override fun onWindowFocusChanged(hasFocus: Boolean) {
    super.onWindowFocusChanged(hasFocus)
    if (hasFocus) {
      val force = pendingClipboardPushFromNotification
      pendingClipboardPushFromNotification = false
      tryPushLocalClipboard(force = force)
    }
  }

  private fun handleIncomingIntent(incomingIntent: Intent?) {
    if (incomingIntent == null) return

    if (incomingIntent.getBooleanExtra(SessionNotification.EXTRA_SEND_CLIPBOARD, false)) {
      incomingIntent.removeExtra(SessionNotification.EXTRA_SEND_CLIPBOARD)
      pendingClipboardPushFromNotification = true
      if (hasWindowFocus()) {
        pendingClipboardPushFromNotification = false
        tryPushLocalClipboard(force = true)
      }
    }

    when (incomingIntent.action) {
      Intent.ACTION_SEND -> {
        val streamUri = readParcelableUriExtra(incomingIntent, Intent.EXTRA_STREAM)
        if (streamUri != null) {
          enqueueOrSendUris(listOf(streamUri))
        } else {
          val sharedText = incomingIntent.getStringExtra(Intent.EXTRA_TEXT)
          if (!sharedText.isNullOrBlank()) {
            enqueueOrSendSharedText(sharedText)
          }
        }
      }
      Intent.ACTION_SEND_MULTIPLE -> {
        val streamUris = readParcelableUriListExtra(incomingIntent, Intent.EXTRA_STREAM)
        if (streamUris.isNotEmpty()) {
          enqueueOrSendUris(streamUris)
        }
      }
      else -> {
        val uri: Uri = incomingIntent.data ?: return
        if (uri.scheme.equals("ashare", ignoreCase = true) && uri.host.equals("pair", ignoreCase = true)) {
          handlePairingUri(uri)
        }
      }
    }
  }

  private fun readParcelableUriExtra(intent: Intent, key: String): Uri? {
    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
      intent.getParcelableExtra(key, Uri::class.java)
    } else {
      @Suppress("DEPRECATION")
      intent.getParcelableExtra(key)
    }
  }

  private fun readParcelableUriListExtra(intent: Intent, key: String): List<Uri> {
    val list = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
      intent.getParcelableArrayListExtra(key, Uri::class.java)
    } else {
      @Suppress("DEPRECATION")
      intent.getParcelableArrayListExtra(key)
    }
    return list?.filterNotNull().orEmpty()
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
    if (WifiClient.isValidFingerprint(fp)) {
      selectedFingerprint = fp
    }
    if (code.length == 6) {
      pairingCode = code
    }

    if (ips.isNotEmpty() && code.length == 6 && WifiClient.isValidFingerprint(fp) && !wifiConnected && !wifiConnecting) {
      connectOverWifi()
    } else if (ips.isNotEmpty() && code.length == 6 && !WifiClient.isValidFingerprint(fp)) {
      wifiStatus = "That pairing link does not contain a valid certificate fingerprint. Re-scan the QR code."
    }
  }

  private fun updateThemeMode(mode: AppThemeMode) {
    themeMode = mode
    getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
      .edit()
      .putString(PREF_THEME, mode.prefValue)
      .apply()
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

        var activeTlsSocket: javax.net.ssl.SSLSocket? = null
        var pairingRejected = false
        try {
          val tlsSocket = connectedSocket ?: throw (lastError ?: IOException("Could not reach Windows."))
          activeTlsSocket = tlsSocket
          closeExistingSessionBeforeSwitch()
          sessionSocket = tlsSocket
          val input = tlsSocket.getInputStream()
          val output = DataOutputStream(tlsSocket.getOutputStream())
          output.write(("$HELLO $code\n").toByteArray(StandardCharsets.UTF_8))
          output.flush()

          if (readLineUtf8(input) != HELLO || readLineUtf8(input) != CONNECTED) {
            pairingRejected = true
            throw IOException("Windows rejected the pairing code.")
          }

          runOnUiThread {
            selectedHostIp = connectedIp
            wifiConnecting = false
            wifiConnected = true
            wifiStatus = "Connected to Windows ($connectedIp)."
          }

          val endedByRemote = runBinarySessionLoop(tlsSocket, input, output, "Wi-Fi")
          if (endedByRemote) {
            wifiDisconnectRequested = true
            runOnUiThread {
              wifiStatus = "Disconnected from Windows."
            }
          }
          if (wifiDisconnectRequested || stopping) break

          runOnUiThread {
            wifiConnected = false
            wifiConnecting = true
            wifiStatus = "Wi-Fi connection lost. Reconnecting…"
          }
        } catch (exception: Exception) {
          if (activeTlsSocket != null) {
            if (sessionSocket === activeTlsSocket) sessionSocket = null
            runCatching { activeTlsSocket.close() }
          }
          if (pairingRejected) {
            runOnUiThread {
              wifiConnecting = false
              wifiConnected = false
              wifiStatus = exception.message ?: "Windows rejected the pairing code."
            }
            break
          }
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
    closeExistingSessionBeforeSwitch()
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

  private fun closeExistingSessionBeforeSwitch() {
    val previous = sessionSocket
    if (previous != null) {
      runCatching {
        val output = sessionOutput
        if (output != null) {
          synchronized(sessionWriteLock) {
            output.writeByte(FRAME_TYPE_DISCONNECT)
            output.writeInt(0)
            output.flush()
          }
        }
      }
      runCatching { previous.close() }
      sessionSocket = null
    }
  }

  private fun toggleAudioRouteFromPhone() {
    setAudioRouteFromPhone(if (audioMode == 1) 0 else 1)
  }

  private fun requestSessionNotificationIfNeeded() {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
      checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
    ) {
      if (!notificationPermissionAsked) {
        notificationPermissionAsked = true
        runOnUiThread {
          android.app.AlertDialog.Builder(this)
            .setTitle("Allow notifications?")
            .setMessage("AShare uses a notification so you can disconnect or change audio while the session is running.")
            .setPositiveButton("Allow") { _, _ ->
              notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
            .setNegativeButton("Not now", null)
            .show()
        }
      }
      return
    }
    SessionNotification.show(this, activeTransport, audioMode, shareOnlySession)
  }

  private fun setAudioRouteFromPhone(mode: Int) {
    audioMode = mode
    if (mode == 1) {
      audioPlayer.reset()
    }
    if (sessionSocket != null) {
      SessionNotification.show(this, activeTransport, mode, shareOnlySession)
      sendBinaryFrame(FRAME_TYPE_AUDIO_ROUTE, byteArrayOf(mode.toByte()))
    }
  }

  private fun disconnectActiveSession() {
    wifiDisconnectRequested = true
    val socketToClose = sessionSocket
    SessionNotification.dismiss(this)
    sendExecutor.execute {
      runCatching {
        val output = sessionOutput
        if (output != null) {
          synchronized(sessionWriteLock) {
            output.writeByte(FRAME_TYPE_DISCONNECT)
            output.writeInt(0)
            output.flush()
          }
        }
      }
      runCatching { socketToClose?.close() }
    }
  }

  private fun sendTouch(action: Int, normX: Float, normY: Float) {
    val payload = ByteBuffer.allocate(9).order(ByteOrder.BIG_ENDIAN)
      .put(action.toByte())
      .putFloat(normX.coerceIn(0f, 1f))
      .putFloat(normY.coerceIn(0f, 1f))
      .array()
    sendBinaryFrame(FRAME_TYPE_TOUCH_EVENT, payload)
  }

  private fun writeFrameBlocking(output: DataOutputStream, frameType: Int, payload: ByteArray, length: Int = payload.size) {
    synchronized(sessionWriteLock) {
      if (sessionOutput !== output) throw IOException("Session closed.")
      output.writeByte(frameType)
      output.writeInt(length)
      if (length > 0) {
        output.write(payload, 0, length)
      }
      output.flush()
    }
  }

  private fun sendBinaryFrame(frameType: Int, payload: ByteArray) {
    val output = sessionOutput ?: return
    sendExecutor.execute {
      try {
        writeFrameBlocking(output, frameType, payload)
      } catch (_: IOException) {
        // Ignore send errors if session closed.
      }
    }
  }

  private fun applyRemoteClipboardText(text: String) {
    runOnUiThread {
      lastRemoteClipText = text
      lastRemoteClipTimeMs = System.currentTimeMillis()
      clipboardPreview = if (text.isBlank()) "" else "From laptop: ${text.replace('\n', ' ').take(180)}"
      val manager = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return@runOnUiThread
      manager.setPrimaryClip(ClipData.newPlainText("AShare", text))
      lastClipboardTimestamp = manager.primaryClipDescription?.timestamp ?: System.currentTimeMillis()
      shareStatus = "Synced clipboard text from laptop."
    }
  }

  private fun tryPushLocalClipboard(force: Boolean) {
    val manager = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return
    val description = manager.primaryClipDescription ?: run {
      if (force) shareStatus = "Phone clipboard is empty."
      return
    }
    val clipTimestamp = description.timestamp
    if (!force && clipTimestamp != 0L && clipTimestamp == lastClipboardTimestamp) {
      return
    }

    val clip = manager.primaryClip ?: run {
      if (force) shareStatus = "Phone clipboard is empty."
      return
    }
    if (clip.itemCount == 0) return
    val text = clip.getItemAt(0).coerceToText(this)?.toString().orEmpty()
    if (clipTimestamp != 0L) {
      lastClipboardTimestamp = clipTimestamp
    }

    if (text.isEmpty()) {
      if (force) shareStatus = "Phone clipboard has no text to send."
      return
    }

    val bytes = text.toByteArray(StandardCharsets.UTF_8)
    if (bytes.size > MAX_CLIPBOARD_BYTES) {
      if (force) shareStatus = "Clipboard text exceeds the 1 MB sync limit."
      return
    }

    val now = System.currentTimeMillis()
    if (!force) {
      if (text == lastRemoteClipText && (now - lastRemoteClipTimeMs) < 3000L) return
      if (text == lastSentClipText && (now - lastSentClipTimeMs) < 1000L) return
    }

    if (sessionOutput == null) {
      if (force) {
        pendingSharedText = text
        clipboardPreview = "Queued: ${text.replace('\n', ' ').take(180)}"
        shareStatus = "Queued clipboard text — connect USB or Wi-Fi on Windows to send."
      }
      return
    }

    lastSentClipText = text
    lastSentClipTimeMs = now
    clipboardPreview = "Sent to laptop: ${text.replace('\n', ' ').take(180)}"
    shareStatus = "Sent phone clipboard to laptop."
    sendBinaryFrame(FRAME_TYPE_CLIPBOARD_TEXT, bytes)
  }

  private fun enqueueOrSendSharedText(text: String) {
    val bytes = text.toByteArray(StandardCharsets.UTF_8)
    if (bytes.size > MAX_CLIPBOARD_BYTES) {
      runOnUiThread { shareStatus = "Shared text exceeds the 1 MB sync limit." }
      return
    }

    if (sessionOutput == null) {
      fileTransferExecutor.execute {
        if (trySendFrameViaReverseAdb(FRAME_TYPE_CLIPBOARD_TEXT, bytes)) {
          lastSentClipText = text
          lastSentClipTimeMs = System.currentTimeMillis()
          runOnUiThread {
            clipboardPreview = "Sent to laptop: ${text.replace('\n', ' ').take(180)}"
            shareStatus = "Sent shared text to laptop clipboard."
          }
        } else {
          runOnUiThread {
            pendingSharedText = text
            clipboardPreview = "Queued: ${text.replace('\n', ' ').take(180)}"
            shareStatus = "Queued shared text — connect to your laptop to send."
          }
        }
      }
      return
    }

    lastSentClipText = text
    lastSentClipTimeMs = System.currentTimeMillis()
    runOnUiThread {
      clipboardPreview = "Sent to laptop: ${text.replace('\n', ' ').take(180)}"
      shareStatus = "Sent shared text to laptop clipboard."
    }
    sendBinaryFrame(FRAME_TYPE_CLIPBOARD_TEXT, bytes)
  }

  private fun enqueueOrSendUris(uris: List<Uri>) {
    if (uris.isEmpty()) return
    val activeOut = sessionOutput
    if (activeOut != null) {
      sendUrisOverActiveSession(uris)
      return
    }

    fileTransferExecutor.execute {
      if (trySendUrisViaReverseAdb(uris)) {
        return@execute
      }
      runOnUiThread {
        pendingShareUrisState = (pendingShareUrisState + uris).distinct()
        shareStatus = "Queued ${pendingShareUrisState.size} file(s) — connect USB or scan Wi-Fi QR on Windows to send."
      }
    }
  }

  private fun flushPendingSharesIfConnected() {
    val textToSend = pendingSharedText
    val urisToSend = pendingShareUrisState
    if (textToSend != null && sessionOutput != null) {
      pendingSharedText = null
      enqueueOrSendSharedText(textToSend)
    }
    if (urisToSend.isNotEmpty() && sessionOutput != null) {
      pendingShareUrisState = emptyList()
      sendUrisOverActiveSession(urisToSend)
    }
  }

  private fun sendUrisOverActiveSession(uris: List<Uri>) {
    fileTransferExecutor.execute {
      val output = sessionOutput
      if (output == null) {
        if (!trySendUrisViaReverseAdb(uris)) {
          runOnUiThread {
            pendingShareUrisState = (pendingShareUrisState + uris).distinct()
            shareStatus = "Connect to Windows first to send ${pendingShareUrisState.size} file(s)."
          }
        }
        return@execute
      }

      sendUrisToOutput(uris, output) { frameType, payload, len ->
        writeFrameBlocking(output, frameType, payload, len)
      }
    }
  }

  private fun trySendFrameViaReverseAdb(frameType: Int, payload: ByteArray): Boolean {
    return try {
      Socket().use { socket ->
        socket.connect(InetSocketAddress("127.0.0.1", REVERSE_SHARE_PORT), 900)
        socket.soTimeout = 5000
        socket.tcpNoDelay = true
        val input = socket.getInputStream()
        val output = DataOutputStream(socket.getOutputStream())
        output.write((HELLO + "\n").toByteArray(StandardCharsets.UTF_8))
        output.flush()
        if (readLineUtf8(input) != HELLO || readLineUtf8(input) != CONNECTED) {
          return false
        }
        socket.soTimeout = 0
        output.writeByte(frameType)
        output.writeInt(payload.size)
        if (payload.isNotEmpty()) output.write(payload)
        output.writeByte(FRAME_TYPE_DISCONNECT)
        output.writeInt(0)
        output.flush()
      }
      true
    } catch (_: IOException) {
      false
    }
  }

  private fun trySendUrisViaReverseAdb(uris: List<Uri>): Boolean {
    return try {
      Socket().use { socket ->
        socket.connect(InetSocketAddress("127.0.0.1", REVERSE_SHARE_PORT), 900)
        socket.soTimeout = 5000
        socket.tcpNoDelay = true
        val input = socket.getInputStream()
        val output = DataOutputStream(socket.getOutputStream())
        output.write((HELLO + "\n").toByteArray(StandardCharsets.UTF_8))
        output.flush()
        if (readLineUtf8(input) != HELLO || readLineUtf8(input) != CONNECTED) {
          return false
        }
        socket.soTimeout = 0

        sendUrisToOutput(uris, output) { frameType, payload, len ->
          output.writeByte(frameType)
          output.writeInt(len)
          if (len > 0) output.write(payload, 0, len)
          output.flush()
        }
        output.writeByte(FRAME_TYPE_DISCONNECT)
        output.writeInt(0)
        output.flush()
      }
      true
    } catch (_: IOException) {
      false
    }
  }

  private fun sendUrisToOutput(
    uris: List<Uri>,
    output: DataOutputStream,
    writePacket: (Int, ByteArray, Int) -> Unit
  ) {
    val buffer = ByteArray(FILE_CHUNK_SIZE)
    for (uri in uris) {
      val meta = shareStorage.inspectOutgoingUri(this, uri) ?: continue
      val transferId = outgoingTransferIdCounter.incrementAndGet()
      val nameBytes = meta.displayName.toByteArray(StandardCharsets.UTF_8)
      val mimeBytes = meta.mimeType.toByteArray(StandardCharsets.UTF_8)
      if (14 + nameBytes.size + 2 + mimeBytes.size > MAX_FILE_START_BYTES) {
        runOnUiThread { shareStatus = "Filename too long: ${meta.displayName}" }
        continue
      }

      val startPayload = ByteBuffer.allocate(14 + nameBytes.size + 2 + mimeBytes.size)
        .order(ByteOrder.BIG_ENDIAN)
        .putInt(transferId)
        .putLong(meta.sizeBytes)
        .putShort(nameBytes.size.toShort())
        .put(nameBytes)
        .putShort(mimeBytes.size.toShort())
        .put(mimeBytes)
        .array()

      var sentBytes = 0L
      var endStatus = 0
      try {
        writePacket(FRAME_TYPE_FILE_START, startPayload, startPayload.size)
        runOnUiThread {
          shareTransferProgress = 0f
          shareTransferLabel = "Sending ${meta.displayName}…"
        }

        val stream = contentResolver.openInputStream(uri)
          ?: throw IOException("Cannot open ${meta.displayName}")
        stream.use { input ->
          while (!stopping) {
            val read = input.read(buffer)
            if (read <= 0) break
            val chunkPayload = ByteArray(4 + read)
            ByteBuffer.wrap(chunkPayload, 0, 4).order(ByteOrder.BIG_ENDIAN).putInt(transferId)
            System.arraycopy(buffer, 0, chunkPayload, 4, read)
            writePacket(FRAME_TYPE_FILE_CHUNK, chunkPayload, chunkPayload.size)
            sentBytes += read
            val frac = if (meta.sizeBytes > 0) sentBytes.toFloat() / meta.sizeBytes.toFloat() else 0.5f
            runOnUiThread {
              shareTransferProgress = frac.coerceIn(0f, 1f)
              shareTransferLabel = "Sending ${meta.displayName} (${ShareStorageHelper.formatBytes(sentBytes)})…"
            }
          }
        }
        if (stopping) {
          endStatus = 1
          throw IOException("App closed before transfer finished.")
        }
        runOnUiThread {
          shareTransferProgress = null
          shareTransferLabel = ""
          shareStatus = "Sent ${meta.displayName} (${ShareStorageHelper.formatBytes(sentBytes)}) to laptop."
        }
      } catch (exception: Exception) {
        endStatus = 1
        runOnUiThread {
          shareTransferProgress = null
          shareTransferLabel = ""
          shareStatus = "Failed to send ${meta.displayName}: ${exception.message ?: "error"}"
        }
      } finally {
        val endPayload = ByteBuffer.allocate(5).order(ByteOrder.BIG_ENDIAN)
          .putInt(transferId)
          .put(endStatus.toByte())
          .array()
        runCatching { writePacket(FRAME_TYPE_FILE_END, endPayload, endPayload.size) }
      }
    }
  }

  private fun openReceivedPhoneFile(file: ReceivedPhoneFile) {
    val viewIntent = Intent(Intent.ACTION_VIEW)
      .setDataAndType(file.uri, file.mimeType)
      .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    runCatching { startActivity(viewIntent) }.onFailure {
      shareStatus = "Saved ${file.fileName} in ${file.folderLabel}."
    }
  }

  private fun runBinarySessionLoop(socket: Socket, input: InputStream, output: DataOutputStream, transport: String): Boolean {
    activeTransport = transport
    shareOnlySession = false
    sessionOutput = output
    runOnUiThread {
      sessionActiveUi = true
      flushPendingSharesIfConnected()
    }
    runOnUiThread(::requestSessionNotificationIfNeeded)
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
          return false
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
                SessionNotification.show(this, activeTransport, mode, shareOnlySession)
              }
            }
          }
          FRAME_TYPE_CLIPBOARD_TEXT -> {
            if (payload.size <= MAX_CLIPBOARD_BYTES) {
              applyRemoteClipboardText(String(payload, StandardCharsets.UTF_8))
            }
          }
          FRAME_TYPE_FILE_START -> {
            if (payload.size in 16..MAX_FILE_START_BYTES) {
              fileIncomingExecutor.execute {
                val buf = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
                val transferId = buf.int
                val fileSize = buf.long
                val nameLen = buf.short.toInt() and 0xFFFF
                if (fileSize >= 0 && 14 + nameLen + 2 <= payload.size) {
                  val nameBytes = ByteArray(nameLen)
                  buf.get(nameBytes)
                  val mimeLen = buf.short.toInt() and 0xFFFF
                  if (14 + nameLen + 2 + mimeLen <= payload.size) {
                    val mimeBytes = ByteArray(mimeLen)
                    buf.get(mimeBytes)
                    val safeName = shareStorage.beginIncomingFile(
                      this,
                      transferId,
                      fileSize,
                      String(nameBytes, StandardCharsets.UTF_8),
                      String(mimeBytes, StandardCharsets.UTF_8)
                    )
                    if (safeName != null) {
                      runOnUiThread {
                        shareTransferProgress = 0f
                        shareTransferLabel = "Receiving $safeName…"
                      }
                    }
                  }
                }
              }
            }
          }
          FRAME_TYPE_FILE_CHUNK -> {
            if (payload.size in 4..MAX_FILE_CHUNK_PAYLOAD_BYTES) {
              fileIncomingExecutor.execute {
                val transferId = ByteBuffer.wrap(payload, 0, 4).order(ByteOrder.BIG_ENDIAN).int
                val progressPair = shareStorage.writeIncomingChunk(transferId, payload, 4, payload.size - 4)
                if (progressPair != null) {
                  val (received, total) = progressPair
                  val frac = if (total > 0) received.toFloat() / total.toFloat() else 0.5f
                  runOnUiThread {
                    shareTransferProgress = frac.coerceIn(0f, 1f)
                    shareTransferLabel = "Receiving (${ShareStorageHelper.formatBytes(received)})…"
                  }
                }
              }
            }
          }
          FRAME_TYPE_FILE_END -> {
            if (payload.size >= 5) {
              fileIncomingExecutor.execute {
                val buf = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
                val transferId = buf.int
                val status = buf.get().toInt() and 0xFF
                val saved = shareStorage.finishIncomingFile(this, transferId, status)
                runOnUiThread {
                  shareTransferProgress = null
                  shareTransferLabel = ""
                  if (saved != null) {
                    receivedPhoneFiles = (listOf(saved) + receivedPhoneFiles).take(25)
                    shareStatus = "Saved ${saved.fileName} to ${saved.folderLabel}."
                  } else if (status != 0) {
                    shareStatus = "Incoming transfer was cancelled."
                  }
                }
              }
            }
          }
          FRAME_TYPE_SESSION_MODE -> {
            if (payload.isNotEmpty()) {
              val isShareOnly = (payload[0].toInt() and 0xFF) == 1
              shareOnlySession = isShareOnly
              runOnUiThread {
                if (isShareOnly) {
                  audioPlayer.reset()
                  player.reset()
                  streamingWidth = 0
                  streamingHeight = 0
                  val msg = "Connected to Windows in Share mode (Clipboard & Files)."
                  if (activeTransport == "Wi-Fi") {
                    wifiStatus = msg
                  } else {
                    connectionStatus = msg
                  }
                }
                SessionNotification.show(this, activeTransport, audioMode, isShareOnly)
              }
            }
          }
          FRAME_TYPE_PONG -> Unit
          FRAME_TYPE_DISCONNECT -> return true
        }
      }
      return false
    } catch (_: EOFException) {
      return false
    } finally {
      pingScheduler?.shutdownNow()
      val isCurrentSession = sessionOutput === output || sessionSocket === socket
      if (isCurrentSession) {
        sessionOutput = null
        shareOnlySession = false
        fileIncomingExecutor.execute { shareStorage.abortAllIncoming(this) }
        SessionNotification.dismiss(this)
        audioPlayer.reset()
        player.reset()
        runOnUiThread {
          streamingWidth = 0
          streamingHeight = 0
          sessionActiveUi = false
          shareTransferProgress = null
          shareTransferLabel = ""
        }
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
        if (buffer.size() >= 4096) {
          throw IOException("Handshake line exceeded maximum length.")
        }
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
    fileTransferExecutor.shutdownNow()
    fileIncomingExecutor.shutdownNow()
    super.onDestroy()
  }

  private companion object {
    const val PREFS_NAME = "ashare_prefs"
    const val PREF_THEME = "theme"
    const val PREF_ONBOARDING_SEEN = "onboarding_seen"
    const val PORT = 39081
    const val REVERSE_SHARE_PORT = 39084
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
    const val FRAME_TYPE_CLIPBOARD_TEXT = 0x0A
    const val FRAME_TYPE_FILE_START = 0x0B
    const val FRAME_TYPE_FILE_CHUNK = 0x0C
    const val FRAME_TYPE_FILE_END = 0x0D
    const val FRAME_TYPE_SESSION_MODE = 0x0E
    const val MAX_CLIPBOARD_BYTES = 1024 * 1024
    const val MAX_FILE_START_BYTES = 8192
    const val FILE_CHUNK_SIZE = 64 * 1024
    const val MAX_FILE_CHUNK_PAYLOAD_BYTES = 4 + FILE_CHUNK_SIZE
    const val MAX_FRAME_BYTES = 16 * 1024 * 1024
  }
}
