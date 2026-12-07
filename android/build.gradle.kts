plugins {
    id("com.android.application") version "8.7.3" apply false
    id("org.jetbrains.kotlin.android") version "2.0.21" apply false
    id("org.jetbrains.kotlin.plugin.compose") version "2.0.21" apply false
    id("org.jetbrains.kotlin.plugin.serialization") version "2.0.21" apply false
}

allprojects {
    val localAppData = System.getenv("LOCALAPPDATA") ?: System.getProperty("user.home")
    layout.buildDirectory.set(file("$localAppData/DeskScreenCompanion/Build/${project.name}"))
}
