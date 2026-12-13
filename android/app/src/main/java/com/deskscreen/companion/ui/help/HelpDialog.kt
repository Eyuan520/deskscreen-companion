package com.deskscreen.companion.ui.help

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
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.deskscreen.companion.ui.components.MinimalCloseButton
import com.deskscreen.companion.ui.components.liquidGlass

private val HelpAccent = Color(0xFF8AB4F8)

private data class HelpLink(val label: String, val url: String)

private data class HelpTopic(
    val question: String,
    val answer: String,
    val links: List<HelpLink> = emptyList(),
)

private val HelpTopics = listOf(
    HelpTopic(
        "平板一直显示未连接",
        """
        1. 电脑打开“桌面伴侣”，确认状态为“运行中”。
        2. 平板：设置 → 关于平板 → 连续点“版本号”7 次，开启开发者选项。
        3. 设置 → 系统 → 开发者选项 → 打开“USB 调试”。
        4. 用能传数据的线连接电脑，只能充电的线不行，优先用原装线。
        5. 平板弹出“允许 USB 调试吗”时点“允许”，建议勾选“一律允许”。
        6. 仍连不上：开发者选项里点“撤销 USB 调试授权”，拔插数据线后重试。
        """.trimIndent(),
        links = listOf(
            HelpLink("Android 官方：开启开发者选项", "https://developer.android.com/studio/debug/dev-options"),
        ),
    ),
    HelpTopic(
        "已连接后变成断连降级",
        """
        心跳超过 10 秒没有响应会自动降级，常见原因是数据线松动、电脑睡眠、USB 口供电不足。
        排查顺序：重新插紧数据线 → 换一个 USB 口 → 把电脑“睡眠”改为“从不” → 检查平板省电策略。
        恢复连接后状态会自动回到“已连接”，无需手动操作。
        """.trimIndent(),
    ),
    HelpTopic(
        "网易云音乐进度条不动或不同步",
        """
        网易云 Windows 客户端默认不提供播放进度，需要 BetterNCM 与 InfLink-rs 两个插件：
        1. 打开 BetterNCM 官网，下载并运行安装器，按提示完成安装。
        2. 完全退出网易云音乐后重新打开，左上角出现“🌀”图标即安装成功。
        3. 点“🌀” → 扩展市场 → 搜索 InfLink-rs → 安装。
        4. 重启网易云音乐，播放歌曲，平板进度条即可同步。
        注意：只装 InfLink-rs，不要同时装旧版 InfLink，两者共存会失效。QQ 音乐、Spotify 无需插件。
        """.trimIndent(),
        links = listOf(
            HelpLink("BetterNCM 官网", "https://microblock.cc/betterncm"),
            HelpLink("BetterNCM 项目", "https://github.com/std-microblock/BetterNCM"),
            HelpLink("InfLink-rs 项目", "https://github.com/apoint123/inflink-rs"),
        ),
    ),
    HelpTopic(
        "没有歌词或歌词与歌曲对不上",
        """
        歌词按“播放器自带 → 本地 LRC → 在线服务”顺序获取。
        在线歌词只采用歌名、歌手、专辑都一致的版本，Live、翻唱、剪辑版不会被采用，“纯音乐，请欣赏”这类占位歌词会被过滤。
        电脑端窗口需勾选“在线歌词与封面”才会联网查询。
        如果某首歌始终没有歌词，多半是版本信息与在线库不一致，可在电脑播放器里核对歌名、歌手、专辑后重试。
        """.trimIndent(),
    ),
    HelpTopic(
        "歌词加载很慢或经常失败",
        """
        在线歌词按“QQ 音乐官方 → 本机 NeteaseCloudMusicApi → 网易云官方 → LRCLIB”顺序尝试，可自建首选源提高命中率：
        1. 安装 Node.js，LTS 版本即可。
        2. 打开命令行执行：npx NeteaseCloudMusicApi@latest
        3. 出现 http://localhost:3000 即启动成功，保持窗口不要关闭。
        4. 桌面伴侣保持默认配置即可，无需修改。
        未启动时会自动回退到其它来源，不影响使用，只是命中率略低。
        """.trimIndent(),
        links = listOf(
            HelpLink("Node.js 下载", "https://nodejs.org/zh-cn"),
            HelpLink("NeteaseCloudMusicApi 项目", "https://github.com/Binaryify/NeteaseCloudMusicApi"),
        ),
    ),
    HelpTopic(
        "副屏提示扩展屏不可用",
        """
        扩展屏需要电脑端安装驱动，只用镜像模式则不需要：
        1. 打开电脑“桌面伴侣”窗口。
        2. 在“扩展屏”卡片点击“安装扩展屏驱动”。
        3. 弹出 UAC 授权窗口时点“是”，等待提示安装成功。
        4. 回到平板副屏页点“重试”。
        安装后仍不可用请重启电脑再试；不再需要扩展屏时，可在同一卡片点“删除驱动”。
        """.trimIndent(),
    ),
    HelpTopic(
        "副屏触摸没有反应或点不准",
        """
        单指点击、拖动对应鼠标操作，双指上下滑动对应滚轮。
        只有落在画面上的触摸才会传给电脑，顶部“镜像 / 扩展 / 返回”按钮不会误触电脑。
        如果落点偏移，请把电脑主屏与扩展屏的缩放比例设为相同：设置 → 系统 → 显示 → 缩放与布局。
        """.trimIndent(),
    ),
    HelpTopic(
        "天气不更新",
        """
        天气依赖平板定位，需要授予定位权限。
        1. 设置 → 天气 → 点“允许定位”，系统弹窗选择“仅使用期间允许”。
        2. 获取失败会保留上一次结果，点击主界面底部天气区域可重新定位。
        3. 长时间不更新时，请检查平板是否联网。
        """.trimIndent(),
    ),
    HelpTopic(
        "提醒没有声音或没有通知",
        """
        1. 设置 → 提醒，开启“提示音”“振动”“系统通知”。
        2. 点“授权通知”，在系统弹窗中允许通知。
        3. 设置 → 后台，点“允许后台运行”并在系统弹窗中允许。
        4. 小米平板还需：系统设置 → 应用 → 桌面伴侣 → 省电策略 → 无限制，否则息屏后可能被清理。
        """.trimIndent(),
    ),
    HelpTopic(
        "电脑端找不到平板",
        """
        1. 确认数据线支持数据传输，USB 调试已开启并授权。
        2. 换一个 USB 口，优先使用主板后置接口。
        3. 多台安卓设备同时连接时，在 config.json 中填写 serial 字段，可用 adb devices 查看序列号。
        4. 仍找不到时，命令行执行 adb kill-server，再重新插拔数据线。
        """.trimIndent(),
    ),
)

/** 使用帮助：每条问题独立卡片，正文默认最多三行，超出可展开；相关链接直接可点。 */
@Composable
fun HelpDialog(onDismiss: () -> Unit) {
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .padding(24.dp),
            contentAlignment = Alignment.Center,
        ) {
            val dialogMaxHeight = maxHeight
            Box(
                modifier = Modifier
                    .widthIn(max = 560.dp)
                    .fillMaxWidth()
                    .heightIn(max = dialogMaxHeight)
                    .liquidGlass(
                        shape = RoundedCornerShape(24.dp),
                        darken = 0.86f,
                        elevation = 24.dp,
                    ),
            ) {
                Column(
                    modifier = Modifier.padding(24.dp),
                    verticalArrangement = Arrangement.spacedBy(18.dp),
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            text = "帮助",
                            style = MaterialTheme.typography.headlineSmall,
                            fontWeight = FontWeight.SemiBold,
                            color = Color.White,
                        )
                        Spacer(Modifier.weight(1f))
                        MinimalCloseButton(onClick = onDismiss)
                    }
                    Column(
                        modifier = Modifier
                            .weight(1f, fill = false)
                            .verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(12.dp),
                    ) {
                        HelpTopics.forEach { topic ->
                            HelpTopicItem(topic)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun HelpTopicItem(topic: HelpTopic) {
    var expanded by remember { mutableStateOf(false) }
    var overflowed by remember { mutableStateOf(false) }
    val shape = RoundedCornerShape(16.dp)
    val uriHandler = LocalUriHandler.current

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .liquidGlass(shape, washAlpha = 0.035f)
            .padding(horizontal = 18.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            text = topic.question,
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            color = Color.White,
        )
        Text(
            text = topic.answer,
            style = MaterialTheme.typography.bodyMedium,
            color = Color.White.copy(alpha = 0.62f),
            maxLines = if (expanded) Int.MAX_VALUE else 3,
            overflow = TextOverflow.Ellipsis,
            onTextLayout = { result ->
                if (!expanded && result.hasVisualOverflow) {
                    overflowed = true
                }
            },
        )
        if (overflowed) {
            Text(
                text = if (expanded) "收起" else "展开全文",
                fontSize = 12.sp,
                color = HelpAccent.copy(alpha = 0.9f),
                modifier = Modifier
                    .clip(RoundedCornerShape(8.dp))
                    .clickable { expanded = !expanded }
                    .padding(vertical = 4.dp),
            )
        }
        topic.links.forEach { link ->
            HelpLinkRow(
                link = link,
                onClick = { runCatching { uriHandler.openUri(link.url) } },
            )
        }
    }
}

@Composable
private fun HelpLinkRow(link: HelpLink, onClick: () -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .clickable(onClick = onClick)
            .semantics { contentDescription = "打开链接：${link.label}" }
            .padding(vertical = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Box(
            modifier = Modifier
                .size(5.dp)
                .clip(CircleShape)
                .background(HelpAccent.copy(alpha = 0.85f)),
        )
        Text(
            text = link.label,
            fontSize = 12.sp,
            color = HelpAccent,
            textDecoration = TextDecoration.Underline,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
    }
}
