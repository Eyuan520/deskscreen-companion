package com.deskscreen.companion.protocol

object HandshakeValidator {
    data class Rejection(
        val code: String,
        val message: String,
    )

    fun rejection(welcome: WelcomeMessage): Rejection? = when {
        welcome.protocolVersion != PROTOCOL_VERSION ->
            Rejection(
                code = "PROTOCOL_VERSION_MISMATCH",
                message = "Unsupported protocol version ${welcome.protocolVersion}",
            )

        !welcome.capabilities.containsAll(REQUIRED_CAPABILITIES) ->
            Rejection(
                code = "CAPABILITY_MISMATCH",
                message = "Missing required capabilities: " +
                    REQUIRED_CAPABILITIES.minus(welcome.capabilities.toSet())
                        .sorted()
                        .joinToString(","),
            )

        else -> null
    }
}
