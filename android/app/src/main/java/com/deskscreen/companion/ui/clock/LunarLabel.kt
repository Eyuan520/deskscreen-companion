package com.deskscreen.companion.ui.clock

import com.nlf.calendar.Solar
import java.time.Instant
import java.time.ZoneId

internal data class LunarLabel(
    val day: String,
    val yearMonth: String,
)

internal fun lunarLabel(epochMs: Long, zoneId: ZoneId = ZoneId.systemDefault()): LunarLabel {
    val date = Instant.ofEpochMilli(epochMs.takeIf { it > 0 } ?: System.currentTimeMillis())
        .atZone(zoneId)
        .toLocalDate()
    val lunar = Solar.fromYmd(date.year, date.monthValue, date.dayOfMonth).lunar
    return LunarLabel(
        day = lunar.dayInChinese,
        yearMonth = "${lunar.yearInGanZhi}年${lunar.monthInChinese}月",
    )
}
