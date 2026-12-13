package com.deskscreen.companion.ui.music

import android.graphics.Bitmap
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.Crossfade
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shadow
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathBuilder
import androidx.compose.ui.graphics.vector.path
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.palette.graphics.Palette
import com.deskscreen.companion.music.LrcLine
import com.deskscreen.companion.music.activeLyricIndex
import com.deskscreen.companion.protocol.MediaControls
import com.deskscreen.companion.protocol.MediaPlaybackState
import com.deskscreen.companion.protocol.MediaState
import com.deskscreen.companion.ui.ConnectionViewModel
import com.deskscreen.companion.ui.CompactWidthThreshold
import com.deskscreen.companion.ui.MusicUiState
import com.deskscreen.companion.ui.StageChrome
import com.deskscreen.companion.ui.StageClockIcon
import com.deskscreen.companion.ui.StageFunction
import com.deskscreen.companion.ui.StageMusicIcon
import com.deskscreen.companion.ui.components.liquidGlass
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

@Composable
fun MusicScreen(
    viewModel: ConnectionViewModel,
    onShowClock: () -> Unit,
    onOpenFunction: (StageFunction) -> Unit,
    timerActive: Boolean,
    controlsVisible: Boolean = true,
    backdropBaseColor: Color = Color(0xFF0B0F14),
    accentColor: Color = Color(0xFF8AB4F8),
    showBackdrop: Boolean = true,
    clockVisible: Boolean = true,
) {
    val liveState by viewModel.musicState.collectAsStateWithLifecycle()
    // 切歌瞬间媒体信息会短暂清空：缓存最后一次有效画面并继续显示，
    // 配合外层的 1 秒离开缓冲，播放页保持原样而不是闪成黑屏转圈。
    var lastFrame by remember { mutableStateOf<MusicUiState?>(null) }
    SideEffect {
        if (liveState.media != null) {
            lastFrame = liveState
        }
    }
    val musicState = if (liveState.media != null) liveState else lastFrame
    val media = musicState?.media
    if (musicState == null || media == null) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(MaterialTheme.colorScheme.background),
            contentAlignment = Alignment.Center,
        ) {
            CircularProgressIndicator(color = MaterialTheme.colorScheme.primary)
        }
        return
    }

    val currentLyricIndex = activeLyricIndex(musicState.lyrics, musicState.positionSeconds)

    Box(modifier = Modifier.fillMaxSize()) {
        if (showBackdrop) {
            CoverFlowBackdrop(
                cover = musicState.cover,
                baseColor = backdropBaseColor,
                accentColor = accentColor,
                modifier = Modifier.fillMaxSize(),
            )
        }

        BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
            val landscape = maxWidth >= 640.dp && maxWidth > maxHeight
            val compact = maxWidth < CompactWidthThreshold
            if (landscape) {
                val contentHeight = maxHeight - 112.dp
                val expandedLyricsHeight = minOf(
                    LyricItemHeight * 7,
                    (contentHeight - 124.dp).coerceAtLeast(LyricItemHeight * 3),
                )
                val compactLyricsHeight = minOf(
                    contentHeight * 0.56f,
                    expandedLyricsHeight - LyricItemHeight,
                )
                LandscapeMusicLayout(
                    musicState = musicState,
                    media = media,
                    accentColor = accentColor,
                    currentLyricIndex = currentLyricIndex,
                    coverSize = minOf(maxWidth * 0.33f, maxHeight * 0.52f),
                    compactLyricsHeight = compactLyricsHeight,
                    expandedLyricsHeight = expandedLyricsHeight,
                    controlsVisible = controlsVisible,
                    onCommand = viewModel::sendMediaCommand,
                )
            } else {
                PortraitMusicLayout(
                    musicState = musicState,
                    media = media,
                    accentColor = accentColor,
                    currentLyricIndex = currentLyricIndex,
                    controlsVisible = controlsVisible,
                    onCommand = viewModel::sendMediaCommand,
                    compact = compact,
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
                switchIcon = StageClockIcon,
                switchDescription = "时钟",
                onSwitch = onShowClock,
                onOpenFunction = onOpenFunction,
                toolsActive = timerActive,
                active = controlsVisible,
            )
        }

        SunkProgressBar(
            positionSeconds = musicState.positionSeconds,
            durationSeconds = musicState.durationSeconds,
            playbackRate = media.playbackRate,
            accentColor = accentColor,
            modifier = Modifier.align(Alignment.BottomCenter),
        )

        if (clockVisible) {
            MusicClock(
                nowMs = rememberWallClockMs(),
                modifier = Modifier
                    .align(Alignment.TopCenter)
                    .safeDrawingPadding()
                    .padding(top = 14.dp),
            )
        }
    }
}

/** 播放页仅展示时间：每秒刷新一次，跨分钟时更新文本。 */
@Composable
private fun MusicClock(nowMs: Long, modifier: Modifier = Modifier) {
    val time = remember(nowMs / 60_000L) {
        Instant.ofEpochMilli(nowMs)
            .atZone(ZoneId.systemDefault())
            .format(DateTimeFormatter.ofPattern("HH:mm"))
    }
    Text(
        text = time,
        fontSize = 20.sp,
        fontWeight = FontWeight.Medium,
        letterSpacing = 0.16.em,
        color = Color.White.copy(alpha = 0.55f),
        style = MaterialTheme.typography.titleMedium.copy(fontFeatureSettings = "tnum"),
        modifier = modifier,
    )
}

@Composable
private fun rememberWallClockMs(): Long {
    var nowMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(1_000)
            nowMs = System.currentTimeMillis()
        }
    }
    return nowMs
}

/** 当前歌词的浮动效果：缓慢上下漂浮并轻微呼吸，其它行保持静止。 */
@Composable
private fun Modifier.lyricFloat(enabled: Boolean): Modifier {
    if (!enabled) {
        return this
    }

    val transition = rememberInfiniteTransition(label = "lyricFloat")
    val phase by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 2_800, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "lyricFloatPhase",
    )
    return graphicsLayer {
        translationY = -5.dp.toPx() * phase
        val breathe = 1f + 0.015f * phase
        scaleX = breathe
        scaleY = breathe
    }
}

@Composable
private fun LandscapeMusicLayout(
    musicState: MusicUiState,
    media: MediaState,
    accentColor: Color,
    currentLyricIndex: Int,
    coverSize: androidx.compose.ui.unit.Dp,
    compactLyricsHeight: androidx.compose.ui.unit.Dp,
    expandedLyricsHeight: androidx.compose.ui.unit.Dp,
    controlsVisible: Boolean,
    onCommand: (String) -> Unit,
) {
    val lyricsHeight by animateDpAsState(
        targetValue = if (controlsVisible) compactLyricsHeight else expandedLyricsHeight,
        animationSpec = tween(durationMillis = 520, easing = FastOutSlowInEasing),
        label = "lyricsHeight",
    )
    Column(
        modifier = Modifier
            .fillMaxSize()
            .safeDrawingPadding()
            .padding(start = 52.dp, end = 52.dp, top = 62.dp, bottom = 50.dp),
    ) {
        Row(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier = Modifier
                    .weight(0.96f)
                    .fillMaxHeight(),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.Center,
            ) {
                CoverArtwork(
                    cover = musicState.cover,
                    accentColor = accentColor,
                    modifier = Modifier.size(coverSize),
                )
                Spacer(Modifier.height(22.dp))
                MediaInfo(
                    media = media,
                    modifier = Modifier.fillMaxWidth(),
                )
                musicState.commandError?.let { error ->
                    Spacer(Modifier.height(8.dp))
                    Text(
                        text = error,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                        textAlign = TextAlign.Center,
                    )
                }
            }

            Spacer(Modifier.width(56.dp))

            Column(
                modifier = Modifier
                    .weight(1.04f)
                    .fillMaxHeight(),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.Center,
            ) {
                LyricPanel(
                    musicState = musicState,
                    currentLyricIndex = currentLyricIndex,
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(lyricsHeight),
                )
                Spacer(Modifier.height(20.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(104.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    ControlsFade(visible = controlsVisible) {
                        MediaControlsPanel(
                            controls = media.controls,
                            playing = media.state == MediaPlaybackState.PLAYING,
                            onCommand = onCommand,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun ControlsFade(
    visible: Boolean,
    content: @Composable () -> Unit,
) {
    AnimatedVisibility(
        visible = visible,
        enter = fadeIn(tween(260)),
        exit = fadeOut(tween(380)),
    ) {
        content()
    }
}

@Composable
private fun PortraitMusicLayout(
    musicState: MusicUiState,
    media: MediaState,
    accentColor: Color,
    currentLyricIndex: Int,
    controlsVisible: Boolean,
    onCommand: (String) -> Unit,
    compact: Boolean,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .safeDrawingPadding()
            .padding(
                start = if (compact) 18.dp else 24.dp,
                end = if (compact) 18.dp else 24.dp,
                top = 64.dp,
                bottom = 54.dp,
            ),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(18.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            CoverArtwork(
                cover = musicState.cover,
                accentColor = accentColor,
                modifier = Modifier.size(if (compact) 112.dp else 148.dp),
            )
            MediaInfo(
                media = media,
                compact = compact,
                modifier = Modifier.weight(1f),
            )
        }
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(104.dp),
            contentAlignment = Alignment.Center,
        ) {
            ControlsFade(visible = controlsVisible) {
                MediaControlsPanel(
                    controls = media.controls,
                    playing = media.state == MediaPlaybackState.PLAYING,
                    onCommand = onCommand,
                    compact = compact,
                )
            }
        }
        musicState.commandError?.let { error ->
            Text(
                text = error,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.error,
            )
        }
        LyricPanel(
            musicState = musicState,
            currentLyricIndex = currentLyricIndex,
            modifier = Modifier
                .fillMaxWidth()
                .weight(1f),
        )
    }
}

@Composable
private fun CoverArtwork(
    cover: Bitmap?,
    accentColor: Color,
    modifier: Modifier = Modifier,
) {
    val shape = RoundedCornerShape(28.dp)
    Surface(
        modifier = modifier
            .shadow(
                elevation = 28.dp,
                shape = shape,
                ambientColor = accentColor.copy(alpha = 0.28f),
                spotColor = accentColor.copy(alpha = 0.38f),
            ),
        shape = shape,
        color = Color(0xFF171B22),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.12f)),
    ) {
        if (cover == null) {
            Box(contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(
                        imageVector = StageMusicIcon,
                        contentDescription = null,
                        tint = accentColor.copy(alpha = 0.72f),
                        modifier = Modifier.size(64.dp),
                    )
                    Spacer(Modifier.height(10.dp))
                    Text(
                        text = "暂无封面",
                        style = MaterialTheme.typography.bodyMedium,
                        color = Color.White.copy(alpha = 0.48f),
                    )
                }
            }
        } else {
            Crossfade(targetState = cover, label = "coverArtwork") { bitmap ->
                Image(
                    bitmap = bitmap.asImageBitmap(),
                    contentDescription = "专辑封面",
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxSize(),
                )
            }
        }
    }
}

@Composable
private fun MediaInfo(
    media: MediaState,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
) {
    Column(
        modifier = modifier,
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            text = media.title.ifBlank { "未知歌曲" },
            fontSize = if (compact) 22.sp else 34.sp,
            lineHeight = if (compact) 28.sp else 40.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color.White,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(),
        )
        Text(
            text = media.artist.ifBlank { "未知歌手" },
            fontSize = if (compact) 15.sp else 20.sp,
            lineHeight = if (compact) 20.sp else 26.sp,
            color = Color.White.copy(alpha = 0.76f),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(),
        )
        Text(
            text = media.album.ifBlank { "未知专辑" },
            fontSize = if (compact) 12.sp else 15.sp,
            lineHeight = if (compact) 16.sp else 20.sp,
            color = Color.White.copy(alpha = 0.52f),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(),
        )
    }
}

@Composable
private fun MediaControlsPanel(
    controls: MediaControls?,
    playing: Boolean,
    onCommand: (String) -> Unit,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
) {
    val playEnabled = if (playing) controls?.pause == true else controls?.play == true
    Column(
        modifier = modifier,
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Row(
            horizontalArrangement = Arrangement.spacedBy(14.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            ControlIconButton(
                icon = SkipPreviousIcon,
                description = "上一首",
                enabled = controls?.previous == true,
                onClick = { onCommand("previous") },
                compact = compact,
            )
            IconButton(
                onClick = { onCommand(if (playing) "pause" else "play") },
                enabled = playEnabled,
                modifier = Modifier
                    .size(if (compact) 60.dp else 72.dp)
                    .liquidGlass(CircleShape, washAlpha = 0.08f)
                    .alpha(if (playEnabled) 1f else 0.45f),
                colors = IconButtonDefaults.iconButtonColors(
                    contentColor = Color.White,
                    disabledContentColor = Color.White.copy(alpha = 0.3f),
                ),
            ) {
                Icon(
                    imageVector = if (playing) PauseIcon else Icons.Filled.PlayArrow,
                    contentDescription = if (playing) "暂停" else "播放",
                    modifier = Modifier.size(if (compact) 28.dp else 34.dp),
                )
            }
            ControlIconButton(
                icon = SkipNextIcon,
                description = "下一首",
                enabled = controls?.next == true,
                onClick = { onCommand("next") },
                compact = compact,
            )
        }
        if (controls == null || (!controls.play && !controls.pause && !controls.next && !controls.previous)) {
            Text(
                text = "PC 未开放媒体控制",
                style = MaterialTheme.typography.bodySmall,
                color = Color.White.copy(alpha = 0.42f),
            )
        }
    }
}

@Composable
private fun ControlIconButton(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    description: String,
    enabled: Boolean,
    onClick: () -> Unit,
    compact: Boolean = false,
) {
    IconButton(
        onClick = onClick,
        enabled = enabled,
        modifier = Modifier
            .size(if (compact) 44.dp else 52.dp)
            .liquidGlass(CircleShape, washAlpha = 0.05f)
            .alpha(if (enabled) 1f else 0.45f),
        colors = IconButtonDefaults.iconButtonColors(
            contentColor = Color.White.copy(alpha = 0.86f),
            disabledContentColor = Color.White.copy(alpha = 0.22f),
        ),
    ) {
        Icon(
            imageVector = icon,
            contentDescription = description,
            modifier = Modifier.size(if (compact) 22.dp else 28.dp),
        )
    }
}

@Composable
private fun SunkProgressBar(
    positionSeconds: Double,
    durationSeconds: Double,
    playbackRate: Double,
    accentColor: Color,
    modifier: Modifier = Modifier,
) {
    val duration = durationSeconds.takeIf { it.isFinite() && it > 0.0 } ?: 0.0
    val position = positionSeconds
        .takeIf { it.isFinite() }
        ?.coerceAtLeast(0.0)
        ?.let { if (duration > 0.0) it.coerceAtMost(duration) else it }
        ?: 0.0
    val progress = if (duration > 0.0) (position / duration).toFloat().coerceIn(0f, 1f) else 0f

    Column(modifier = modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 34.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text(
                text = formatTime(position),
                style = MaterialTheme.typography.bodySmall.copy(fontFeatureSettings = "tnum"),
                color = Color.White.copy(alpha = 0.58f),
            )
            Text(
                text = if (playbackRate == 1.0) {
                    formatTime(duration)
                } else {
                    "${formatTime(duration)} · ${String.format(Locale.ROOT, "%.2f", playbackRate)}×"
                },
                style = MaterialTheme.typography.bodySmall.copy(fontFeatureSettings = "tnum"),
                color = Color.White.copy(alpha = 0.4f),
            )
        }
        Spacer(Modifier.height(7.dp))
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(3.dp)
                .background(Color.White.copy(alpha = 0.12f)),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth(progress)
                    .height(3.dp)
                    .background(Color.White),
            )
        }
    }
}

@Composable
private fun LyricPanel(
    musicState: MusicUiState,
    currentLyricIndex: Int,
    modifier: Modifier = Modifier,
) {
    if (musicState.lyrics.isEmpty()) {
        Box(
            modifier = modifier,
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text = musicState.lyricError ?: "未找到当前歌曲的在线歌词",
                style = MaterialTheme.typography.bodyLarge,
                color = Color.White.copy(alpha = 0.38f),
                textAlign = TextAlign.Center,
            )
        }
    } else {
        CenteredLyricList(
            lyrics = musicState.lyrics,
            currentLyricIndex = currentLyricIndex,
            modifier = modifier,
        )
    }
}

@Composable
private fun CenteredLyricList(
    lyrics: List<LrcLine>,
    currentLyricIndex: Int,
    modifier: Modifier = Modifier,
) {
    val listState = rememberLazyListState()
    LaunchedEffect(currentLyricIndex, lyrics) {
        if (currentLyricIndex >= 0) {
            listState.animateScrollToItem(currentLyricIndex)
        }
    }

    BoxWithConstraints(modifier = modifier) {
        val itemHeight = LyricItemHeight
        val verticalPadding = ((maxHeight - itemHeight) / 2).coerceAtLeast(0.dp)
        LazyColumn(
            state = listState,
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(vertical = verticalPadding),
        ) {
            itemsIndexed(lyrics) { index, line ->
                LyricLine(
                    line = line,
                    current = index == currentLyricIndex,
                    distance = if (currentLyricIndex < 0) Int.MAX_VALUE else abs(index - currentLyricIndex),
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(itemHeight),
                )
            }
        }
    }
}

@Composable
private fun LyricLine(
    line: LrcLine,
    current: Boolean,
    distance: Int,
    modifier: Modifier = Modifier,
) {
    val alpha = when {
        current -> 1f
        distance == 1 -> 0.52f
        distance == 2 -> 0.34f
        else -> 0.22f
    }
    Box(
        modifier = modifier,
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = line.text,
            style = if (current) {
                MaterialTheme.typography.headlineMedium.copy(
                    shadow = Shadow(
                        color = Color.White.copy(alpha = 0.9f),
                        blurRadius = 26f,
                    ),
                )
            } else {
                MaterialTheme.typography.titleLarge
            },
            fontWeight = if (current) FontWeight.SemiBold else FontWeight.Normal,
            color = if (current) Color.White else Color.White.copy(alpha = alpha),
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            textAlign = TextAlign.Center,
            modifier = Modifier.lyricFloat(current),
        )
    }
}

private val LyricItemHeight = 64.dp

private val PauseIcon = vectorIcon("Pause") {    moveTo(6f, 4f)
    lineTo(10f, 4f)
    lineTo(10f, 20f)
    lineTo(6f, 20f)
    close()
    moveTo(14f, 4f)
    lineTo(18f, 4f)
    lineTo(18f, 20f)
    lineTo(14f, 20f)
    close()
}

private val SkipPreviousIcon = vectorIcon("SkipPrevious") {
    moveTo(5f, 5f)
    lineTo(8f, 5f)
    lineTo(8f, 19f)
    lineTo(5f, 19f)
    close()
    moveTo(19f, 5f)
    lineTo(9f, 12f)
    lineTo(19f, 19f)
    close()
}

private val SkipNextIcon = vectorIcon("SkipNext") {
    moveTo(16f, 5f)
    lineTo(19f, 5f)
    lineTo(19f, 19f)
    lineTo(16f, 19f)
    close()
    moveTo(5f, 5f)
    lineTo(15f, 12f)
    lineTo(5f, 19f)
    close()
}

private fun vectorIcon(
    name: String,
    pathBuilder: PathBuilder.() -> Unit,
): ImageVector = ImageVector.Builder(
    name = name,
    defaultWidth = 24.dp,
    defaultHeight = 24.dp,
    viewportWidth = 24f,
    viewportHeight = 24f,
).apply {
    path(fill = SolidColor(Color.Black), pathBuilder = pathBuilder)
}.build()

private fun formatTime(seconds: Double): String {
    val totalSeconds = seconds.takeIf { it.isFinite() }?.coerceAtLeast(0.0)?.roundToInt() ?: 0
    val minutes = totalSeconds / 60
    val remainder = totalSeconds % 60
    return String.format(Locale.ROOT, "%d:%02d", minutes, remainder)
}
