package com.ashare.app.ui.theme

import android.app.Activity
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat

enum class AppThemeMode(val prefValue: String, val label: String) {
  SYSTEM("system", "Follow system"),
  LIGHT("light", "Light"),
  DARK("dark", "Dark"),
  AMOLED("amoled", "AMOLED black");

  companion object {
    fun fromPref(value: String?): AppThemeMode =
      entries.firstOrNull { it.prefValue.equals(value, ignoreCase = true) } ?: SYSTEM
  }
}

private val LightColorScheme = lightColorScheme(
  primary = LightAccent,
  onPrimary = LightOnAccent,
  primaryContainer = LightAccentContainer,
  onPrimaryContainer = LightTextPrimary,
  secondaryContainer = LightSurfaceSecondary,
  onSecondaryContainer = LightTextPrimary,
  background = LightCanvas,
  onBackground = LightTextPrimary,
  surface = LightSurface,
  onSurface = LightTextPrimary,
  surfaceVariant = LightSurfaceSecondary,
  onSurfaceVariant = LightTextMuted,
  outline = LightBorder,
  outlineVariant = LightBorder,
  error = LightError,
  onError = LightOnError
)

private val DarkColorScheme = darkColorScheme(
  primary = DarkAccent,
  onPrimary = DarkOnAccent,
  primaryContainer = DarkAccentContainer,
  onPrimaryContainer = DarkTextPrimary,
  secondaryContainer = DarkSurfaceSecondary,
  onSecondaryContainer = DarkTextPrimary,
  background = DarkCanvas,
  onBackground = DarkTextPrimary,
  surface = DarkSurface,
  onSurface = DarkTextPrimary,
  surfaceVariant = DarkSurfaceSecondary,
  onSurfaceVariant = DarkTextMuted,
  outline = DarkBorder,
  outlineVariant = DarkBorder,
  error = DarkError,
  onError = DarkOnError
)

private val AmoledColorScheme = darkColorScheme(
  primary = DarkAccent,
  onPrimary = DarkOnAccent,
  primaryContainer = AmoledAccentContainer,
  onPrimaryContainer = DarkTextPrimary,
  secondaryContainer = AmoledSurfaceSecondary,
  onSecondaryContainer = DarkTextPrimary,
  background = AmoledCanvas,
  onBackground = DarkTextPrimary,
  surface = AmoledSurface,
  onSurface = DarkTextPrimary,
  surfaceVariant = AmoledSurfaceSecondary,
  onSurfaceVariant = DarkTextMuted,
  outline = AmoledBorder,
  outlineVariant = AmoledBorder,
  error = DarkError,
  onError = DarkOnError
)

@Composable
fun AShareTheme(
  themeMode: AppThemeMode = AppThemeMode.SYSTEM,
  isStreaming: Boolean = false,
  content: @Composable () -> Unit
) {
  val systemDark = isSystemInDarkTheme()
  val useDark = when (themeMode) {
    AppThemeMode.SYSTEM -> systemDark
    AppThemeMode.LIGHT -> false
    AppThemeMode.DARK, AppThemeMode.AMOLED -> true
  }

  val colorScheme = when {
    themeMode == AppThemeMode.AMOLED -> AmoledColorScheme
    useDark -> DarkColorScheme
    else -> LightColorScheme
  }

  val view = LocalView.current
  if (!view.isInEditMode) {
    SideEffect {
      val window = (view.context as? Activity)?.window
      if (window != null) {
        val controller = WindowCompat.getInsetsController(window, view)
        val lightBars = !useDark && !isStreaming
        controller.isAppearanceLightStatusBars = lightBars
        controller.isAppearanceLightNavigationBars = lightBars
      }
    }
  }

  MaterialTheme(
    colorScheme = colorScheme,
    typography = Typography,
    content = content
  )
}
