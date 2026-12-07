package com.deskscreen.companion.ui.agent

import android.content.Context
import android.content.SharedPreferences

data class OverlayPosition(
    val xFraction: Float,
    val yFraction: Float,
) {
    fun normalized(): OverlayPosition = OverlayPosition(
        xFraction = xFraction.coerceIn(0f, 1f),
        yFraction = yFraction.coerceIn(0f, 1f),
    )

    companion object {
        val Default = OverlayPosition(xFraction = 1f, yFraction = 0.14f)
    }
}

class AgentOverlayPositionStore(context: Context) {
    private val preferences: SharedPreferences =
        context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)

    fun load(): OverlayPosition {
        val saved = OverlayPosition(
            xFraction = preferences.getFloat(KEY_X, OverlayPosition.Default.xFraction),
            yFraction = preferences.getFloat(KEY_Y, OverlayPosition.Default.yFraction),
        )
        return saved.normalized()
    }

    fun save(position: OverlayPosition) {
        val normalized = position.normalized()
        preferences.edit()
            .putFloat(KEY_X, normalized.xFraction)
            .putFloat(KEY_Y, normalized.yFraction)
            .apply()
    }

    private companion object {
        const val PREFERENCES_NAME = "agent_overlay"
        const val KEY_X = "x_fraction"
        const val KEY_Y = "y_fraction"
    }
}
