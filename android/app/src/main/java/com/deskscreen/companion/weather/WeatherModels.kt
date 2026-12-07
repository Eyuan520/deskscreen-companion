package com.deskscreen.companion.weather

import kotlinx.serialization.Serializable

@Serializable
data class WeatherDaily(
    val date: String,
    val textDay: String,
    val textNight: String = "",
    val maxC: Int,
    val minC: Int,
    val iconDay: String = "",
)

@Serializable
data class WeatherSnapshot(
    val city: String,
    val fetchedAtMs: Long,
    val temperatureC: Int,
    val apparentC: Int,
    val humidityPercent: Int,
    val windDirection: String,
    val windScale: String,
    val weatherText: String,
    val iconCode: String,
    val daily: List<WeatherDaily> = emptyList(),
)

data class WeatherUiState(
    val snapshot: WeatherSnapshot? = null,
    val loading: Boolean = false,
    val error: String? = null,
    val needsLocationPermission: Boolean = false,
)

data class QWeatherLocation(
    val name: String,
    val latitude: Double,
    val longitude: Double,
)
