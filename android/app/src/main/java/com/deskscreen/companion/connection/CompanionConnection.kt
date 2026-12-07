package com.deskscreen.companion.connection

import com.deskscreen.companion.protocol.AgentTaskChangePayload
import com.deskscreen.companion.protocol.ClientErrorMessage
import com.deskscreen.companion.protocol.ClientHeartbeatMessage
import com.deskscreen.companion.protocol.ClientMessage
import com.deskscreen.companion.protocol.CoverRequestMessage
import com.deskscreen.companion.protocol.EventMessage
import com.deskscreen.companion.protocol.GoodbyeMessage
import com.deskscreen.companion.protocol.HandshakeValidator
import com.deskscreen.companion.protocol.HeartbeatMessage
import com.deskscreen.companion.protocol.HelloMessage
import com.deskscreen.companion.protocol.LineReadException
import com.deskscreen.companion.protocol.MediaCommandMessage
import com.deskscreen.companion.protocol.MediaCommandResult
import com.deskscreen.companion.protocol.MediaCoverMessage
import com.deskscreen.companion.protocol.MediaState
import com.deskscreen.companion.protocol.ProtocolLineReader
import com.deskscreen.companion.protocol.ProtocolParseException
import com.deskscreen.companion.protocol.ProtocolParser
import com.deskscreen.companion.protocol.ServerErrorMessage
import com.deskscreen.companion.protocol.SnapshotMessage
import com.deskscreen.companion.protocol.StateSnapshot
import com.deskscreen.companion.protocol.UnknownMessage
import com.deskscreen.companion.protocol.WelcomeMessage
import java.io.BufferedWriter
import java.io.EOFException
import java.io.IOException
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.Socket
import java.time.Instant
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong
import kotlin.random.Random
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.serialization.json.decodeFromJsonElement

enum class ConnectionPhase {
    IDLE,
    CONNECTING,
    HANDSHAKING,
    CONNECTED,
    RECONNECTING,
}

enum class DiagnosticLevel {
    INFO,
    WARN,
    ERROR,
}

data class DiagnosticEntry(
    val timestamp: String,
    val message: String,
    val level: DiagnosticLevel = DiagnosticLevel.INFO,
)

data class LastEvent(
    val timestamp: String,
    val description: String,
)

data class ConnectionUiState(
    val status: TabletStatus = TabletStatus.DISCONNECTED,
    val phase: ConnectionPhase = ConnectionPhase.IDLE,
    val settings: ConnectionSettings = ConnectionSettings(),
    val sessionId: String? = null,
    val snapshot: StateSnapshot? = null,
    val lastSequence: Long = 0,
    val lastEvent: LastEvent? = null,
    val diagnostics: List<DiagnosticEntry> = emptyList(),
    val reconnectAttempt: Int = 0,
    val nextReconnectDelayMs: Long? = null,
    val lastPacketAt: String? = null,
    val serverClockOffsetMs: Long = 0,
)

class CompanionConnection(
    private val scope: CoroutineScope,
    private val settingsStore: ConnectionSettingsStore,
    private val deviceId: String,
    private val appVersion: String,
    private val clock: () -> Instant = { Instant.now() },
    private val random: Random = Random.Default,
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
) {
    private val stateMachine = ConnectionStateMachine()
    private val stateLock = Any()
    private val socketLock = Any()
    private val outboundLock = Any()
    private val requestedCoverLock = Any()

    private val _state = MutableStateFlow(
        ConnectionUiState(settings = settingsStore.settings.value),
    )
    val state: StateFlow<ConnectionUiState> = _state.asStateFlow()

    private val _covers = MutableSharedFlow<MediaCoverMessage>(
        extraBufferCapacity = 8,
        onBufferOverflow = BufferOverflow.DROP_OLDEST,
    )
    val covers: SharedFlow<MediaCoverMessage> = _covers.asSharedFlow()

    private val _commandResults = MutableSharedFlow<MediaCommandResult>(
        extraBufferCapacity = 16,
        onBufferOverflow = BufferOverflow.DROP_OLDEST,
    )
    val commandResults: SharedFlow<MediaCommandResult> = _commandResults.asSharedFlow()

    private val _agentChanges = MutableSharedFlow<AgentTaskChangePayload>(
        extraBufferCapacity = 32,
        onBufferOverflow = BufferOverflow.DROP_OLDEST,
    )
    val agentChanges: SharedFlow<AgentTaskChangePayload> = _agentChanges.asSharedFlow()

    private var outbound: Channel<ClientMessage>? = null
    private val requestedCoverIds = mutableSetOf<String>()

    fun sendMediaCommand(action: String): String? {
        if (action !in MEDIA_ACTIONS) return null
        val requestId = UUID.randomUUID().toString()
        val sent = send(MediaCommandMessage(requestId = requestId, action = action))
        return requestId.takeIf { sent }
    }

    fun requestCover(coverId: String) {
        if (coverId.isBlank()) return
        val added = synchronized(requestedCoverLock) {
            requestedCoverIds.add(coverId)
        }
        if (!added) return
        if (!send(CoverRequestMessage(coverId = coverId))) {
            synchronized(requestedCoverLock) {
                requestedCoverIds.remove(coverId)
            }
        }
    }

    private fun requestMissingCover(media: MediaState?) {
        media?.coverId?.takeIf { it.isNotBlank() }?.let(::requestCover)
    }

    private fun send(message: ClientMessage): Boolean {
        val channel = synchronized(outboundLock) { outbound } ?: return false
        return channel.trySend(message).isSuccess
    }

    private fun closeOutbound(expected: Channel<ClientMessage>? = null) {
        val channel = synchronized(outboundLock) {
            if (expected != null && outbound !== expected) {
                null
            } else {
                val current = outbound
                outbound = null
                current
            }
        }
        if (expected != null && channel == null) return
        channel?.close()
        synchronized(requestedCoverLock) {
            requestedCoverIds.clear()
        }
    }

    @Volatile
    private var runGeneration = 0L

    private var loopJob: Job? = null
    private var activeSocket: Socket? = null

    fun start() {
        if (!settingsStore.settings.value.autoConnect) {
            _state.update { it.copy(phase = ConnectionPhase.IDLE, nextReconnectDelayMs = null) }
            return
        }
        val generation = synchronized(socketLock) {
            if (loopJob?.isActive == true) return
            ++runGeneration
        }
        val job = scope.launch(ioDispatcher) { runLoop(generation) }
        synchronized(socketLock) {
            if (generation == runGeneration) {
                loopJob = job
            } else {
                job.cancel()
            }
        }
    }

    fun stop() {
        val (job, socket) = synchronized(socketLock) {
            ++runGeneration
            val currentJob = loopJob
            loopJob = null
            val currentSocket = activeSocket
            activeSocket = null
            currentJob to currentSocket
        }
        job?.cancel()
        socket?.let { runCatching { it.close() } }
        closeOutbound()
        onConnectionLost()
        _state.update {
            it.copy(
                status = currentStatus(),
                phase = ConnectionPhase.IDLE,
                nextReconnectDelayMs = null,
            )
        }
    }

    /**
     * Skips the remaining reconnect backoff when the app returns to the foreground.
     * A connected session is left untouched so waking the tablet never interrupts playback.
     */
    fun reconnectNow() {
        if (!settingsStore.settings.value.autoConnect) return
        if (_state.value.phase != ConnectionPhase.RECONNECTING) return
        stop()
        start()
    }

    fun applySettings(settings: ConnectionSettings) {
        val previous = settingsStore.settings.value
        val normalized = settings.copy(host = settings.host.trim())
        settingsStore.save(normalized)
        _state.update { it.copy(settings = normalized) }

        if (!normalized.autoConnect) {
            stop()
            return
        }
        if (previous.host != normalized.host || previous.port != normalized.port) {
            stop()
            start()
        } else {
            start()
        }
    }

    private suspend fun runLoop(generation: Long) {
        var attempt = 0
        while (isCurrent(generation)) {
            if (!settingsStore.settings.value.autoConnect) break

            _state.update {
                it.copy(
                    phase = if (attempt == 0) ConnectionPhase.CONNECTING else ConnectionPhase.RECONNECTING,
                    reconnectAttempt = attempt,
                    nextReconnectDelayMs = null,
                )
            }
            val result = connectSession(generation)
            if (!isCurrent(generation)) break

            onConnectionLost()
            _state.update {
                it.copy(
                    status = currentStatus(),
                    phase = if (settingsStore.settings.value.autoConnect) {
                        ConnectionPhase.RECONNECTING
                    } else {
                        ConnectionPhase.IDLE
                    },
                )
            }
            result.failure?.let { recordFailure(it) }
            if (result.failure == null && !result.handshaken) {
                addDiagnostic("连接在握手完成前关闭", DiagnosticLevel.WARN)
            }

            if (!settingsStore.settings.value.autoConnect) break
            if (result.handshaken) {
                attempt = 0
            }

            val delayMs = reconnectDelayMs(attempt)
            _state.update {
                it.copy(
                    phase = ConnectionPhase.RECONNECTING,
                    reconnectAttempt = attempt + 1,
                    nextReconnectDelayMs = delayMs,
                )
            }
            delay(delayMs)
            attempt = (attempt + 1).coerceAtMost(MAX_BACKOFF_ATTEMPT)
        }

        if (isCurrent(generation)) {
            _state.update {
                it.copy(
                    phase = ConnectionPhase.IDLE,
                    nextReconnectDelayMs = null,
                )
            }
        }
    }

    private suspend fun connectSession(generation: Long): SessionResult {
        val settings = settingsStore.settings.value
        val socket = Socket()
        var handshaken = false
        var sessionOutbound: Channel<ClientMessage>? = null
        return try {
            socket.connect(InetSocketAddress(settings.host, settings.port), CONNECT_TIMEOUT_MS)
            if (!isCurrent(generation)) {
                return SessionResult(false, null)
            }
            socket.tcpNoDelay = true
            synchronized(socketLock) {
                if (!isCurrent(generation)) {
                    return SessionResult(false, null)
                }
                activeSocket = socket
            }
            _state.update {
                it.copy(
                    phase = ConnectionPhase.HANDSHAKING,
                    lastPacketAt = null,
                )
            }

            val output = BufferedWriter(OutputStreamWriter(socket.getOutputStream(), Charsets.UTF_8))
            val writeLock = Any()
            val channel = Channel<ClientMessage>(Channel.UNLIMITED)
            sessionOutbound = channel
            synchronized(outboundLock) {
                outbound = channel
            }
            synchronized(requestedCoverLock) {
                requestedCoverIds.clear()
            }

            val lastReceivedNanos = AtomicLong(System.nanoTime())
            val reader = ProtocolLineReader(socket.getInputStream())

            coroutineScope {
                val writerJob = launch {
                    try {
                        for (message in channel) {
                            synchronized(writeLock) {
                                output.write(ProtocolParser.encode(message))
                                output.flush()
                            }
                        }
                    } catch (error: Exception) {
                        closeSocket(socket)
                        throw error
                    }
                }
                if (!send(
                        HelloMessage(
                            deviceId = deviceId,
                            appVersion = appVersion,
                        ),
                    )
                ) {
                    throw EOFException()
                }
                val heartbeatJob = launch {
                    try {
                        while (isActive) {
                            delay(HEARTBEAT_INTERVAL_MS)
                            if (!send(ClientHeartbeatMessage(timestamp = clock().toString()))) {
                                throw EOFException()
                            }
                        }
                    } catch (error: Exception) {
                        closeSocket(socket)
                        throw error
                    }
                }
                val watchdogJob = launch {
                    try {
                        while (isActive) {
                            delay(WATCHDOG_INTERVAL_MS)
                            val idleMs = (System.nanoTime() - lastReceivedNanos.get()) / 1_000_000
                            if (idleMs >= INACTIVITY_TIMEOUT_MS) {
                                throw InactivityTimeoutException(idleMs)
                            }
                        }
                    } catch (error: Exception) {
                        closeSocket(socket)
                        throw error
                    }
                }

                try {
                    while (true) {
                        val line = reader.readLine() ?: throw EOFException()
                        if (!isCurrent(generation)) break
                        lastReceivedNanos.set(System.nanoTime())
                        val receivedAt = clock()
                        _state.update { it.copy(lastPacketAt = receivedAt.toString()) }
                        val message = ProtocolParser.parse(line)
                        if (!isCurrent(generation)) break
                        when (message) {
                            is WelcomeMessage -> {
                                val rejection = HandshakeValidator.rejection(message)
                                if (rejection != null) {
                                    send(
                                        ClientErrorMessage(
                                            code = rejection.code,
                                            message = rejection.message,
                                            fatal = true,
                                        ),
                                    )
                                    throw HandshakeRejectedException(rejection.code)
                                }
                                synchronized(stateLock) {
                                    stateMachine.onWelcome(message)
                                    handshaken = true
                                }
                                publishMachineState(
                                    ConnectionPhase.CONNECTED,
                                    serverClockOffsetMs = runCatching {
                                        Instant.parse(message.serverTime).toEpochMilli() - receivedAt.toEpochMilli()
                                    }.getOrDefault(0),
                                )
                                addDiagnostic(
                                    "握手成功，会话 ${message.sessionId}，快照 #${message.snapshot.snapshotId}",
                                )
                                setLastEvent("welcome · 快照 #${message.snapshot.snapshotId}", receivedAt)
                                requestMissingCover(message.snapshot.media)
                            }

                            is HeartbeatMessage -> Unit

                            is SnapshotMessage -> {
                                if (!handshaken) {
                                    addDiagnostic("握手前收到快照，已忽略", DiagnosticLevel.WARN)
                                } else {
                                    val applied = synchronized(stateLock) {
                                        stateMachine.onSnapshot(message.snapshot)
                                    }
                                    if (applied) {
                                        publishMachineState(ConnectionPhase.CONNECTED)
                                        setLastEvent("snapshot · 快照 #${message.snapshot.snapshotId}", receivedAt)
                                        requestMissingCover(message.snapshot.media)
                                    }
                                }
                            }

                            is EventMessage -> handleEvent(message, receivedAt)

                            is MediaCoverMessage -> {
                                if (handshaken) {
                                    _covers.tryEmit(message)
                                    setLastEvent("media.cover · ${message.coverId}", receivedAt)
                                } else {
                                    addDiagnostic("握手前收到封面，已忽略", DiagnosticLevel.WARN)
                                }
                            }

                            is ServerErrorMessage -> {
                                addDiagnostic(
                                    "PC 错误 ${message.code}：${message.message}",
                                    DiagnosticLevel.ERROR,
                                )
                                if (message.fatal) {
                                    throw ServerReportedException(message.code)
                                }
                            }

                            is GoodbyeMessage -> {
                                setLastEvent("goodbye · ${message.reason}", receivedAt)
                                throw GoodbyeException(message.reason)
                            }

                            is UnknownMessage -> {
                                addDiagnostic("未知报文类型 ${message.type}，已忽略", DiagnosticLevel.WARN)
                                setLastEvent("未知报文 ${message.type} · 已忽略", receivedAt)
                            }
                        }
                    }
                } finally {
                    heartbeatJob.cancel()
                    watchdogJob.cancel()
                    writerJob.cancel()
                    channel.close()
                }
            }
            SessionResult(handshaken, null)
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            SessionResult(handshaken, error)
        } finally {
            sessionOutbound?.let(::closeOutbound)
            closeSocket(socket)
            if (isCurrent(generation)) {
                onConnectionLost()
                _state.update {
                    it.copy(
                        status = currentStatus(),
                        phase = if (handshaken) ConnectionPhase.RECONNECTING else ConnectionPhase.CONNECTING,
                        nextReconnectDelayMs = null,
                    )
                }
            }
        }
    }

    private fun handleEvent(event: EventMessage, receivedAt: Instant) {
        val disposition = synchronized(stateLock) {
            stateMachine.onEvent(event)
        }
        when (disposition) {
            EventDisposition.APPLIED -> {
                publishMachineState(ConnectionPhase.CONNECTED)
                if (event.eventType == "media.command.result") {
                    val result = runCatching {
                        ProtocolParser.json.decodeFromJsonElement<MediaCommandResult>(event.payload)
                    }.getOrNull()
                    if (result == null) {
                        addDiagnostic("事件 seq=${event.seq} 的命令结果无效，已忽略", DiagnosticLevel.WARN)
                    } else {
                        _commandResults.tryEmit(result)
                        setLastEvent(
                            "media.command.result · seq=${event.seq} · ${result.action} · ${result.ok}",
                            receivedAt,
                        )
                    }
                    return
                }
                if (event.eventType == "agent.task.changed") {
                    val payload = runCatching {
                        ProtocolParser.json.decodeFromJsonElement<AgentTaskChangePayload>(event.payload)
                    }.getOrNull()
                    if (payload == null) {
                        addDiagnostic("事件 seq=${event.seq} 的 Agent 数据无效，已忽略", DiagnosticLevel.WARN)
                    } else {
                        _agentChanges.tryEmit(payload)
                        setLastEvent(
                            "agent.task.changed · ${payload.change} · ${payload.task.appName}",
                            receivedAt,
                        )
                    }
                    return
                }
                val mediaState = synchronized(stateLock) { stateMachine.snapshot?.media?.state }
                setLastEvent("media.changed · seq=${event.seq} · $mediaState", receivedAt)
                requestMissingCover(synchronized(stateLock) { stateMachine.snapshot?.media })
            }

            EventDisposition.IGNORED_DISCONNECTED -> {
                addDiagnostic("会话外事件 seq=${event.seq}，已忽略", DiagnosticLevel.WARN)
            }

            EventDisposition.IGNORED_STALE -> {
                addDiagnostic("过期事件 seq=${event.seq}，已忽略", DiagnosticLevel.WARN)
            }

            EventDisposition.IGNORED_UNKNOWN -> {
                addDiagnostic("未知事件类型 ${event.eventType}，已忽略", DiagnosticLevel.WARN)
                setLastEvent("未知事件 ${event.eventType} · 已忽略", receivedAt)
            }

            EventDisposition.IGNORED_MALFORMED -> {
                addDiagnostic("事件 seq=${event.seq} 的数据无效，已忽略", DiagnosticLevel.WARN)
            }
        }
    }

    private fun publishMachineState(
        phase: ConnectionPhase,
        serverClockOffsetMs: Long? = null,
    ) {
        val snapshot = synchronized(stateLock) {
            StatePublish(
                stateMachine.status,
                stateMachine.sessionId,
                stateMachine.snapshot,
                stateMachine.lastSequence,
            )
        }
        _state.update {
            it.copy(
                status = snapshot.status,
                phase = phase,
                sessionId = snapshot.sessionId,
                snapshot = snapshot.snapshot,
                lastSequence = snapshot.lastSequence,
                serverClockOffsetMs = serverClockOffsetMs ?: it.serverClockOffsetMs,
            )
        }
    }

    private fun onConnectionLost() {
        synchronized(stateLock) {
            stateMachine.onConnectionLost()
        }
    }

    private fun currentStatus(): TabletStatus = synchronized(stateLock) {
        stateMachine.status
    }

    private fun addDiagnostic(message: String, level: DiagnosticLevel = DiagnosticLevel.INFO) {
        val entry = DiagnosticEntry(clock().toString(), message, level)
        _state.update {
            it.copy(diagnostics = (listOf(entry) + it.diagnostics).take(MAX_DIAGNOSTICS))
        }
    }

    private fun setLastEvent(description: String, timestamp: Instant = clock()) {
        _state.update { it.copy(lastEvent = LastEvent(timestamp.toString(), description)) }
    }

    private fun recordFailure(error: Throwable) {
        val message = when (error) {
            is HandshakeRejectedException -> "握手被拒绝：${error.code}"
            is ProtocolParseException -> "协议解析失败（${error.reason}），连接已关闭"
            is LineReadException -> "协议帧无效：${error.message}，连接已关闭"
            is InactivityTimeoutException -> "心跳超时（${error.idleMs} ms 无报文），连接已关闭"
            is GoodbyeException -> "PC 主动断开：${error.reason}"
            is ServerReportedException -> "PC 报告致命错误：${error.code}"
            is EOFException -> "PC 关闭了连接"
            is IOException -> "连接失败：${error.message ?: error.javaClass.simpleName}"
            else -> "连接异常：${error.message ?: error.javaClass.simpleName}"
        }
        addDiagnostic(message, DiagnosticLevel.ERROR)
    }

    private fun reconnectDelayMs(attempt: Int): Long {
        val exponent = attempt.coerceIn(0, MAX_BACKOFF_ATTEMPT)
        val baseMs = INITIAL_RECONNECT_MS shl exponent
        val jitterMs = (baseMs * JITTER_RATIO).toLong()
        val offsetMs = random.nextLong(-jitterMs, jitterMs + 1)
        return (baseMs + offsetMs).coerceIn(INITIAL_RECONNECT_MS, MAX_RECONNECT_MS)
    }

    private fun closeSocket(socket: Socket) {
        synchronized(socketLock) {
            if (activeSocket === socket) {
                activeSocket = null
            }
        }
        runCatching { socket.close() }
    }

    private fun isCurrent(generation: Long): Boolean = generation == runGeneration

    private data class StatePublish(
        val status: TabletStatus,
        val sessionId: String?,
        val snapshot: StateSnapshot?,
        val lastSequence: Long,
    )

    private data class SessionResult(
        val handshaken: Boolean,
        val failure: Throwable?,
    )

    private class InactivityTimeoutException(val idleMs: Long) : Exception("Inactivity timeout")
    private class HandshakeRejectedException(val code: String) : Exception(code)
    private class ServerReportedException(val code: String) : Exception(code)
    private class GoodbyeException(val reason: String) : Exception(reason)

    private companion object {
        const val CONNECT_TIMEOUT_MS = 5_000
        const val HEARTBEAT_INTERVAL_MS = 5_000L
        const val WATCHDOG_INTERVAL_MS = 250L
        const val INACTIVITY_TIMEOUT_MS = 9_500L
        const val INITIAL_RECONNECT_MS = 2_000L
        const val MAX_RECONNECT_MS = 8_000L
        const val MAX_BACKOFF_ATTEMPT = 2
        const val JITTER_RATIO = 0.2
        const val MAX_DIAGNOSTICS = 50
        val MEDIA_ACTIONS = setOf("play", "pause", "stop", "next", "previous")
    }
}
