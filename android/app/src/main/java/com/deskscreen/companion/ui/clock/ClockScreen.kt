package com.deskscreen.companion.ui.clock

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.ExperimentalTextApi
import androidx.compose.ui.text.PlatformTextStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontVariation
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.LineHeightStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.deskscreen.companion.R
import com.deskscreen.companion.connection.ConnectionUiState
import com.deskscreen.companion.connection.TabletStatus
import com.deskscreen.companion.ui.CompactWidthThreshold
import com.deskscreen.companion.ui.StageChrome
import com.deskscreen.companion.ui.StageFunction
import com.deskscreen.companion.ui.StageMusicIcon
import com.deskscreen.companion.ui.components.liquidGlass
import com.deskscreen.companion.ui.local.ToolsUiState
import com.deskscreen.companion.weather.WeatherSnapshot
import com.deskscreen.companion.weather.WeatherUiState
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.sin
import kotlin.random.Random

@OptIn(ExperimentalTextApi::class)
private val ClockDigitsFont = FontFamily(
    Font(
        resId = R.font.clock_digits,
        weight = FontWeight.Bold,
        variationSettings = FontVariation.Settings(FontVariation.weight(800)),
    ),
)

private val ClockDigitColors = listOf(
    Color(0xFFF7F8FA),
    Color(0xFFE4E8EC),
    Color(0xFFC5CCD4),
    Color(0xFFA8B1BB),
)

private val HighLowColors = listOf(
    Color(0xFFE8B4B4),
    Color(0xFFB4CBE8),
)

@Composable
fun ClockScreen(
    connectionState: ConnectionUiState,
    weather: WeatherUiState,
    tools: ToolsUiState,
    onOpenFunction: (StageFunction) -> Unit,
    onWeatherRefresh: () -> Unit,
    controlsVisible: Boolean = true,
    showMusicButton: Boolean = false,
    onOpenMusic: () -> Unit = {},
    transparentBackground: Boolean = false,
    onForecastVisibilityChange: (Boolean) -> Unit = {},
) {
    val nowMs = tools.wallNowMs.takeIf { it > 0 } ?: System.currentTimeMillis()
    val now = Instant.ofEpochMilli(nowMs).atZone(ZoneId.systemDefault())
    var showForecast by remember { mutableStateOf(false) }

    LaunchedEffect(showForecast) {
        onForecastVisibilityChange(showForecast)
    }
    DisposableEffect(Unit) {
        onDispose { onForecastVisibilityChange(false) }
    }

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .then(if (transparentBackground) Modifier else Modifier.clockBackdrop())
            .safeDrawingPadding(),
    ) {
        val landscape = maxWidth > maxHeight
        val compactWeather = maxWidth < 900.dp
        val phone = maxWidth < CompactWidthThreshold
        val clockFontSize = minOf(maxHeight.value * 0.46f, maxWidth.value * 0.29f).sp

        DateHeading(
            now = now,
            landscape = landscape,
            maxWidthDp = maxWidth.value,
            maxHeightDp = maxHeight.value,
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = if (landscape) 30.dp else 94.dp),
        )

        Row(
            modifier = Modifier
                .align(Alignment.Center)
                .padding(horizontal = 24.dp),
            horizontalArrangement = Arrangement.Center,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            ClockDisplay(
                minuteOfDay = now.hour * 60 + now.minute,
                fontSize = clockFontSize,
            )
        }

        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .padding(horizontal = if (landscape) 48.dp else 26.dp, vertical = 26.dp),
        ) {
            val snapshot = weather.snapshot
            if (snapshot != null) {
                WeatherBar(
                    snapshot = snapshot,
                    weather = weather,
                    compact = compactWeather,
                    showMetrics = !phone,
                    onClick = { showForecast = true },
                )
            } else {
                WeatherPlaceholder(
                    weather = weather,
                    onClick = onWeatherRefresh,
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(vertical = 14.dp),
                )
            }
        }

        AnimatedVisibility(
            visible = controlsVisible,
            enter = fadeIn(tween(260)),
            exit = fadeOut(tween(380)),
            modifier = Modifier
                .align(Alignment.TopStart)
                .padding(
                    start = 26.dp,
                    top = if (showMusicButton) 68.dp else 16.dp,
                ),
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                Box(
                    modifier = Modifier
                        .size(6.dp)
                        .clip(CircleShape)
                        .background(
                            if (isConnected(connectionState)) Color(0xFF7BD88F) else Color(0xFF5C6675),
                        ),
                )
                Text(
                    text = if (isConnected(connectionState)) "已连接" else "未连接",
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.46f),
                )
            }
        }

        AnimatedVisibility(
            visible = controlsVisible,
            enter = fadeIn(tween(260)),
            exit = fadeOut(tween(380)),
            modifier = Modifier.fillMaxSize(),
        ) {
            StageChrome(
                switchIcon = StageMusicIcon,
                switchDescription = "音乐",
                onSwitch = onOpenMusic,
                onOpenFunction = onOpenFunction,
                showSwitch = showMusicButton,
                toolsActive = tools.pomodoro.running || tools.countdown.running || tools.stopwatch.running,
                active = controlsVisible,
            )
        }
    }

    if (showForecast) {
        val snapshot = weather.snapshot
        if (snapshot != null) {
            WeatherForecastDialog(
                snapshot = snapshot,
                weather = weather,
                onRefresh = onWeatherRefresh,
                onDismiss = { showForecast = false },
            )
        }
    }
}

@Composable
private fun DateHeading(
    now: java.time.ZonedDateTime,
    landscape: Boolean,
    maxWidthDp: Float,
    maxHeightDp: Float,
    modifier: Modifier = Modifier,
) {
    val daySizeValue = minOf(maxHeightDp * 0.135f, maxWidthDp * 0.11f)
    val daySize = daySizeValue.sp
    val weekdayValue = daySizeValue * 0.32f
    val yearValue = daySizeValue * 0.21f
    val lunar = remember(now.toLocalDate()) { lunarLabel(now.toInstant().toEpochMilli(), now.zone) }
    val weekday = weekdayLabel(now.dayOfWeek.value)
    val yearMonth = "${now.year}年${now.monthValue}月"

    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = now.dayOfMonth.toString(),
            style = TextStyle(
                fontSize = daySize,
                lineHeight = daySize,
                fontWeight = FontWeight.ExtraBold,
                brush = Brush.verticalGradient(
                    listOf(Color.White, Color.White.copy(alpha = 0.72f)),
                ),
            ),
        )
        Spacer(Modifier.width(if (landscape) 16.dp else 12.dp))
        Column {
            Text(
                text = weekday,
                fontSize = weekdayValue.sp,
                lineHeight = (weekdayValue * 1.15f).sp,
                letterSpacing = 0.2.em,
                color = Color.White.copy(alpha = 0.92f),
            )
            Text(
                text = yearMonth,
                fontSize = yearValue.sp,
                lineHeight = (yearValue * 1.3f).sp,
                letterSpacing = 0.18.em,
                color = Color.White.copy(alpha = 0.78f),
            )
        }
        Spacer(Modifier.width(if (maxWidthDp < 600f) 20.dp else if (landscape) 64.dp else 40.dp))
        Column {
            Text(
                text = lunar.day,
                fontSize = (daySizeValue * 0.32f).sp,
                lineHeight = (daySizeValue * 0.40f).sp,
                letterSpacing = 0.16.em,
                color = Color.White.copy(alpha = 0.9f),
            )
            Text(
                text = lunar.yearMonth,
                fontSize = (daySizeValue * 0.21f).sp,
                lineHeight = (daySizeValue * 0.28f).sp,
                letterSpacing = 0.14.em,
                color = Color.White.copy(alpha = 0.78f),
            )
        }
    }
}

@Composable
private fun ClockDisplay(
    minuteOfDay: Int,
    fontSize: TextUnit,
) {
    val density = LocalDensity.current
    val fontSizeDp = with(density) { fontSize.toDp() }
    val cellWidth = fontSizeDp * 0.62f
    val cellHeight = fontSizeDp * 1.16f
    val digits = remember(minuteOfDay) {
        val hours = minuteOfDay / 60
        val minutes = minuteOfDay % 60
        listOf(hours / 10, hours % 10, minutes / 10, minutes % 10)
    }

    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        digits.forEachIndexed { index, digit ->
            RollingDigit(
                digit = digit,
                fontSize = fontSize,
                width = cellWidth,
                height = cellHeight,
                color = ClockDigitColors[index],
                tiltKey = minuteOfDay,
                delayMs = index * 55,
            )
            if (index == 1) {
                ClockColon(fontSizeDp = fontSizeDp, height = cellHeight)
            }
        }
    }
}

@OptIn(ExperimentalTextApi::class)
@Composable
private fun RollingDigit(
    digit: Int,
    fontSize: TextUnit,
    width: Dp,
    height: Dp,
    color: Color,
    tiltKey: Int,
    delayMs: Int,
) {
    val targetTilt = remember(tiltKey) { Random.nextFloat() * 7f - 3.5f }
    val tilt by animateFloatAsState(
        targetValue = targetTilt,
        animationSpec = tween(durationMillis = 700),
        label = "digitTilt",
    )

    Box(
        modifier = Modifier
            .width(width)
            .height(height)
            .clipToBounds()
            .graphicsLayer { rotationZ = tilt },
        contentAlignment = Alignment.Center,
    ) {
        AnimatedContent(
            targetState = digit,
            transitionSpec = {
                (
                    slideInVertically(
                        animationSpec = tween(delayMillis = delayMs, durationMillis = 420, easing = FastOutSlowInEasing),
                        initialOffsetY = { it },
                    ) + fadeIn(tween(delayMillis = delayMs, durationMillis = 220))
                    ).togetherWith(
                    slideOutVertically(
                        animationSpec = tween(delayMillis = delayMs, durationMillis = 320, easing = FastOutSlowInEasing),
                        targetOffsetY = { -it },
                    ) + fadeOut(tween(delayMillis = delayMs, durationMillis = 160)),
                ).using(SizeTransform(clip = true))
            },
            label = "digitRoll",
        ) { value ->
            Text(
                text = value.toString(),
                style = TextStyle(
                    fontSize = fontSize,
                    lineHeight = (fontSize.value * 1.0f).sp,
                    lineHeightStyle = LineHeightStyle(
                        alignment = LineHeightStyle.Alignment.Center,
                        trim = LineHeightStyle.Trim.None,
                    ),
                    platformStyle = PlatformTextStyle(includeFontPadding = false),
                    fontFamily = ClockDigitsFont,
                    fontWeight = FontWeight.Bold,
                    color = color,
                ),
                maxLines = 1,
            )
        }
    }
}

@Composable
private fun ClockColon(fontSizeDp: Dp, height: Dp) {
    Box(
        modifier = Modifier
            .width(fontSizeDp * 0.34f)
            .height(height),
        contentAlignment = Alignment.Center,
    ) {
        Canvas(modifier = Modifier.fillMaxSize()) {
            val radius = size.height * 0.045f
            val centers = listOf(
                Offset(size.width / 2f, size.height * 0.456f),
                Offset(size.width / 2f, size.height * 0.676f),
            )
            centers.forEach { center ->
                drawCircle(
                    color = Color(0xFFC9D0D7),
                    radius = radius,
                    center = center,
                )
            }
        }
    }
}

@Composable
private fun WeatherBar(
    snapshot: WeatherSnapshot,
    weather: WeatherUiState,
    compact: Boolean,
    onClick: () -> Unit,
    showMetrics: Boolean = true,
) {
    val today = snapshot.daily.firstOrNull()
    val conditionSize = if (compact) 20.sp else 25.sp
    val temperatureSize = if (compact) 46.sp else 62.sp
    val citySize = if (compact) 11.sp else 12.5.sp
    val metricSize = if (compact) 14.sp else 15.sp
    val iconSize = if (compact) 54.dp else 68.dp

    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(18.dp))
            .clickable(onClick = onClick)
            .semantics { contentDescription = "天气详情" }
            .padding(horizontal = 4.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        WeatherGlyph(
            iconCode = snapshot.iconCode,
            weatherText = snapshot.weatherText,
            modifier = Modifier.size(iconSize),
        )
        Spacer(Modifier.width(if (compact) 12.dp else 18.dp))
        Column {
            Text(
                text = snapshot.weatherText.ifBlank { "—" },
                fontSize = conditionSize,
                fontWeight = FontWeight.SemiBold,
                color = Color.White,
                maxLines = 1,
            )
            Spacer(Modifier.height(4.dp))
            Text(
                text = buildString {
                    append(snapshot.city)
                    val wind = listOf(snapshot.windDirection, snapshot.windScale)
                        .filter { it.isNotBlank() }
                        .joinToString(" ")
                    if (wind.isNotBlank()) append(" · $wind")
                    when {
                        weather.error != null -> append(" · 更新失败")
                        weather.loading -> append(" · 更新中")
                    }
                },
                fontSize = citySize,
                letterSpacing = 0.08.em,
                color = Color.White.copy(alpha = 0.62f),
                maxLines = 1,
            )
        }

        Spacer(Modifier.width(if (compact) 24.dp else 40.dp))

        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "${snapshot.temperatureC}",
                fontSize = temperatureSize,
                fontWeight = FontWeight.Light,
                color = Color.White,
                style = MaterialTheme.typography.displayLarge.copy(fontFeatureSettings = "tnum"),
            )
            Text(
                text = "°C",
                fontSize = (metricSize.value * 1.25f).sp,
                color = Color.White.copy(alpha = 0.72f),
                modifier = Modifier.padding(start = 3.dp, bottom = if (compact) 10.dp else 14.dp),
            )
            if (today != null) {
                Spacer(Modifier.width(if (compact) 10.dp else 18.dp))
                Column(
                    horizontalAlignment = Alignment.End,
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    Text(
                        text = "${today.maxC}°",
                        fontSize = metricSize,
                        fontWeight = FontWeight.Medium,
                        color = HighLowColors[0],
                        style = MaterialTheme.typography.bodyMedium.copy(fontFeatureSettings = "tnum"),
                    )
                    Text(
                        text = "${today.minC}°",
                        fontSize = metricSize,
                        fontWeight = FontWeight.Medium,
                        color = HighLowColors[1],
                        style = MaterialTheme.typography.bodyMedium.copy(fontFeatureSettings = "tnum"),
                    )
                }
            }
        }

        Spacer(Modifier.width(if (compact) 20.dp else 34.dp))

        if (showMetrics) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(if (compact) 16.dp else 28.dp),
            ) {
                WeatherMetric(
                    value = "${snapshot.humidityPercent}%",
                    textSize = metricSize,
                    icon = { HumidityGlyph(Modifier.size(if (compact) 16.dp else 18.dp)) },
                )
                WeatherMetric(
                    value = "${snapshot.apparentC}°C",
                    textSize = metricSize,
                    icon = { ThermometerGlyph(Modifier.size(if (compact) 16.dp else 18.dp)) },
                )
            }
        }
    }
}

@Composable
private fun WeatherMetric(
    value: String,
    textSize: TextUnit,
    icon: @Composable () -> Unit,
) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(
            text = value,
            fontSize = textSize,
            color = Color.White.copy(alpha = 0.9f),
            style = MaterialTheme.typography.bodyLarge.copy(fontFeatureSettings = "tnum"),
        )
        Spacer(Modifier.width(6.dp))
        icon()
    }
}

@Composable
private fun WeatherPlaceholder(
    weather: WeatherUiState,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier = modifier.clickable(onClick = onClick),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = when {
                weather.loading -> "天气加载中"
                weather.needsLocationPermission -> "天气 · 允许定位"
                weather.error != null -> "天气暂不可用 · 点击重试"
                else -> "天气 · 点击获取"
            },
            style = MaterialTheme.typography.titleMedium,
            color = Color.White.copy(alpha = 0.52f),
        )
    }
}

@Composable
private fun WeatherForecastDialog(
    snapshot: WeatherSnapshot,
    weather: WeatherUiState,
    onRefresh: () -> Unit,
    onDismiss: () -> Unit,
) {
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(20.dp),
            contentAlignment = Alignment.Center,
        ) {
            Box(
                modifier = Modifier
                    .widthIn(max = 520.dp)
                    .fillMaxWidth()
                    .liquidGlass(
                        shape = RoundedCornerShape(28.dp),
                        darken = 0.86f,
                        elevation = 24.dp,
                    ),
            ) {
                Column(
                    modifier = Modifier.padding(horizontal = 28.dp, vertical = 24.dp),
                    verticalArrangement = Arrangement.spacedBy(18.dp),
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = snapshot.city,
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.SemiBold,
                            color = Color.White,
                        )
                        Spacer(Modifier.weight(1f))
                        Text(
                            text = "更新 ${formatUpdatedAt(snapshot.fetchedAtMs)}",
                            style = MaterialTheme.typography.bodySmall,
                            color = Color.White.copy(alpha = 0.62f),
                        )
                    }

                    snapshot.daily.take(3).forEachIndexed { index, day ->
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(
                                text = listOf("今天", "明天", "后天").getOrNull(index) ?: "",
                                style = MaterialTheme.typography.bodyMedium,
                                color = Color.White.copy(alpha = 0.62f),
                                modifier = Modifier.width(56.dp),
                            )
                            Text(
                                text = day.textDay,
                                style = MaterialTheme.typography.bodyLarge,
                                color = Color.White,
                                modifier = Modifier.weight(1f),
                            )
                            Text(
                                text = "${day.maxC}°",
                                style = MaterialTheme.typography.bodyLarge.copy(fontFeatureSettings = "tnum"),
                                color = Color.White,
                            )
                            Spacer(Modifier.width(10.dp))
                            Text(
                                text = "${day.minC}°",
                                style = MaterialTheme.typography.bodyLarge.copy(fontFeatureSettings = "tnum"),
                                color = Color.White.copy(alpha = 0.7f),
                            )
                        }
                    }

                    Row(verticalAlignment = Alignment.CenterVertically) {
                        if (weather.error != null) {
                            Text(
                                text = "更新失败",
                                style = MaterialTheme.typography.bodySmall,
                                color = Color.White.copy(alpha = 0.7f),
                            )
                        }
                        Spacer(Modifier.weight(1f))
                        TextButton(
                            onClick = onRefresh,
                            enabled = !weather.loading,
                            colors = ButtonDefaults.textButtonColors(
                                contentColor = Color.White,
                                disabledContentColor = Color.White.copy(alpha = 0.4f),
                            ),
                        ) {
                            Text(if (weather.loading) "更新中…" else "刷新")
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun WeatherGlyph(
    iconCode: String,
    weatherText: String,
    modifier: Modifier = Modifier,
) {
    val kind = weatherKind(iconCode, weatherText)
    Canvas(modifier = modifier) {
        val w = size.width
        val h = size.height
        val unit = min(w, h)
        val sunColor = Color(0xFFFFC64D)
        val cloudColor = Color(0xFFDCE7F7)

        fun drawSun(cx: Float, cy: Float, radius: Float) {
            repeat(8) { index ->
                val angle = index * PI.toFloat() / 4f
                val inner = radius * 1.35f
                val outer = radius * 1.9f
                drawLine(
                    color = sunColor,
                    start = Offset(cx + cos(angle) * inner, cy + sin(angle) * inner),
                    end = Offset(cx + cos(angle) * outer, cy + sin(angle) * outer),
                    strokeWidth = unit * 0.05f,
                    cap = StrokeCap.Round,
                )
            }
            drawCircle(color = sunColor, radius = radius, center = Offset(cx, cy))
        }

        fun drawCloud(centerY: Float) {
            drawCircle(cloudColor, unit * 0.15f, Offset(w * 0.35f, centerY + unit * 0.05f))
            drawCircle(cloudColor, unit * 0.20f, Offset(w * 0.52f, centerY - unit * 0.05f))
            drawCircle(cloudColor, unit * 0.14f, Offset(w * 0.70f, centerY + unit * 0.06f))
            drawRoundRect(
                color = cloudColor,
                topLeft = Offset(w * 0.25f, centerY),
                size = Size(w * 0.52f, h * 0.18f),
                cornerRadius = CornerRadius(unit * 0.09f),
            )
        }

        when (kind) {
            WeatherKind.SUN -> drawSun(w * 0.5f, h * 0.48f, unit * 0.19f)
            WeatherKind.PARTLY -> {
                drawSun(w * 0.66f, h * 0.3f, unit * 0.13f)
                drawCloud(h * 0.56f)
            }

            WeatherKind.CLOUD -> drawCloud(h * 0.55f)
            WeatherKind.RAIN -> {
                drawCloud(h * 0.48f)
                repeat(3) { index ->
                    val x = w * (0.34f + index * 0.16f)
                    drawLine(
                        color = Color(0xFF6FA8FF),
                        start = Offset(x, h * 0.82f),
                        end = Offset(x - w * 0.03f, h * 0.95f),
                        strokeWidth = unit * 0.05f,
                        cap = StrokeCap.Round,
                    )
                }
            }

            WeatherKind.SNOW -> {
                drawCloud(h * 0.48f)
                repeat(3) { index ->
                    drawCircle(
                        color = Color(0xFFBFD7F5),
                        radius = unit * 0.035f,
                        center = Offset(w * (0.36f + index * 0.15f), h * 0.87f),
                    )
                }
            }

            WeatherKind.FOG -> {
                drawCloud(h * 0.44f)
                repeat(2) { index ->
                    val y = h * (0.8f + index * 0.11f)
                    drawLine(
                        color = Color(0xFF9FB3C8),
                        start = Offset(w * 0.28f, y),
                        end = Offset(w * 0.72f, y),
                        strokeWidth = unit * 0.04f,
                        cap = StrokeCap.Round,
                    )
                }
            }
        }
    }
}

private enum class WeatherKind { SUN, PARTLY, CLOUD, RAIN, SNOW, FOG }

private fun weatherKind(iconCode: String, weatherText: String): WeatherKind {
    val code = iconCode.toIntOrNull() ?: 0
    return when {
        weatherText.contains("雨") || weatherText.contains("雷") || code in 300..399 -> WeatherKind.RAIN
        weatherText.contains("雪") || weatherText.contains("冰") || code in 400..499 -> WeatherKind.SNOW
        weatherText.contains("雾") || weatherText.contains("霾") ||
            weatherText.contains("沙") || weatherText.contains("尘") || code in 500..599 -> WeatherKind.FOG
        weatherText.contains("阴") -> WeatherKind.CLOUD
        weatherText.contains("云") -> WeatherKind.PARTLY
        weatherText.contains("晴") || code in 100..103 -> WeatherKind.SUN
        else -> WeatherKind.CLOUD
    }
}

@Composable
private fun HumidityGlyph(modifier: Modifier = Modifier) {
    Canvas(modifier = modifier) {
        val color = Color(0xFF6FA8FF)
        val w = size.width
        val h = size.height
        drawCircle(color = color, radius = w * 0.30f, center = Offset(w * 0.5f, h * 0.66f))
        val drop = Path().apply {
            moveTo(w * 0.5f, h * 0.05f)
            lineTo(w * 0.82f, h * 0.62f)
            lineTo(w * 0.18f, h * 0.62f)
            close()
        }
        drawPath(drop, color)
    }
}

@Composable
private fun ThermometerGlyph(modifier: Modifier = Modifier) {
    Canvas(modifier = modifier) {
        val color = Color(0xFFFFB36B)
        val w = size.width
        val h = size.height
        drawRoundRect(
            color = color,
            topLeft = Offset(w * 0.40f, h * 0.05f),
            size = Size(w * 0.20f, h * 0.55f),
            cornerRadius = CornerRadius(w * 0.10f),
        )
        drawCircle(color = color, radius = w * 0.21f, center = Offset(w * 0.5f, h * 0.72f))
    }
}

private fun isConnected(state: ConnectionUiState): Boolean =
    state.status == TabletStatus.STANDBY ||
        state.status == TabletStatus.PLAYING ||
        state.status == TabletStatus.PAUSED

private fun formatUpdatedAt(epochMs: Long): String {
    val time = Instant.ofEpochMilli(epochMs).atZone(ZoneId.systemDefault())
    return time.format(DateTimeFormatter.ofPattern("HH:mm"))
}

private fun weekdayLabel(dayOfWeek: Int): String = when (dayOfWeek) {
    1 -> "周一"
    2 -> "周二"
    3 -> "周三"
    4 -> "周四"
    5 -> "周五"
    6 -> "周六"
    else -> "周日"
}
