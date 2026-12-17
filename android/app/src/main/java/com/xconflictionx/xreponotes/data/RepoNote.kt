package com.xconflictionx.xreponotes.data

import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID

const val PERSONAL_NOTEBOOK_REPO_PATH = ""
const val PROJECTS_NOTEBOOK_REPO_PATH = "Projects Notebook"
const val WORK_NOTEBOOK_REPO_PATH = "Work Notebook"
const val VAULT_PERSONAL_REPO_PATH = "Vault - Personal"
const val VAULT_PROJECTS_REPO_PATH = "Vault - Projects"
const val VAULT_WORK_REPO_PATH = "Vault - Work"
const val VAULT_LOCKED_REPO_PATH = "Vault - Locked Vault"

const val WORK_TAB_PREFIX = "$WORK_NOTEBOOK_REPO_PATH::"
const val VAULT_PERSONAL_PREFIX = "$VAULT_PERSONAL_REPO_PATH::"
const val VAULT_PROJECTS_PREFIX = "$VAULT_PROJECTS_REPO_PATH::"
const val VAULT_WORK_PREFIX = "$VAULT_WORK_REPO_PATH::"
const val VAULT_LOCKED_PREFIX = "$VAULT_LOCKED_REPO_PATH::"

fun isPersonalRepoPath(rawPath: String): Boolean {
    val trimmed = rawPath.trim()
    return trimmed.isEmpty() ||
        trimmed.equals(PERSONAL_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        trimmed.equals("General", ignoreCase = true) ||
        (!isSpecialScopeRepoPath(trimmed) && !trimmed.contains('\\') && !trimmed.contains('/'))
}

fun isProjectsRepoPath(rawPath: String): Boolean {
    val trimmed = rawPath.trim()
    return trimmed.equals(PROJECTS_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        (trimmed.isNotEmpty() && !isSpecialScopeRepoPath(trimmed) && (trimmed.contains('\\') || trimmed.contains('/')))
}

fun isWorkRepoPath(rawPath: String): Boolean {
    val trimmed = rawPath.trim()
    return trimmed.equals(WORK_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        trimmed.equals("work", ignoreCase = true) ||
        trimmed.startsWith(WORK_TAB_PREFIX, ignoreCase = true)
}

fun isVaultPersonalRepoPath(rawPath: String): Boolean =
    rawPath.trim().equals(VAULT_PERSONAL_REPO_PATH, ignoreCase = true) ||
        rawPath.trim().startsWith(VAULT_PERSONAL_PREFIX, ignoreCase = true)

fun isVaultProjectsRepoPath(rawPath: String): Boolean =
    rawPath.trim().equals(VAULT_PROJECTS_REPO_PATH, ignoreCase = true) ||
        rawPath.trim().startsWith(VAULT_PROJECTS_PREFIX, ignoreCase = true)

fun isVaultWorkRepoPath(rawPath: String): Boolean =
    rawPath.trim().equals(VAULT_WORK_REPO_PATH, ignoreCase = true) ||
        rawPath.trim().startsWith(VAULT_WORK_PREFIX, ignoreCase = true)

fun isVaultLockedRepoPath(rawPath: String): Boolean =
    rawPath.trim().equals(VAULT_LOCKED_REPO_PATH, ignoreCase = true) ||
        rawPath.trim().startsWith(VAULT_LOCKED_PREFIX, ignoreCase = true)

fun isVaultRepoPath(rawPath: String): Boolean =
    isVaultPersonalRepoPath(rawPath) || isVaultProjectsRepoPath(rawPath) || isVaultWorkRepoPath(rawPath) || isVaultLockedRepoPath(rawPath)

fun isSpecialScopeRepoPath(rawPath: String): Boolean =
    rawPath.trim().equals(PERSONAL_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        rawPath.trim().equals(PROJECTS_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        isWorkRepoPath(rawPath) ||
        isVaultPersonalRepoPath(rawPath) ||
        isVaultProjectsRepoPath(rawPath) ||
        isVaultWorkRepoPath(rawPath) ||
        isVaultLockedRepoPath(rawPath)

fun unwrapRepoPath(rawPath: String): String {
    val trimmed = rawPath.trim()
    if (trimmed.isEmpty()) return ""
    if (trimmed.startsWith(VAULT_PERSONAL_PREFIX, ignoreCase = true)) {
        return trimmed.substring(VAULT_PERSONAL_PREFIX.length)
    }
    if (trimmed.equals(VAULT_PERSONAL_REPO_PATH, ignoreCase = true)) return ""

    if (trimmed.startsWith(VAULT_PROJECTS_PREFIX, ignoreCase = true)) {
        return trimmed.substring(VAULT_PROJECTS_PREFIX.length)
    }
    if (trimmed.equals(VAULT_PROJECTS_REPO_PATH, ignoreCase = true)) return ""

    if (trimmed.startsWith(VAULT_WORK_PREFIX, ignoreCase = true)) {
        return trimmed.substring(VAULT_WORK_PREFIX.length)
    }
    if (trimmed.equals(VAULT_WORK_REPO_PATH, ignoreCase = true)) return WORK_NOTEBOOK_REPO_PATH

    if (trimmed.startsWith(VAULT_LOCKED_PREFIX, ignoreCase = true)) {
        return trimmed.substring(VAULT_LOCKED_PREFIX.length)
    }
    if (trimmed.equals(VAULT_LOCKED_REPO_PATH, ignoreCase = true)) return ""

    if (trimmed.startsWith(WORK_TAB_PREFIX, ignoreCase = true)) {
        return trimmed.substring(WORK_TAB_PREFIX.length).trim()
    }
    if (trimmed.equals(WORK_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        trimmed.equals("work", ignoreCase = true)
    ) return ""

    return trimmed
}

fun encodePersonalTabRepoPath(tabName: String): String {
    val trimmed = tabName.trim()
    return if (trimmed.isEmpty() || trimmed.equals("General", ignoreCase = true)) "" else trimmed
}

fun encodeWorkTabRepoPath(tabName: String): String {
    val trimmed = tabName.trim()
    if (trimmed.startsWith(WORK_TAB_PREFIX, ignoreCase = true)) {
        val inner = trimmed.substring(WORK_TAB_PREFIX.length).trim()
        return if (inner.isEmpty() || inner.equals("General", ignoreCase = true)) WORK_NOTEBOOK_REPO_PATH else "$WORK_TAB_PREFIX$inner"
    }
    return if (trimmed.isEmpty() ||
        trimmed.equals("General", ignoreCase = true) ||
        trimmed.equals(WORK_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        trimmed.equals("work", ignoreCase = true)
    ) {
        WORK_NOTEBOOK_REPO_PATH
    } else {
        "$WORK_TAB_PREFIX$trimmed"
    }
}

fun workTabLabel(rawPath: String): String {
    val trimmed = rawPath.trim()
    if (trimmed.isEmpty() ||
        trimmed.equals(WORK_NOTEBOOK_REPO_PATH, ignoreCase = true) ||
        trimmed.equals("work", ignoreCase = true) ||
        trimmed.equals("General", ignoreCase = true)
    ) {
        return "General"
    }
    if (trimmed.startsWith(WORK_TAB_PREFIX, ignoreCase = true)) {
        return trimmed.substring(WORK_TAB_PREFIX.length).trim().ifBlank { "General" }
    }
    return trimmed
}

fun encodeVaultRepoPath(vaultScope: String, originalRepoPath: String): String {
    val unwrapped = unwrapRepoPath(originalRepoPath)
    return when {
        vaultScope.equals(VAULT_WORK_REPO_PATH, ignoreCase = true) || vaultScope.equals("Work", ignoreCase = true) -> VAULT_WORK_REPO_PATH
        vaultScope.equals(VAULT_PROJECTS_REPO_PATH, ignoreCase = true) || vaultScope.equals("Projects", ignoreCase = true) -> {
            if (unwrapped.isBlank() || isSpecialScopeRepoPath(unwrapped)) VAULT_PROJECTS_REPO_PATH
            else "$VAULT_PROJECTS_PREFIX$unwrapped"
        }
        else -> VAULT_PERSONAL_REPO_PATH
    }
}

fun restoreRepoPathFromVault(targetScope: String, vaultRepoPath: String): String {
    val unwrapped = unwrapRepoPath(vaultRepoPath)
    return when {
        targetScope.equals(WORK_NOTEBOOK_REPO_PATH, ignoreCase = true) || targetScope.equals("Work Notebook", ignoreCase = true) -> {
            if (unwrapped.isBlank()) WORK_NOTEBOOK_REPO_PATH else unwrapped
        }
        targetScope.equals(PROJECTS_NOTEBOOK_REPO_PATH, ignoreCase = true) || targetScope.equals("Projects Notebook", ignoreCase = true) -> {
            if (unwrapped.isBlank()) PROJECTS_NOTEBOOK_REPO_PATH else unwrapped
        }
        else -> ""
    }
}

/**
 * Converts Windows paths (including URL-encoded paths from older sync records)
 * into a short project label for the notebook UI.
 */
fun projectLabel(rawPath: String): String {
    if (isWorkRepoPath(rawPath)) {
        return workTabLabel(rawPath)
    }
    if (rawPath.trim().equals(PROJECTS_NOTEBOOK_REPO_PATH, ignoreCase = true)) {
        return "General"
    }
    if (isVaultPersonalRepoPath(rawPath)) {
        return "Personal"
    }
    if (isVaultProjectsRepoPath(rawPath)) {
        return "Projects"
    }
    if (isVaultWorkRepoPath(rawPath)) {
        return "Work"
    }
    var decoded = rawPath.trim()
    repeat(3) {
        val next = android.net.Uri.decode(decoded)
        if (next != decoded) decoded = next
    }
    val normalized = decoded.replace("\\", "/").trimEnd('/')
    val leaf = normalized.substringAfterLast('/')
    return leaf.substringAfterLast(':').ifBlank { "General" }
}

data class RepoNote(
    val id: Long = 0L,
    val pcId: Long = 0L,
    val clientId: String = "local:" + UUID.randomUUID().toString(),
    val repoPath: String = "",
    val title: String = "",
    val body: String = "",
    val createdUtc: String = getCurrentIsoUtcString(),
    val updatedUtc: String = getCurrentIsoUtcString(),
    val lastSyncedBody: String = "",
    val isDirty: Boolean = false,
    val isDeleted: Boolean = false
) {
    val displayTitle: String
        get() = when {
            title.isNotBlank() -> title
            body.isNotBlank() -> body.lines().firstOrNull { it.isNotBlank() }?.take(35) ?: "Untitled Note"
            else -> "Untitled Note"
        }

    val formattedDate: String
        get() {
            return try {
                val sdf = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.US)
                sdf.timeZone = TimeZone.getTimeZone("UTC")
                val date = sdf.parse(updatedUtc) ?: Date()
                val outSdf = SimpleDateFormat("MMM d, h:mm a", Locale.getDefault())
                outSdf.format(date)
            } catch (e: Exception) {
                updatedUtc
            }
        }

    companion object {
        fun getCurrentIsoUtcString(): String {
            val sdf = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US)
            sdf.timeZone = TimeZone.getTimeZone("UTC")
            return sdf.format(Date())
        }
    }
}
