package com.deskscreen.companion

import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.deskscreen.companion.ui.CompanionRoot
import com.deskscreen.companion.ui.ConnectionViewModel
import com.deskscreen.companion.ui.local.LocalFeaturesViewModel
import com.deskscreen.companion.ui.theme.DeskscreenTheme

class MainActivity : ComponentActivity() {
    private val connectionViewModel: ConnectionViewModel by viewModels()
    private val localViewModel: LocalFeaturesViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        enterFullscreen()
        preferHighRefreshRate()
        setContent {
            val tools by localViewModel.toolsState.collectAsStateWithLifecycle()
            val base = LocalDensity.current
            val fontScale = when (tools.settings.fontScaleLevel) {
                1 -> 1.15f
                2 -> 1.30f
                else -> 1f
            }
            CompositionLocalProvider(
                LocalDensity provides Density(base.density, base.fontScale * fontScale),
            ) {
                DeskscreenTheme {
                    CompanionRoot(
                        connectionViewModel = connectionViewModel,
                        localViewModel = localViewModel,
                        reminders = (application as CompanionApplication).reminders,
                    )
                }
            }
        }
    }

    override fun onStart() {
        super.onStart()
        connectionViewModel.start()
        connectionViewModel.onForeground()
        localViewModel.onForeground()
    }

    override fun onResume() {
        super.onResume()
        enterFullscreen()
        preferHighRefreshRate()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            enterFullscreen()
        }
    }

    private fun enterFullscreen() {
        WindowCompat.setDecorFitsSystemWindows(window, false)
        window.attributes = window.attributes.apply {
            layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
        }
        WindowInsetsControllerCompat(window, window.decorView).apply {
            hide(WindowInsetsCompat.Type.systemBars())
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    /** 在当前分辨率下优先使用最高刷新率，保证动效与歌词滚动的流畅度。 */
    private fun preferHighRefreshRate() {
        val display = display ?: return
        val current = display.mode
        val best = display.supportedModes
            .filter {
                it.physicalWidth == current.physicalWidth &&
                    it.physicalHeight == current.physicalHeight
            }
            .maxByOrNull { it.refreshRate }
            ?: return
        if (best.modeId == current.modeId) {
            return
        }
        window.attributes = window.attributes.apply { preferredDisplayModeId = best.modeId }
    }
}
