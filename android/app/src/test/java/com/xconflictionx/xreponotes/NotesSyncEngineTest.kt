package com.xconflictionx.xreponotes

import com.xconflictionx.xreponotes.data.PROJECTS_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.WORK_NOTEBOOK_REPO_PATH
import com.xconflictionx.xreponotes.data.encodePersonalTabRepoPath
import com.xconflictionx.xreponotes.data.encodeWorkTabRepoPath
import com.xconflictionx.xreponotes.data.isPersonalRepoPath
import com.xconflictionx.xreponotes.data.isProjectsRepoPath
import com.xconflictionx.xreponotes.data.isWorkRepoPath
import com.xconflictionx.xreponotes.data.workTabLabel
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
}
