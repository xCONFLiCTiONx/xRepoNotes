package com.xconflictionx.xreponotes.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.net.Uri
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items as gridItems
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.xconflictionx.xreponotes.data.*
import com.xconflictionx.xreponotes.ui.theme.cardColorForAccent
import com.xconflictionx.xreponotes.ui.theme.chipColorForAccent
import com.xconflictionx.xreponotes.ui.theme.projectAccentColor
import com.xconflictionx.xreponotes.ui.theme.projectCardColor
import com.xconflictionx.xreponotes.ui.theme.projectChipColor
import com.xconflictionx.xreponotes.ui.theme.workNoteAccentColor
import com.xconflictionx.xreponotes.util.ImageOcrHelper
import com.xconflictionx.xreponotes.util.NoteImageStore
import com.xconflictionx.xreponotes.util.NotebookSyncEngine
import com.xconflictionx.xreponotes.util.NotesSyncEngine
import java.util.UUID
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

private enum class Destination { NOTES, RECYCLE_BIN, FILE_EDITOR, SETTINGS }

@OptIn(ExperimentalMaterial3Api::class, ExperimentalFoundationApi::class)
@Composable
fun TextEditorScreen(viewModel: MainViewModel, onOpenClick: () -> Unit, onSaveAsClick: () -> Unit) {
    val context = LocalContext.current
    val document by viewModel.document.collectAsState()
    val documentError = document.errorMessage
    val textValue by viewModel.textFieldValue.collectAsState()
    val canUndo by viewModel.canUndo.collectAsState()
    val canRedo by viewModel.canRedo.collectAsState()
    val searchVisible by viewModel.showSearch.collectAsState()
    val searchQuery by viewModel.searchQuery.collectAsState()
    val repoNotes by viewModel.repoNotes.collectAsState()
    val serverUrl by viewModel.serverUrl.collectAsState()
    val apiKey by viewModel.apiKey.collectAsState()
    val syncing by viewModel.isSyncing.collectAsState()
    val status by viewModel.statusMessage.collectAsState()
    val showUnsaved by viewModel.showUnsavedDialog.collectAsState()
    val notebookRefreshVersion by viewModel.notebookRefreshVersion.collectAsState()
    val fileEditorOpenRequestVersion by viewModel.fileEditorOpenRequestVersion.collectAsState()
    val aiServerUrl by viewModel.aiServerUrl.collectAsState()
    val aiModel by viewModel.aiModel.collectAsState()
    val aiApiKey by viewModel.aiApiKey.collectAsState()
    val aiModels by viewModel.aiModels.collectAsState()
    val isFetchingAiModels by viewModel.isFetchingAiModels.collectAsState()
    val isTestingAiConnection by viewModel.isTestingAiConnection.collectAsState()
    val isFormattingAi by viewModel.isFormattingAi.collectAsState()
    val aiDialogInfo by viewModel.aiDialogInfo.collectAsState()
    val recycleBinRetentionDays by viewModel.recycleBinRetentionDays.collectAsState()
    val isSavingRetention by viewModel.isSavingRetention.collectAsState()
    val recycleBinNotes by viewModel.recycleBinNotes.collectAsState()
    val recycleBinTotalCount by viewModel.recycleBinTotalCount.collectAsState()
    val recycleBinOlderCount by viewModel.recycleBinOlderCount.collectAsState()
    val recycleBinHasMore by viewModel.recycleBinHasMore.collectAsState()
    val isLoadingRecycleBin by viewModel.isLoadingRecycleBin.collectAsState()
    val isLoadingMoreRecycleBin by viewModel.isLoadingMoreRecycleBin.collectAsState()
    val recycleBinError by viewModel.recycleBinError.collectAsState()

    val store = remember { NotebookStore(context) }
    val projectsStore = remember { ProjectsNotebookStore(context) }
    val workStore = remember { WorkNotebookStore(context) }
    val vaultStore = remember { VaultNotebookStore(context) }
    val tabStore = remember { TabStore(context) }

    val initialNotebooks = remember {
        val existing = store.load()
        val legacyWork = existing.firstOrNull { it.title.equals("Work Notebook", true) }
        val projects = projectsStore.load()
        val work = workStore.load(legacyWork)
        val vault = vaultStore.load()
        val personal = existing.filterNot {
            it.title.equals("Work Notebook", true) || it.title.equals("Projects Notebook", true) || it.title.equals(VaultNotebookStore.VAULT_TITLE, true)
        }
        if (legacyWork != null) store.save(personal)
        personal + projects + work + vault
    }

    var notebooks by remember { mutableStateOf(initialNotebooks) }
    var notebookId by remember { mutableStateOf(notebooks.first().id) }
    var sectionId by remember { mutableStateOf(notebooks.first().sections.first().id) }
    var pageId by remember { mutableStateOf(notebooks.first().sections.first().pages.first().id) }
    var destination by remember { mutableStateOf(Destination.NOTES) }
    var drawerOpen by remember { mutableStateOf(false) }
    val drawerScope = rememberCoroutineScope()

    var search by remember { mutableStateOf("") }
    var dialog by remember { mutableStateOf("") }
    var dialogValue by remember { mutableStateOf("") }
    var dialogTargetTab by remember { mutableStateOf("") }
    var moveTargetNote by remember { mutableStateOf<NotePage?>(null) }
    var linkText by remember { mutableStateOf("") }
    var linkUrl by remember { mutableStateOf("") }
    var pageTitle by remember { mutableStateOf("") }
    var pageContent by remember { mutableStateOf("") }
    var previewMode by remember { mutableStateOf(true) }
    var selectedTab by remember { mutableStateOf("General") }
    var noteOpen by remember { mutableStateOf(false) }
    var deleteTarget by remember { mutableStateOf<NotePage?>(null) }
    var recycleBinSearch by remember { mutableStateOf("") }
    var permanentDeleteTarget by remember { mutableStateOf<NotesSyncEngine.RecycleBinNote?>(null) }
    var showEmptyRecycleBinConfirm by remember { mutableStateOf(false) }
    var localMutationVersion by remember { mutableIntStateOf(0) }

    val preferences = remember { context.getSharedPreferences("xreponotes_prefs", Context.MODE_PRIVATE) }
    val legacyPreferences = remember { context.getSharedPreferences("xtexteditor_prefs", Context.MODE_PRIVATE) }
    var fontSize by remember { mutableFloatStateOf(preferences.getFloat("editor_font_size", legacyPreferences.getFloat("editor_font_size", 16f))) }
    var themeChoice by remember { mutableStateOf(preferences.getString("theme", legacyPreferences.getString("theme", "Dark")) ?: "Dark") }

    var serverUrlDraft by remember { mutableStateOf(serverUrl) }
    var apiKeyDraft by remember { mutableStateOf(apiKey) }
    var aiUrlDraft by remember { mutableStateOf(aiServerUrl) }
    var aiModelDraft by remember { mutableStateOf(aiModel) }
    var aiKeyDraft by remember { mutableStateOf(aiApiKey) }
    var aiKeyVisible by remember { mutableStateOf(false) }
    var aiModelMenuExpanded by remember { mutableStateOf(false) }
    var undoAiState by remember { mutableStateOf<Pair<String, String>?>(null) }
    var retentionDaysDraft by remember { mutableStateOf(recycleBinRetentionDays.toString()) }

    LaunchedEffect(serverUrl) { serverUrlDraft = serverUrl }
    LaunchedEffect(apiKey) { apiKeyDraft = apiKey }
    LaunchedEffect(recycleBinRetentionDays) { retentionDaysDraft = recycleBinRetentionDays.toString() }
    LaunchedEffect(aiServerUrl) { aiUrlDraft = aiServerUrl }
    LaunchedEffect(aiModel) { aiModelDraft = aiModel }
    LaunchedEffect(aiApiKey) { aiKeyDraft = aiApiKey }

    LaunchedEffect(destination) {
        if (destination == Destination.SETTINGS) {
            viewModel.loadServerSettings(context, silent = true)
            if (aiModels.isEmpty() && (aiServerUrl.isNotBlank() || aiApiKey.isNotBlank())) {
                viewModel.fetchAiModels(aiServerUrl, aiApiKey, silent = true)
            }
        }
    }

    val notebook = notebooks.firstOrNull { it.id == notebookId } ?: notebooks.first()
    val section = notebook.sections.firstOrNull { it.id == sectionId } ?: notebook.sections.first()
    val page = section.pages.firstOrNull { it.id == pageId } ?: section.pages.first()

    val activeScope = remember(notebook.title) {
        when {
            notebook.title.equals("Work Notebook", true) -> WORK_NOTEBOOK_REPO_PATH
            notebook.title.equals("Projects Notebook", true) -> PROJECTS_NOTEBOOK_REPO_PATH
            notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true) -> VaultNotebookStore.VAULT_TITLE
            else -> PERSONAL_NOTEBOOK_REPO_PATH
        }
    }

    var customTabs by remember(activeScope) { mutableStateOf(tabStore.getCustomTabs(activeScope)) }
    fun refreshTabs() { customTabs = tabStore.getCustomTabs(activeScope) }

    fun persistNotebooks(all: List<Notebook>) {
        store.save(all.filterNot {
            it.title.equals("Work Notebook", true) || it.title.equals("Projects Notebook", true) || it.title.equals(VaultNotebookStore.VAULT_TITLE, true)
        })
        all.firstOrNull { it.title.equals("Projects Notebook", true) }?.let(projectsStore::save)
        all.firstOrNull { it.title.equals("Work Notebook", true) }?.let(workStore::save)
        all.firstOrNull { it.title.equals(VaultNotebookStore.VAULT_TITLE, true) }?.let(vaultStore::save)
    }

    fun mutate(transform: (List<Notebook>) -> List<Notebook>) {
        notebooks = transform(notebooks)
        localMutationVersion += 1
    }

    fun savePage(title: String = pageTitle, body: String = pageContent) {
        pageTitle = title
        pageContent = body
        mutate { all -> all.map { nb -> if (nb.id != notebook.id) nb else nb.copy(sections = nb.sections.map { sec -> if (sec.id != section.id) sec else sec.copy(pages = sec.pages.map { p -> if (p.id == page.id) p.copy(title = title, content = body, updatedAt = System.currentTimeMillis(), isDirty = true) else p }) }) } }
        viewModel.scheduleAutoSync(context)
    }

    val isProjectsNotebook = notebook.title.equals("Projects Notebook", true)
    val isWorkNotebook = notebook.title.equals("Work Notebook", true)
    val isVaultNotebook = notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true)

    val availableTabs = remember(notebook, customTabs, repoNotes, activeScope) {
        val sectionTitles = notebook.sections
            .map { it.title }
            .filter { it.isNotBlank() && !isSpecialScopeRepoPath(it) && !it.equals("General", true) && !it.equals("Work Notebook", true) }

        val dbTabs = when {
            isWorkNotebook -> repoNotes
                .filter { isWorkRepoPath(it.repoPath) }
                .map { workTabLabel(it.repoPath) }
                .filter { it.isNotBlank() && !it.equals("General", true) && !isSpecialScopeRepoPath(it) }
            isProjectsNotebook -> emptyList()
            else -> repoNotes
                .filter { isPersonalRepoPath(it.repoPath) }
                .map { projectLabel(it.repoPath) }
                .filter { it.isNotBlank() && !it.equals("General", true) && !isSpecialScopeRepoPath(it) }
        }

        (listOf("General") + sectionTitles + customTabs + dbTabs)
            .map { it.trim() }
            .filter { it.isNotBlank() && !it.equals("All notes", true) && !it.equals("All repos", true) && !it.equals("Work Notebook", true) && !isSpecialScopeRepoPath(it) }
            .distinctBy { it.lowercase() }
    }

    var serverRepos by remember { mutableStateOf(NotesSyncEngine.getCachedRepositories(context)) }
    LaunchedEffect(isProjectsNotebook) {
        if (isProjectsNotebook) {
            try {
                val fetched = NotesSyncEngine.getRepositories(context = context)
                if (fetched.isNotEmpty()) serverRepos = fetched
            } catch (_: Exception) {
                // Keep cached list if offline.
            }
        }
    }

    val availableRepos = remember(notebook, repoNotes, serverRepos) {
        val fromServer = serverRepos.map { it.name.ifBlank { projectLabel(it.path) } }
        val fromNotebook = notebook.sections.map { projectLabel(it.repoPath.ifBlank { it.title }) }
        val fromDb = repoNotes.filter { isProjectsRepoPath(it.repoPath) }.map { projectLabel(it.repoPath) }
        (fromServer + fromNotebook + fromDb)
            .map { it.trim() }
            .filter { it.isNotBlank() && !it.equals("General", true) && !it.equals("All notes", true) && !it.equals("All repos", true) && !it.equals(PROJECTS_NOTEBOOK_REPO_PATH, true) }
            .distinctBy { it.lowercase() }
            .sortedBy { it.lowercase() }
    }

    fun createNewNoteInActiveNotebook(targetRepoOrTab: String = "") {
        val chosenRepoOrTab = when {
            targetRepoOrTab.isNotBlank() -> targetRepoOrTab
            isProjectsNotebook -> if (selectedTab != "All repos" && selectedTab != "All notes") selectedTab else "General"
            else -> if (selectedTab != "All notes") selectedTab else "General"
        }

        val targetSection = when {
            isWorkNotebook -> {
                val isGen = chosenRepoOrTab.equals("General", true) || chosenRepoOrTab.equals(WORK_NOTEBOOK_REPO_PATH, true)
                val targetTitle = if (isGen) "General" else chosenRepoOrTab.trim()
                val targetPath = encodeWorkTabRepoPath(targetTitle)
                notebook.sections.firstOrNull {
                    if (isGen) {
                        it.id == "work-general" || it.title.equals("General", true) || it.repoPath.equals(WORK_NOTEBOOK_REPO_PATH, true)
                    } else {
                        it.title.equals(targetTitle, true) || it.repoPath.equals(targetPath, true)
                    }
                } ?: NoteSection(
                    id = if (isGen) "work-general" else "work-tab-" + UUID.nameUUIDFromBytes(targetTitle.toByteArray(Charsets.UTF_8)).toString(),
                    title = targetTitle,
                    repoPath = targetPath
                )
            }
            isProjectsNotebook -> {
                val isGen = chosenRepoOrTab.equals("General", true) || chosenRepoOrTab.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)
                if (isGen) {
                    notebook.sections.firstOrNull {
                        it.id == "projects-general" || it.title.equals("General", true) || it.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)
                    } ?: NoteSection(
                        id = "projects-general",
                        title = "General",
                        repoPath = PROJECTS_NOTEBOOK_REPO_PATH
                    )
                } else {
                    val matchedExisting = notebook.sections.firstOrNull {
                        it.repoPath.equals(chosenRepoOrTab, true) ||
                            it.title.equals(chosenRepoOrTab, true) ||
                            projectLabel(it.repoPath).equals(chosenRepoOrTab, true)
                    }
                    if (matchedExisting != null) {
                        matchedExisting
                    } else {
                        val serverPath = serverRepos.firstOrNull {
                            it.name.equals(chosenRepoOrTab, true) || projectLabel(it.path).equals(chosenRepoOrTab, true)
                        }?.path
                        val dbPath = repoNotes.firstOrNull {
                            isProjectsRepoPath(it.repoPath) && projectLabel(it.repoPath).equals(chosenRepoOrTab, true)
                        }?.repoPath
                        val resolvedPath = serverPath ?: dbPath ?: chosenRepoOrTab.trim()
                        NoteSection(
                            id = "project-" + UUID.nameUUIDFromBytes(resolvedPath.toByteArray(Charsets.UTF_8)).toString(),
                            title = projectLabel(resolvedPath),
                            repoPath = resolvedPath
                        )
                    }
                }
            }
            isVaultNotebook -> notebook.sections.firstOrNull { isVaultPersonalRepoPath(it.repoPath) } ?: notebook.sections.first()
            else -> {
                val isGen = chosenRepoOrTab.equals("General", true)
                val targetTitle = if (isGen) "General" else chosenRepoOrTab.trim()
                val targetPath = encodePersonalTabRepoPath(targetTitle)
                notebook.sections.firstOrNull {
                    if (isGen) {
                        it.id == "general" || it.title.equals("General", true) || (it.title.isBlank() && it.repoPath.isBlank())
                    } else {
                        it.title.equals(targetTitle, true) || it.repoPath.equals(targetPath, true)
                    }
                } ?: NoteSection(
                    id = if (isGen) "general" else "personal-tab-" + UUID.nameUUIDFromBytes(targetTitle.toByteArray(Charsets.UTF_8)).toString(),
                    title = targetTitle,
                    repoPath = targetPath
                )
            }
        }

        val rawId = UUID.randomUUID().toString()
        val cid = when {
            isWorkNotebook -> "work:$rawId"
            isProjectsNotebook -> "projects:$rawId"
            isVaultNotebook -> "vault:$rawId"
            else -> "local:$rawId"
        }
        val newPage = NotePage(
            id = NotebookSyncEngine.stablePageId(cid),
            clientId = cid,
            title = "",
            content = "",
            updatedAt = System.currentTimeMillis(),
            isDirty = true
        )

        viewModel.setEditingNote(context, true)
        var resolvedSectionId = targetSection.id
        mutate { all ->
            all.map { n ->
                if (n.id == notebook.id) {
                    var secFound = false
                    val updatedSections = n.sections.map { sec ->
                        val isMatch = when {
                            isProjectsNotebook -> sec.id == targetSection.id || sec.repoPath.equals(targetSection.repoPath, true) || sec.title.equals(targetSection.title, true)
                            isWorkNotebook -> sec.id == targetSection.id || sec.repoPath.equals(targetSection.repoPath, true) || sec.title.equals(targetSection.title, true)
                            isVaultNotebook -> sec.id == targetSection.id
                            else -> sec.id == targetSection.id || sec.title.equals(targetSection.title, true)
                        }
                        if (isMatch) {
                            secFound = true
                            resolvedSectionId = sec.id
                            sec.copy(
                                pages = sec.pages.filterNot {
                                    (it.title.isBlank() || it.title.equals("New page", true) || it.title.equals("New note", true)) &&
                                        it.content.isBlank() &&
                                        it.pcId == 0L
                                } + newPage
                            )
                        } else sec
                    }
                    if (!secFound) {
                        n.copy(sections = updatedSections + targetSection.copy(pages = listOf(newPage)))
                    } else {
                        n.copy(sections = updatedSections)
                    }
                } else n
            }
        }

        sectionId = resolvedSectionId
        pageId = newPage.id
        pageTitle = ""
        pageContent = ""
        previewMode = false
        noteOpen = true
    }

    val isActivelyEditing = destination == Destination.NOTES && noteOpen && !previewMode
    LaunchedEffect(isActivelyEditing) {
        if (isActivelyEditing) {
            viewModel.setEditingNote(context, true)
        } else {
            persistNotebooks(notebooks)
            viewModel.setEditingNote(context, false)
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            NotebookSyncEngine.isEditingNote = false
        }
    }

    LaunchedEffect(page.id) { pageTitle = page.title; pageContent = page.content }

    LaunchedEffect(fileEditorOpenRequestVersion) {
        if (fileEditorOpenRequestVersion > 0) {
            destination = Destination.FILE_EDITOR
            noteOpen = false
            drawerOpen = false
        }
    }

    LaunchedEffect(notebookRefreshVersion) {
        if (notebookRefreshVersion > 0) {
            if (isActivelyEditing) return@LaunchedEffect

            viewModel.refreshLocalNotes(context)
            val currentNotebookTitle = notebook.title
            val currentSectionRepoPath = section.repoPath
            val currentPageId = page.id
            val currentPageClientId = page.clientId
            val currentPagePcId = page.pcId
            val refreshed = store.load() + projectsStore.load() + workStore.load() + vaultStore.load()
            notebooks = refreshed
            val selectedNotebook = refreshed.firstOrNull { it.id == notebookId }
                ?: refreshed.firstOrNull { it.title.equals(currentNotebookTitle, ignoreCase = true) }
                ?: refreshed.first()
            val selectedSection = selectedNotebook.sections.firstOrNull { it.id == sectionId }
                ?: selectedNotebook.sections.firstOrNull { it.repoPath.equals(currentSectionRepoPath, ignoreCase = true) }
                ?: selectedNotebook.sections.first()
            val matchedPage = selectedSection.pages.firstOrNull { it.id == currentPageId }
                ?: selectedSection.pages.firstOrNull { currentPageClientId.isNotBlank() && it.clientId == currentPageClientId }
                ?: selectedSection.pages.firstOrNull { currentPagePcId > 0L && it.pcId == currentPagePcId }

            notebookId = selectedNotebook.id
            sectionId = selectedSection.id
            if (matchedPage != null) {
                pageId = matchedPage.id
                if (pageTitle != matchedPage.title) pageTitle = matchedPage.title
                if (pageContent != matchedPage.content) pageContent = matchedPage.content
            } else if (!noteOpen) {
                val fallback = selectedSection.pages.first()
                pageId = fallback.id
                pageTitle = fallback.title
                pageContent = fallback.content
            } else {
                // Currently open page was deleted on another device
                noteOpen = false
                previewMode = true
            }
        }
    }

    LaunchedEffect(localMutationVersion) {
        if (localMutationVersion > 0) {
            delay(400)
            persistNotebooks(notebooks)
        }
    }

    LaunchedEffect(fontSize) {
        preferences.edit().putFloat("editor_font_size", fontSize).apply()
        legacyPreferences.edit().putFloat("editor_font_size", fontSize).apply()
    }

    LaunchedEffect(status) { status?.let { Toast.makeText(context, it, Toast.LENGTH_SHORT).show(); viewModel.clearStatusMessage() } }

    fun syncNow() {
        persistNotebooks(notebooks)
        viewModel.triggerManualSync(context)
    }

    BackHandler(enabled = noteOpen || drawerOpen || destination != Destination.NOTES || dialog.isNotBlank()) {
        when {
            dialog.isNotBlank() -> dialog = ""
            drawerOpen -> drawerOpen = false
            noteOpen -> { noteOpen = false; previewMode = true }
            destination != Destination.NOTES -> destination = Destination.NOTES
        }
    }

    val attachmentPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            try { context.contentResolver.takePersistableUriPermission(uri, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (_: Exception) { }
            savePage(body = pageContent + "\n\n[Attachment](" + uri.toString() + ")")
        }
    }

    val imagePicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            drawerScope.launch {
                val imageId = NoteImageStore.saveImageUri(context, uri)
                if (imageId == null) {
                    Toast.makeText(context, "Could not load selected image", Toast.LENGTH_SHORT).show()
                } else {
                    val prefix = if (pageContent.isBlank() || pageContent.endsWith("\n")) "" else "\n"
                    savePage(body = "$pageContent$prefix![image](xreponotes-image://$imageId)\n")
                    val uploaded = NoteImageStore.uploadImage(context, imageId, serverUrl, apiKey)
                    Toast.makeText(
                        context,
                        if (uploaded) "Image added" else "Image saved locally (upload pending)",
                        Toast.LENGTH_SHORT
                    ).show()
                }
            }
        }
    }

    val drawerState = rememberDrawerState(DrawerValue.Closed)
    fun closeDrawer() {
        drawerOpen = false
        drawerScope.launch { drawerState.close() }
    }

    LaunchedEffect(drawerOpen) {
        if (drawerOpen) drawerState.open() else drawerState.close()
    }
    LaunchedEffect(drawerState.currentValue) {
        if (drawerState.currentValue == DrawerValue.Closed) drawerOpen = false
    }

    fun isVaultTargetMatch(sec: NoteSection, targetTabName: String): Boolean {
        return when {
            targetTabName.equals("Work", true) || isVaultWorkRepoPath(targetTabName) -> isVaultWorkRepoPath(sec.repoPath) || sec.id == VaultNotebookStore.SECTION_WORK_ID
            targetTabName.equals("Server Vault", true) || isVaultLockedRepoPath(targetTabName) -> isVaultLockedRepoPath(sec.repoPath) || sec.id == VaultNotebookStore.SECTION_LOCKED_ID
            targetTabName.equals("Projects", true) || isVaultProjectsRepoPath(targetTabName) -> isVaultProjectsRepoPath(sec.repoPath) || sec.id == VaultNotebookStore.SECTION_PROJECTS_ID
            else -> isVaultPersonalRepoPath(sec.repoPath) || sec.id == VaultNotebookStore.SECTION_PERSONAL_ID
        }
    }

    fun moveNoteToTarget(noteToMove: NotePage, targetNotebookTitle: String, targetTabName: String) {
        val isProjectsTarget = targetNotebookTitle.equals("Projects Notebook", true)
        val isWorkTarget = targetNotebookTitle.equals("Work Notebook", true)
        val isVaultTarget = targetNotebookTitle.equals(VaultNotebookStore.VAULT_TITLE, true)
        val isGeneralTarget = targetTabName.isBlank() || targetTabName.equals("General", true)

        val targetRepoPath = when {
            isProjectsTarget -> if (isGeneralTarget || targetTabName.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)) PROJECTS_NOTEBOOK_REPO_PATH else targetTabName
            isWorkTarget -> encodeWorkTabRepoPath(targetTabName)
            isVaultTarget -> targetTabName
            else -> encodePersonalTabRepoPath(targetTabName)
        }

        val targetSectionTitle = when {
            isProjectsTarget && isGeneralTarget -> "General"
            isProjectsTarget -> projectLabel(targetRepoPath)
            isWorkTarget -> workTabLabel(targetRepoPath)
            targetTabName.isNotBlank() && !isGeneralTarget -> targetTabName.trim()
            else -> "General"
        }

        val movedPage = noteToMove.copy(
            updatedAt = System.currentTimeMillis(),
            isDirty = true
        )

        // Step 1: Remove from source notebook
        val afterRemove = notebooks.map { nb ->
            if (nb.id == notebook.id) {
                nb.copy(sections = nb.sections.map { sec ->
                    sec.copy(pages = sec.pages.filterNot { it.id == movedPage.id }.ifEmpty { listOf(NotePage()) })
                })
            } else nb
        }

        // Step 2: Insert into target notebook and target section
        val updated = afterRemove.map { nb ->
            if (nb.title.equals(targetNotebookTitle, true)) {
                var sectionFound = false
                val updatedSections = nb.sections.map { sec ->
                    val isMatch = when {
                        isProjectsTarget -> if (isGeneralTarget) {
                            sec.id == "projects-general" || sec.title.equals("General", true) || sec.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true)
                        } else {
                            sec.repoPath.equals(targetRepoPath, true) || sec.title.equals(targetSectionTitle, true) || projectLabel(sec.repoPath).equals(targetSectionTitle, true)
                        }
                        isWorkTarget -> if (targetSectionTitle.equals("General", true)) {
                            sec.id == "work-general" || sec.title.equals("General", true) || sec.repoPath.equals(WORK_NOTEBOOK_REPO_PATH, true)
                        } else {
                            sec.title.equals(targetSectionTitle, true) || sec.repoPath.equals(targetRepoPath, true)
                        }
                        isVaultTarget -> isVaultTargetMatch(sec, targetTabName)
                        else -> if (targetSectionTitle.equals("General", true)) {
                            sec.id == "general" || sec.title.equals("General", true) || sec.repoPath.isBlank()
                        } else {
                            sec.title.equals(targetSectionTitle, true) || sec.repoPath.equals(targetRepoPath, true)
                        }
                    }
                    if (isMatch) {
                        sectionFound = true
                        sec.copy(
                            pages = sec.pages.filterNot { (it.title.isBlank() || it.title == "New page" || it.title == "New note") && it.content.isBlank() && it.pcId == 0L } + movedPage
                        )
                    } else sec
                }

                if (!sectionFound) {
                    val newSecId = when {
                        isProjectsTarget && isGeneralTarget -> "projects-general"
                        isProjectsTarget -> "project-" + UUID.nameUUIDFromBytes(targetRepoPath.toByteArray(Charsets.UTF_8)).toString()
                        isWorkTarget && targetSectionTitle.equals("General", true) -> "work-general"
                        isWorkTarget -> "work-tab-" + UUID.nameUUIDFromBytes(targetSectionTitle.toByteArray(Charsets.UTF_8)).toString()
                        targetSectionTitle.equals("General", true) -> "general"
                        else -> "personal-tab-" + UUID.nameUUIDFromBytes(targetSectionTitle.toByteArray(Charsets.UTF_8)).toString()
                    }
                    val newSection = NoteSection(
                        id = newSecId,
                        title = targetSectionTitle,
                        repoPath = targetRepoPath,
                        pages = listOf(movedPage)
                    )
                    nb.copy(sections = updatedSections + newSection)
                } else {
                    nb.copy(sections = updatedSections)
                }
            } else nb
        }

        if (!targetSectionTitle.equals("General", true) && !isProjectsTarget && !isVaultTarget) {
            val tabScope = if (isWorkTarget) WORK_NOTEBOOK_REPO_PATH else PERSONAL_NOTEBOOK_REPO_PATH
            tabStore.addCustomTab(tabScope, targetSectionTitle)
            refreshTabs()
        }

        notebooks = updated
        persistNotebooks(updated)
        viewModel.scheduleAutoSync(context)
        noteOpen = false
        previewMode = true
        Toast.makeText(context, "Note moved to $targetNotebookTitle" + if (targetSectionTitle.isNotBlank()) " ($targetSectionTitle)" else "", Toast.LENGTH_SHORT).show()
    }

    ModalNavigationDrawer(
        drawerState = drawerState,
        drawerContent = {
            ModalDrawerSheet {
                Column(Modifier.fillMaxWidth().padding(18.dp)) {
                    Text("xRepoNotes", style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
                    Text("Your notes and files", color = MaterialTheme.colorScheme.onSurfaceVariant)
                    Spacer(Modifier.height(24.dp))
                    NavigationDrawerItem(
                        label = { Text("Personal Notebook") },
                        selected = destination == Destination.NOTES &&
                            !notebook.title.equals("Projects Notebook", true) &&
                            !notebook.title.equals("Work Notebook", true) &&
                            !notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true),
                        onClick = {
                            destination = Destination.NOTES
                            val personal = notebooks.first {
                                !it.title.equals("Projects Notebook", true) &&
                                !it.title.equals("Work Notebook", true) &&
                                !it.title.equals(VaultNotebookStore.VAULT_TITLE, true)
                            }
                            selectedTab = "General"
                            noteOpen = false
                            notebookId = personal.id
                            sectionId = personal.sections.first().id
                            pageId = personal.sections.first().pages.first().id
                            closeDrawer()
                        },
                        icon = { Icon(Icons.Default.Book, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Projects Notebook") },
                        selected = destination == Destination.NOTES && notebook.title.equals("Projects Notebook", true),
                        onClick = {
                            destination = Destination.NOTES
                            val projects = notebooks.firstOrNull { it.title.equals("Projects Notebook", true) }
                                ?: Notebook(title = "Projects Notebook")
                            selectedTab = "General"
                            noteOpen = false
                            notebookId = projects.id
                            sectionId = projects.sections.first().id
                            pageId = projects.sections.first().pages.first().id
                            closeDrawer()
                        },
                        icon = { Icon(Icons.Default.Folder, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Work Notebook") },
                        selected = destination == Destination.NOTES && notebook.title.equals("Work Notebook", true),
                        onClick = {
                            destination = Destination.NOTES
                            val work = notebooks.first { it.title.equals("Work Notebook", true) }
                            selectedTab = "General"
                            noteOpen = false
                            notebookId = work.id
                            sectionId = work.sections.first().id
                            pageId = work.sections.first().pages.first().id
                            closeDrawer()
                        },
                        icon = { Icon(Icons.Default.Work, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Vault") },
                        selected = destination == Destination.NOTES && notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true),
                        onClick = {
                            destination = Destination.NOTES
                            val vault = notebooks.first { it.title.equals(VaultNotebookStore.VAULT_TITLE, true) }
                            selectedTab = "All notes"
                            noteOpen = false
                            notebookId = vault.id
                            sectionId = vault.sections.first().id
                            pageId = vault.sections.first().pages.first().id
                            closeDrawer()
                        },
                        icon = { Icon(Icons.Default.Lock, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Recycle Bin") },
                        selected = destination == Destination.RECYCLE_BIN,
                        onClick = {
                            destination = Destination.RECYCLE_BIN
                            noteOpen = false
                            recycleBinSearch = ""
                            closeDrawer()
                            viewModel.loadRecycleBin(context, loadMore = false)
                        },
                        icon = { Icon(Icons.Default.DeleteOutline, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("File Editor") },
                        selected = destination == Destination.FILE_EDITOR,
                        onClick = {
                            destination = Destination.FILE_EDITOR
                            noteOpen = false
                            closeDrawer()
                        },
                        icon = { Icon(Icons.Default.Description, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Open File…") },
                        selected = false,
                        onClick = {
                            closeDrawer()
                            onOpenClick()
                        },
                        icon = { Icon(Icons.Default.FolderOpen, null) }
                    )
                    NavigationDrawerItem(
                        label = { Text("Settings") },
                        selected = destination == Destination.SETTINGS,
                        onClick = { destination = Destination.SETTINGS; closeDrawer() },
                        icon = { Icon(Icons.Default.Settings, null) }
                    )
                }
            }
        }
    ) {
        Scaffold(topBar = {
            TopAppBar(
                navigationIcon = { IconButton(onClick = { drawerOpen = true }) { Icon(Icons.Default.Menu, "Open menu") } },
                title = {
                    Text(
                        when (destination) {
                            Destination.NOTES -> "Notes"
                            Destination.RECYCLE_BIN -> "Recycle Bin"
                            Destination.FILE_EDITOR -> "File Editor"
                            Destination.SETTINGS -> "Settings"
                        },
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                },
                actions = {
                    val refreshBusy = if (destination == Destination.RECYCLE_BIN) isLoadingRecycleBin else syncing
                    IconButton(
                        onClick = {
                            if (destination == Destination.RECYCLE_BIN) {
                                viewModel.loadRecycleBin(context, loadMore = false)
                            } else {
                                syncNow()
                            }
                        },
                        enabled = !refreshBusy
                    ) {
                        if (refreshBusy) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                        else Icon(Icons.Default.Sync, if (destination == Destination.RECYCLE_BIN) "Refresh Recycle Bin" else "Sync notes")
                    }
                    when (destination) {
                        Destination.NOTES -> {
                            if (noteOpen) {
                                val inVault = notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true)
                                IconButton(onClick = {
                                    moveTargetNote = page
                                    dialog = "move_note"
                                }) {
                                    Icon(Icons.Default.DriveFileMove, "Move note to tab or notebook")
                                }
                                IconButton(onClick = { deleteTarget = page }) {
                                    Icon(Icons.Default.Delete, "Delete note", tint = MaterialTheme.colorScheme.error)
                                }
                            }
                            IconButton(onClick = { dialog = "search" }) { Icon(Icons.Default.Search, "Search notes") }
                        }
                        Destination.RECYCLE_BIN -> Unit
                        Destination.FILE_EDITOR -> {
                            IconButton(
                                onClick = {
                                    val sent = textValue.text
                                    viewModel.formatWithAi(sent) { formatted ->
                                        if (viewModel.textFieldValue.value.text == sent) {
                                            viewModel.onTextFieldValueChanged(TextFieldValue(formatted))
                                            Toast.makeText(context, "Formatted with AI", Toast.LENGTH_SHORT).show()
                                        } else {
                                            Toast.makeText(context, "Document changed while AI was working; result discarded.", Toast.LENGTH_SHORT).show()
                                        }
                                    }
                                },
                                enabled = !isFormattingAi
                            ) {
                                if (isFormattingAi) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                                else Icon(Icons.Default.AutoAwesome, "Format with AI")
                            }
                            IconButton(onClick = { viewModel.undo() }, enabled = canUndo) { Text("↶") }
                            IconButton(onClick = { viewModel.redo() }, enabled = canRedo) { Text("↷") }
                            IconButton(onClick = { viewModel.toggleSearch() }) { Icon(Icons.Default.Search, "Find") }
                            TextButton(onClick = { viewModel.saveDocument(context, onSaveAsClick) }) { Text("Save") }
                        }
                        Destination.SETTINGS -> Unit
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = MaterialTheme.colorScheme.surface)
            )
        }) { padding ->
            Box(Modifier.fillMaxSize().padding(padding).background(MaterialTheme.colorScheme.background)) {
                when (destination) {
                    Destination.NOTES -> {
                        val matches = remember(notebook, search) {
                            if (search.isBlank()) emptyList()
                            else notebook.sections.flatMap { sec -> sec.pages.map { Triple(notebook, sec, it) } }
                                .filter { it.third.title.contains(search, true) || it.third.content.contains(search, true) }
                        }

                        val dashboardCards = notebook.sections.flatMap { sec ->
                            sec.pages.filter { it.content.isNotBlank() }.map { sec to it }
                        }.filter { item ->
                            when {
                                isVaultNotebook -> when (selectedTab) {
                                    "Personal" -> isVaultPersonalRepoPath(item.first.repoPath)
                                    "Projects" -> isVaultProjectsRepoPath(item.first.repoPath)
                                    "Work" -> isVaultWorkRepoPath(item.first.repoPath)
                                    "Server Vault" -> isVaultLockedRepoPath(item.first.repoPath)
                                    else -> true
                                }
                                isProjectsNotebook -> when {
                                    selectedTab == "All repos" || selectedTab == "All notes" -> true
                                    selectedTab.equals("General", true) -> item.first.id == "projects-general" ||
                                        item.first.title.equals("General", true) ||
                                        item.first.repoPath.equals(PROJECTS_NOTEBOOK_REPO_PATH, true) ||
                                        item.first.repoPath.isBlank()
                                    else -> item.first.repoPath.equals(selectedTab, ignoreCase = true) ||
                                            item.first.title.equals(selectedTab, ignoreCase = true) ||
                                            projectLabel(item.first.repoPath).equals(selectedTab, ignoreCase = true)
                                }
                                else -> when {
                                    selectedTab == "All notes" -> true
                                    selectedTab.equals("General", true) -> item.first.title.equals("General", true) || (item.first.title.isBlank() && item.first.repoPath.isBlank()) || item.first.repoPath.equals("General", true)
                                    else -> item.first.title.equals(selectedTab, ignoreCase = true) ||
                                            item.first.repoPath.equals(selectedTab, ignoreCase = true) ||
                                            projectLabel(item.first.repoPath).equals(selectedTab, ignoreCase = true)
                                }
                            }
                        }

                        Column(
                            Modifier
                                .fillMaxSize()
                                .imePadding()
                                .padding(16.dp)
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                if (noteOpen) {
                                    TextButton(onClick = { noteOpen = false; previewMode = true }) {
                                        Icon(Icons.Default.ArrowBack, null)
                                        Text("Notes")
                                    }
                                } else {
                                    Text(notebook.title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                                    TextButton(onClick = {
                                        if (isProjectsNotebook && (selectedTab == "All repos" || selectedTab == "All notes")) {
                                            dialogValue = ""
                                            dialog = "choose_repo_for_new_note"
                                        } else {
                                            createNewNoteInActiveNotebook()
                                        }
                                    }) {
                                        Icon(Icons.Default.Add, null)
                                        Text("New note")
                                    }
                                }
                                Spacer(Modifier.weight(1f))
                            }

                            // --- TABS / REPOS BAR ---
                            if (!noteOpen && search.isBlank()) {
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(vertical = 8.dp)
                                        .horizontalScroll(rememberScrollState()),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    if (isVaultNotebook) {
                                        listOf("All notes", "Personal", "Projects", "Work", "Server Vault").forEach { tabName ->
                                            FilterChip(
                                                selected = selectedTab == tabName,
                                                onClick = { selectedTab = tabName },
                                                label = { Text(tabName) }
                                            )
                                        }
                                    } else if (isProjectsNotebook) {
                                        FilterChip(
                                            selected = selectedTab == "All repos" || selectedTab == "All notes",
                                            onClick = { selectedTab = "All repos" },
                                            label = { Text("All repos") }
                                        )
                                        FilterChip(
                                            selected = selectedTab.equals("General", true),
                                            onClick = { selectedTab = "General" },
                                            label = { Text("General") }
                                        )

                                        availableRepos.forEach { repoName ->
                                            FilterChip(
                                                selected = selectedTab == repoName,
                                                onClick = { selectedTab = repoName },
                                                label = { Text(repoName) }
                                            )
                                        }
                                    } else {
                                        FilterChip(
                                            selected = selectedTab == "All notes",
                                            onClick = { selectedTab = "All notes" },
                                            label = { Text("All notes") }
                                        )

                                        availableTabs.forEach { tabName ->
                                            val isCustom = customTabs.any { it.equals(tabName, true) }
                                            var tabMenuExpanded by remember { mutableStateOf(false) }
                                            Box {
                                                FilterChip(
                                                    selected = selectedTab == tabName,
                                                    onClick = { selectedTab = tabName },
                                                    label = {
                                                        Row(verticalAlignment = Alignment.CenterVertically) {
                                                            Text(tabName)
                                                            if (isCustom && !tabName.equals("General", true)) {
                                                                Spacer(Modifier.width(4.dp))
                                                                Icon(
                                                                    Icons.Default.MoreVert,
                                                                    contentDescription = "Tab menu",
                                                                    modifier = Modifier
                                                                        .size(16.dp)
                                                                        .clickable { tabMenuExpanded = true }
                                                                )
                                                            }
                                                        }
                                                    }
                                                )
                                                if (isCustom && !tabName.equals("General", true)) {
                                                    DropdownMenu(
                                                        expanded = tabMenuExpanded,
                                                        onDismissRequest = { tabMenuExpanded = false }
                                                    ) {
                                                        DropdownMenuItem(
                                                            text = { Text("✏️ Rename tab") },
                                                            onClick = {
                                                                tabMenuExpanded = false
                                                                dialogTargetTab = tabName
                                                                dialogValue = tabName
                                                                dialog = "rename_tab"
                                                            }
                                                        )
                                                        DropdownMenuItem(
                                                            text = { Text("🗑️ Delete tab", color = MaterialTheme.colorScheme.error) },
                                                            onClick = {
                                                                tabMenuExpanded = false
                                                                dialogTargetTab = tabName
                                                                dialog = "delete_tab"
                                                            }
                                                        )
                                                    }
                                                }
                                            }
                                        }

                                        AssistChip(
                                            onClick = {
                                                dialogValue = ""
                                                dialog = "new_tab"
                                            },
                                            label = { Text("+ New Tab") },
                                            leadingIcon = { Icon(Icons.Default.Add, null, modifier = Modifier.size(16.dp)) }
                                        )
                                    }
                                }

                                if (dashboardCards.isEmpty()) {
                                    Box(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) {
                                        Text(
                                            when {
                                                isVaultNotebook -> "No notes in Vault"
                                                selectedTab != "All notes" -> "No notes in '$selectedTab'"
                                                else -> "No notes yet"
                                            },
                                            color = MaterialTheme.colorScheme.onSurfaceVariant
                                        )
                                    }
                                } else {
                                    LazyVerticalGrid(
                                        columns = GridCells.Adaptive(minSize = 145.dp),
                                        modifier = Modifier.fillMaxWidth().weight(1f),
                                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                                        verticalArrangement = Arrangement.spacedBy(8.dp)
                                    ) {
                                        gridItems(dashboardCards, key = { "${it.first.id}:${it.second.id}" }) { item ->
                                            val effectiveRepo = item.first.repoPath.ifBlank { item.first.title }
                                            val accent = projectAccentColor(effectiveRepo)
                                            val cardColor = projectCardColor(effectiveRepo)
                                            val chipColor = projectChipColor(effectiveRepo)
                                            Card(
                                                modifier = Modifier.fillMaxWidth().heightIn(min = 90.dp).combinedClickable(
                                                    onClick = {
                                                        sectionId = item.first.id
                                                        pageId = item.second.id
                                                        noteOpen = true
                                                        previewMode = true
                                                    },
                                                    onLongClick = {
                                                        moveTargetNote = item.second
                                                        dialog = "move_note"
                                                    }
                                                ),
                                                colors = CardDefaults.cardColors(containerColor = cardColor),
                                                shape = RoundedCornerShape(10.dp)
                                            ) {
                                                Column {
                                                    Box(Modifier.fillMaxWidth().height(3.dp).background(accent))
                                                    Column(Modifier.padding(10.dp)) {
                                                        val cardImageIds = remember(item.second.content) {
                                                            NoteImageStore.extractImageIds(item.second.content)
                                                        }
                                                        val cardPreview = remember(item.second.content, cardImageIds.isNotEmpty()) {
                                                            val source = if (cardImageIds.isNotEmpty()) {
                                                                NoteImageStore.stripInternalImageMarkdown(item.second.content)
                                                            } else {
                                                                item.second.content
                                                            }
                                                            renderMarkdownCardPreview(source)
                                                        }
                                                        if (cardImageIds.isNotEmpty()) {
                                                            NoteCardThumbnail(
                                                                imageId = cardImageIds.first(),
                                                                extraCount = cardImageIds.size - 1,
                                                                serverUrl = serverUrl,
                                                                apiKey = apiKey,
                                                                modifier = Modifier.fillMaxWidth()
                                                            )
                                                            if (cardPreview.text.isNotBlank()) {
                                                                Spacer(Modifier.height(6.dp))
                                                            }
                                                        }
                                                        if (cardPreview.text.isNotBlank()) {
                                                            Text(
                                                                text = cardPreview,
                                                                maxLines = if (cardImageIds.isNotEmpty()) 3 else 6,
                                                                overflow = TextOverflow.Ellipsis,
                                                                style = MaterialTheme.typography.bodySmall,
                                                                color = MaterialTheme.colorScheme.onSurface
                                                            )
                                                        } else if (cardImageIds.isEmpty()) {
                                                            Text(
                                                                text = "Empty note",
                                                                style = MaterialTheme.typography.bodySmall,
                                                                color = MaterialTheme.colorScheme.onSurfaceVariant
                                                            )
                                                        }
                                                        Spacer(Modifier.height(6.dp))
                                                        Surface(color = chipColor, shape = RoundedCornerShape(50)) {
                                                            Text(item.first.title, Modifier.padding(horizontal = 7.dp, vertical = 3.dp), style = MaterialTheme.typography.labelSmall, color = accent, maxLines = 1)
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }

                            if (!noteOpen && search.isNotBlank()) {
                                Text(matches.size.toString() + " matching notes", color = MaterialTheme.colorScheme.primary)
                                LazyColumn(Modifier.weight(1f)) {
                                    items(matches, key = { it.third.id }) { m ->
                                        val previewHeadline = remember(m.third.content) {
                                            renderMarkdownCardPreview(m.third.content)
                                        }
                                        ListItem(
                                            headlineContent = {
                                                Text(
                                                    text = previewHeadline.ifEmpty { AnnotatedString("Empty note") },
                                                    maxLines = 2,
                                                    overflow = TextOverflow.Ellipsis
                                                )
                                            },
                                            supportingContent = { Text(m.second.title) },
                                            modifier = Modifier.combinedClickable(
                                                onClick = { sectionId = m.second.id; pageId = m.third.id; noteOpen = true; previewMode = true },
                                                onLongClick = {
                                                    moveTargetNote = m.third
                                                    dialog = "move_note"
                                                }
                                            )
                                        )
                                    }
                                }
                            }

                            if (noteOpen) {
                                val noteAccent = if (isWorkNotebook) {
                                    workNoteAccentColor(page.clientId.ifBlank { page.id })
                                } else {
                                    projectAccentColor(section.repoPath)
                                }
                                Box(Modifier.fillMaxWidth().height(3.dp).background(noteAccent, RoundedCornerShape(2.dp)))
                                Spacer(Modifier.height(6.dp))
                                Text(section.title, style = MaterialTheme.typography.titleSmall, color = noteAccent)
                                Spacer(Modifier.height(8.dp))
                                Divider()
                                val onDeleteImageAttachment: (String) -> Unit = { imageId ->
                                    val updated = NoteImageStore.removeImageReference(pageContent, imageId)
                                    savePage(body = updated)
                                    drawerScope.launch {
                                        NoteImageStore.deleteImage(context, imageId, serverUrl, apiKey)
                                    }
                                    Toast.makeText(context, "Attachment deleted", Toast.LENGTH_SHORT).show()
                                }
                                val onExtractImageText: (String, String) -> Unit = { _, extractedText ->
                                    val trimmed = extractedText.trim()
                                    if (trimmed.isEmpty()) {
                                        Toast.makeText(context, "No text found in image", Toast.LENGTH_SHORT).show()
                                    } else {
                                        val currentIds = NoteImageStore.extractImageIds(pageContent)
                                        val cleanBody = NoteImageStore.stripInternalImageMarkdown(pageContent)
                                        val newClean = if (cleanBody.isBlank()) {
                                            trimmed
                                        } else {
                                            "${cleanBody.trimEnd()}\n\n$trimmed"
                                        }
                                        savePage(body = NoteImageStore.combineBodyAndImages(newClean, currentIds))
                                        Toast.makeText(context, "Text extracted and added to note", Toast.LENGTH_SHORT).show()
                                    }
                                }
                                Box(
                                    Modifier
                                        .weight(1f)
                                        .fillMaxWidth()
                                        .padding(top = 10.dp)
                                ) {
                                    if (previewMode) {
                                        MarkdownPreview(
                                            markdown = pageContent,
                                            serverUrl = serverUrl,
                                            apiKey = apiKey,
                                            onDeleteAttachment = onDeleteImageAttachment,
                                            onTextExtracted = onExtractImageText,
                                            modifier = Modifier
                                                .fillMaxSize()
                                                .combinedClickable(
                                                    onClick = {},
                                                    onLongClick = {
                                                        val rendered = renderMarkdownAsPlainText("", pageContent)
                                                        copyToClipboard(context, "Note", rendered)
                                                        Toast.makeText(context, "Copied rendered note", Toast.LENGTH_SHORT).show()
                                                    }
                                                )
                                        )
                                    } else {
                                        val editImageIds = remember(pageContent) { NoteImageStore.extractImageIds(pageContent) }
                                        val cleanEditBody = remember(pageContent) { NoteImageStore.stripInternalImageMarkdown(pageContent) }
                                        var editDraft by remember { mutableStateOf(cleanEditBody) }
                                        LaunchedEffect(pageContent) {
                                            if (NoteImageStore.combineBodyAndImages(editDraft, editImageIds) != pageContent) {
                                                editDraft = cleanEditBody
                                            }
                                        }
                                        Column(
                                            Modifier
                                                .fillMaxSize()
                                                .verticalScroll(rememberScrollState())
                                                .imePadding()
                                        ) {
                                            BasicTextField(
                                                value = editDraft,
                                                onValueChange = { updatedClean ->
                                                    editDraft = updatedClean
                                                    savePage(body = NoteImageStore.combineBodyAndImages(updatedClean, editImageIds))
                                                },
                                                modifier = Modifier.fillMaxWidth().defaultMinSize(minHeight = 160.dp),
                                                textStyle = TextStyle(
                                                    color = MaterialTheme.colorScheme.onBackground,
                                                    fontSize = fontSize.sp,
                                                    lineHeight = (fontSize * 1.55f).sp
                                                ),
                                                cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                                                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                                                decorationBox = { inner ->
                                                    if (editDraft.isEmpty()) Text("Start writing… Markdown supports headings, lists, checklists, tables, code and links.", color = MaterialTheme.colorScheme.onSurfaceVariant)
                                                    inner()
                                                }
                                            )
                                            if (editImageIds.isNotEmpty()) {
                                                Spacer(Modifier.height(14.dp))
                                                NoteAttachmentsSection(
                                                    imageIds = editImageIds,
                                                    serverUrl = serverUrl,
                                                    apiKey = apiKey,
                                                    onDeleteAttachment = onDeleteImageAttachment,
                                                    onTextExtracted = onExtractImageText
                                                )
                                            }
                                        }
                                    }
                                    if (isFormattingAi) {
                                        Box(
                                            Modifier
                                                .fillMaxSize()
                                                .background(MaterialTheme.colorScheme.background.copy(alpha = 0.78f)),
                                            contentAlignment = Alignment.Center
                                        ) {
                                            Surface(
                                                shape = RoundedCornerShape(12.dp),
                                                tonalElevation = 6.dp,
                                                color = MaterialTheme.colorScheme.surface
                                            ) {
                                                Column(
                                                    Modifier.padding(horizontal = 24.dp, vertical = 20.dp),
                                                    horizontalAlignment = Alignment.CenterHorizontally,
                                                    verticalArrangement = Arrangement.spacedBy(12.dp)
                                                ) {
                                                    CircularProgressIndicator(Modifier.size(28.dp), strokeWidth = 3.dp)
                                                    Text("Formatting with AI…", style = MaterialTheme.typography.bodyMedium)
                                                    OutlinedButton(onClick = { viewModel.cancelAiFormatting() }) {
                                                        Text("Cancel")
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                Row(
                                    Modifier
                                        .fillMaxWidth()
                                        .horizontalScroll(rememberScrollState()),
                                    horizontalArrangement = Arrangement.spacedBy(4.dp, Alignment.End),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    if (undoAiState?.first == page.id) {
                                        TextButton(
                                            onClick = {
                                                val previous = undoAiState?.second ?: return@TextButton
                                                savePage(body = previous)
                                                undoAiState = null
                                                Toast.makeText(context, "AI formatting undone", Toast.LENGTH_SHORT).show()
                                            },
                                            enabled = !isFormattingAi
                                        ) {
                                            Icon(Icons.Default.Undo, null)
                                            Spacer(Modifier.width(4.dp))
                                            Text("Undo AI")
                                        }
                                    }
                                    TextButton(
                                        onClick = {
                                            val targetPageId = page.id
                                            val sentBody = pageContent
                                            viewModel.formatWithAi(sentBody) { formatted ->
                                                if (page.id != targetPageId || pageContent != sentBody) {
                                                    Toast.makeText(
                                                        context,
                                                        "The note changed while AI was working, so the result was discarded.",
                                                        Toast.LENGTH_SHORT
                                                    ).show()
                                                } else {
                                                    undoAiState = targetPageId to sentBody
                                                    savePage(body = formatted)
                                                    Toast.makeText(context, "Formatted with AI", Toast.LENGTH_SHORT).show()
                                                }
                                            }
                                        },
                                        enabled = !isFormattingAi
                                    ) {
                                        Icon(Icons.Default.AutoAwesome, null)
                                        Spacer(Modifier.width(4.dp))
                                        Text("Format with AI")
                                    }
                                    if (!previewMode) {
                                        TextButton(
                                            onClick = {
                                                imagePicker.launch(arrayOf("image/*"))
                                            }
                                        ) {
                                            Icon(Icons.Default.Image, null)
                                            Spacer(Modifier.width(4.dp))
                                            Text("Add Image")
                                        }
                                        TextButton(
                                            onClick = {
                                                copyToClipboard(context, "Note", pageContent)
                                                Toast.makeText(context, "Copied note with Markdown", Toast.LENGTH_SHORT).show()
                                            }
                                        ) {
                                            Icon(Icons.Default.ContentCopy, null)
                                            Spacer(Modifier.width(4.dp))
                                            Text("Copy all")
                                        }
                                    }
                                    TextButton(onClick = { previewMode = !previewMode }) {
                                        Icon(if (previewMode) Icons.Default.Edit else Icons.Default.Check, null)
                                        Text(if (previewMode) "Edit" else "Done")
                                    }
                                }
                            }
                        }
                    }
                    Destination.RECYCLE_BIN -> {
                        val filteredRecycled = remember(recycleBinNotes, recycleBinSearch) {
                            val q = recycleBinSearch.trim()
                            if (q.isEmpty()) recycleBinNotes
                            else recycleBinNotes.filter {
                                it.title.contains(q, true) ||
                                    it.body.contains(q, true) ||
                                    it.sourceLabel.contains(q, true)
                            }
                        }

                        Column(
                            Modifier
                                .fillMaxSize()
                                .imePadding()
                                .padding(16.dp),
                            verticalArrangement = Arrangement.spacedBy(10.dp)
                        ) {
                            Row(
                                Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(Modifier.weight(1f)) {
                                    Text(
                                        if (recycleBinTotalCount == 0) "Recycle Bin is empty"
                                        else if (recycleBinNotes.size < recycleBinTotalCount)
                                            "Showing ${recycleBinNotes.size} of $recycleBinTotalCount deleted notes"
                                        else "$recycleBinTotalCount deleted note${if (recycleBinTotalCount == 1) "" else "s"}",
                                        style = MaterialTheme.typography.titleSmall,
                                        fontWeight = FontWeight.SemiBold
                                    )
                                    Text(
                                        if (recycleBinRetentionDays == 0) "Kept indefinitely on server"
                                        else "Auto-deleted after $recycleBinRetentionDays day${if (recycleBinRetentionDays == 1) "" else "s"}",
                                        style = MaterialTheme.typography.bodySmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant
                                    )
                                }
                                TextButton(
                                    onClick = { showEmptyRecycleBinConfirm = true },
                                    enabled = recycleBinTotalCount > 0 && !isLoadingRecycleBin
                                ) {
                                    Text(
                                        "Empty",
                                        color = if (recycleBinTotalCount > 0 && !isLoadingRecycleBin)
                                            MaterialTheme.colorScheme.error
                                        else MaterialTheme.colorScheme.onSurfaceVariant
                                    )
                                }
                            }

                            OutlinedTextField(
                                value = recycleBinSearch,
                                onValueChange = { recycleBinSearch = it },
                                modifier = Modifier.fillMaxWidth(),
                                label = { Text("Search loaded recycled notes") },
                                singleLine = true,
                                trailingIcon = if (recycleBinSearch.isNotEmpty()) {
                                    {
                                        IconButton(onClick = { recycleBinSearch = "" }) {
                                            Icon(Icons.Default.Close, "Clear search")
                                        }
                                    }
                                } else null
                            )

                            if (recycleBinError != null) {
                                Surface(
                                    color = MaterialTheme.colorScheme.errorContainer,
                                    shape = RoundedCornerShape(10.dp),
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Row(
                                        Modifier.padding(12.dp),
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        Text(
                                            recycleBinError ?: "",
                                            color = MaterialTheme.colorScheme.onErrorContainer,
                                            style = MaterialTheme.typography.bodySmall,
                                            modifier = Modifier.weight(1f)
                                        )
                                        TextButton(onClick = { viewModel.loadRecycleBin(context, loadMore = false) }) {
                                            Text("Retry")
                                        }
                                    }
                                }
                            }

                            if (isLoadingRecycleBin && recycleBinNotes.isEmpty()) {
                                Box(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) {
                                    CircularProgressIndicator()
                                }
                            } else if (filteredRecycled.isEmpty()) {
                                Box(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) {
                                    Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                        Text(
                                            when {
                                                recycleBinSearch.isNotBlank() -> "No matching recycled notes"
                                                recycleBinOlderCount > 0 -> "No deleted notes in the last 30 days"
                                                else -> "Recycle Bin is empty"
                                            },
                                            style = MaterialTheme.typography.titleMedium
                                        )
                                        Text(
                                            when {
                                                recycleBinOlderCount > 0 -> "$recycleBinOlderCount older deleted note${if (recycleBinOlderCount == 1) "" else "s"} available."
                                                recycleBinSearch.isNotBlank() -> "Try clearing your search filter."
                                                else -> "Deleted notes will appear here so you can restore them."
                                            },
                                            style = MaterialTheme.typography.bodySmall,
                                            color = MaterialTheme.colorScheme.onSurfaceVariant
                                        )
                                        if (recycleBinHasMore) {
                                            OutlinedButton(
                                                onClick = { viewModel.loadRecycleBin(context, loadMore = true) },
                                                enabled = !isLoadingMoreRecycleBin
                                            ) {
                                                if (isLoadingMoreRecycleBin) {
                                                    CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                                    Spacer(Modifier.width(8.dp))
                                                }
                                                Text(
                                                    if (recycleBinOlderCount > 0) "Load older 30 days ($recycleBinOlderCount older)"
                                                    else "Load older 30 days"
                                                )
                                            }
                                        }
                                    }
                                }
                            } else {
                                LazyColumn(
                                    modifier = Modifier.fillMaxWidth().weight(1f),
                                    verticalArrangement = Arrangement.spacedBy(10.dp)
                                ) {
                                    items(filteredRecycled, key = { it.id }) { item ->
                                        val accent = projectAccentColor(item.repoPath)
                                        val cardColor = projectCardColor(item.repoPath)
                                        val chipColor = projectChipColor(item.repoPath)
                                        val previewText = remember(item.body) {
                                            val stripped = NoteImageStore.stripInternalImageMarkdown(item.body)
                                            renderMarkdownCardPreview(stripped)
                                        }

                                        Card(
                                            modifier = Modifier.fillMaxWidth(),
                                            colors = CardDefaults.cardColors(containerColor = cardColor),
                                            shape = RoundedCornerShape(12.dp)
                                        ) {
                                            Column {
                                                Box(Modifier.fillMaxWidth().height(3.dp).background(accent))
                                                Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                                    Row(
                                                        Modifier.fillMaxWidth(),
                                                        verticalAlignment = Alignment.CenterVertically,
                                                        horizontalArrangement = Arrangement.SpaceBetween
                                                    ) {
                                                        Surface(color = chipColor, shape = RoundedCornerShape(50)) {
                                                            Text(
                                                                item.sourceLabel,
                                                                Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
                                                                style = MaterialTheme.typography.labelSmall,
                                                                color = accent,
                                                                maxLines = 1,
                                                                overflow = TextOverflow.Ellipsis
                                                            )
                                                        }
                                                        Text(
                                                            item.formattedDeletedDate,
                                                            style = MaterialTheme.typography.labelSmall,
                                                            color = MaterialTheme.colorScheme.onSurfaceVariant
                                                        )
                                                    }
                                                    if (item.title.isNotBlank()) {
                                                        Text(
                                                            item.title,
                                                            style = MaterialTheme.typography.titleSmall,
                                                            fontWeight = FontWeight.SemiBold,
                                                            maxLines = 1,
                                                            overflow = TextOverflow.Ellipsis
                                                        )
                                                    }
                                                    if (previewText.text.isNotBlank()) {
                                                        Text(
                                                            text = previewText,
                                                            maxLines = 4,
                                                            overflow = TextOverflow.Ellipsis,
                                                            style = MaterialTheme.typography.bodySmall,
                                                            color = MaterialTheme.colorScheme.onSurface
                                                        )
                                                    } else {
                                                        Text(
                                                            "Empty note",
                                                            style = MaterialTheme.typography.bodySmall,
                                                            color = MaterialTheme.colorScheme.onSurfaceVariant
                                                        )
                                                    }
                                                    Row(
                                                        Modifier.fillMaxWidth(),
                                                        horizontalArrangement = Arrangement.End,
                                                        verticalAlignment = Alignment.CenterVertically
                                                    ) {
                                                        TextButton(onClick = { permanentDeleteTarget = item }) {
                                                            Text("Delete forever", color = MaterialTheme.colorScheme.error)
                                                        }
                                                        Spacer(Modifier.width(8.dp))
                                                        FilledTonalButton(onClick = { viewModel.restoreFromRecycleBin(context, item) }) {
                                                            Icon(Icons.Default.RestoreFromTrash, null, modifier = Modifier.size(16.dp))
                                                            Spacer(Modifier.width(6.dp))
                                                            Text("Restore")
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }

                                    if (recycleBinHasMore) {
                                        item(key = "load-older-footer") {
                                            Box(
                                                Modifier.fillMaxWidth().padding(vertical = 8.dp),
                                                contentAlignment = Alignment.Center
                                            ) {
                                                OutlinedButton(
                                                    onClick = { viewModel.loadRecycleBin(context, loadMore = true) },
                                                    enabled = !isLoadingMoreRecycleBin
                                                ) {
                                                    if (isLoadingMoreRecycleBin) {
                                                        CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                                        Spacer(Modifier.width(8.dp))
                                                    }
                                                    Text(
                                                        if (recycleBinOlderCount > 0) "Load older 30 days ($recycleBinOlderCount older)"
                                                        else "Load older 30 days"
                                                    )
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    Destination.FILE_EDITOR -> {
                        Column(
                            Modifier
                                .fillMaxSize()
                                .imePadding()
                                .padding(12.dp)
                        ) {
                            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                Button(onClick = onOpenClick) { Text("Open") }
                                OutlinedButton(onClick = viewModel::requestNewDocument) { Text("New") }
                                OutlinedButton(onClick = onSaveAsClick) { Text("Save As") }
                            }
                            if (searchVisible) Row(verticalAlignment = Alignment.CenterVertically) {
                                OutlinedTextField(
                                    searchQuery,
                                    viewModel::updateSearchQuery,
                                    Modifier.weight(1f),
                                    label = { Text("Find in document") },
                                    singleLine = true,
                                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences)
                                )
                                TextButton(onClick = viewModel::toggleSearch) { Text("Close") }
                            }
                            documentError?.let { Text(it, color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(vertical = 8.dp)) }
                            if (document.isBinaryWarning) Text("Warning: this file appears to contain binary data. Editing is allowed, but saving over the original is disabled.", color = MaterialTheme.colorScheme.error)
                            Text(
                                document.fileName,
                                style = MaterialTheme.typography.titleMedium,
                                fontWeight = FontWeight.SemiBold,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.fillMaxWidth().padding(top = 8.dp)
                            )
                            Text(
                                buildString {
                                    if (document.isModified) append("Unsaved changes • ")
                                    append("${document.lineCount} lines • ${document.wordCount} words • ${document.formattedSize}")
                                },
                                style = MaterialTheme.typography.labelSmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.padding(top = 2.dp, bottom = 8.dp)
                            )
                            BoxWithConstraints(
                                Modifier
                                    .weight(1f)
                                    .fillMaxWidth()
                                    .background(MaterialTheme.colorScheme.surface, RoundedCornerShape(10.dp))
                                    .padding(12.dp)
                            ) {
                                val editorMinHeight = maxHeight
                                Box(
                                    Modifier
                                        .fillMaxSize()
                                        .verticalScroll(rememberScrollState())
                                ) {
                                    BasicTextField(
                                        value = textValue,
                                        onValueChange = viewModel::onTextFieldValueChanged,
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .defaultMinSize(minHeight = editorMinHeight),
                                        textStyle = TextStyle(fontFamily = FontFamily.Monospace, fontSize = fontSize.sp, color = MaterialTheme.colorScheme.onSurface, lineHeight = 21.sp),
                                        cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                                        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                                        decorationBox = { innerTextField ->
                                            if (textValue.text.isEmpty()) {
                                                Text(
                                                    "Start typing…",
                                                    style = TextStyle(
                                                        fontFamily = FontFamily.Monospace,
                                                        fontSize = fontSize.sp,
                                                        color = MaterialTheme.colorScheme.onSurfaceVariant
                                                    )
                                                )
                                            }
                                            innerTextField()
                                        }
                                    )
                                }
                            }
                        }
                    }
                    Destination.SETTINGS -> {
                        Column(
                            Modifier
                                .fillMaxSize()
                                .verticalScroll(rememberScrollState())
                                .imePadding()
                                .padding(20.dp),
                            verticalArrangement = Arrangement.spacedBy(14.dp)
                        ) {
                            Text("xRepoNotes server", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                            OutlinedTextField(
                                serverUrlDraft,
                                { serverUrlDraft = it },
                                Modifier.fillMaxWidth(),
                                label = { Text("Server URL") },
                                singleLine = true
                            )
                            OutlinedTextField(
                                apiKeyDraft,
                                { apiKeyDraft = it },
                                Modifier.fillMaxWidth(),
                                label = { Text("xRepoNotes API key") },
                                singleLine = true,
                                visualTransformation = PasswordVisualTransformation()
                            )
                            Text(
                                "The API key is encrypted with Android Keystore on this device.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                OutlinedButton(onClick = { viewModel.updateServerUrl(context, serverUrlDraft) }) {
                                    Text("Save URL")
                                }
                                OutlinedButton(onClick = { viewModel.updateApiKey(context, apiKeyDraft) }) {
                                    Text("Save key")
                                }
                                TextButton(onClick = {
                                    apiKeyDraft = ""
                                    viewModel.updateApiKey(context, "")
                                }) {
                                    Text("Clear key")
                                }
                            }
                            Button(
                                onClick = {
                                    persistNotebooks(notebooks)
                                    viewModel.updateServerUrl(context, serverUrlDraft)
                                    viewModel.updateApiKey(context, apiKeyDraft)
                                    viewModel.triggerManualSync(context)
                                },
                                enabled = !syncing,
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Icon(Icons.Default.Sync, null)
                                Spacer(Modifier.width(8.dp))
                                Text(if (syncing) "Syncing…" else "Sync now")
                            }
                            Divider()
                            Text("Recycle Bin", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                            Text(
                                "Deleted notes are stored in the Server Recycle Bin before automatic cleanup. 0 keeps deleted notes indefinitely (default: 365 days / 1 year). Synced across PC and Android.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            OutlinedTextField(
                                value = retentionDaysDraft,
                                onValueChange = { input ->
                                    if (input.all { it.isDigit() } && input.length <= 5) {
                                        retentionDaysDraft = input
                                    }
                                },
                                modifier = Modifier.fillMaxWidth(),
                                label = { Text("Retention (days, 0 = indefinitely)") },
                                singleLine = true,
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                            )
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .horizontalScroll(rememberScrollState()),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                listOf(30 to "30d", 90 to "90d", 365 to "1 year", 0 to "Forever").forEach { (days, label) ->
                                    FilterChip(
                                        selected = retentionDaysDraft == days.toString(),
                                        onClick = { retentionDaysDraft = days.toString() },
                                        label = { Text(label) }
                                    )
                                }
                            }
                            Button(
                                onClick = {
                                    val parsed = retentionDaysDraft.toIntOrNull()
                                    if (parsed == null || parsed < 0 || parsed > 36500) {
                                        Toast.makeText(context, "Enter a number between 0 and 36500", Toast.LENGTH_SHORT).show()
                                    } else {
                                        viewModel.updateRecycleBinRetentionDays(context, parsed)
                                    }
                                },
                                enabled = !isSavingRetention,
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                if (isSavingRetention) {
                                    CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                    Spacer(Modifier.width(8.dp))
                                    Text("Saving retention…")
                                } else {
                                    Text("Save retention")
                                }
                            }
                            Divider()
                            Text("AI Configuration", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                            Text(
                                "Configured for xAssistant by default (or enter any OpenAI/Ollama-compatible server URL, or leave blank for Gemini cloud).",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            OutlinedTextField(
                                value = aiUrlDraft,
                                onValueChange = { aiUrlDraft = it },
                                modifier = Modifier.fillMaxWidth(),
                                label = { Text("AI Server URL") },
                                placeholder = { Text("https://inference.server.local") },
                                singleLine = true
                            )
                            Box(Modifier.fillMaxWidth()) {
                                OutlinedTextField(
                                    value = aiModelDraft,
                                    onValueChange = { aiModelDraft = it },
                                    modifier = Modifier.fillMaxWidth(),
                                    label = { Text("AI Model Name") },
                                    placeholder = { Text("xAssistant") },
                                    singleLine = true,
                                    trailingIcon = if (aiModels.isNotEmpty()) {
                                        {
                                            IconButton(onClick = { aiModelMenuExpanded = !aiModelMenuExpanded }) {
                                                Icon(Icons.Default.ArrowDropDown, "Choose model")
                                            }
                                        }
                                    } else null
                                )
                                DropdownMenu(
                                    expanded = aiModelMenuExpanded,
                                    onDismissRequest = { aiModelMenuExpanded = false }
                                ) {
                                    aiModels.forEach { m ->
                                        DropdownMenuItem(
                                            text = { Text(m) },
                                            onClick = {
                                                aiModelDraft = m
                                                aiModelMenuExpanded = false
                                            }
                                        )
                                    }
                                }
                            }
                            OutlinedTextField(
                                value = aiKeyDraft,
                                onValueChange = { aiKeyDraft = it },
                                modifier = Modifier.fillMaxWidth(),
                                label = { Text("AI API Key") },
                                singleLine = true,
                                visualTransformation = if (aiKeyVisible) VisualTransformation.None else PasswordVisualTransformation(),
                                trailingIcon = {
                                    IconButton(onClick = { aiKeyVisible = !aiKeyVisible }) {
                                        Icon(
                                            if (aiKeyVisible) Icons.Default.VisibilityOff else Icons.Default.Visibility,
                                            if (aiKeyVisible) "Hide key" else "Show key"
                                        )
                                    }
                                }
                            )
                            Text(
                                when {
                                    aiKeyDraft.trim() != aiApiKey.trim() -> "Unsaved API key changes — tap Save AI settings to store encrypted."
                                    aiApiKey.isNotBlank() -> "AI API key is saved encrypted with Android Keystore."
                                    else -> "Required for Gemini cloud or authenticated AI servers. Stored encrypted."
                                },
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                OutlinedButton(
                                    onClick = { viewModel.fetchAiModels(aiUrlDraft, aiKeyDraft, silent = false) },
                                    enabled = !isFetchingAiModels && !isTestingAiConnection,
                                    modifier = Modifier.weight(1f)
                                ) {
                                    if (isFetchingAiModels) {
                                        CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                        Spacer(Modifier.width(6.dp))
                                        Text("Fetching…")
                                    } else {
                                        Text("Fetch models")
                                    }
                                }
                                OutlinedButton(
                                    onClick = { viewModel.testAiConnection(aiUrlDraft, aiKeyDraft, aiModelDraft) },
                                    enabled = !isTestingAiConnection && !isFetchingAiModels,
                                    modifier = Modifier.weight(1f)
                                ) {
                                    if (isTestingAiConnection) {
                                        CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                        Spacer(Modifier.width(6.dp))
                                        Text("Testing…")
                                    } else {
                                        Text("Test connection")
                                    }
                                }
                            }
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Button(
                                    onClick = { viewModel.saveAiConfig(context, aiUrlDraft, aiModelDraft, aiKeyDraft) },
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(Icons.Default.AutoAwesome, null)
                                    Spacer(Modifier.width(8.dp))
                                    Text("Save AI settings")
                                }
                                TextButton(
                                    onClick = {
                                        aiKeyDraft = ""
                                        viewModel.clearAiKey(context)
                                    }
                                ) {
                                    Text("Clear key")
                                }
                            }
                            Divider()
                            Text("Font size: " + fontSize.toInt() + " sp")
                            Slider(fontSize, { fontSize = it }, valueRange = 12f..24f)
                            Divider()
                            Text("Appearance", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                listOf("Dark", "Light", "System").forEach { choice ->
                                    FilterChip(
                                        selected = themeChoice == choice,
                                        onClick = {
                                            themeChoice = choice
                                            preferences.edit().putString("theme", choice).apply()
                                            legacyPreferences.edit().putString("theme", choice).apply()
                                        },
                                        label = { Text(choice) }
                                    )
                                }
                            }
                            Divider()
                            Text("About", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                            Text("xRepoNotes — personal, projects, and work notebooks with Markdown notes.", color = MaterialTheme.colorScheme.onSurfaceVariant)
                            Text("Version 1.1", style = MaterialTheme.typography.labelSmall)
                        }
                    }
                }
            }
        }
    }

    if (deleteTarget != null) {
        val target = deleteTarget!!
        AlertDialog(
            onDismissRequest = { deleteTarget = null },
            title = { Text("Delete note?") },
            text = { Text("This note will be moved to the Recycle Bin on the server.") },
            confirmButton = {
                TextButton(onClick = {
                    val updated = notebooks.map { nb ->
                        nb.copy(sections = nb.sections.map { sec ->
                            val remainingPages = sec.pages.filterNot { it.id == target.id }
                            sec.copy(pages = remainingPages.ifEmpty { listOf(NotePage()) })
                        })
                    }
                    notebooks = updated
                    persistNotebooks(updated)
                    viewModel.deleteNotebookNote(context, target)
                    noteOpen = false
                    previewMode = true
                    deleteTarget = null
                }) { Text("Delete", color = MaterialTheme.colorScheme.error) }
            },
            dismissButton = { TextButton(onClick = { deleteTarget = null }) { Text("Cancel") } }
        )
    }

    if (permanentDeleteTarget != null) {
        val target = permanentDeleteTarget!!
        AlertDialog(
            onDismissRequest = { permanentDeleteTarget = null },
            title = { Text("Delete permanently?") },
            text = { Text("“${target.displayTitle}” will be permanently deleted from the Server Recycle Bin and cannot be recovered.") },
            confirmButton = {
                TextButton(onClick = {
                    viewModel.permanentlyDeleteFromRecycleBin(context, target)
                    permanentDeleteTarget = null
                }) { Text("Delete forever", color = MaterialTheme.colorScheme.error) }
            },
            dismissButton = { TextButton(onClick = { permanentDeleteTarget = null }) { Text("Cancel") } }
        )
    }

    if (showEmptyRecycleBinConfirm) {
        AlertDialog(
            onDismissRequest = { showEmptyRecycleBinConfirm = false },
            title = { Text("Empty Recycle Bin?") },
            text = { Text("All $recycleBinTotalCount note(s) in the Recycle Bin will be permanently deleted and cannot be recovered.") },
            confirmButton = {
                TextButton(onClick = {
                    viewModel.emptyRecycleBin(context)
                    showEmptyRecycleBinConfirm = false
                }) { Text("Empty Recycle Bin", color = MaterialTheme.colorScheme.error) }
            },
            dismissButton = { TextButton(onClick = { showEmptyRecycleBinConfirm = false }) { Text("Cancel") } }
        )
    }

    when (dialog) {
        "search" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("Search notes") },
            text = {
                OutlinedTextField(
                    search,
                    { search = it },
                    placeholder = { Text("Page title or content") },
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences)
                )
            },
            confirmButton = { TextButton(onClick = { dialog = "" }) { Text("Done") } }
        )
        "new_tab" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("New Tab") },
            text = {
                OutlinedTextField(
                    value = dialogValue,
                    onValueChange = { dialogValue = it },
                    label = { Text("Tab Name") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words)
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    val newName = dialogValue.trim()
                    if (tabStore.addCustomTab(activeScope, newName)) {
                        refreshTabs()
                        selectedTab = newName
                    } else {
                        Toast.makeText(context, "Invalid or duplicate tab name", Toast.LENGTH_SHORT).show()
                    }
                    dialog = ""
                }) { Text("Add") }
            },
            dismissButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
        "rename_tab" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("Rename Tab") },
            text = {
                OutlinedTextField(
                    value = dialogValue,
                    onValueChange = { dialogValue = it },
                    label = { Text("New Name") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words)
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    val newName = dialogValue.trim()
                    val oldName = dialogTargetTab
                    if (tabStore.renameCustomTab(activeScope, oldName, newName)) {
                        val now = System.currentTimeMillis()
                        val updated = notebooks.map { nb ->
                            if (nb.id != notebook.id) nb
                            else nb.copy(sections = nb.sections.map { sec ->
                                if (sec.title.equals(oldName, true)) {
                                    sec.copy(
                                        title = newName,
                                        repoPath = if (isWorkNotebook) encodeWorkTabRepoPath(newName) else encodePersonalTabRepoPath(newName),
                                        pages = sec.pages.map { p -> p.copy(updatedAt = now, isDirty = true) }
                                    )
                                } else sec
                            })
                        }
                        notebooks = updated
                        persistNotebooks(updated)
                        viewModel.scheduleAutoSync(context)
                        refreshTabs()
                        selectedTab = newName
                    } else {
                        Toast.makeText(context, "Invalid or duplicate tab name", Toast.LENGTH_SHORT).show()
                    }
                    dialog = ""
                }) { Text("Rename") }
            },
            dismissButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
        "delete_tab" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("Delete Tab?") },
            text = { Text("Are you sure you want to delete tab '$dialogTargetTab'? Notes in this tab will be moved to 'General'.") },
            confirmButton = {
                TextButton(onClick = {
                    val oldTab = dialogTargetTab
                    tabStore.deleteCustomTab(activeScope, oldTab)
                    val now = System.currentTimeMillis()
                    val updated = notebooks.map { nb ->
                        if (nb.id != notebook.id) nb
                        else {
                            val movedPages = nb.sections
                                .filter { it.title.equals(oldTab, true) }
                                .flatMap { it.pages }
                                .filterNot { (it.title.isBlank() || it.title.equals("New page", true) || it.title.equals("New note", true)) && it.content.isBlank() && it.pcId == 0L }
                                .map { it.copy(updatedAt = now, isDirty = true) }
                            val remainingSections = nb.sections.filterNot { it.title.equals(oldTab, true) }
                            val withMoved = remainingSections.map { sec ->
                                val isGen = sec.title.equals("General", true) || sec.id == "general" || sec.id == "work-general"
                                if (isGen && movedPages.isNotEmpty()) {
                                    sec.copy(
                                        pages = sec.pages.filterNot { (it.title.isBlank() || it.title.equals("New page", true) || it.title.equals("New note", true)) && it.content.isBlank() && it.pcId == 0L } + movedPages
                                    )
                                } else sec
                            }
                            nb.copy(sections = withMoved)
                        }
                    }
                    notebooks = updated
                    persistNotebooks(updated)
                    viewModel.scheduleAutoSync(context)
                    refreshTabs()
                    selectedTab = "General"
                    dialog = ""
                }) { Text("Delete", color = MaterialTheme.colorScheme.error) }
            },
            dismissButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
        "move_note" -> {
            val targetNote = moveTargetNote ?: page
            val isProjectsNotebook = notebook.title.equals("Projects Notebook", true)
            val isWorkNotebook = notebook.title.equals("Work Notebook", true)
            val isVaultNotebook = notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true)

            val activeSectionsOrTabs = when {
                isProjectsNotebook -> listOf("General") + availableRepos
                isWorkNotebook -> availableTabs
                isVaultNotebook -> listOf("Personal", "Projects", "Work", "Server Vault")
                else -> availableTabs
            }

            AlertDialog(
                onDismissRequest = { dialog = "" },
                title = { Text("Move note") },
                text = {
                    Column(
                        Modifier.verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Text(
                            if (isProjectsNotebook) "Move to repository in Projects Notebook:"
                            else "Move to tab in ${notebook.title}:",
                            fontWeight = FontWeight.Bold,
                            style = MaterialTheme.typography.bodyMedium
                        )
                        Divider()

                        activeSectionsOrTabs.forEach { tabOrRepo ->
                            TextButton(
                                onClick = {
                                    moveNoteToTarget(targetNote, notebook.title, tabOrRepo)
                                    dialog = ""
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text(tabOrRepo, modifier = Modifier.fillMaxWidth()) }
                        }

                        if (isProjectsNotebook) {
                            TextButton(
                                onClick = {
                                    dialogValue = ""
                                    dialog = "new_repo_and_move"
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("＋ Create new repo & move…", modifier = Modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.primary) }
                        } else if (!isVaultNotebook) {
                            TextButton(
                                onClick = {
                                    dialogValue = ""
                                    dialog = "new_tab_and_move"
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("＋ Create new tab & move…", modifier = Modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.primary) }
                        }

                        Spacer(Modifier.height(8.dp))
                        Divider()
                        Text("Move to another notebook:", fontWeight = FontWeight.Bold, style = MaterialTheme.typography.bodyMedium)

                        if (!notebook.title.equals("Personal Notebook", true)) {
                            TextButton(
                                onClick = {
                                    moveNoteToTarget(targetNote, "Personal Notebook", "General")
                                    dialog = ""
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("Personal Notebook", modifier = Modifier.fillMaxWidth()) }
                        }
                        if (!notebook.title.equals("Projects Notebook", true)) {
                            TextButton(
                                onClick = {
                                    moveNoteToTarget(targetNote, "Projects Notebook", "General")
                                    dialog = ""
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("Projects Notebook", modifier = Modifier.fillMaxWidth()) }
                        }
                        if (!notebook.title.equals("Work Notebook", true)) {
                            TextButton(
                                onClick = {
                                    moveNoteToTarget(targetNote, "Work Notebook", "General")
                                    dialog = ""
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("Work Notebook", modifier = Modifier.fillMaxWidth()) }
                        }
                        if (!notebook.title.equals(VaultNotebookStore.VAULT_TITLE, true)) {
                            TextButton(
                                onClick = {
                                    val vaultTarget = when {
                                        notebook.title.equals("Work Notebook", true) -> VAULT_WORK_REPO_PATH
                                        notebook.title.equals("Projects Notebook", true) -> VAULT_PROJECTS_REPO_PATH
                                        else -> VAULT_PERSONAL_REPO_PATH
                                    }
                                    moveNoteToTarget(targetNote, VaultNotebookStore.VAULT_TITLE, vaultTarget)
                                    dialog = ""
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("Vault 🔒", modifier = Modifier.fillMaxWidth()) }
                        }
                    }
                },
                confirmButton = { TextButton(onClick = { dialog = "" }) { Text("Close") } }
            )
        }
        "new_tab_and_move" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("New Tab & Move") },
            text = {
                OutlinedTextField(
                    value = dialogValue,
                    onValueChange = { dialogValue = it },
                    label = { Text("Tab Name") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words)
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    val newName = dialogValue.trim()
                    if (newName.isNotBlank()) {
                        tabStore.addCustomTab(activeScope, newName)
                        refreshTabs()
                        selectedTab = newName
                        val targetNote = moveTargetNote ?: page
                        moveNoteToTarget(targetNote, notebook.title, newName)
                    } else {
                        Toast.makeText(context, "Tab name cannot be blank", Toast.LENGTH_SHORT).show()
                    }
                    dialog = ""
                }) { Text("Create & Move") }
            },
            dismissButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
        "new_repo_and_move" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("New Repo & Move") },
            text = {
                OutlinedTextField(
                    value = dialogValue,
                    onValueChange = { dialogValue = it },
                    label = { Text("Repository Name / Path") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words)
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    val newRepo = dialogValue.trim()
                    if (newRepo.isNotBlank()) {
                        val targetNote = moveTargetNote ?: page
                        moveNoteToTarget(targetNote, "Projects Notebook", newRepo)
                    } else {
                        Toast.makeText(context, "Repository name cannot be blank", Toast.LENGTH_SHORT).show()
                    }
                    dialog = ""
                }) { Text("Create & Move") }
            },
            dismissButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
        "choose_repo_for_new_note" -> AlertDialog(
            onDismissRequest = { dialog = "" },
            title = { Text("Select Project for Note") },
            text = {
                val query = dialogValue.trim()
                val filteredRepos = remember(availableRepos, query) {
                    if (query.isBlank()) availableRepos
                    else availableRepos.filter { it.contains(query, ignoreCase = true) }
                }
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = dialogValue,
                        onValueChange = { dialogValue = it },
                        label = { Text("Filter projects") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Column(
                        Modifier
                            .heightIn(max = 320.dp)
                            .verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(2.dp)
                    ) {
                        if (query.isBlank() || "General".contains(query, ignoreCase = true)) {
                            TextButton(
                                onClick = {
                                    dialog = ""
                                    selectedTab = "General"
                                    createNewNoteInActiveNotebook("General")
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text("General", modifier = Modifier.fillMaxWidth()) }
                        }
                        filteredRepos.forEach { repoName ->
                            TextButton(
                                onClick = {
                                    dialog = ""
                                    selectedTab = repoName
                                    createNewNoteInActiveNotebook(repoName)
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) { Text(repoName, modifier = Modifier.fillMaxWidth()) }
                        }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { dialog = "" }) { Text("Cancel") } }
        )
    }

    if (aiDialogInfo != null) {
        val info = aiDialogInfo!!
        AlertDialog(
            onDismissRequest = { viewModel.dismissAiDialog() },
            title = { Text(info.title) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(info.message)
                }
            },
            confirmButton = {
                if (info.offerOpenSettings) {
                    TextButton(onClick = {
                        viewModel.dismissAiDialog()
                        noteOpen = false
                        destination = Destination.SETTINGS
                    }) { Text("Open settings") }
                } else {
                    TextButton(onClick = { viewModel.dismissAiDialog() }) { Text("OK") }
                }
            },
            dismissButton = if (info.offerOpenSettings) {
                { TextButton(onClick = { viewModel.dismissAiDialog() }) { Text("Cancel") } }
            } else null
        )
    }

    if (showUnsaved) {
        AlertDialog(
            onDismissRequest = { viewModel.dismissUnsavedDialog() },
            title = { Text("Unsaved changes") },
            text = { Text("The current document has unsaved changes. Save them before continuing?") },
            confirmButton = {
                TextButton(onClick = {
                    viewModel.dismissUnsavedDialog()
                    viewModel.saveDocument(context, onSaveAsClick)
                }) { Text("Save") }
            },
            dismissButton = {
                Row {
                    TextButton(onClick = { viewModel.confirmPendingAction(context) }) { Text("Discard", color = MaterialTheme.colorScheme.error) }
                    TextButton(onClick = { viewModel.dismissUnsavedDialog() }) { Text("Cancel") }
                }
            }
        )
    }
}

@Composable
private fun NoteCardThumbnail(
    imageId: String,
    extraCount: Int = 0,
    serverUrl: String,
    apiKey: String,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    var bitmap by remember(imageId, serverUrl, apiKey) { mutableStateOf<android.graphics.Bitmap?>(NoteImageStore.getCachedThumbnail(imageId)) }
    var isLoading by remember(imageId, serverUrl, apiKey) { mutableStateOf(bitmap == null) }

    LaunchedEffect(imageId, serverUrl, apiKey) {
        if (bitmap == null) {
            isLoading = true
            bitmap = NoteImageStore.loadThumbnailBitmap(context, imageId, serverUrl, apiKey)
            isLoading = false
        }
    }

    Box(
        modifier = modifier
            .fillMaxWidth()
            .height(130.dp)
            .clip(RoundedCornerShape(8.dp))
            .background(MaterialTheme.colorScheme.surfaceVariant)
    ) {
        val currentBitmap = bitmap
        if (currentBitmap != null) {
            Image(
                bitmap = currentBitmap.asImageBitmap(),
                contentDescription = "Thumbnail",
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize()
            )
        } else if (isLoading) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                CircularProgressIndicator(modifier = Modifier.size(24.dp), strokeWidth = 2.dp)
            }
        } else {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Icon(
                    imageVector = Icons.Default.BrokenImage,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f)
                )
            }
        }

        if (extraCount > 0) {
            Surface(
                color = androidx.compose.ui.graphics.Color.Black.copy(alpha = 0.65f),
                shape = RoundedCornerShape(4.dp),
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(6.dp)
            ) {
                Text(
                    text = "+$extraCount",
                    color = androidx.compose.ui.graphics.Color.White,
                    style = MaterialTheme.typography.labelSmall,
                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                )
            }
        }
    }
}

@Composable
private fun NoteAttachmentsSection(
    imageIds: List<String>,
    serverUrl: String,
    apiKey: String,
    onDeleteAttachment: ((String) -> Unit)? = null,
    onTextExtracted: ((String, String) -> Unit)? = null,
    modifier: Modifier = Modifier
) {
    if (imageIds.isEmpty()) return
    Column(
        modifier = modifier.fillMaxWidth(),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.6f))
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            Icon(
                imageVector = Icons.Default.AttachFile,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.primary,
                modifier = Modifier.size(18.dp)
            )
            Text(
                text = "Attachments (${imageIds.size})",
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.SemiBold,
                color = MaterialTheme.colorScheme.onSurface
            )
            Text(
                text = "• Tap image to zoom",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
        imageIds.forEachIndexed { index, imageId ->
            NoteImageView(
                imageId = imageId,
                attachmentLabel = "Image ${index + 1}",
                serverUrl = serverUrl,
                apiKey = apiKey,
                onDelete = onDeleteAttachment?.let { cb -> { cb(imageId) } },
                onTextExtracted = onTextExtracted?.let { cb -> { text -> cb(imageId, text) } },
                modifier = Modifier.fillMaxWidth()
            )
        }
    }
}

@Composable
private fun NoteImageView(
    imageId: String,
    serverUrl: String,
    apiKey: String,
    attachmentLabel: String = "Image",
    onDelete: (() -> Unit)? = null,
    onTextExtracted: ((String) -> Unit)? = null,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var bitmap by remember(imageId, serverUrl, apiKey) { mutableStateOf<android.graphics.Bitmap?>(null) }
    var isLoading by remember(imageId, serverUrl, apiKey) { mutableStateOf(true) }
    var showFullDialog by remember { mutableStateOf(false) }
    var isExtractingOcr by remember { mutableStateOf(false) }

    LaunchedEffect(imageId, serverUrl, apiKey) {
        isLoading = true
        bitmap = NoteImageStore.loadImageBitmap(context, imageId, serverUrl, apiKey)
            ?: NoteImageStore.loadThumbnailBitmap(context, imageId, serverUrl, apiKey, maxDimension = 512)
        isLoading = false
    }

    fun runOcr(closeDialogOnDone: Boolean = false) {
        val currentBitmap = bitmap ?: return
        if (isExtractingOcr || onTextExtracted == null) return
        scope.launch {
            isExtractingOcr = true
            try {
                val extracted = ImageOcrHelper.extractText(currentBitmap)
                onTextExtracted(extracted)
                if (closeDialogOnDone && extracted.isNotBlank()) {
                    showFullDialog = false
                }
            } catch (e: Exception) {
                Toast.makeText(context, "OCR failed: ${e.message ?: "Unknown error"}", Toast.LENGTH_SHORT).show()
            } finally {
                isExtractingOcr = false
            }
        }
    }

    fun downloadImage() {
        scope.launch {
            val res = NoteImageStore.downloadOriginalImage(context, imageId, serverUrl, apiKey)
            res.onSuccess { fileName ->
                Toast.makeText(context, "Saved to Downloads/$fileName", Toast.LENGTH_SHORT).show()
            }.onFailure { err ->
                Toast.makeText(context, err.message ?: "Download failed", Toast.LENGTH_SHORT).show()
            }
        }
    }

    Surface(
        shape = RoundedCornerShape(10.dp),
        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.55f),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)),
        modifier = modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.fillMaxWidth()) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(MaterialTheme.colorScheme.surfaceVariant)
                    .clickable(enabled = bitmap != null) { showFullDialog = true }
            ) {
                val currentBitmap = bitmap
                if (currentBitmap != null) {
                    Image(
                        bitmap = currentBitmap.asImageBitmap(),
                        contentDescription = attachmentLabel,
                        contentScale = ContentScale.FillWidth,
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(max = 320.dp)
                    )
                    Surface(
                        color = Color.Black.copy(alpha = 0.58f),
                        shape = RoundedCornerShape(6.dp),
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(8.dp)
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(4.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Default.ZoomIn,
                                contentDescription = "Zoom",
                                tint = Color.White,
                                modifier = Modifier.size(14.dp)
                            )
                            Text(
                                text = "Zoom",
                                style = MaterialTheme.typography.labelSmall,
                                color = Color.White
                            )
                        }
                    }
                } else if (isLoading) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(140.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        CircularProgressIndicator(modifier = Modifier.size(28.dp), strokeWidth = 2.5.dp)
                    }
                } else {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(100.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Icon(
                                imageVector = Icons.Default.BrokenImage,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            Text(
                                text = "Image unavailable",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                    }
                }
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 10.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(
                        imageVector = Icons.Default.Image,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.size(16.dp)
                    )
                    Text(
                        text = "$attachmentLabel (${imageId.take(6)})",
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }

                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(2.dp)
                ) {
                    if (onTextExtracted != null) {
                        TextButton(
                            onClick = { runOcr(closeDialogOnDone = false) },
                            enabled = bitmap != null && !isExtractingOcr,
                            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp)
                        ) {
                            if (isExtractingOcr) {
                                CircularProgressIndicator(modifier = Modifier.size(14.dp), strokeWidth = 2.dp)
                            } else {
                                Icon(Icons.Default.TextSnippet, contentDescription = null, modifier = Modifier.size(16.dp))
                            }
                            Spacer(Modifier.width(4.dp))
                            Text(if (isExtractingOcr) "OCR…" else "To Text", style = MaterialTheme.typography.labelMedium)
                        }
                    }
                    IconButton(
                        onClick = { downloadImage() },
                        modifier = Modifier.size(34.dp)
                    ) {
                        Icon(
                            imageVector = Icons.Default.Download,
                            contentDescription = "Download image",
                            tint = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.size(18.dp)
                        )
                    }
                    if (onDelete != null) {
                        IconButton(
                            onClick = { onDelete() },
                            modifier = Modifier.size(34.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Default.Delete,
                                contentDescription = "Delete attachment",
                                tint = MaterialTheme.colorScheme.error,
                                modifier = Modifier.size(18.dp)
                            )
                        }
                    }
                }
            }
        }
    }

    if (showFullDialog && bitmap != null) {
        Dialog(
            onDismissRequest = { showFullDialog = false },
            properties = DialogProperties(usePlatformDefaultWidth = false)
        ) {
            var scale by remember(imageId) { mutableFloatStateOf(1f) }
            var offset by remember(imageId) { mutableStateOf(Offset.Zero) }
            var rotationDegrees by remember(imageId) { mutableFloatStateOf(0f) }
            var containerSize by remember { mutableStateOf(IntSize.Zero) }

            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(0xF50E0E12))
                    .onSizeChanged { containerSize = it }
            ) {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .pointerInput(imageId) {
                            detectTapGestures(
                                onDoubleTap = {
                                    if (scale > 1.1f) {
                                        scale = 1f
                                        offset = Offset.Zero
                                    } else {
                                        scale = 2.5f
                                    }
                                }
                            )
                        }
                        .pointerInput(imageId) {
                            detectTransformGestures { _, pan, zoom, _ ->
                                val newScale = (scale * zoom).coerceIn(1f, 6f)
                                if (newScale <= 1.01f) {
                                    scale = 1f
                                    offset = Offset.Zero
                                } else {
                                    val maxX = (containerSize.width * (newScale - 1f)) / 2f
                                    val maxY = (containerSize.height * (newScale - 1f)) / 2f
                                    val newOffset = offset + pan
                                    scale = newScale
                                    offset = Offset(
                                        x = newOffset.x.coerceIn(-maxX, maxX),
                                        y = newOffset.y.coerceIn(-maxY, maxY)
                                    )
                                }
                            }
                        },
                    contentAlignment = Alignment.Center
                ) {
                    Image(
                        bitmap = bitmap!!.asImageBitmap(),
                        contentDescription = "Full Image",
                        contentScale = ContentScale.Fit,
                        modifier = Modifier
                            .fillMaxSize()
                            .graphicsLayer(
                                scaleX = scale,
                                scaleY = scale,
                                translationX = offset.x,
                                translationY = offset.y,
                                rotationZ = rotationDegrees
                            )
                    )
                }

                // Top overlay bar: zoom indicator + reset + close
                Row(
                    modifier = Modifier
                        .align(Alignment.TopCenter)
                        .fillMaxWidth()
                        .background(Color.Black.copy(alpha = 0.55f))
                        .padding(horizontal = 12.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text(
                            text = "${"%.1f".format(scale)}x",
                            color = Color.White,
                            style = MaterialTheme.typography.labelLarge,
                            fontWeight = FontWeight.SemiBold
                        )
                        if (scale > 1.05f || rotationDegrees != 0f) {
                            TextButton(
                                onClick = {
                                    scale = 1f
                                    offset = Offset.Zero
                                    rotationDegrees = 0f
                                },
                                colors = ButtonDefaults.textButtonColors(contentColor = Color(0xFFF38020))
                            ) {
                                Text("Reset")
                            }
                        } else {
                            Text(
                                text = "Pinch or double-tap to zoom",
                                color = Color.White.copy(alpha = 0.7f),
                                style = MaterialTheme.typography.labelSmall
                            )
                        }
                    }
                    IconButton(onClick = { showFullDialog = false }) {
                        Icon(Icons.Default.Close, contentDescription = "Close", tint = Color.White)
                    }
                }

                // Bottom overlay bar: OCR, Download, Delete
                Row(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .background(Color.Black.copy(alpha = 0.65f))
                        .padding(horizontal = 12.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceEvenly
                ) {
                    if (onTextExtracted != null) {
                        TextButton(
                            onClick = { runOcr(closeDialogOnDone = true) },
                            enabled = !isExtractingOcr,
                            colors = ButtonDefaults.textButtonColors(contentColor = Color(0xFFF38020))
                        ) {
                            if (isExtractingOcr) {
                                CircularProgressIndicator(
                                    modifier = Modifier.size(16.dp),
                                    strokeWidth = 2.dp,
                                    color = Color(0xFFF38020)
                                )
                            } else {
                                Icon(Icons.Default.TextSnippet, contentDescription = null, modifier = Modifier.size(18.dp))
                            }
                            Spacer(Modifier.width(6.dp))
                            Text(if (isExtractingOcr) "Extracting…" else "Image to Text")
                        }
                    }
                    TextButton(
                        onClick = { rotationDegrees = (rotationDegrees + 90f) % 360f },
                        colors = ButtonDefaults.textButtonColors(contentColor = Color.White)
                    ) {
                        Icon(Icons.Default.RotateRight, contentDescription = "Rotate 90°", modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Rotate")
                    }
                    TextButton(
                        onClick = { downloadImage() },
                        colors = ButtonDefaults.textButtonColors(contentColor = Color.White)
                    ) {
                        Icon(Icons.Default.Download, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("Download")
                    }
                    if (onDelete != null) {
                        TextButton(
                            onClick = {
                                showFullDialog = false
                                onDelete()
                            },
                            colors = ButtonDefaults.textButtonColors(contentColor = Color(0xFFEF4444))
                        ) {
                            Icon(Icons.Default.Delete, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("Delete")
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun MarkdownPreview(
    markdown: String,
    serverUrl: String,
    apiKey: String,
    onDeleteAttachment: ((String) -> Unit)? = null,
    onTextExtracted: ((String, String) -> Unit)? = null,
    modifier: Modifier = Modifier
) {
    val imageIds = remember(markdown) { NoteImageStore.extractImageIds(markdown) }
    val cleanMarkdown = remember(markdown) { NoteImageStore.stripInternalImageMarkdown(markdown) }
    var inCodeBlock = false
    Column(modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        if (cleanMarkdown.isNotBlank()) {
            cleanMarkdown.lines().forEach { line ->
                when {
                    line.trim().startsWith("```") -> inCodeBlock = !inCodeBlock
                    inCodeBlock -> Surface(color = MaterialTheme.colorScheme.surfaceVariant, shape = RoundedCornerShape(6.dp), modifier = Modifier.fillMaxWidth()) {
                        Text(line, Modifier.padding(horizontal = 10.dp, vertical = 5.dp), fontFamily = FontFamily.Monospace, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    line.startsWith("# ") -> Text(line.removePrefix("# "), style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
                    line.startsWith("## ") -> Text(line.removePrefix("## "), style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
                    line.startsWith("### ") -> Text(line.removePrefix("### "), style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                    line.startsWith("- [ ] ") || line.startsWith("- [x] ") || line.startsWith("- [X] ") -> Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = !line.startsWith("- [ ] "), onCheckedChange = null)
                        Text(inlineMarkdown(line.drop(6)))
                    }
                    line.startsWith("- ") || line.startsWith("* ") -> Row(verticalAlignment = Alignment.Top) {
                        Text("•", modifier = Modifier.padding(end = 8.dp))
                        Text(inlineMarkdown(line.drop(2)))
                    }
                    line.matches(Regex("^\\d+\\.\\s.*")) -> Text(inlineMarkdown(line))
                    line.startsWith("|") && line.indexOf("|", startIndex = 1) >= 0 && !line.contains("---") -> {
                        val cells = line.trim().trim('|').split("|").map { it.trim() }
                        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            cells.forEach { cell ->
                                Surface(Modifier.weight(1f), color = MaterialTheme.colorScheme.surfaceVariant, shape = RoundedCornerShape(4.dp)) {
                                    Text(cell, Modifier.padding(7.dp), style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                    }
                    line.isBlank() -> Spacer(Modifier.height(4.dp))
                    else -> Text(inlineMarkdown(line), style = MaterialTheme.typography.bodyLarge)
                }
            }
        }
        if (imageIds.isNotEmpty()) {
            Spacer(Modifier.height(10.dp))
            NoteAttachmentsSection(
                imageIds = imageIds,
                serverUrl = serverUrl,
                apiKey = apiKey,
                onDeleteAttachment = onDeleteAttachment,
                onTextExtracted = onTextExtracted
            )
        }
    }
}

private fun inlineMarkdown(source: String): AnnotatedString {
    val pattern = Regex("(\\*\\*.+?\\*\\*|\\*.+?\\*|`.+?`|\\[[^\\]]+]\\([^)]+\\))")
    return buildAnnotatedString {
        var cursor = 0
        pattern.findAll(source).forEach { match ->
            append(source.substring(cursor, match.range.first))
            val token = match.value
            when {
                token.startsWith("**") -> withStyle(SpanStyle(fontWeight = FontWeight.Bold)) { append(token.removePrefix("**").removeSuffix("**")) }
                token.startsWith("*") -> withStyle(SpanStyle(fontStyle = androidx.compose.ui.text.font.FontStyle.Italic)) { append(token.removePrefix("*").removeSuffix("*")) }
                token.startsWith("`") -> withStyle(SpanStyle(fontFamily = FontFamily.Monospace, background = MaterialThemeColorCode)) { append(token.removePrefix("`").removeSuffix("`")) }
                else -> {
                    val label = token.substringAfter("[").substringBefore("]")
                    withStyle(SpanStyle(fontWeight = FontWeight.Medium, textDecoration = androidx.compose.ui.text.style.TextDecoration.Underline)) {
                        append(label)
                    }
                }
            }
            cursor = match.range.last + 1
        }
        append(source.substring(cursor))
    }
}

private val MaterialThemeColorCode = androidx.compose.ui.graphics.Color(0x33808080)

private fun renderMarkdownCardPreview(markdown: String): AnnotatedString {
    val cleaned = NoteImageStore.replaceImageMarkdownWithPlaceholder(markdown)
    var inCodeBlock = false
    val lines = cleaned.lines()
    return buildAnnotatedString {
        var firstRendered = true
        for (rawLine in lines) {
            val trimmed = rawLine.trim()
            if (trimmed.startsWith("```") || trimmed.startsWith("~~~")) {
                inCodeBlock = !inCodeBlock
                continue
            }
            if (!inCodeBlock && trimmed.isEmpty()) continue
            if (!firstRendered) append('\n')
            firstRendered = false

            if (inCodeBlock) {
                withStyle(SpanStyle(fontFamily = FontFamily.Monospace, background = MaterialThemeColorCode)) {
                    append(rawLine)
                }
            } else {
                append(inlineMarkdown(rawLine))
            }
        }
    }
}

private fun renderMarkdownAsPlainText(title: String, markdown: String): String {
    val bodyWithoutImages = NoteImageStore.stripInternalImageMarkdown(markdown)
    val lines = bodyWithoutImages.lines().map { line ->
        line.removePrefix("# ")
            .removePrefix("## ")
            .removePrefix("### ")
            .removePrefix("- [ ] ")
            .removePrefix("- [x] ")
            .removePrefix("- [X] ")
            .removePrefix("- ")
            .removePrefix("* ")
    }
    val bodyText = lines.joinToString("\n").trim()
    return if (title.isNotBlank()) "$title\n\n$bodyText" else bodyText
}

private fun copyToClipboard(context: Context, label: String, text: String) {
    val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    val clip = ClipData.newPlainText(label, text)
    clipboard.setPrimaryClip(clip)
}
