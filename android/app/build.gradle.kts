plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "io.github.limsym.hyplayer"
    compileSdk = 36

    defaultConfig {
        applicationId = "io.github.limsym.hyplayer"
        minSdk = 29
        targetSdk = 36
        versionCode = 3
        versionName = "0.2.1-preview"
    }
    buildTypes {
        debug { applicationIdSuffix = ".preview" }
        create("preview") {
            initWith(getByName("release"))
            applicationIdSuffix = ".preview"
            matchingFallbacks += listOf("release")
            // Local sideload build. Reuse this workstation's debug certificate for in-place preview
            // upgrades, but do not expose the debugger or configure a production signing identity.
            signingConfig = signingConfigs.getByName("debug")
            isDebuggable = false
            isJniDebuggable = false
        }
    }
    buildFeatures { compose = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin { jvmToolchain(21); compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }

dependencies {
    implementation(libs.lifecycle.viewmodel)
    implementation(libs.lifecycle.runtime)
    implementation(libs.coil.compose)
    implementation(libs.coil.network)
    testImplementation(libs.junit)
    implementation(project(":core:data"))
    implementation(project(":core:playback"))
    implementation(project(":feature:atlas"))
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.material3)
    implementation(libs.activity.compose)
    implementation(libs.androidx.core)
    implementation(libs.media3.session)
    implementation(libs.webkit)
    implementation(libs.coroutines.android)
}
