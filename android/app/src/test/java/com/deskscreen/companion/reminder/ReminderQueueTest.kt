package com.deskscreen.companion.reminder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ReminderQueueTest {
    private var now = 1_000L

    @Test
    fun remindersInsideMergeWindowShareOneBatch() {
        val queue = ReminderQueue(clock = { now })

        queue.submit(item("a"))
        now += 200
        queue.submit(item("b"))

        val batch = queue.state.value!!
        assertEquals(1, batch.id)
        assertEquals(2, batch.totalCount)
        assertEquals(listOf("a", "b"), batch.items.map { it.id })
    }

    @Test
    fun remindersOutsideMergeWindowCreateNewBatch() {
        val queue = ReminderQueue(clock = { now })
        queue.submit(item("a"))

        now += 5_000
        queue.submit(item("b"))

        val batch = queue.state.value!!
        assertEquals(2, batch.id)
        assertEquals(1, batch.totalCount)
        assertEquals(listOf("b"), batch.items.map { it.id })
    }

    @Test
    fun duplicateReminderInsideBatchIsIgnored() {
        val queue = ReminderQueue(clock = { now })

        queue.submit(item("a"))
        now += 100
        queue.submit(item("a"))

        assertEquals(1, queue.state.value!!.totalCount)
    }

    @Test
    fun batchKeepsTotalCountWhenDisplayItemsAreCapped() {
        val queue = ReminderQueue(clock = { now }, maxItems = 2)

        queue.submit(item("a"))
        queue.submit(item("b"))
        queue.submit(item("c"))

        val batch = queue.state.value!!
        assertEquals(2, batch.items.size)
        assertEquals(3, batch.totalCount)
    }

    @Test
    fun differentKindsMergeAndSelectiveDismissKeepsLocalReminder() {
        val queue = ReminderQueue(clock = { now })
        queue.submit(item("agent").copy(kind = ReminderKind.AGENT_COMPLETED))
        now += 100
        queue.submit(item("pomodoro").copy(kind = ReminderKind.POMODORO_FOCUS_COMPLETED))

        val merged = queue.state.value!!
        assertEquals(2, merged.totalCount)

        queue.dismissKinds(setOf(ReminderKind.AGENT_COMPLETED, ReminderKind.AGENT_FAILED))

        val remaining = queue.state.value!!
        assertEquals(1, remaining.totalCount)
        assertEquals(listOf("pomodoro"), remaining.items.map { it.id })
    }

    @Test
    fun dismissOnlyClearsMatchingBatch() {
        val queue = ReminderQueue(clock = { now })
        queue.submit(item("a"))
        val first = queue.state.value!!

        queue.dismiss(first.id + 1)
        assertNotEquals(null, queue.state.value)

        queue.dismiss(first.id)
        assertNull(queue.state.value)
    }

    private fun item(id: String) = ReminderItem(
        id = id,
        kind = ReminderKind.AGENT_COMPLETED,
        title = "Trae 任务完成",
        detail = "",
        receivedAtMs = now,
    )
}
