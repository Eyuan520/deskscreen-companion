package com.deskscreen.companion.ui

import android.Manifest
import android.app.Activity
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.BlurredEdgeTreatment
import androidx.compose.ui.draw.blur
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.connection.TabletStatus
import com.deskscreen.companion.mirror.MirrorProtocol
import com.deskscreen.companion.reminder.ReminderQueue
import com.deskscreen.companion.tools.PomodoroPhase
import com.deskscreen.companion.ui.agent.AgentOverlayLayer
import com.deskscreen.companion.ui.clock.ClockScreen
import com.deskscreen.companion.ui.clock.clockBackdrop
import com.deskscreen.companion.ui.components.MinimalPillButton
import com.deskscreen.companion.ui.guide.ConnectionGuideDialog
import com.deskscreen.companion.ui.local.LocalFeaturesViewModel
import com.deskscreen.companion.ui.music.CoverFlowBackdrop
import com.deskscreen.companion.ui.music.MusicScreen
import com.deskscreen.companion.ui.music.rememberCoverPalette
import com.deskscreen.companion.ui.mirror.MirrorScreen
import com.deskscreen.companion.ui.reminder.ReminderBannerLayer
import com.deskscreen.companion.ui.reminder.WaterPetLayer
import com.deskscreen.companion.ui.settings.SettingsLayer
import com.deskscreen.companion.ui.tools.ToolTab
import com.deskscreen.companion.ui.tools.ToolsLayer
import java.time.Instant
import java.time.ZoneId
import kotlinx.coroutines.delay

private enum class RootPage {
    STAGE,
    CONNECTION,
    MIRROR,
}

@Composable
fun CompanionRoot(
    connectionViewModel: ConnectionViewModel,
    localViewModel: LocalFeaturesViewModel,
    reminders: ReminderQueue,
) {
    val connectionState by connectionViewModel.state.collectAsStateWithLifecycle()
    val tools by localViewModel.toolsState.collectAsStateWithLifecycle()
    val weather by localViewModel.weatherState.collectAsStateWithLifecycle()
    var pageName by rememberSaveable { mutableStateOf(RootPage.STAGE.name) }
    val page = RootPage.entries.firstOrNull { it.name == pageName } ?: RootPage.STAGE
    var showClockWhilePlaying by remember { mutableStateOf(false) }
    var toolsPanelOpen by rememberSaveable { mutableStateOf(false) }
    var settingsPanelOpen by rememberSaveable { mutableStateOf(false) }
    var panelOriginIndex by remember { mutableIntStateOf(0) }
    var requestedToolTab by remember { mutableStateOf<ToolTab?>(null) }
    var showGuide by rememberSaveable { mutableStateOf(false) }
    var forecastOpen by remember { mutableStateOf(false) }
    var controlsVisible by rememberSaveable { mutableStateOf(true) }
    var interactionNonce by remember { mutableIntStateOf(0) }
    var lastInteractionMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    val musicState by connectionViewModel.musicState.collectAsStateWithLifecycle()
    val statusMusicLive = connectionState.status == TabletStatus.PLAYING ||
        connectionState.status == TabletStatus.PAUSED
    // 切歌瞬间播放器状态会短暂跌落，离开播放页需持续 2 秒才真正切走，避免页面闪烁。
    var musicLive by remember { mutableStateOf(statusMusicLive) }
    LaunchedEffect(statusMusicLive) {
        if (statusMusicLive) {
            musicLive = true
        } else {
            delay(2_000)
            musicLive = false
        }
    }
    val timerActive = tools.pomodoro.running || tools.countdown.running || tools.stopwatch.running
    val openFunction: (StageFunction) -> Unit = { function ->
        lastInteractionMs = System.currentTimeMillis()
        panelOriginIndex = function.ordinal
        if (function == StageFunction.SETTINGS) {
            settingsPanelOpen = true
            toolsPanelOpen = false
        } else if (function == StageFunction.MIRROR) {
            settingsPanelOpen = false
            toolsPanelOpen = false
            pageName = RootPage.MIRROR.name
        } else {
            requestedToolTab = when (function) {
                StageFunction.POMODORO -> ToolTab.POMODORO
                StageFunction.COUNTDOWN -> ToolTab.COUNTDOWN
                StageFunction.STOPWATCH -> ToolTab.STOPWATCH
                StageFunction.MIRROR -> null
                StageFunction.MORE -> null
                StageFunction.SETTINGS -> null
            }
            settingsPanelOpen = false
            toolsPanelOpen = true
        }
    }

    LaunchedEffect(interactionNonce, page) {
        controlsVisible = true
        if (page == RootPage.STAGE) {
            delay(10_000)
            controlsVisible = false
        }
    }

    LaunchedEffect(connectionState.settings.guideCompleted) {
        if (!connectionState.settings.guideCompleted) {
            showGuide = true
        }
    }

    LaunchedEffect(musicLive) {
        if (!musicLive) {
            showClockWhilePlaying = false
        }
    }

    val locationPermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { grants ->
        if (grants.values.any { it }) {
            localViewModel.refreshWeatherByLocation()
        } else {
            localViewModel.onLocationPermissionDenied()
        }
    }
    val requestLocationPermission: () -> Unit = {
        locationPermissionLauncher.launch(
            arrayOf(
                Manifest.permission.ACCESS_FINE_LOCATION,
                Manifest.permission.ACCESS_COARSE_LOCATION,
            ),
        )
    }

    val timeoutMinutes = tools.settings.screenTimeoutMinutes
    var nowMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(timeoutMinutes) {
        while (timeoutMinutes != 0) {
            delay(5_000)
            nowMs = System.currentTimeMillis()
        }
    }
    val withinTimeout = timeoutMinutes > 0 && nowMs - lastInteractionMs < timeoutMinutes * 60_000L
    val keepScreenOn = (tools.settings.keepScreenOnDuringFocus &&
        tools.pomodoro.running &&
        tools.pomodoro.phase == PomodoroPhase.FOCUS) ||
        timeoutMinutes == -1 ||
        withinTimeout
    val view = LocalView.current
    DisposableEffect(keepScreenOn) {
        view.keepScreenOn = keepScreenOn
        onDispose { view.keepScreenOn = false }
    }

    val activity = LocalContext.current as? Activity
    LaunchedEffect(tools.settings.brightnessLevel) {
        val window = activity?.window ?: return@LaunchedEffect
        val brightness = when (tools.settings.brightnessLevel) {
            1 -> 0.18f
            2 -> 0.45f
            3 -> 0.85f
            else -> WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE
        }
        window.attributes = window.attributes.apply { screenBrightness = brightness }
    }

    BackHandler(enabled = page != RootPage.STAGE) {
        pageName = RootPage.STAGE.name
    }

    val nightDim = tools.settings.nightDimEnabled && isNight(tools.wallNowMs)
    val musicPageVisible = musicLive && !showClockWhilePlaying && page == RootPage.STAGE
    val sharedBackdropActive = tools.settings.sharedBackdropEnabled &&
        musicState.media != null &&
        (page == RootPage.CONNECTION || (page == RootPage.STAGE && !musicPageVisible))
    val coverPalette = rememberCoverPalette(musicState.cover)
    val coverBase by animateColorAsState(
        targetValue = coverPalette.background,
        animationSpec = tween(durationMillis = 700),
        label = "coverBase",
    )
    val coverAccent by animateColorAsState(
        targetValue = coverPalette.accent,
        animationSpec = tween(durationMillis = 700),
        label = "coverAccent",
    )
    // 抽屉玻璃的透光层：面板覆盖区域内渲染当前页面，由 FluidDrawer 做 3dp 局部模糊。
    val drawerBackdrop: @Composable () -> Unit = {
        if (musicPageVisible) {
            CoverFlowBackdrop(
                cover = musicState.cover,
                baseColor = coverBase,
                accentColor = coverAccent,
                modifier = Modifier.fillMaxSize(),
            )
            MusicScreen(
                viewModel = connectionViewModel,
                onShowClock = {},
                onOpenFunction = {},
                timerActive = timerActive,
                controlsVisible = controlsVisible,
                backdropBaseColor = coverBase,
                accentColor = coverAccent,
                showBackdrop = false,
                clockVisible = tools.settings.musicClockEnabled,
            )
        } else {
            if (sharedBackdropActive) {
                CoverFlowBackdrop(
                    cover = musicState.cover,
                    baseColor = coverBase,
                    accentColor = coverAccent,
                    modifier = Modifier.fillMaxSize(),
                )
            } else {
                Box(modifier = Modifier.fillMaxSize().clockBackdrop())
            }
            ClockScreen(
                connectionState = connectionState,
                weather = weather,
                tools = tools,
                onOpenFunction = {},
                onWeatherRefresh = {},
                controlsVisible = controlsVisible,
                showMusicButton = musicLive,
                onOpenMusic = {},
                transparentBackground = true,
                onForecastVisibilityChange = {},
            )
        }
    }
    // 引导与天气弹窗打开时，弹窗玻璃下方页面模糊 6dp。
    val dialogBlur by animateDpAsState(
        targetValue = if (showGuide || forecastOpen) 6.dp else 0.dp,
        animationSpec = tween(durationMillis = 200),
        label = "dialogBlur",
    )

    Box(
        modifier = Modifier
            .fillMaxSize()
            .pointerInput(page) {
                if (page != RootPage.STAGE) {
                    return@pointerInput
                }
                awaitPointerEventScope {
                    while (true) {
                        val event = awaitPointerEvent(PointerEventPass.Initial)
                        if (event.type == PointerEventType.Press) {
                            interactionNonce += 1
                            lastInteractionMs = System.currentTimeMillis()
                        }
                    }
                }
            },
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .then(
                    if (dialogBlur > 0.5.dp) {
                        Modifier.blur(
                            radius = dialogBlur,
                            edgeTreatment = BlurredEdgeTreatment.Unbounded,
                        )
                    } else {
                        Modifier
                    },
                ),
        ) {
            if (page == RootPage.MIRROR) {
                // 副屏是独立页面：不参与主舞台过渡动画，避免 SurfaceView 在淡入淡出中黑屏。
                MirrorScreen(
                    host = connectionState.settings.host,
                    port = connectionState.settings.port + MirrorProtocol.PORT_OFFSET,
                    clockOffsetMs = connectionState.serverClockOffsetMs,
                    onExit = { pageName = RootPage.STAGE.name },
                )
            } else {
                if (musicPageVisible || sharedBackdropActive) {
                    CoverFlowBackdrop(
                        cover = musicState.cover,
                        baseColor = coverBase,
                        accentColor = coverAccent,
                        modifier = Modifier.fillMaxSize(),
                    )
                } else {
                    Box(modifier = Modifier.fillMaxSize().clockBackdrop())
                }
                val burnInShift = rememberBurnInShift(
                    enabled = tools.settings.burnInGuardEnabled && !controlsVisible && page == RootPage.STAGE,
                )
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .offset(x = burnInShift.first, y = burnInShift.second),
                ) {
                    AnimatedContent(
                        targetState = page,
                        transitionSpec = { fadeIn(tween(260)) togetherWith fadeOut(tween(200)) },
                        label = "rootPage",
                    ) { target ->
                        when (target) {
                            RootPage.STAGE -> AnimatedContent(
                                targetState = musicLive && !showClockWhilePlaying,
                                transitionSpec = { fadeIn(tween(300)) togetherWith fadeOut(tween(220)) },
                                label = "stagePage",
                            ) { music ->
                                if (music) {
                                    MusicScreen(
                                        viewModel = connectionViewModel,
                                        onShowClock = { showClockWhilePlaying = true },
                                        onOpenFunction = openFunction,
                                        timerActive = timerActive,
                                        controlsVisible = controlsVisible,
                                        backdropBaseColor = coverBase,
                                        accentColor = coverAccent,
                                        showBackdrop = false,
                                        clockVisible = tools.settings.musicClockEnabled,
                                    )
                                } else {
                                    ClockScreen(
                                        connectionState = connectionState,
                                        weather = weather,
                                        tools = tools,
                                        onOpenFunction = openFunction,
                                        onWeatherRefresh = {
                                            if (weather.needsLocationPermission) {
                                                requestLocationPermission()
                                            } else {
                                                localViewModel.refreshWeatherByLocation()
                                            }
                                        },
                                        controlsVisible = controlsVisible,
                                        showMusicButton = musicLive,
                                        onOpenMusic = { showClockWhilePlaying = false },
                                        transparentBackground = true,
                                        onForecastVisibilityChange = { forecastOpen = it },
                                    )
                                }
                            }

                            RootPage.CONNECTION -> Box(modifier = Modifier.fillMaxSize()) {
                                ConnectionScreen(
                                    viewModel = connectionViewModel,
                                    transparentBackground = true,
                                )
                                MinimalPillButton(
                                    text = "返回",
                                    onClick = { pageName = RootPage.STAGE.name },
                                    modifier = Modifier
                                        .align(Alignment.TopEnd)
                                        .safeDrawingPadding()
                                        .padding(20.dp),
                                )
                            }

                            RootPage.MIRROR -> Box(modifier = Modifier.fillMaxSize())
                        }
                    }
                }
            }
        }

        if (page == RootPage.STAGE && nightDim) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = 0.35f)),
            )
        }

        if (page == RootPage.STAGE) {
            ToolsLayer(
                viewModel = localViewModel,
                panelOpen = toolsPanelOpen,
                requestedTab = requestedToolTab,
                originIndex = panelOriginIndex,
                controlsVisible = controlsVisible,
                onOpenPanel = {
                    panelOriginIndex = 0
                    toolsPanelOpen = true
                },
                onClosePanel = {
                    toolsPanelOpen = false
                    requestedToolTab = null
                },
                backdrop = drawerBackdrop,
            )
            SettingsLayer(
                open = settingsPanelOpen,
                originIndex = panelOriginIndex,
                onClose = { settingsPanelOpen = false },
                connectionState = connectionState,
                weather = weather,
                tools = tools,
                onOpenConnectionDetails = {
                    settingsPanelOpen = false
                    pageName = RootPage.CONNECTION.name
                },
                onOpenGuide = {
                    settingsPanelOpen = false
                    showGuide = true
                },
                onAutoConnectChange = connectionViewModel::setAutoConnect,
                onRefreshWeather = localViewModel::refreshWeatherByLocation,
                onRequestLocation = requestLocationPermission,
                onNightDim = localViewModel::setNightDimEnabled,
                onKeepScreenOn = localViewModel::setKeepScreenOnDuringFocus,
                onSharedBackdropChange = localViewModel::setSharedBackdropEnabled,
                onMusicClockChange = localViewModel::setMusicClockEnabled,
                onReminderSound = localViewModel::setReminderSoundEnabled,
                onReminderVibration = localViewModel::setReminderVibrationEnabled,
                onSystemNotification = localViewModel::setSystemNotificationEnabled,
                onBurnInGuard = localViewModel::setBurnInGuardEnabled,
                onBrightnessLevel = localViewModel::setBrightnessLevel,
                onScreenTimeout = localViewModel::setScreenTimeoutMinutes,
                onFontScale = localViewModel::setFontScaleLevel,
                backdrop = drawerBackdrop,
            )
        }

        AgentOverlayLayer(connectionViewModel)
        ReminderBannerLayer(reminders)
        WaterPetLayer(reminders = reminders, onAcknowledge = localViewModel::acknowledgeWater)
    }

    if (showGuide) {
        ConnectionGuideDialog(
            onDismiss = {
                showGuide = false
                connectionViewModel.setGuideCompleted(true)
            },
        )
    }
}

private fun isNight(epochMs: Long): Boolean {
    val hour = Instant.ofEpochMilli(epochMs.takeIf { it > 0 } ?: System.currentTimeMillis())
        .atZone(ZoneId.systemDefault())
        .hour
    return hour >= 22 || hour < 7
}

/** 防烧屏：空闲时每隔一分钟把舞台内容平移到新的小偏移，避免同一像素长时间点亮。 */
@Composable
private fun rememberBurnInShift(enabled: Boolean): Pair<Dp, Dp> {
    val offsets = remember {
        listOf(0.dp to 0.dp, 6.dp to 4.dp, -5.dp to 6.dp, -6.dp to -4.dp, 5.dp to -6.dp)
    }
    var index by remember { mutableIntStateOf(0) }
    LaunchedEffect(enabled) {
        if (!enabled) {
            index = 0
            return@LaunchedEffect
        }
        while (true) {
            delay(60_000)
            index = (index + 1) % offsets.size
        }
    }
    val x by animateDpAsState(offsets[index].first, tween(1500), label = "burnInX")
    val y by animateDpAsState(offsets[index].second, tween(1500), label = "burnInY")
    return x to y
}
