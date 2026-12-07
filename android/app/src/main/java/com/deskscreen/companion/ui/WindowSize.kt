package com.deskscreen.companion.ui

import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.unit.dp

/** 可用宽度小于该阈值时按手机竖屏布局处理。 */
val CompactWidthThreshold = 600.dp

/** 当前容器是否使用紧凑（手机）布局，由抽屉按实际面板宽度提供。 */
val LocalCompactLayout = staticCompositionLocalOf { false }
