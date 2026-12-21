package com.ashare.app

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build

internal object SessionNotification {
  const val CHANNEL_ID = "ashare_session"
  const val NOTIFICATION_ID = 3908
  const val ACTION_TOGGLE_AUDIO = "com.ashare.app.ACTION_TOGGLE_AUDIO"
  const val ACTION_DISCONNECT = "com.ashare.app.ACTION_DISCONNECT"

  fun show(context: Context, transport: String, audioMode: Int) {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
      context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
    ) {
      return
    }

    val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
      val channel = NotificationChannel(
        CHANNEL_ID,
        "AShare active session",
        NotificationManager.IMPORTANCE_LOW
      )
      manager.createNotificationChannel(channel)
    }

    val openIntent = PendingIntent.getActivity(
      context,
      0,
      Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
      PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
    )

    val toggleAudioIntent = PendingIntent.getBroadcast(
      context,
      1,
      Intent(ACTION_TOGGLE_AUDIO).setPackage(context.packageName),
      PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
    )

    val disconnectIntent = PendingIntent.getBroadcast(
      context,
      2,
      Intent(ACTION_DISCONNECT).setPackage(context.packageName),
      PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
    )

    val audioLabel = when (audioMode) {
      2 -> "Phone only"
      1 -> "Laptop only"
      else -> "Phone + Laptop"
    }
    val notification = Notification.Builder(context, CHANNEL_ID)
      .setSmallIcon(android.R.drawable.ic_media_play)
      .setContentTitle("AShare • Connected ($transport)")
      .setContentText("Audio playing on: $audioLabel")
      .setContentIntent(openIntent)
      .setOngoing(true)
      .setOnlyAlertOnce(true)
      .addAction(Notification.Action.Builder(null, "Switch audio", toggleAudioIntent).build())
      .addAction(Notification.Action.Builder(null, "Disconnect", disconnectIntent).build())
      .build()

    manager.notify(NOTIFICATION_ID, notification)
  }

  fun dismiss(context: Context) {
    val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
    manager.cancel(NOTIFICATION_ID)
  }
}
