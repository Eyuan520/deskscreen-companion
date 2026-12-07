package com.deskscreen.companion.weather

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test

class WeatherParsingTest {
    @Test
    fun parsesCityLookupWithRegionName() {
        val location = WeatherParsing.parseCityLookup(
            """
            {
              "code": "200",
              "location": [
                {
                  "name": "东城",
                  "id": "101011600",
                  "lat": "39.91755",
                  "lon": "116.41876",
                  "adm2": "北京",
                  "adm1": "北京市",
                  "country": "中国"
                }
              ]
            }
            """.trimIndent(),
        )

        assertEquals("北京", location?.name)
        assertEquals(39.91755, location?.latitude ?: 0.0, 0.0001)
        assertEquals(116.41876, location?.longitude ?: 0.0, 0.0001)
    }

    @Test
    fun returnsNullWhenCityLookupHasNoLocation() {
        assertNull(WeatherParsing.parseCityLookup("""{"code":"200"}"""))
    }

    @Test
    fun parsesNowAndDailyForecast() {
        val snapshot = WeatherParsing.parseSnapshot(
            nowRaw = """
                {
                  "code": "200",
                  "now": {
                    "temp": "4",
                    "feelsLike": "2",
                    "humidity": "41",
                    "windDir": "南风",
                    "windScale": "1",
                    "text": "阴",
                    "icon": "104"
                  }
                }
            """.trimIndent(),
            dailyRaw = """
                {
                  "code": "200",
                  "daily": [
                    {"fxDate":"2026-12-01","textDay":"晴","textNight":"多云","tempMax":"10","tempMin":"0","iconDay":"100"},
                    {"fxDate":"2026-12-02","textDay":"多云","textNight":"多云","tempMax":"9","tempMin":"0","iconDay":"101"}
                  ]
                }
            """.trimIndent(),
            city = "北京",
            fetchedAtMs = 1_000L,
        )

        assertEquals("北京", snapshot.city)
        assertEquals(4, snapshot.temperatureC)
        assertEquals(2, snapshot.apparentC)
        assertEquals(41, snapshot.humidityPercent)
        assertEquals("南风", snapshot.windDirection)
        assertEquals("阴", snapshot.weatherText)
        assertEquals(2, snapshot.daily.size)
        assertEquals("晴", snapshot.daily.first().textDay)
        assertEquals(9, snapshot.daily.last().maxC)
        assertEquals(0, snapshot.daily.last().minC)
    }

    @Test
    fun rejectsNonSuccessCodeWithReadableMessage() {
        val error = assertThrows(WeatherApiException::class.java) {
            WeatherParsing.parseSnapshot(
                nowRaw = """{"code":"401"}""",
                dailyRaw = """{"code":"200","daily":[]}""",
                city = "北京",
                fetchedAtMs = 0L,
            )
        }

        assertEquals("401", error.code)
        assertEquals("天气 API Key 无效", error.message)
    }
}
