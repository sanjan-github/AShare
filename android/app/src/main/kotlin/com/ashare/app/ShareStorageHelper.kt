package com.ashare.app

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.webkit.MimeTypeMap
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.concurrent.ConcurrentHashMap

internal data class OutgoingShareFile(
  val uri: Uri,
  val displayName: String,
  val sizeBytes: Long,
  val mimeType: String
)

internal data class ReceivedPhoneFile(
  val fileName: String,
  val uri: Uri,
  val sizeBytes: Long,
  val mimeType: String,
  val folderLabel: String
)

internal class ShareStorageHelper {
  private data class IncomingState(
    val transferId: Int,
    val fileName: String,
    val expectedSize: Long,
    val mimeType: String,
    val folderLabel: String,
    val uri: Uri,
    val outputStream: OutputStream,
    var receivedBytes: Long = 0L
  )

  private val incomingLock = Any()
  private val incomingTransfers = ConcurrentHashMap<Int, IncomingState>()

  fun beginIncomingFile(
    context: Context,
    transferId: Int,
    expectedSize: Long,
    rawName: String,
    rawMime: String
  ): String? = synchronized(incomingLock) {
    if (incomingTransfers.size >= MAX_CONCURRENT_INCOMING || expectedSize < 0) {
      return null
    }

    val safeName = sanitizeFileName(rawName)
    val mime = resolveMimeType(safeName, rawMime)
    val resolver = context.contentResolver

    val (uri, folderLabel) = insertMediaStoreEntry(context, safeName, mime) ?: return null
    val outputStream = try {
      resolver.openOutputStream(uri, "w")
    } catch (_: Exception) {
      null
    }
    if (outputStream == null) {
      runCatching { resolver.delete(uri, null, null) }
      return null
    }

    val state = IncomingState(
      transferId = transferId,
      fileName = safeName,
      expectedSize = expectedSize,
      mimeType = mime,
      folderLabel = folderLabel,
      uri = uri,
      outputStream = outputStream
    )
    val existing = incomingTransfers.putIfAbsent(transferId, state)
    if (existing != null) {
      runCatching { outputStream.close() }
      runCatching { resolver.delete(uri, null, null) }
      return null
    }
    return safeName
  }

  fun writeIncomingChunk(transferId: Int, payload: ByteArray, offset: Int, length: Int): Pair<Long, Long>? =
    synchronized(incomingLock) {
      val state = incomingTransfers[transferId] ?: return@synchronized null
      if (length > 0) {
        if (state.receivedBytes + length > state.expectedSize) {
          return@synchronized null
        }
        try {
          state.outputStream.write(payload, offset, length)
          state.receivedBytes += length
        } catch (_: IOException) {
          return@synchronized null
        }
      }
      state.receivedBytes to state.expectedSize
    }

  fun finishIncomingFile(context: Context, transferId: Int, status: Int): ReceivedPhoneFile? =
    synchronized(incomingLock) {
      val state = incomingTransfers.remove(transferId) ?: return@synchronized null
      val resolver = context.contentResolver
      try {
        state.outputStream.flush()
        state.outputStream.close()
      } catch (_: IOException) {
        runCatching { resolver.delete(state.uri, null, null) }
        return@synchronized null
      }

      if (status != 0) {
        runCatching { resolver.delete(state.uri, null, null) }
        return@synchronized null
      }

      val clearPending = ContentValues().apply {
        put(MediaStore.MediaColumns.IS_PENDING, 0)
      }
      runCatching { resolver.update(state.uri, clearPending, null, null) }
      ReceivedPhoneFile(
        fileName = state.fileName,
        uri = state.uri,
        sizeBytes = state.receivedBytes,
        mimeType = state.mimeType,
        folderLabel = state.folderLabel
      )
    }

  fun abortAllIncoming(context: Context) = synchronized(incomingLock) {
    val resolver = context.contentResolver
    for (transferId in incomingTransfers.keys.toList()) {
      val state = incomingTransfers.remove(transferId) ?: continue
      runCatching { state.outputStream.close() }
      runCatching { resolver.delete(state.uri, null, null) }
    }
  }

  fun inspectOutgoingUri(context: Context, uri: Uri): OutgoingShareFile? {
    val resolver = context.contentResolver
    var displayName: String? = null
    var sizeBytes = -1L

    runCatching {
      resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cursor ->
        if (cursor.moveToFirst()) {
          val nameIndex = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
          if (nameIndex >= 0 && !cursor.isNull(nameIndex)) {
            displayName = cursor.getString(nameIndex)
          }
          val sizeIndex = cursor.getColumnIndex(OpenableColumns.SIZE)
          if (sizeIndex >= 0 && !cursor.isNull(sizeIndex)) {
            sizeBytes = cursor.getLong(sizeIndex)
          }
        }
      }
    }

    if (sizeBytes < 0) {
      sizeBytes = runCatching {
        resolver.openAssetFileDescriptor(uri, "r")?.use { it.length } ?: -1L
      }.getOrDefault(-1L)
    }
    if (sizeBytes < 0) {
      sizeBytes = runCatching {
        resolver.openInputStream(uri)?.use { computeStreamLength(it) } ?: -1L
      }.getOrDefault(-1L)
    }

    val safeName = sanitizeFileName(displayName ?: uri.lastPathSegment)
    val rawMime = runCatching { resolver.getType(uri) }.getOrNull().orEmpty()
    val mime = resolveMimeType(safeName, rawMime)
    return OutgoingShareFile(
      uri = uri,
      displayName = safeName,
      sizeBytes = sizeBytes.coerceAtLeast(0L),
      mimeType = mime
    )
  }

  private fun computeStreamLength(stream: InputStream): Long {
    val buffer = ByteArray(16 * 1024)
    var total = 0L
    while (true) {
      val read = stream.read(buffer)
      if (read <= 0) break
      total += read
    }
    return total
  }

  private fun insertMediaStoreEntry(context: Context, fileName: String, mime: String): Pair<Uri, String>? {
    val resolver = context.contentResolver
    val candidates = mutableListOf<Triple<Uri, String, String>>()
    if (mime.startsWith("image/", ignoreCase = true)) {
      candidates.add(Triple(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, "${Environment.DIRECTORY_PICTURES}/AShare", "Pictures/AShare"))
    } else if (mime.startsWith("video/", ignoreCase = true)) {
      candidates.add(Triple(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, "${Environment.DIRECTORY_MOVIES}/AShare", "Movies/AShare"))
    }
    candidates.add(Triple(MediaStore.Downloads.EXTERNAL_CONTENT_URI, "${Environment.DIRECTORY_DOWNLOADS}/AShare", "Downloads/AShare"))

    for ((collection, relativePath, label) in candidates) {
      val values = ContentValues().apply {
        put(MediaStore.MediaColumns.DISPLAY_NAME, fileName)
        put(MediaStore.MediaColumns.MIME_TYPE, mime)
        put(MediaStore.MediaColumns.RELATIVE_PATH, relativePath)
        put(MediaStore.MediaColumns.IS_PENDING, 1)
      }
      val uri = runCatching { resolver.insert(collection, values) }.getOrNull()
      if (uri != null) {
        return uri to label
      }
    }
    return null
  }

  companion object {
    private const val MAX_CONCURRENT_INCOMING = 16

    fun sanitizeFileName(raw: String?): String {
      if (raw.isNullOrBlank()) return "shared-file.bin"
      val leaf = raw.substringAfterLast('/').substringAfterLast('\\')
      val builder = StringBuilder(leaf.length)
      for (ch in leaf) {
        val invalid = ch.code < 32 || ch in charArrayOf('<', '>', ':', '"', '/', '\\', '|', '?', '*')
        builder.append(if (invalid) '_' else ch)
      }
      var sanitized = builder.toString().trim().trimEnd('.')
      if (sanitized.isEmpty() || sanitized == "." || sanitized == "..") {
        return "shared-file.bin"
      }
      if (sanitized.length > 140) {
        val dot = sanitized.lastIndexOf('.')
        sanitized = if (dot > 0 && sanitized.length - dot <= 20) {
          val ext = sanitized.substring(dot)
          val stem = sanitized.substring(0, (140 - ext.length).coerceAtLeast(1)).trimEnd('.')
          (if (stem.isEmpty()) "file" else stem) + ext
        } else {
          sanitized.take(140)
        }
      }
      return sanitized
    }

    fun resolveMimeType(fileName: String, rawMime: String): String {
      if (rawMime.isNotBlank() && rawMime != "*/*" && !rawMime.equals("application/octet-stream", ignoreCase = true)) {
        return rawMime
      }
      val ext = fileName.substringAfterLast('.', "").lowercase()
      val mapped = if (ext.isNotEmpty()) MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext) else null
      return mapped ?: "application/octet-stream"
    }

    fun formatBytes(bytes: Long): String {
      if (bytes < 1024L) return "$bytes B"
      if (bytes < 1024L * 1024L) return String.format("%.1f KB", bytes / 1024.0)
      if (bytes < 1024L * 1024L * 1024L) return String.format("%.1f MB", bytes / (1024.0 * 1024.0))
      return String.format("%.2f GB", bytes / (1024.0 * 1024.0 * 1024.0))
    }
  }
}
