package com.xconflictionx.xreponotes.data

import android.content.Context
import org.json.JSONArray

class TabStore(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences("xreponotes_tabs", Context.MODE_PRIVATE)

    fun getCustomTabs(scope: String): List<String> {
        val key = keyForScope(scope)
        val raw = prefs.getString(key, null) ?: return emptyList()
        return try {
            val array = JSONArray(raw)
            (0 until array.length()).map { array.getString(it) }.distinct()
        } catch (_: Exception) {
            emptyList()
        }
    }

    fun saveCustomTabs(scope: String, tabs: List<String>) {
        val key = keyForScope(scope)
        val array = JSONArray().apply { tabs.distinct().forEach { put(it) } }
        prefs.edit().putString(key, array.toString()).apply()
    }

    fun addCustomTab(scope: String, name: String): Boolean {
        val trimmed = name.trim()
        if (trimmed.isEmpty() || trimmed.equals("General", ignoreCase = true) || trimmed.equals("All notes", ignoreCase = true)) {
            return false
        }
        val current = getCustomTabs(scope).toMutableList()
        if (current.any { it.equals(trimmed, ignoreCase = true) }) {
            return false
        }
        current.add(trimmed)
        saveCustomTabs(scope, current)
        return true
    }

    fun renameCustomTab(scope: String, oldName: String, newName: String): Boolean {
        val trimmedNew = newName.trim()
        if (trimmedNew.isEmpty() || trimmedNew.equals("General", ignoreCase = true) || trimmedNew.equals("All notes", ignoreCase = true)) {
            return false
        }
        val current = getCustomTabs(scope).toMutableList()
        val index = current.indexOfFirst { it.equals(oldName, ignoreCase = true) }
        if (index < 0) return false
        current[index] = trimmedNew
        saveCustomTabs(scope, current)
        return true
    }

    fun deleteCustomTab(scope: String, name: String) {
        val current = getCustomTabs(scope).toMutableList()
        current.removeAll { it.equals(name, ignoreCase = true) }
        saveCustomTabs(scope, current)
    }

    fun moveCustomTab(scope: String, fromIndex: Int, toIndex: Int): List<String> {
        val current = getCustomTabs(scope).toMutableList()
        if (fromIndex < 0 || fromIndex >= current.size || toIndex < 0 || toIndex >= current.size || fromIndex == toIndex) {
            return current
        }
        val item = current.removeAt(fromIndex)
        current.add(toIndex, item)
        saveCustomTabs(scope, current)
        return current
    }

    private fun keyForScope(scope: String): String = when {
        isWorkRepoPath(scope) -> "work_tabs"
        isProjectsRepoPath(scope) -> "projects_tabs"
        else -> "personal_tabs"
    }
}
