package com.deskscreen.companion.reminder

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

enum class ReminderKind {
    AGENT_COMPLETED,
    AGENT_FAILED,
    POMODORO_FOCUS_COMPLETED,
    POMODORO_BREAK_COMPLETED,
    COUNTDOWN_COMPLETED,
    WATER_REMINDER,
}

data class ReminderItem(
    val id: String,
    val kind: ReminderKind,
    val title: String,
    val detail: String = "",
    val receivedAtMs: Long,
)

/**
 * A merged group of reminders that reached the notification surface together.
 * [totalCount] keeps the real number when [items] is capped for display.
 */
data class ReminderBatch(
    val id: Long,
    val items: List<ReminderItem>,
    val totalCount: Int,
    val createdAtMs: Long,
)

/**
 * Single entry point for user-facing reminders. Agent completion, pomodoro and
 * hydration reminders all submit here so simultaneous events merge into one
 * banner instead of stacking.
 */
class ReminderQueue(
    private val clock: () -> Long = { System.currentTimeMillis() },
    private val mergeWindowMs: Long = 1500,
    private val maxItems: Int = 3,
) {
    private val _state = MutableStateFlow<ReminderBatch?>(null)
    val state: StateFlow<ReminderBatch?> = _state.asStateFlow()

    private var nextBatchId = 0L
    private val gate = Any()

    fun submit(item: ReminderItem) {
        synchronized(gate) {
            val now = clock()
            val current = _state.value
            if (current != null && now - current.createdAtMs <= mergeWindowMs) {
                if (current.items.any { it.id == item.id }) {
                    return
                }

                _state.value = current.copy(
                    items = (current.items + item).take(maxItems),
                    totalCount = current.totalCount + 1,
                )
                return
            }

            nextBatchId += 1
            _state.value = ReminderBatch(nextBatchId, listOf(item), 1, now)
        }
    }

    fun dismiss(batchId: Long? = null) {
        synchronized(gate) {
            val current = _state.value ?: return
            if (batchId == null || current.id == batchId) {
                _state.value = null
            }
        }
    }

    /** Removes only matching kinds, keeping unrelated local reminders visible. */
    fun dismissKinds(kinds: Set<ReminderKind>) {
        synchronized(gate) {
            val current = _state.value ?: return
            val remaining = current.items.filterNot { it.kind in kinds }
            _state.value = if (remaining.isEmpty()) {
                null
            } else {
                current.copy(items = remaining, totalCount = remaining.size)
            }
        }
    }
}
