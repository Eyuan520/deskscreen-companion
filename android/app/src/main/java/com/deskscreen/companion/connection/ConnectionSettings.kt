package com.deskscreen.companion.connection

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class ConnectionSettings(
    val host: String = DEFAULT_HOST,
    val port: Int = DEFAULT_PORT,
    val autoConnect: Boolean = true,
    val guideCompleted: Boolean = false,
) {
    val endpoint: String
        get() = "$host:$port"

    companion object {
        const val DEFAULT_HOST = "127.0.0.1"
        const val DEFAULT_PORT = 17860

        fun isLoopbackHost(host: String): Boolean =
            host.trim().equals(DEFAULT_HOST, ignoreCase = true) ||
                host.trim().equals("localhost", ignoreCase = true)
    }
}

class ConnectionSettingsStore(context: Context) {
    private val preferences: SharedPreferences =
        context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)

    private val _settings = MutableStateFlow(load())
    val settings: StateFlow<ConnectionSettings> = _settings.asStateFlow()

    fun save(settings: ConnectionSettings) {
        preferences.edit()
            .putString(KEY_HOST, settings.host.trim())
            .putInt(KEY_PORT, settings.port)
            .putBoolean(KEY_AUTO_CONNECT, settings.autoConnect)
            .putBoolean(KEY_GUIDE_COMPLETED, settings.guideCompleted)
            .apply()
        _settings.value = settings.copy(host = settings.host.trim())
    }

    private fun load(): ConnectionSettings {
        val storedHost = preferences.getString(KEY_HOST, ConnectionSettings.DEFAULT_HOST)
            ?.trim()
            .orEmpty()
        val host = if (ConnectionSettings.isLoopbackHost(storedHost)) {
            storedHost
        } else {
            ConnectionSettings.DEFAULT_HOST
        }
        val port = preferences.getInt(KEY_PORT, ConnectionSettings.DEFAULT_PORT)
            .takeIf { it in 1..65535 }
            ?: ConnectionSettings.DEFAULT_PORT
        val autoConnect = preferences.getBoolean(KEY_AUTO_CONNECT, true)
        val guideCompleted = preferences.getBoolean(KEY_GUIDE_COMPLETED, false)
        return ConnectionSettings(host, port, autoConnect, guideCompleted)
    }

    private companion object {
        const val PREFERENCES_NAME = "connection_settings"
        const val KEY_HOST = "host"
        const val KEY_PORT = "port"
        const val KEY_AUTO_CONNECT = "auto_connect"
        const val KEY_GUIDE_COMPLETED = "guide_completed"
    }
}
