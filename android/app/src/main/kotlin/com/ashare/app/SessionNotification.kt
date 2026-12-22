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
  const val EXTRA_SEND_CLIPBOARD = "com.ashare.app.EXTRA_SEND_CLIPBOARD"

  fun show(context: Context, transport: String, audioMode: Int, shareOnly: Boolean = false) {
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

    val sendClipIntent = PendingIntent.getActivity(
      context,
      3,
      Intent(context, MainActivity::class.java)
        .putExtra(EXTRA_SEND_CLIPBOARD, true)
        .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
      PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
    )

    val audioLabel = if (audioMode == 1) "Laptop only" else "Phone + Laptop"
    val builder = Notification.Builder(context, CHANNEL_ID)
      .setSmallIcon(android.R.drawable.ic_media_play)
      .setContentTitle(
        if (shareOnly) "AShare • Share active ($transport)"
        else "AShare • Connected ($transport)"
      )
      .setContentText(
        if (shareOnly) "Clipboard sync & file sharing ready"
        else "Audio: $audioLabel • Clipboard & Files ready"
      )
      .setContentIntent(openIntent)
      .setOngoing(true)
      .setOnlyAlertOnce(true)

    if (!shareOnly) {
      builder.addAction(Notification.Action.Builder(null, "Switch audio", toggleAudioIntent).build())
    }
    builder.addAction(Notification.Action.Builder(null, "Send clip", sendClipIntent).build())
    builder.addAction(Notification.Action.Builder(null, "Disconnect", disconnectIntent).build())

    manager.notify(NOTIFICATION_ID, builder.build())
  }

  fun dismiss(context: Context) {
    val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
    manager.cancel(NOTIFICATION_ID)
  }
}
