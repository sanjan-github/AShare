package com.ashare.app

import android.content.Context
import android.content.Intent
import android.os.Build
import android.provider.Settings
import java.util.Locale

internal data class UsbDebuggingState(
  val developerOptionsEnabled: Boolean,
  val usbDebuggingEnabled: Boolean,
  val brandLabel: String,
  val steps: List<String>
)

internal object UsbDebuggingHelper {
  fun inspect(context: Context): UsbDebuggingState {
    val resolver = context.contentResolver
    val devEnabled = Settings.Global.getInt(resolver, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, 0) == 1
    val adbEnabled = Settings.Global.getInt(resolver, Settings.Global.ADB_ENABLED, 0) == 1
    val (brandLabel, steps) = buildGuide(devEnabled)
    return UsbDebuggingState(devEnabled, adbEnabled, brandLabel, steps)
  }

  fun openDeveloperOptions(context: Context) {
    val intent = Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    try {
      context.startActivity(intent)
    } catch (_: Exception) {
      context.startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
  }

  fun openAboutPhone(context: Context) {
    val intent = Intent(Settings.ACTION_DEVICE_INFO_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    try {
      context.startActivity(intent)
    } catch (_: Exception) {
      context.startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
  }

  private fun buildGuide(devEnabled: Boolean): Pair<String, List<String>> {
    val brand = "${Build.MANUFACTURER} ${Build.BRAND}".lowercase(Locale.ROOT)
    return when {
      brand.contains("samsung") -> "Samsung" to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging and confirm Allow."
        )
      } else {
        listOf(
          "Tap Open About phone below → Software information.",
          "Tap Build number 7 times (enter PIN if asked).",
          "Go back to Settings → Developer options → turn on USB debugging."
        )
      }

      brand.contains("xiaomi") || brand.contains("redmi") || brand.contains("poco") -> "Xiaomi / Redmi / POCO" to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging (and USB debugging (Security settings) for phone control)."
        )
      } else {
        listOf(
          "Tap Open About phone below.",
          "Tap OS version or MIUI version 7 times until Developer mode is on.",
          "Open Settings → Additional settings → Developer options → turn on USB debugging."
        )
      }

      brand.contains("oppo") || brand.contains("realme") -> "OPPO / Realme" to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging and confirm."
        )
      } else {
        listOf(
          "Tap Open About phone below → Version.",
          "Tap Build number 7 times (enter PIN if asked).",
          "Go to Settings → System settings (or Additional settings) → Developer options → turn on USB debugging."
        )
      }

      brand.contains("oneplus") -> "OnePlus" to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging and confirm."
        )
      } else {
        listOf(
          "Tap Open About phone below → Version.",
          "Tap Build number 7 times (enter PIN if asked).",
          "Go to Settings → Additional settings (or System settings) → Developer options → turn on USB debugging."
        )
      }

      brand.contains("vivo") || brand.contains("iqoo") || brand.contains("bbk") -> "Vivo / iQOO" to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging and confirm."
        )
      } else {
        listOf(
          "Tap Open About phone below → Software information.",
          "Tap Build number 7 times (enter PIN if asked).",
          "Go to Settings → System (or System management) → Developer options → turn on USB debugging."
        )
      }

      else -> Build.MANUFACTURER.ifBlank { "Android" } to if (devEnabled) {
        listOf(
          "Tap Open Developer options below.",
          "Turn on USB debugging and confirm."
        )
      } else {
        listOf(
          "Tap Open About phone below.",
          "Tap Build number 7 times (enter PIN if asked).",
          "Go back to Settings → System → Developer options → turn on USB debugging."
        )
      }
    }
  }
}
