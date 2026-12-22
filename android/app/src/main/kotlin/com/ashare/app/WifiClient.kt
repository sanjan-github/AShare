package com.ashare.app

import android.content.Context
import android.content.Intent
import android.net.wifi.WifiManager
import android.os.Build
import android.provider.Settings
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

internal data class DiscoveredHost(
  val name: String,
  val ip: String,
  val port: Int,
  val fingerprintHex: String
)

internal object WifiClient {
  const val DISCOVERY_PORT = 39083
  private const val DISCOVER_REQUEST = "ASHARE_DISCOVER/1"

  fun isWifiEnabled(context: Context): Boolean {
    val wifiManager = context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
    return wifiManager?.isWifiEnabled == true
  }

  fun openWifiPrompt(context: Context) {
    val intent = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
      Intent(Settings.Panel.ACTION_WIFI)
    } else {
      Intent(Settings.ACTION_WIFI_SETTINGS)
    }
    intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    try {
      context.startActivity(intent)
    } catch (_: Exception) {
      val fallback = Intent(Settings.ACTION_WIFI_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
      runCatching { context.startActivity(fallback) }
    }
  }

  fun discoverHosts(timeoutMs: Int = 1200): List<DiscoveredHost> {
    val found = linkedMapOf<String, DiscoveredHost>()
    val targets = buildSet {
      add(InetAddress.getByName("255.255.255.255"))
      try {
        val interfaces = NetworkInterface.getNetworkInterfaces()
        while (interfaces.hasMoreElements()) {
          val nic = interfaces.nextElement()
          if (!nic.isUp || nic.isLoopback) continue
          for (addr in nic.interfaceAddresses) {
            val broadcast = addr.broadcast
            if (broadcast is Inet4Address) {
              add(broadcast)
            }
          }
        }
      } catch (_: IOException) {
        // Fall back to global broadcast only.
      }
    }

    val requestBytes = DISCOVER_REQUEST.toByteArray(StandardCharsets.UTF_8)
    DatagramSocket().use { socket ->
      socket.broadcast = true
      socket.soTimeout = 350

      for (target in targets) {
        try {
          socket.send(DatagramPacket(requestBytes, requestBytes.size, target, DISCOVERY_PORT))
        } catch (_: IOException) {
          // Ignore unreachable interface broadcast.
        }
      }

      val deadline = System.currentTimeMillis() + timeoutMs
      val buffer = ByteArray(512)
      while (System.currentTimeMillis() < deadline) {
        val packet = DatagramPacket(buffer, buffer.size)
        try {
          socket.receive(packet)
          val text = String(packet.data, 0, packet.length, StandardCharsets.UTF_8).trim()
          val parts = text.split('|')
          if (parts.size >= 4 && parts[0] == "ASHARE_HOST/1") {
            val ip = packet.address.hostAddress ?: continue
            val port = parts[2].toIntOrNull() ?: continue
            val fp = parts[3].trim().uppercase()
            if (!isValidFingerprint(fp)) continue
            found[ip] = DiscoveredHost(parts[1], ip, port, fp)
          }
        } catch (_: SocketTimeoutException) {
          // Keep waiting until deadline.
        }
      }
    }

    return found.values.toList()
  }

  fun isValidFingerprint(hex: String?): Boolean {
    if (hex.isNullOrBlank()) return false
    val trimmed = hex.trim()
    return trimmed.length == 64 && trimmed.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }
  }

  fun connectTls(hostIp: String, port: Int, expectedFingerprintHex: String?): SSLSocket {
    val pinnedFingerprint = expectedFingerprintHex?.trim().orEmpty()
    if (!isValidFingerprint(pinnedFingerprint)) {
      throw CertificateException("Missing or invalid Windows TLS certificate fingerprint.")
    }

    val trustManager = object : X509TrustManager {
      override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) = Unit
      override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

      override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
        if (chain.isEmpty()) {
          throw CertificateException("Server presented no TLS certificate.")
        }
        val digest = MessageDigest.getInstance("SHA-256").digest(chain[0].encoded)
        val actualHex = digest.joinToString("") { "%02X".format(it) }
        if (!actualHex.equals(pinnedFingerprint, ignoreCase = true)) {
          throw CertificateException("Server TLS certificate fingerprint did not match.")
        }
      }
    }

    val sslContext = SSLContext.getInstance("TLS")
    sslContext.init(null, arrayOf<TrustManager>(trustManager), SecureRandom())
    val socket = sslContext.socketFactory.createSocket() as SSLSocket
    try {
      socket.connect(InetSocketAddress(hostIp, port), 2500)
      socket.soTimeout = 0
      socket.tcpNoDelay = true
      socket.startHandshake()
      return socket
    } catch (e: Exception) {
      try {
        socket.close()
      } catch (_: IOException) {
        // Ignore close failure.
      }
      throw e
    }
  }
}
