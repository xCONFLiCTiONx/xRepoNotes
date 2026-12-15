package com.xconflictionx.xreponotes

import com.xconflictionx.xreponotes.data.NotePage
import com.xconflictionx.xreponotes.data.NoteSection
import com.xconflictionx.xreponotes.data.PROJECTS_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.WORK_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.encodePersonalTabRepoPath
import com.xconflictionx.xreponotes.data.encodeWorkTabRepoPath
import com.xconflictionx.xreponotes.data.isPersonalRepoPath
import com.xconflictionx.xreponotes.data.isProjectsRepoPath
import com.xconflictionx.xreponotes.data.isWorkRepoPath
import com.xconflictionx.xreponotes.data.workTabLabel
import com.xconflictionx.xreponotes.util.NotebookSyncEngine
import com.xconflictionx.xreponotes.util.NotesSyncEngine
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NotesSyncEngineTest {

    @Test
    fun testMergeContent_conflictResolutionWithMAndDTags() {
        val base = "Line 1\nLine 2\nLine 3"
        val desktop = "Line 1\nDesktop Line 2\nLine 3"
        val mobile = "Line 1\nMobile Line 2\nLine 3"

        val merged = NotesSyncEngine.mergeContent(base, desktop, mobile)
        val expected = "Line 1\n[M] Mobile Line 2\n[D] Desktop Line 2\nLine 3"

        assertEquals(expected, merged)
    }

    @Test
    fun testMergeContent_onlyMobileEdited() {
        val base = "Line 1\nLine 2"
        val desktop = "Line 1\nLine 2"
        val mobile = "Line 1\nMobile Updated Line 2"

        val merged = NotesSyncEngine.mergeContent(base, desktop, mobile)
        val expected = "Line 1\nMobile Updated Line 2"

        assertEquals(expected, merged)
    }

    @Test
    fun testMergeContent_onlyDesktopEdited() {
        val base = "Line 1\nLine 2"
        val desktop = "Line 1\nDesktop Updated Line 2"
        val mobile = "Line 1\nLine 2"

        val merged = NotesSyncEngine.mergeContent(base, desktop, mobile)
        val expected = "Line 1\nDesktop Updated Line 2"

        assertEquals(expected, merged)
    }

    @Test
    fun testMergeContent_bothIdenticalEdits() {
        val base = "Line 1\nLine 2"
        val desktop = "Line 1\nIdentical Edit"
        val mobile = "Line 1\nIdentical Edit"

        val merged = NotesSyncEngine.mergeContent(base, desktop, mobile)
        val expected = "Line 1\nIdentical Edit"

        assertEquals(expected, merged)
    }

    @Test
    fun testPersonalTabEncodingAndScopeDetection() {
        assertEquals("", encodePersonalTabRepoPath(""))
        assertEquals("", encodePersonalTabRepoPath("General"))
        assertEquals("ToDo", encodePersonalTabRepoPath("ToDo"))

        assertTrue(isPersonalRepoPath(""))
        assertTrue(isPersonalRepoPath("General"))
        assertTrue(isPersonalRepoPath("ToDo"))
        assertFalse(isPersonalRepoPath(WORK_NOTEBOOK_REPO_PATH))
        assertFalse(isPersonalRepoPath("Work Notebook::Meetings"))
        assertFalse(isPersonalRepoPath(PROJECTS_NOTEBOOK_REPO_PATH))
        assertFalse(isPersonalRepoPath("E:\\xRepoNotes"))
    }

    @Test
    fun testWorkTabEncodingAndLabels() {
        assertEquals(WORK_NOTEBOOK_REPO_PATH, encodeWorkTabRepoPath(""))
        assertEquals(WORK_NOTEBOOK_REPO_PATH, encodeWorkTabRepoPath("General"))
        assertEquals("Work Notebook::Meetings", encodeWorkTabRepoPath("Meetings"))
        assertEquals("Work Notebook::Meetings", encodeWorkTabRepoPath("Work Notebook::Meetings"))

        assertEquals("General", workTabLabel(WORK_NOTEBOOK_REPO_PATH))
        assertEquals("General", workTabLabel("work"))
        assertEquals("Meetings", workTabLabel("Work Notebook::Meetings"))

        assertTrue(isWorkRepoPath(WORK_NOTEBOOK_REPO_PATH))
        assertTrue(isWorkRepoPath("Work Notebook::Meetings"))
        assertFalse(isWorkRepoPath("ToDo"))
    }

    @Test
    fun testProjectsScopeDetection() {
        assertTrue(isProjectsRepoPath(PROJECTS_NOTEBOOK_REPO_PATH))
        assertTrue(isProjectsRepoPath("E:\\xRepoNotes"))
        assertTrue(isProjectsRepoPath("E:/xRepoNotes"))
        assertFalse(isProjectsRepoPath(""))
        assertFalse(isProjectsRepoPath("ToDo"))
        assertFalse(isProjectsRepoPath("Work Notebook::Meetings"))
    }

    @Test
    fun testPreserveEmptySections_doesNotResurrectDeletedSyncedNotes() {
        val deletedSyncedPage = NotePage(
            id = "note-1",
            clientId = "legacy:365",
            title = "Deleted on PC",
            content = "Old deleted content",
            pcId = 365L,
            isDirty = false
        )
        val zombieProjectSection = NoteSection(
            id = "proj-1",
            title = "OldRepo",
            repoPath = "E:\\OldRepo",
            pages = listOf(deletedSyncedPage)
        )
        val emptyNewRepoSection = NoteSection(
            id = "proj-2",
            title = "BrandNewRepo",
            repoPath = "BrandNewRepo",
            pages = listOf(NotePage(title = "New note", content = "", pcId = 0L))
        )

        val preservedProjects = NotebookSyncEngine.preserveEmptySections(
            previousSections = listOf(zombieProjectSection, emptyNewRepoSection),
            existingTitlesLower = emptySet(),
            savedTabTitlesLower = emptySet(),
            isEligible = { true },
            titleFor = { it.title },
            normalizeEmptySection = { it.copy(pages = listOf(NotePage())) }
        )

        assertEquals(1, preservedProjects.size)
        assertEquals("BrandNewRepo", preservedProjects[0].title)
        assertTrue(preservedProjects[0].pages.all { it.pcId == 0L && it.content.isBlank() })
    }

    @Test
    fun testPreserveEmptySections_savedCustomTabClearsDeletedPages() {
        val deletedSyncedPage = NotePage(
            id = "note-2",
            clientId = "legacy:366",
            title = "Deleted from tab",
            content = "Should not reappear",
            pcId = 366L,
            isDirty = false
        )
        val savedCustomTab = NoteSection(
            id = "tab-1",
            title = "Ideas",
            repoPath = "Ideas",
            pages = listOf(deletedSyncedPage)
        )

        val preservedTabs = NotebookSyncEngine.preserveEmptySections(
            previousSections = listOf(savedCustomTab),
            existingTitlesLower = emptySet(),
            savedTabTitlesLower = setOf("ideas"),
            isEligible = { true },
            titleFor = { it.title },
            normalizeEmptySection = { it.copy(pages = listOf(NotePage())) }
        )

        assertEquals(1, preservedTabs.size)
        assertEquals("Ideas", preservedTabs[0].title)
        assertEquals(1, preservedTabs[0].pages.size)
        assertEquals(0L, preservedTabs[0].pages[0].pcId)
        assertEquals("", preservedTabs[0].pages[0].content)
    }
}
