package com.deskscreen.companion.weather

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.intOrNull

class WeatherApiException(val code: String, message: String) : Exception(message)

object WeatherParsing {
    private val json = Json { ignoreUnknownKeys = true }

    fun parseCityLookup(raw: String): QWeatherLocation? {
        val root = requireRoot(raw)
        val first = (root["location"] as? JsonArray)?.firstOrNull() as? JsonObject ?: return null
        val name = first.string("adm2").orEmpty().ifBlank { first.string("name").orEmpty() }
        if (name.isBlank()) return null
        val latitude = first.primitive("lat")?.doubleOrNull ?: return null
        val longitude = first.primitive("lon")?.doubleOrNull ?: return null
        return QWeatherLocation(name, latitude, longitude)
    }

    fun parseSnapshot(
        nowRaw: String,
        dailyRaw: String,
        city: String,
        fetchedAtMs: Long,
    ): WeatherSnapshot {
        val nowRoot = requireRoot(nowRaw)
        val now = nowRoot["now"] as? JsonObject
            ?: throw WeatherApiException("bad-response", "实时天气响应缺少数据")
        val dailyRoot = requireRoot(dailyRaw)
        val daily = (dailyRoot["daily"] as? JsonArray).orEmpty().mapNotNull { element ->
            val item = element as? JsonObject ?: return@mapNotNull null
            WeatherDaily(
                date = item.string("fxDate").orEmpty(),
                textDay = item.string("textDay").orEmpty(),
                textNight = item.string("textNight").orEmpty(),
                maxC = item.primitive("tempMax")?.intOrNull ?: 0,
                minC = item.primitive("tempMin")?.intOrNull ?: 0,
                iconDay = item.string("iconDay").orEmpty(),
            )
        }

        return WeatherSnapshot(
            city = city,
            fetchedAtMs = fetchedAtMs,
            temperatureC = now.primitive("temp")?.intOrNull ?: 0,
            apparentC = now.primitive("feelsLike")?.intOrNull ?: 0,
            humidityPercent = now.primitive("humidity")?.intOrNull ?: 0,
            windDirection = now.string("windDir").orEmpty(),
            windScale = now.string("windScale").orEmpty(),
            weatherText = now.string("text").orEmpty(),
            iconCode = now.string("icon").orEmpty(),
            daily = daily,
        )
    }

    private fun requireRoot(raw: String): JsonObject {
        val root = json.parseToJsonElement(raw) as? JsonObject
            ?: throw WeatherApiException("bad-response", "天气响应格式无效")
        val code = root.string("code") ?: "bad-response"
        if (code != "200") {
            throw WeatherApiException(code, errorMessage(code))
        }
        return root
    }

    private fun errorMessage(code: String): String = when (code) {
        "400" -> "天气请求参数错误"
        "401" -> "天气 API Key 无效"
        "402" -> "天气 API 配额已用完"
        "403" -> "天气 API 无访问权限"
        "404" -> "未找到该地区天气"
        "429" -> "天气请求过于频繁"
        "204" -> "该地区暂无天气数据"
        else -> "天气服务错误（$code）"
    }

    private fun JsonObject.primitive(key: String): JsonPrimitive? = this[key] as? JsonPrimitive

    private fun JsonObject.string(key: String): String? =
        primitive(key)?.takeIf { it.isString }?.content
}
