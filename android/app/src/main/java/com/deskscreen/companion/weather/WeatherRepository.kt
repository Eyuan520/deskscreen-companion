package com.deskscreen.companion.weather

import android.content.Context
import android.content.SharedPreferences
import com.deskscreen.companion.BuildConfig
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

class WeatherRepository(context: Context) {
    private val preferences: SharedPreferences =
        context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val apiKey: String = BuildConfig.QWEATHER_API_KEY.trim()

    fun loadCached(): WeatherSnapshot? {
        val raw = preferences.getString(KEY_CACHE, null) ?: return null
        return runCatching { json.decodeFromString<WeatherSnapshot>(raw) }.getOrNull()
    }

    suspend fun refreshByLocation(latitude: Double, longitude: Double): Result<WeatherSnapshot> =
        withContext(Dispatchers.IO) {
            runCatching {
                if (apiKey.isBlank()) {
                    throw IOException("未配置和风天气 API Key")
                }

                val locationParam = locationParameter(latitude, longitude)
                val city = fetchCityName(locationParam)
                val nowRaw = httpGet(
                    "https://devapi.qweather.com/v7/weather/now" +
                        "?location=$locationParam&lang=zh",
                )
                val dailyRaw = httpGet(
                    "https://devapi.qweather.com/v7/weather/3d" +
                        "?location=$locationParam&lang=zh",
                )
                val snapshot = WeatherParsing.parseSnapshot(
                    nowRaw,
                    dailyRaw,
                    city ?: "当前位置",
                    System.currentTimeMillis(),
                )
                saveCache(snapshot)
                snapshot
            }
        }

    private fun fetchCityName(locationParam: String): String? {
        val raw = httpGet(
            "https://geoapi.qweather.com/v2/city/lookup" +
                "?location=$locationParam&lang=zh&number=1",
        )
        return WeatherParsing.parseCityLookup(raw)?.name
    }

    private fun saveCache(snapshot: WeatherSnapshot) {
        preferences.edit()
            .putString(KEY_CACHE, json.encodeToString(snapshot))
            .apply()
    }

    private fun locationParameter(latitude: Double, longitude: Double): String {
        val lon = String.format(Locale.ROOT, "%.2f", longitude)
        val lat = String.format(Locale.ROOT, "%.2f", latitude)
        return URLEncoder.encode("$lon,$lat", StandardCharsets.UTF_8.name())
    }

    private fun httpGet(url: String): String {
        val connection = URL(url).openConnection() as HttpURLConnection
        return try {
            connection.connectTimeout = TIMEOUT_MS
            connection.readTimeout = TIMEOUT_MS
            connection.requestMethod = "GET"
            connection.setRequestProperty("User-Agent", "DesktopCompanion/1.0 (Android)")
            connection.setRequestProperty("X-QW-Api-Key", apiKey)
            val status = connection.responseCode
            if (status !in 200..299) {
                throw IOException("天气服务返回 $status")
            }

            connection.inputStream.bufferedReader(StandardCharsets.UTF_8).use { it.readText() }
        } finally {
            connection.disconnect()
        }
    }

    private companion object {
        const val PREFERENCES_NAME = "weather"
        const val KEY_CACHE = "cache_qweather_v1"
        const val TIMEOUT_MS = 10_000
    }
}
