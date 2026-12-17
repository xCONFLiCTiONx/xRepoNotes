package com.xconflictionx.xreponotes.util

import android.content.Context
import com.xconflictionx.xreponotes.data.NotesDatabaseHelper
import com.xconflictionx.xreponotes.data.PROJECTS_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.RepoNote
import com.xconflictionx.xreponotes.data.isPersonalRepoPath
import com.xconflictionx.xreponotes.data.isProjectsRepoPath
import com.xconflictionx.xreponotes.data.isVaultPersonalRepoPath
import com.xconflictionx.xreponotes.data.isVaultProjectsRepoPath
import com.xconflictionx.xreponotes.data.isVaultWorkRepoPath
import com.xconflictionx.xreponotes.data.isVaultLockedRepoPath
import com.xconflictionx.xreponotes.data.isWorkRepoPath
import com.xconflictionx.xreponotes.data.projectLabel
import com.xconflictionx.xreponotes.data.unwrapRepoPath
import com.xconflictionx.xreponotes.data.workTabLabel
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedReader
import java.io.IOException
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.TimeZone
import kotlin.math.max

sealed class SyncResult {
    data class Success(
        val count: Int,
        val conflicts: Int,
        val message: String,
        val hasChanges: Boolean = true
    ) : SyncResult()
    data object Deferred : SyncResult()
    data class Failure(val errorMessage: String) : SyncResult()
}

object NotesSyncEngine {
    const val DEFAULT_SERVER_URL = ""
    const val PREF_KEY_SERVER_URL = "xreponotes_server_url"
    const val PREF_KEY_RECYCLE_BIN_RETENTION_DAYS = "recycle_bin_retention_days"
    const val DEFAULT_RECYCLE_BIN_RETENTION_DAYS = 365

    data class ServerRepository(val path: String, val name: String)

    data class RecycleBinNote(
        val id: Long,
        val repoPath: String,
        val title: String,
        val body: String,
        val createdUtc: String,
        val updatedUtc: String,
        val deletedUtc: String
    ) {
        val displayTitle: String
            get() = when {
                title.isNotBlank() -> title
                body.isNotBlank() -> body.lines().firstOrNull { it.isNotBlank() }?.trim()?.take(45) ?: "Untitled Note"
                else -> "Untitled Note"
            }

        val sourceLabel: String
            get() = when {
                isVaultPersonalRepoPath(repoPath) -> "Vault · Personal"
                isVaultProjectsRepoPath(repoPath) -> {
                    val sub = unwrapRepoPath(repoPath)
                    if (sub.isBlank()) "Vault · Projects" else "Vault · ${projectLabel(sub)}"
                }
                isVaultWorkRepoPath(repoPath) -> "Vault · Work"
                isVaultLockedRepoPath(repoPath) -> "Vault · Locked Vault"
                isWorkRepoPath(repoPath) -> {
                    val tab = workTabLabel(repoPath)
                    if (tab.equals("General", true)) "Work Notebook" else "Work · $tab"
                }
                isProjectsRepoPath(repoPath) -> {
                    val unwrapped = unwrapRepoPath(repoPath)
                    if (unwrapped.isBlank() || unwrapped.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)) "Projects · General"
                    else "Projects · ${projectLabel(unwrapped)}"
                }
                isPersonalRepoPath(repoPath) -> {
                    val tab = if (repoPath.isBlank() || repoPath.equals("General", true)) "" else projectLabel(repoPath)
                    if (tab.isBlank()) "Personal Notebook" else "Personal · $tab"
                }
                else -> "Personal Notebook"
            }

        val formattedDeletedDate: String
            get() = try {
                val cleaned = deletedUtc.substringBefore('.').substringBefore('+').substringBefore('Z')
                val sdf = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.US)
                sdf.timeZone = TimeZone.getTimeZone("UTC")
                val date = sdf.parse(cleaned)
                if (date != null) {
                    SimpleDateFormat("MMM d, yyyy · h:mm a", Locale.getDefault()).format(date)
                } else {
                    deletedUtc
                }
            } catch (_: Exception) {
                deletedUtc
            }
    }

    data class RecycleBinPage(
        val notes: List<RecycleBinNote>,
        val totalCount: Int,
        val retentionDays: Int,
        val hasMore: Boolean,
        val olderCount: Int,
        val nextBeforeUtc: String?,
        val nextBeforeId: Long?
    )

    private fun resolveCredentials(
        context: Context,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): Pair<String, String> {
        val prefs = context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
        val legacyPrefs = context.getSharedPreferences("xtexteditor_prefs", Context.MODE_PRIVATE)
        val serverUrl = (serverUrlInput
            ?: prefs.getString(PREF_KEY_SERVER_URL, legacyPrefs.getString(PREF_KEY_SERVER_URL, DEFAULT_SERVER_URL))
            ?: DEFAULT_SERVER_URL).trim().trimEnd('/')
        val apiKey = (apiKeyInput ?: ApiKeyStore.read(context)).orEmpty().trim()
        return serverUrl to apiKey
    }

    suspend fun getServerSettings(
        context: Context,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): Int = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank() || apiKey.isBlank()) {
            val prefs = context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
            return@withContext prefs.getInt(PREF_KEY_RECYCLE_BIN_RETENTION_DAYS, DEFAULT_RECYCLE_BIN_RETENTION_DAYS)
        }
        val obj = JSONObject(request("$serverUrl/api/settings", "GET", apiKey))
        val days = max(0, obj.optInt("recycleBinRetentionDays", DEFAULT_RECYCLE_BIN_RETENTION_DAYS))
        context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
            .edit().putInt(PREF_KEY_RECYCLE_BIN_RETENTION_DAYS, days).apply()
        days
    }

    suspend fun updateServerSettings(
        context: Context,
        retentionDays: Int,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): Int = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank()) throw IllegalStateException("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) throw IllegalStateException("Enter your xRepoNotes API key in Settings.")
        val clamped = retentionDays.coerceIn(0, 36500)
        val payload = JSONObject().put("recycleBinRetentionDays", clamped)
        val obj = JSONObject(request("$serverUrl/api/settings", "PUT", apiKey, payload))
        val saved = max(0, obj.optInt("recycleBinRetentionDays", clamped))
        context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
            .edit().putInt(PREF_KEY_RECYCLE_BIN_RETENTION_DAYS, saved).apply()
        saved
    }

    suspend fun getRecycleBinPage(
        context: Context,
        windowDays: Int = 30,
        beforeUtc: String? = null,
        beforeId: Long? = null,
        limit: Int = 100,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): RecycleBinPage = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank()) throw IllegalStateException("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) throw IllegalStateException("Enter your xRepoNotes API key in Settings.")

        val params = mutableListOf(
            "windowDays=${windowDays.coerceIn(1, 3650)}",
            "limit=${limit.coerceIn(1, 500)}"
        )
        if (!beforeUtc.isNullOrBlank()) {
            params += "beforeUtc=${URLEncoder.encode(beforeUtc, Charsets.UTF_8.name())}"
        }
        if (beforeId != null && beforeId > 0L) {
            params += "beforeId=$beforeId"
        }
        val obj = JSONObject(request("$serverUrl/api/recycle-bin?${params.joinToString("&")}", "GET", apiKey))
        val arr = obj.optJSONArray("notes") ?: JSONArray()
        val notes = (0 until arr.length()).map { i ->
            val n = arr.getJSONObject(i)
            RecycleBinNote(
                id = n.getLong("id"),
                repoPath = n.optString("repoPath", ""),
                title = n.optString("title", ""),
                body = n.optString("body", ""),
                createdUtc = n.optString("createdUtc", ""),
                updatedUtc = n.optString("updatedUtc", ""),
                deletedUtc = n.optString("deletedUtc", "")
            )
        }
        val retentionDays = max(0, obj.optInt("retentionDays", DEFAULT_RECYCLE_BIN_RETENTION_DAYS))
        context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
            .edit().putInt(PREF_KEY_RECYCLE_BIN_RETENTION_DAYS, retentionDays).apply()

        val nextBeforeUtc = if (obj.isNull("nextBeforeUtc")) null else obj.optString("nextBeforeUtc", "").ifBlank { null }
        val nextBeforeId = if (obj.isNull("nextBeforeId")) null else obj.optLong("nextBeforeId", 0L).takeIf { it > 0L }

        RecycleBinPage(
            notes = notes,
            totalCount = obj.optInt("totalCount", notes.size),
            retentionDays = retentionDays,
            hasMore = obj.optBoolean("hasMore", false),
            olderCount = obj.optInt("olderCount", 0),
            nextBeforeUtc = nextBeforeUtc,
            nextBeforeId = nextBeforeId
        )
    }

    suspend fun restoreRecycleBinNote(
        context: Context,
        id: Long,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ) = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank()) throw IllegalStateException("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) throw IllegalStateException("Enter your xRepoNotes API key in Settings.")
        request("$serverUrl/api/recycle-bin/$id/restore", "POST", apiKey, JSONObject())
    }

    suspend fun permanentlyDeleteRecycleBinNote(
        context: Context,
        id: Long,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ) = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank()) throw IllegalStateException("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) throw IllegalStateException("Enter your xRepoNotes API key in Settings.")
        request("$serverUrl/api/recycle-bin/$id", "DELETE", apiKey, allowNotFound = true)
    }

    suspend fun emptyRecycleBin(
        context: Context,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): Int = withContext(Dispatchers.IO) {
        val (serverUrl, apiKey) = resolveCredentials(context, serverUrlInput, apiKeyInput)
        if (serverUrl.isBlank()) throw IllegalStateException("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) throw IllegalStateException("Enter your xRepoNotes API key in Settings.")
        val obj = JSONObject(request("$serverUrl/api/recycle-bin", "DELETE", apiKey))
        obj.optInt("purged", 0)
    }

    fun getCachedRepositories(context: Context): List<ServerRepository> {
        val prefs = context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
        val raw = prefs.getString("cached_server_repositories", null) ?: return emptyList()
        return try {
            val array = JSONArray(raw)
            (0 until array.length()).mapNotNull { i ->
                val item = array.optJSONObject(i) ?: return@mapNotNull null
                val path = item.optString("path", "").trim()
                val name = item.optString("name", "").trim()
                if (path.isNotBlank()) ServerRepository(path, name.ifBlank { projectLabel(path) }) else null
            }
        } catch (_: Exception) {
            emptyList()
        }
    }

    suspend fun getRepositories(
        serverUrlInput: String? = null,
        apiKeyInput: String? = null,
        context: Context
    ): List<ServerRepository> = withContext(Dispatchers.IO) {
        val prefs = context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
        val legacyPrefs = context.getSharedPreferences("xtexteditor_prefs", Context.MODE_PRIVATE)
        val serverUrl = (serverUrlInput ?: prefs.getString(PREF_KEY_SERVER_URL, legacyPrefs.getString(PREF_KEY_SERVER_URL, DEFAULT_SERVER_URL)) ?: DEFAULT_SERVER_URL).trim().trimEnd('/')
        val apiKey = (apiKeyInput ?: ApiKeyStore.read(context)).orEmpty().trim()
        if (serverUrl.isBlank() || apiKey.isBlank()) return@withContext emptyList()
        val rawJson = request("$serverUrl/api/repositories", "GET", apiKey)
        val array = JSONArray(rawJson)
        val repos = (0 until array.length()).map { i ->
            val item = array.getJSONObject(i)
            val path = item.optString("path", "").trim()
            val name = item.optString("name", "").trim()
            ServerRepository(path, name.ifBlank { projectLabel(path) })
        }.filter { it.path.isNotBlank() }
        if (repos.isNotEmpty()) {
            prefs.edit().putString("cached_server_repositories", rawJson).apply()
        }
        repos
    }

    private data class ServerNote(
        val id: Long,
        val clientId: String,
        val repoPath: String,
        val title: String,
        val body: String,
        val createdUtc: String,
        val updatedUtc: String
    )

    suspend fun syncNotes(
        context: Context,
        serverUrlInput: String? = null,
        apiKeyInput: String? = null
    ): SyncResult = withContext(Dispatchers.IO) {
        val prefs = context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE)
        val legacyPrefs = context.getSharedPreferences("xtexteditor_prefs", Context.MODE_PRIVATE)
        val serverUrl = (serverUrlInput
            ?: prefs.getString(PREF_KEY_SERVER_URL, legacyPrefs.getString(PREF_KEY_SERVER_URL, DEFAULT_SERVER_URL))
            ?: DEFAULT_SERVER_URL).trim().trimEnd('/')
        val apiKey = (apiKeyInput ?: ApiKeyStore.read(context)).orEmpty().trim()

        if (serverUrl.isBlank()) return@withContext SyncResult.Failure("Enter the xRepoNotes server URL in Settings.")
        if (apiKey.isBlank()) return@withContext SyncResult.Failure("Enter your xRepoNotes API key in Settings.")

        try {
            NoteImageStore.uploadPendingImages(context, serverUrl, apiKey)
            val database = NotesDatabaseHelper(context)
            val localNotes = database.getAllNotes(includeDeleted = true)
            var remoteNotes = getRemoteNotes(serverUrl, apiKey)
            val deletedNotes = localNotes.filter { it.isDeleted }
            for (deleted in deletedNotes) {
                val remote = remoteNotes.firstOrNull { it.id == deleted.pcId && deleted.pcId > 0L }
                    ?: remoteNotes.firstOrNull { it.clientId == deleted.clientId }
                if (remote != null) {
                    val changedRemotely = if (deleted.isDirty) {
                        remote.body != deleted.lastSyncedBody
                    } else {
                        remote.updatedUtc != deleted.updatedUtc
                    }
                    if (deleted.pcId > 0L && changedRemotely)
                        throw HttpStatusException(409, "A note changed on the Server after deletion was queued. The local deletion is retained for review.")
                    deleteRemoteNote(serverUrl, apiKey, remote)
                }
                database.purgeNote(deleted.id)
            }
            val activeLocalNotes = localNotes.filterNot { it.isDeleted }
            if (remoteNotes.isEmpty() && activeLocalNotes.any { it.pcId > 0L })
                throw IOException("The Server database returned no notes even though this device has previously synced notes. Local data was kept; refusing to upload or replace it automatically.")
            if (deletedNotes.isNotEmpty()) {
                remoteNotes = getRemoteNotes(serverUrl, apiKey)
            }
            val matchedLocalIds = mutableSetOf<Long>()
            var conflictCount = 0

            // Reconcile each server record with its matching local copy.
            for (remote in remoteNotes) {
                val local = activeLocalNotes.firstOrNull { it.pcId == remote.id && remote.id > 0L }
                    ?: activeLocalNotes.firstOrNull { it.clientId == remote.clientId && remote.clientId.isNotBlank() }
                if (local != null) matchedLocalIds.add(local.id)

                val baseBody = local?.let {
                    if (it.pcId == 0L) remote.body else it.lastSyncedBody.ifEmpty { it.body }
                } ?: remote.body
                val mergedBody = if (local != null && local.isDirty) {
                    if (local.body != remote.body && remote.body != baseBody && local.body != baseBody) conflictCount++
                    mergeContent(baseBody, remote.body, local.body)
                } else {
                    remote.body
                }
                val title = if (local != null && local.isDirty) local.title else remote.title
                val repoPath = if (local != null && local.isDirty) local.repoPath else remote.repoPath

                val savedRemote = if (
                    local != null && local.isDirty &&
                    (mergedBody != remote.body || title != remote.title || repoPath != remote.repoPath)
                ) {
                    updateRemoteNote(serverUrl, apiKey, remote, title, repoPath, mergedBody)
                } else {
                    remote
                }

                val synced = RepoNote(
                    id = local?.id ?: 0L,
                    pcId = savedRemote.id,
                    clientId = savedRemote.clientId.ifBlank { local?.clientId ?: "legacy:" + savedRemote.id },
                    repoPath = savedRemote.repoPath,
                    title = savedRemote.title,
                    body = savedRemote.body,
                    createdUtc = savedRemote.createdUtc,
                    updatedUtc = savedRemote.updatedUtc,
                    lastSyncedBody = savedRemote.body,
                    isDirty = false
                )
                if (local != null) {
                    val changedLocally = local.pcId != synced.pcId ||
                        local.clientId != synced.clientId ||
                        local.repoPath != synced.repoPath ||
                        local.title != synced.title ||
                        local.body != synced.body ||
                        local.updatedUtc != synced.updatedUtc ||
                        local.lastSyncedBody != synced.lastSyncedBody ||
                        local.isDirty != synced.isDirty
                    if (changedLocally) {
                        database.updateNote(synced.copy(id = local.id))
                    }
                } else {
                    database.insertNote(synced)
                }
            }

            // Upload local-only notes. The server assigns the authoritative ID.
            for (local in activeLocalNotes.filter { it.id !in matchedLocalIds }) {
                if (local.pcId > 0L && !local.isDirty) {
                    database.purgeNote(local.id)
                    continue
                }
                val isBlankPlaceholder = (local.title.isBlank() ||
                    local.title.equals("New page", ignoreCase = true) ||
                    local.title.equals("New note", ignoreCase = true)) && local.body.isBlank()
                if (isBlankPlaceholder) {
                    database.purgeNote(local.id)
                    continue
                }
                val created = createRemoteNote(serverUrl, apiKey, local)
                database.updateNote(
                    local.copy(
                        pcId = created.id,
                        repoPath = created.repoPath,
                        title = created.title,
                        body = created.body,
                        createdUtc = created.createdUtc,
                        updatedUtc = created.updatedUtc,
                        lastSyncedBody = created.body,
                        isDirty = false
                    )
                )
            }

            val total = remoteNotes.size + activeLocalNotes.count { it.id !in matchedLocalIds }
            SyncResult.Success(
                count = total,
                conflicts = conflictCount,
                message = if (conflictCount > 0) {
                    "Synced $total notes; merged $conflictCount conflicting edit(s) with [M]/[D] tags"
                } else {
                    "Synced $total note(s) with the Server database"
                }
            )
        } catch (e: HttpStatusException) {
            val message = when (e.statusCode) {
                401 -> "The xRepoNotes API key was rejected. Check the key in Settings."
                409 -> "A note changed on the server during sync. Sync again to reconcile the latest version."
                else -> "xRepoNotes returned HTTP ${e.statusCode}: ${e.message}"
            }
            SyncResult.Failure(message)
        } catch (e: Exception) {
            SyncResult.Failure("Sync failed: ${e.localizedMessage ?: "Could not connect to xRepoNotes at $serverUrl"}")
        }
    }

    private fun getRemoteNotes(serverUrl: String, apiKey: String): List<ServerNote> {
        val response = request("$serverUrl/api/notes", "GET", apiKey)
        val array = JSONArray(response)
        return (0 until array.length()).map { index -> parseServerNote(array.getJSONObject(index)) }
    }

    private fun createRemoteNote(serverUrl: String, apiKey: String, local: RepoNote): ServerNote {
        val payload = JSONObject().apply {
            put("clientId", local.clientId)
            put("repoPath", local.repoPath)
            put("title", local.title)
            put("body", local.body)
            put("createdUtc", local.createdUtc)
            put("updatedUtc", local.updatedUtc)
        }
        return parseServerNote(JSONObject(request("$serverUrl/api/notes", "POST", apiKey, payload)))
    }

    private fun updateRemoteNote(
        serverUrl: String,
        apiKey: String,
        remote: ServerNote,
        title: String,
        repoPath: String,
        body: String
    ): ServerNote {
        val payload = JSONObject().apply {
            put("clientId", remote.clientId)
            put("repoPath", repoPath)
            put("title", title)
            put("body", body)
            put("createdUtc", remote.createdUtc)
            put("updatedUtc", remote.updatedUtc)
            put("expectedUpdatedUtc", remote.updatedUtc)
        }
        return parseServerNote(JSONObject(request("$serverUrl/api/notes/${remote.id}", "PUT", apiKey, payload)))
    }

    private fun deleteRemoteNote(serverUrl: String, apiKey: String, remote: ServerNote) {
        val expected = java.net.URLEncoder.encode(remote.updatedUtc, Charsets.UTF_8.name())
        request("$serverUrl/api/notes/${remote.id}?expectedUpdatedUtc=$expected", "DELETE", apiKey, allowNotFound = true)
    }

    private fun parseServerNote(obj: JSONObject): ServerNote = ServerNote(
        id = obj.getLong("id"),
        clientId = obj.optString("clientId", ""),
        repoPath = obj.optString("repoPath", ""),
        title = obj.optString("title", ""),
        body = obj.optString("body", ""),
        createdUtc = obj.optString("createdUtc", RepoNote.getCurrentIsoUtcString()),
        updatedUtc = obj.optString("updatedUtc", RepoNote.getCurrentIsoUtcString())
    )

    private fun request(
        targetUrl: String,
        method: String,
        apiKey: String,
        payload: JSONObject? = null,
        allowNotFound: Boolean = false
    ): String {
        val connection = URL(targetUrl).openConnection() as HttpURLConnection
        try {
            connection.requestMethod = method
            connection.connectTimeout = 10000
            connection.readTimeout = 15000
            connection.setRequestProperty("Accept", "application/json")
            connection.setRequestProperty("X-RepoNotes-Key", apiKey)
            if (payload != null) {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                OutputStreamWriter(connection.outputStream, Charsets.UTF_8).use { it.write(payload.toString()) }
            }

            val status = connection.responseCode
            val stream = if (status in 200..299) connection.inputStream else connection.errorStream
            val response = stream?.let {
                BufferedReader(InputStreamReader(it, Charsets.UTF_8)).use { reader -> reader.readText() }
            }.orEmpty()
            if (status !in 200..299 && !(allowNotFound && status == 404)) throw HttpStatusException(status, response)
            return response
        } finally {
            connection.disconnect()
        }
    }

    private class HttpStatusException(val statusCode: Int, message: String) :
        IOException("HTTP $statusCode${if (message.isNotBlank()) ": $message" else ""}")

    fun mergeContent(baseText: String, desktopText: String, mobileText: String): String {
        if (desktopText == mobileText) return mobileText
        if (desktopText == baseText) return mobileText
        if (mobileText == baseText) return desktopText

        val baseLines = baseText.split("\n")
        val desktopLines = desktopText.split("\n")
        val mobileLines = mobileText.split("\n")
        val maxLines = max(desktopLines.size, mobileLines.size)
        val resultLines = mutableListOf<String>()

        for (i in 0 until maxLines) {
            val dLine = desktopLines.getOrNull(i)
            val mLine = mobileLines.getOrNull(i)
            val bLine = baseLines.getOrNull(i)
            when {
                dLine == mLine && dLine != null -> resultLines.add(dLine)
                mLine != null && bLine != null && mLine == bLine && dLine != null -> resultLines.add(dLine)
                dLine != null && bLine != null && dLine == bLine && mLine != null -> resultLines.add(mLine)
                else -> {
                    if (mLine != null) resultLines.add(if (mLine.startsWith("[M]")) mLine else "[M] $mLine")
                    if (dLine != null) resultLines.add(if (dLine.startsWith("[D]")) dLine else "[D] $dLine")
                }
            }
        }
        return resultLines.joinToString("\n")
    }
}
