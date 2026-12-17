package com.xconflictionx.xreponotes.util

import android.content.Context
import com.xconflictionx.xreponotes.data.NotePage
import com.xconflictionx.xreponotes.data.NoteSection
import com.xconflictionx.xreponotes.data.Notebook
import com.xconflictionx.xreponotes.data.NotebookStore
import com.xconflictionx.xreponotes.data.PERSONAL_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.ProjectsNotebookStore
import com.xconflictionx.xreponotes.data.TabStore
import com.xconflictionx.xreponotes.data.VaultNotebookStore
import com.xconflictionx.xreponotes.data.WorkNotebookStore
import com.xconflictionx.xreponotes.data.NotesDatabaseHelper
import com.xconflictionx.xreponotes.data.PROJECTS_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.RepoNote
import com.xconflictionx.xreponotes.data.VAULT_PERSONAL_REPO_PATH
import com.xconflictionx.xreponotes.data.VAULT_PROJECTS_REPO_PATH
import com.xconflictionx.xreponotes.data.VAULT_WORK_REPO_PATH
import com.xconflictionx.xreponotes.data.VAULT_LOCKED_REPO_PATH
import com.xconflictionx.xreponotes.data.WORK_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.encodePersonalTabRepoPath
import com.xconflictionx.xreponotes.data.encodeWorkTabRepoPath
import com.xconflictionx.xreponotes.data.isPersonalRepoPath
import com.xconflictionx.xreponotes.data.isProjectsRepoPath
import com.xconflictionx.xreponotes.data.isSpecialScopeRepoPath
import com.xconflictionx.xreponotes.data.isVaultPersonalRepoPath
import com.xconflictionx.xreponotes.data.isVaultProjectsRepoPath
import com.xconflictionx.xreponotes.data.isVaultRepoPath
import com.xconflictionx.xreponotes.data.isVaultWorkRepoPath
import com.xconflictionx.xreponotes.data.isVaultLockedRepoPath
import com.xconflictionx.xreponotes.data.isWorkRepoPath
import com.xconflictionx.xreponotes.data.projectLabel
import com.xconflictionx.xreponotes.data.workTabLabel
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.UUID

/**
 * Keeps the Android Personal Notebook, Projects Notebook, Work Notebook, and Vault synced over the shared xRepoNotes records.
 */
object NotebookSyncEngine {
    private val syncMutex = Mutex()
    private val _syncCompletedVersion = MutableStateFlow(0)
    val syncCompletedVersion: StateFlow<Int> = _syncCompletedVersion.asStateFlow()

    /**
     * True while the user is actively creating or editing a note in the UI.
     * Background and auto-syncs defer until editing finishes so in-progress
     * typing is never interrupted or overwritten.
     */
    @Volatile
    var isEditingNote: Boolean = false

    fun stablePageId(clientId: String, pcId: Long = 0L): String {
        val stableId = if (clientId.isNotBlank()) clientId else "server:$pcId"
        return "note-" + UUID.nameUUIDFromBytes(stableId.toByteArray(Charsets.UTF_8)).toString()
    }

    private fun notebooksFingerprint(notebooks: List<Notebook>): String = buildString {
        for (nb in notebooks) {
            append(nb.title).append('|')
            for (sec in nb.sections) {
                append(sec.title).append(':').append(sec.repoPath).append('[')
                for (p in sec.pages) {
                    append(p.id).append('#')
                        .append(p.clientId).append('#')
                        .append(p.pcId).append('#')
                        .append(p.title).append('#')
                        .append(p.content).append('#')
                        .append(p.isDirty).append(';')
                }
                append(']')
            }
            append('\n')
        }
    }

    suspend fun sync(
        context: Context,
        serverUrl: String,
        apiKey: String,
        force: Boolean = false
    ): SyncResult = syncMutex.withLock {
        if (!force && isEditingNote) return@withLock SyncResult.Deferred
        withContext(Dispatchers.IO) {
            val store = NotebookStore(context)
            val savedNotebooks = store.load()
            val legacyWorkNotebook = savedNotebooks.firstOrNull { it.title.equals("Work Notebook", true) }
            val workStore = WorkNotebookStore(context)
            val workNotebook = try {
                workStore.load(legacyWorkNotebook)
            } finally {
                workStore.close()
            }
            val projectsStore = ProjectsNotebookStore(context)
            val projectsNotebook = try {
                projectsStore.load()
            } finally {
                projectsStore.close()
            }
            val vaultStore = VaultNotebookStore(context)
            val vaultNotebook = try {
                vaultStore.load()
            } finally {
                vaultStore.close()
            }
            val personalNotebooks = savedNotebooks.filterNot {
                it.title.equals("Work Notebook", true) || it.title.equals("Projects Notebook", true) || it.title.equals(VaultNotebookStore.VAULT_TITLE, true)
            }
            val personal = personalNotebooks.firstOrNull() ?: Notebook(title = "Personal Notebook")
            val beforeFingerprint = notebooksFingerprint(listOf(personal, projectsNotebook, workNotebook, vaultNotebook))
            val database = NotesDatabaseHelper(context)
            val catalog = try {
                NotesSyncEngine.getRepositories(serverUrl, apiKey, context)
            } catch (_: Exception) {
                emptyList()
            }
            val catalogByName = catalog.associateBy { it.name.trim().lowercase() }
            val catalogByPath = catalog.associateBy { it.path.trim().lowercase() }

            // Preserve Personal Notebook custom tab sections (do not map Personal tabs to Git repo catalog).
            val normalizedSections = personalNotebooks.flatMap { it.sections }
                .filterNot { isWorkRepoPath(it.repoPath) || isProjectsRepoPath(it.repoPath) || isVaultRepoPath(it.repoPath) || isVaultRepoPath(it.title) }
                .map { section ->
                    val isGeneral = section.id == "general" ||
                        section.title.equals("General", true) ||
                        (section.title.isBlank() && section.repoPath.isBlank())
                    if (isGeneral) {
                        section.copy(id = "general", title = "General", repoPath = "")
                    } else {
                        val tabName = section.title.trim().ifBlank { section.repoPath.trim() }
                        section.copy(title = tabName, repoPath = encodePersonalTabRepoPath(tabName))
                    }
                }

            val normalizedPersonal = personal.copy(
                title = "Personal Notebook",
                sections = normalizedSections.ifEmpty { listOf(NoteSection()) }
            )
            val existingNotes = database.getAllNotes(includeDeleted = true)
            val activeExisting = existingNotes.filterNot { it.isDeleted }

            // Stage Personal Notebook pages into database
            for (section in normalizedPersonal.sections) {
                for (page in section.pages) {
                    val isBlankPlaceholder = (page.title.isBlank() ||
                        page.title.equals("New page", ignoreCase = true) ||
                        page.title.equals("New note", ignoreCase = true)) && page.content.isBlank()
                    if (isBlankPlaceholder && page.pcId == 0L) {
                        if (page.localDbId > 0L) database.purgeNote(page.localDbId)
                        continue
                    }

                    val existing = activeExisting.firstOrNull {
                        page.clientId.isNotBlank() && it.clientId == page.clientId
                    } ?: activeExisting.firstOrNull {
                        page.pcId > 0L && it.pcId == page.pcId
                    } ?: activeExisting.firstOrNull {
                        page.localDbId > 0L && it.id == page.localDbId
                    }

                    val now = RepoNote.getCurrentIsoUtcString()
                    val record = RepoNote(
                        id = existing?.id ?: page.localDbId,
                        pcId = page.pcId.takeIf { it > 0L } ?: existing?.pcId ?: 0L,
                        clientId = page.clientId.ifBlank { existing?.clientId ?: "local:" + page.id },
                        repoPath = section.repoPath,
                        title = page.title,
                        body = page.content,
                        createdUtc = existing?.createdUtc ?: now,
                        updatedUtc = if (page.isDirty) now else existing?.updatedUtc ?: now,
                        lastSyncedBody = page.lastSyncedContent.ifEmpty { existing?.lastSyncedBody ?: "" },
                        isDirty = page.isDirty || existing?.isDirty == true
                    )
                    if (existing != null) database.updateNote(record.copy(id = existing.id))
                    else database.insertNote(record)
                }
            }

            // Stage Projects Notebook pages into database
            for (section in projectsNotebook.sections) {
                for (page in section.pages) {
                    if (page.title == "New note" && page.content.isBlank() &&
                        page.localDbId == 0L && page.pcId == 0L) continue

                    val existing = activeExisting.firstOrNull {
                        page.clientId.isNotBlank() && it.clientId == page.clientId
                    } ?: activeExisting.firstOrNull {
                        page.pcId > 0L && it.pcId == page.pcId
                    } ?: activeExisting.firstOrNull {
                        page.localDbId > 0L && it.id == page.localDbId
                    }

                    val now = RepoNote.getCurrentIsoUtcString()
                    val targetPath = if (section.repoPath.isNotBlank()) section.repoPath else PROJECTS_NOTEBOOK_REPO_PATH
                    val record = RepoNote(
                        id = existing?.id ?: page.localDbId,
                        pcId = page.pcId.takeIf { it > 0L } ?: existing?.pcId ?: 0L,
                        clientId = page.clientId.ifBlank { existing?.clientId ?: "projects:" + page.id },
                        repoPath = targetPath,
                        title = page.title,
                        body = page.content,
                        createdUtc = existing?.createdUtc ?: now,
                        updatedUtc = if (page.isDirty) now else existing?.updatedUtc ?: now,
                        lastSyncedBody = page.lastSyncedContent.ifEmpty { existing?.lastSyncedBody ?: "" },
                        isDirty = page.isDirty || existing?.isDirty == true
                    )
                    if (existing != null) database.updateNote(record.copy(id = existing.id))
                    else database.insertNote(record)
                }
            }

            // Stage Work Notebook pages into database under "Work Notebook" or "Work Notebook::<Tab>"
            for (section in workNotebook.sections) {
                val targetWorkPath = encodeWorkTabRepoPath(
                    if (section.title.equals("General", true)) "" else section.repoPath.ifBlank { section.title }
                )
                for (page in section.pages) {
                    val isBlankPlaceholder = (page.title.isBlank() ||
                        page.title.equals("New page", ignoreCase = true) ||
                        page.title.equals("New note", ignoreCase = true)) && page.content.isBlank()
                    if (isBlankPlaceholder && page.pcId == 0L) {
                        if (page.localDbId > 0L) database.purgeNote(page.localDbId)
                        continue
                    }

                    val existing = activeExisting.firstOrNull {
                        page.clientId.isNotBlank() && it.clientId == page.clientId
                    } ?: activeExisting.firstOrNull {
                        page.pcId > 0L && it.pcId == page.pcId
                    } ?: activeExisting.firstOrNull {
                        page.localDbId > 0L && it.id == page.localDbId
                    }

                    val now = RepoNote.getCurrentIsoUtcString()
                    val record = RepoNote(
                        id = existing?.id ?: page.localDbId,
                        pcId = page.pcId.takeIf { it > 0L } ?: existing?.pcId ?: 0L,
                        clientId = page.clientId.ifBlank { existing?.clientId ?: "work:" + page.id },
                        repoPath = targetWorkPath,
                        title = page.title,
                        body = page.content,
                        createdUtc = existing?.createdUtc ?: now,
                        updatedUtc = if (page.isDirty) now else existing?.updatedUtc ?: now,
                        lastSyncedBody = page.lastSyncedContent.ifEmpty { existing?.lastSyncedBody ?: "" },
                        isDirty = page.isDirty || existing?.isDirty == true
                    )
                    if (existing != null) database.updateNote(record.copy(id = existing.id))
                    else database.insertNote(record)
                }
            }

            // Stage Vault pages into database under "Vault - Personal" / "Vault - Projects" / "Vault - Work" repo paths
            for (section in vaultNotebook.sections) {
                val targetRepoPath = when {
                    section.id == VaultNotebookStore.SECTION_WORK_ID || isVaultWorkRepoPath(section.repoPath) -> VAULT_WORK_REPO_PATH
                    section.id == VaultNotebookStore.SECTION_LOCKED_ID || isVaultLockedRepoPath(section.repoPath) -> VAULT_LOCKED_REPO_PATH
                    section.id == VaultNotebookStore.SECTION_PROJECTS_ID || isVaultProjectsRepoPath(section.repoPath) -> VAULT_PROJECTS_REPO_PATH
                    else -> VAULT_PERSONAL_REPO_PATH
                }
                for (page in section.pages) {
                    val isBlankPlaceholder = (page.title.isBlank() ||
                        page.title.equals("New page", ignoreCase = true) ||
                        page.title.equals("New note", ignoreCase = true)) && page.content.isBlank()
                    if (isBlankPlaceholder && page.pcId == 0L) {
                        if (page.localDbId > 0L) database.purgeNote(page.localDbId)
                        continue
                    }

                    val existing = activeExisting.firstOrNull {
                        page.clientId.isNotBlank() && it.clientId == page.clientId
                    } ?: activeExisting.firstOrNull {
                        page.pcId > 0L && it.pcId == page.pcId
                    } ?: activeExisting.firstOrNull {
                        page.localDbId > 0L && it.id == page.localDbId
                    }

                    val now = RepoNote.getCurrentIsoUtcString()
                    val record = RepoNote(
                        id = existing?.id ?: page.localDbId,
                        pcId = page.pcId.takeIf { it > 0L } ?: existing?.pcId ?: 0L,
                        clientId = page.clientId.ifBlank { existing?.clientId ?: "vault:" + page.id },
                        repoPath = targetRepoPath,
                        title = page.title,
                        body = page.content,
                        createdUtc = existing?.createdUtc ?: now,
                        updatedUtc = if (page.isDirty) now else existing?.updatedUtc ?: now,
                        lastSyncedBody = page.lastSyncedContent.ifEmpty { existing?.lastSyncedBody ?: "" },
                        isDirty = page.isDirty || existing?.isDirty == true
                    )
                    if (existing != null) database.updateNote(record.copy(id = existing.id))
                    else database.insertNote(record)
                }
            }

            val result = NotesSyncEngine.syncNotes(context, serverUrl, apiKey)
            if (result !is SyncResult.Success) return@withContext result

            val syncedRecords = database.getAllNotes()
            val canonicalRecords = syncedRecords.map { record ->
                if (isWorkRepoPath(record.repoPath)) {
                    val canonicalWorkPath = encodeWorkTabRepoPath(workTabLabel(record.repoPath))
                    if (record.repoPath != canonicalWorkPath) {
                        val updated = record.copy(repoPath = canonicalWorkPath, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                } else if (isVaultPersonalRepoPath(record.repoPath)) {
                    if (record.repoPath != VAULT_PERSONAL_REPO_PATH) {
                        val updated = record.copy(repoPath = VAULT_PERSONAL_REPO_PATH, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                } else if (isVaultProjectsRepoPath(record.repoPath)) {
                    if (record.repoPath != VAULT_PROJECTS_REPO_PATH) {
                        val updated = record.copy(repoPath = VAULT_PROJECTS_REPO_PATH, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                } else if (isVaultWorkRepoPath(record.repoPath)) {
                    if (record.repoPath != VAULT_WORK_REPO_PATH) {
                        val updated = record.copy(repoPath = VAULT_WORK_REPO_PATH, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                } else if (isVaultLockedRepoPath(record.repoPath)) {
                    if (record.repoPath != VAULT_LOCKED_REPO_PATH) {
                        val updated = record.copy(repoPath = VAULT_LOCKED_REPO_PATH, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                } else if (catalog.isEmpty() || (!isProjectsRepoPath(record.repoPath) && legacySectionName(record.repoPath).isBlank())) {
                    record
                } else {
                    val oldSectionName = legacySectionName(record.repoPath)
                    val project = catalogByPath[record.repoPath.trim().lowercase()]
                        ?: catalogByName[oldSectionName.trim().lowercase()]
                        ?: catalogByName[projectLabel(record.repoPath).trim().lowercase()]
                    val canonicalPath = project?.path.orEmpty()
                    if (record.repoPath != canonicalPath && canonicalPath.isNotBlank()) {
                        val updated = record.copy(repoPath = canonicalPath, isDirty = true)
                        database.updateNote(updated)
                        updated
                    } else record
                }
            }

            // Build Personal Notebook
            val personalNotes = canonicalRecords.filter { it.repoPath.isBlank() || isPersonalRepoPath(it.repoPath) }
            val generalNotes = personalNotes.filter { it.repoPath.isBlank() || it.repoPath.equals("General", true) }
            val customPersonalNotes = personalNotes.filterNot { it.repoPath.isBlank() || it.repoPath.equals("General", true) }

            val personalSections = mutableListOf<NoteSection>()
            personalSections += NoteSection(
                id = "general",
                title = "General",
                repoPath = "",
                pages = generalNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
            )

            // Group personal notes by their tab name (repoPath)
            val customTabGroups = customPersonalNotes.groupBy { projectLabel(it.repoPath) }
            for ((tabName, notes) in customTabGroups) {
                if (tabName.isNotBlank() && !tabName.equals("General", true) && !isSpecialScopeRepoPath(tabName)) {
                    val repoPath = notes.firstOrNull()?.repoPath?.ifBlank { tabName } ?: tabName
                    personalSections += NoteSection(
                        id = "personal-tab-" + UUID.nameUUIDFromBytes(tabName.toByteArray(Charsets.UTF_8)).toString(),
                        title = tabName,
                        repoPath = repoPath,
                        pages = notes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    )
                }
            }

            // Preserve explicitly created empty custom Personal tabs, without resurrecting deleted synced notes.
            val tabStore = TabStore(context)
            val savedPersonalTabs = tabStore.getCustomTabs(PERSONAL_NOTEBOOK_REPO_PATH).map { it.lowercase() }.toSet()
            personalSections += preserveEmptySections(
                previousSections = normalizedPersonal.sections,
                existingTitlesLower = personalSections.map { it.title.lowercase() }.toSet(),
                savedTabTitlesLower = savedPersonalTabs,
                isEligible = { sec ->
                    sec.id != "general" && !sec.title.equals("General", true) &&
                        isPersonalRepoPath(sec.repoPath) && !isSpecialScopeRepoPath(sec.title)
                },
                titleFor = { it.title },
                normalizeEmptySection = { it.copy(pages = listOf(NotePage())) }
            )

            val rebuiltPersonal = normalizedPersonal.copy(
                title = "Personal Notebook",
                sections = personalSections
            )

            // Build Projects Notebook from synced records with projects repoPath
            val projectsNotes = canonicalRecords.filter { isProjectsRepoPath(it.repoPath) }
            val generalProjectNotes = projectsNotes.filter {
                it.repoPath.isBlank() ||
                    it.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true) ||
                    it.repoPath.equals("General", true)
            }
            val repoProjectNotes = projectsNotes.filterNot {
                it.repoPath.isBlank() ||
                    it.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true) ||
                    it.repoPath.equals("General", true)
            }

            val projectSections = mutableListOf<NoteSection>()
            projectSections += NoteSection(
                id = "projects-general",
                title = "General",
                repoPath = PROJECTS_NOTEBOOK_REPO_PATH,
                pages = generalProjectNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
            )

            val projectGroups = repoProjectNotes.groupBy { projectLabel(it.repoPath) }
            for ((label, notes) in projectGroups) {
                val repoPath = notes.firstOrNull()?.repoPath?.ifBlank { label } ?: label
                projectSections += NoteSection(
                    id = "project-" + UUID.nameUUIDFromBytes(repoPath.toByteArray(Charsets.UTF_8)).toString(),
                    title = label,
                    repoPath = repoPath,
                    pages = notes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                )
            }

            projectSections += preserveEmptySections(
                previousSections = projectsNotebook.sections,
                existingTitlesLower = projectSections.map { it.title.lowercase() }.toSet(),
                savedTabTitlesLower = emptySet(),
                isEligible = { sec ->
                    sec.id != "projects-general" &&
                        !sec.title.equals("General", true) &&
                        !sec.title.equals("Projects Notebook", true) &&
                        !sec.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)
                },
                titleFor = { it.title },
                normalizeEmptySection = { it.copy(pages = listOf(NotePage())) }
            )

            val rebuiltProjects = projectsNotebook.copy(
                title = "Projects Notebook",
                sections = projectSections
            )

            // Build Work Notebook from synced records with Work Notebook / Work Notebook::Tab repoPath
            val workNotes = canonicalRecords.filter { isWorkRepoPath(it.repoPath) }
            val generalWorkNotes = workNotes.filter { workTabLabel(it.repoPath).equals("General", true) }
            val customWorkNotes = workNotes.filterNot { workTabLabel(it.repoPath).equals("General", true) }

            val workSections = mutableListOf<NoteSection>()
            workSections += NoteSection(
                id = "work-general",
                title = "General",
                repoPath = WORK_NOTEBOOK_REPO_PATH,
                pages = generalWorkNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
            )

            val workTabGroups = customWorkNotes.groupBy { workTabLabel(it.repoPath) }
            for ((tabName, notes) in workTabGroups) {
                if (tabName.isNotBlank() && !tabName.equals("General", true)) {
                    workSections += NoteSection(
                        id = "work-tab-" + UUID.nameUUIDFromBytes(tabName.toByteArray(Charsets.UTF_8)).toString(),
                        title = tabName,
                        repoPath = encodeWorkTabRepoPath(tabName),
                        pages = notes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    )
                }
            }

            val savedWorkTabs = tabStore.getCustomTabs(WORK_NOTEBOOK_REPO_PATH).map { it.lowercase() }.toSet()
            workSections += preserveEmptySections(
                previousSections = workNotebook.sections,
                existingTitlesLower = workSections.map { it.title.lowercase() }.toSet(),
                savedTabTitlesLower = savedWorkTabs,
                isEligible = { sec ->
                    val tabTitle = workTabLabel(sec.repoPath.ifBlank { sec.title })
                    sec.id != "work-general" && !tabTitle.equals("General", true)
                },
                titleFor = { sec -> workTabLabel(sec.repoPath.ifBlank { sec.title }) },
                normalizeEmptySection = { sec ->
                    val tabTitle = workTabLabel(sec.repoPath.ifBlank { sec.title })
                    sec.copy(title = tabTitle, repoPath = encodeWorkTabRepoPath(tabTitle), pages = listOf(NotePage()))
                }
            )

            val rebuiltWork = workNotebook.copy(
                title = "Work Notebook",
                sections = workSections
            )

            // Build Vault Notebook from synced records with repoPath == Vault Personal/Projects/Work
            val vaultPersonalNotes = canonicalRecords.filter { isVaultPersonalRepoPath(it.repoPath) }
            val vaultProjectsNotes = canonicalRecords.filter { isVaultProjectsRepoPath(it.repoPath) }
            val vaultWorkNotes = canonicalRecords.filter { isVaultWorkRepoPath(it.repoPath) }
            val vaultLockedNotes = canonicalRecords.filter { isVaultLockedRepoPath(it.repoPath) }
            val rebuiltVault = vaultNotebook.copy(
                title = VaultNotebookStore.VAULT_TITLE,
                sections = listOf(
                    NoteSection(
                        id = VaultNotebookStore.SECTION_PERSONAL_ID,
                        title = "Personal",
                        repoPath = VAULT_PERSONAL_REPO_PATH,
                        pages = vaultPersonalNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    ),
                    NoteSection(
                        id = VaultNotebookStore.SECTION_PROJECTS_ID,
                        title = "Projects",
                        repoPath = VAULT_PROJECTS_REPO_PATH,
                        pages = vaultProjectsNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    ),
                    NoteSection(
                        id = VaultNotebookStore.SECTION_WORK_ID,
                        title = "Work",
                        repoPath = VAULT_WORK_REPO_PATH,
                        pages = vaultWorkNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    ),
                    NoteSection(
                        id = VaultNotebookStore.SECTION_LOCKED_ID,
                        title = "Locked Vault",
                        repoPath = VAULT_LOCKED_REPO_PATH,
                        pages = vaultLockedNotes.map { it.toPage() }.ifEmpty { listOf(NotePage()) }
                    )
                )
            )

            if (!force && isEditingNote) return@withContext SyncResult.Deferred

            val afterFingerprint = notebooksFingerprint(listOf(rebuiltPersonal, rebuiltProjects, rebuiltWork, rebuiltVault))
            val hasChanges = afterFingerprint != beforeFingerprint
            if (hasChanges) {
                store.save(listOf(rebuiltPersonal))
                projectsStore.save(rebuiltProjects)
                workStore.save(rebuiltWork)
                vaultStore.save(rebuiltVault)
                _syncCompletedVersion.value += 1
            }
            result.copy(hasChanges = hasChanges)
        }
    }

    internal fun preserveEmptySections(
        previousSections: List<NoteSection>,
        existingTitlesLower: Set<String>,
        savedTabTitlesLower: Set<String>,
        isEligible: (NoteSection) -> Boolean,
        titleFor: (NoteSection) -> String,
        normalizeEmptySection: (NoteSection) -> NoteSection
    ): List<NoteSection> {
        val preserved = mutableListOf<NoteSection>()
        val seen = existingTitlesLower.toMutableSet()
        for (sec in previousSections) {
            if (!isEligible(sec)) continue
            val titleLower = titleFor(sec).lowercase()
            if (titleLower.isBlank() || titleLower in seen) continue
            val hasOnlyLocalBlankPlaceholders = sec.pages.all { it.pcId == 0L && it.content.isBlank() }
            if (titleLower in savedTabTitlesLower || hasOnlyLocalBlankPlaceholders) {
                preserved += normalizeEmptySection(sec)
                seen += titleLower
            }
        }
        return preserved
    }

    private fun RepoNote.toPage(): NotePage {
        return NotePage(
            id = stablePageId(clientId, pcId),
            clientId = clientId,
            title = title,
            content = body,
            updatedAt = System.currentTimeMillis(),
            localDbId = id,
            pcId = pcId,
            lastSyncedContent = body,
            isDirty = false
        )
    }

    private fun legacySectionName(path: String): String {
        val parts = path.split('/')
        return if (parts.size == 6 && (parts[0] == "xTextEditor" || parts[0] == "xRepoNotes")) {
            try { android.net.Uri.decode(parts[5]) } catch (_: Exception) { "" }
        } else ""
    }
}
