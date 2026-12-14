package com.xconflictionx.xreponotes.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

/**
 * Projects notes live in their own SQLite database and sync under the "Projects Notebook" repo path.
 */
class ProjectsNotebookStore(context: Context) : SQLiteOpenHelper(
    context.applicationContext,
    "projects_notebook.db",
    null,
    1
) {
    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            "CREATE TABLE projects_notebook (id INTEGER PRIMARY KEY CHECK(id = 1), payload TEXT NOT NULL)"
        )
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    fun load(): Notebook {
        val db = readableDatabase
        db.rawQuery("SELECT payload FROM projects_notebook WHERE id = 1", null).use { cursor ->
            if (cursor.moveToFirst()) {
                return try {
                    JSONObject(cursor.getString(0)).toNotebook().asNormalizedProjects()
                } catch (_: Exception) {
                    Notebook(title = "Projects Notebook").asNormalizedProjects()
                }
            }
        }
        return Notebook(title = "Projects Notebook").asNormalizedProjects().also(::save)
    }

    fun save(notebook: Notebook) {
        val values = ContentValues().apply {
            put("id", 1)
            put("payload", notebook.asNormalizedProjects().toJson().toString())
        }
        writableDatabase.insertWithOnConflict(
            "projects_notebook",
            null,
            values,
            SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    private fun Notebook.asNormalizedProjects(): Notebook {
        val isGeneralSection: (NoteSection) -> Boolean = { sec ->
            sec.id == "projects-general" ||
                sec.repoPath.isBlank() ||
                sec.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true) ||
                sec.title.equals("General", true) ||
                sec.title.equals("Projects Notebook", true)
        }
        val generalPages = sections.filter(isGeneralSection).flatMap { it.pages }.distinctBy { it.id }.ifEmpty { listOf(NotePage()) }
        val generalSection = NoteSection(
            id = "projects-general",
            title = "General",
            repoPath = PROJECTS_NOTEBOOK_REPO_PATH,
            pages = generalPages
        )
        val repoSections = sections.filterNot(isGeneralSection)
        return copy(
            title = "Projects Notebook",
            sections = listOf(generalSection) + repoSections
        )
    }

    private fun Notebook.toJson() = JSONObject().apply {
        put("id", id)
        put("title", "Projects Notebook")
        put("sections", JSONArray().apply { sections.forEach { put(it.toJson()) } })
    }

    private fun NoteSection.toJson() = JSONObject().apply {
        put("id", id)
        put("title", title)
        put("repoPath", repoPath)
        put("pages", JSONArray().apply { pages.forEach { put(it.toJson()) } })
    }

    private fun NotePage.toJson() = JSONObject().apply {
        put("id", id)
        put("clientId", clientId.ifBlank { "projects:$id" })
        put("title", title)
        put("content", content)
        put("updatedAt", updatedAt)
        put("localDbId", localDbId)
        put("pcId", pcId)
        put("lastSyncedContent", lastSyncedContent)
        put("isDirty", isDirty)
    }

    private fun JSONObject.toNotebook(): Notebook {
        val sectionArray = optJSONArray("sections") ?: JSONArray()
        return Notebook(
            id = optString("id").ifBlank { UUID.randomUUID().toString() },
            title = "Projects Notebook",
            sections = (0 until sectionArray.length()).map { sectionArray.getJSONObject(it).toSection() }
                .ifEmpty { listOf(NoteSection(id = "projects-general", title = "General", repoPath = PROJECTS_NOTEBOOK_REPO_PATH)) }
        )
    }

    private fun JSONObject.toSection(): NoteSection {
        val pageArray = optJSONArray("pages") ?: JSONArray()
        return NoteSection(
            id = optString("id").ifBlank { UUID.randomUUID().toString() },
            title = optString("title", "General"),
            repoPath = optString("repoPath", PROJECTS_NOTEBOOK_REPO_PATH),
            pages = (0 until pageArray.length()).map { pageArray.getJSONObject(it).toPage() }
                .ifEmpty { listOf(NotePage()) }
        )
    }

    private fun JSONObject.toPage() = NotePage(
        id = optString("id").ifBlank { UUID.randomUUID().toString() },
        clientId = optString("clientId").ifBlank { "projects:" + optString("id") },
        title = optString("title", "New note"),
        content = optString("content", ""),
        updatedAt = optLong("updatedAt", System.currentTimeMillis()),
        localDbId = optLong("localDbId", 0L),
        pcId = optLong("pcId", 0L),
        lastSyncedContent = optString("lastSyncedContent", ""),
        isDirty = optBoolean("isDirty", true)
    )
}
