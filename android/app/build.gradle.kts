import java.io.FileInputStream
import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

// Optional external release signing configuration (outside repository & AppData, never committed).
// Preferred: local process environment variables (no plaintext password saved on disk).
// Fallback: optional %USERPROFILE%\WiredScreen-Signing\signing.properties.
val signingProps = Properties()
val externalSigningFile = System.getenv("USERPROFILE")?.let {
    file("$it/WiredScreen-Signing/signing.properties")
}
if (externalSigningFile != null && externalSigningFile.exists()) {
    FileInputStream(externalSigningFile).use { signingProps.load(it) }
}

fun signingValue(envName: String, propName: String): String? =
    System.getenv(envName)?.takeIf { it.isNotBlank() }
        ?: signingProps.getProperty(propName)?.takeIf { it.isNotBlank() }

val defaultKeystorePath = System.getenv("USERPROFILE")?.let {
    "$it/WiredScreen-Signing/wiredscreen-release.jks"
}
val releaseStoreFilePath = signingValue("WIREDSCREEN_KEYSTORE_PATH", "storeFile") ?: defaultKeystorePath
val releaseStorePassword = signingValue("WIREDSCREEN_KEYSTORE_PASSWORD", "storePassword")
val releaseKeyAlias = signingValue("WIREDSCREEN_KEY_ALIAS", "keyAlias") ?: "wiredscreen-release"
val releaseKeyPassword = signingValue("WIREDSCREEN_KEY_PASSWORD", "keyPassword") ?: releaseStorePassword
val hasReleaseSigning = releaseStoreFilePath != null &&
    file(releaseStoreFilePath).exists() &&
    releaseStorePassword != null &&
    releaseKeyAlias != null &&
    releaseKeyPassword != null

android {
    namespace = "com.wiredscreen.client"
    compileSdk = 34

    defaultConfig {
        applicationId = "com.wiredscreen.client"
        minSdk = 26
        targetSdk = 34
        versionCode = 14
        versionName = "1.1.0-preview.1"
    }

    if (hasReleaseSigning) {
        signingConfigs {
            create("release") {
                storeFile = file(releaseStoreFilePath!!)
                storePassword = releaseStorePassword
                keyAlias = releaseKeyAlias
                keyPassword = releaseKeyPassword
                enableV1Signing = true
                enableV2Signing = true
                enableV3Signing = true
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            if (hasReleaseSigning) {
                signingConfig = signingConfigs.getByName("release")
            }
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = "17"
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    packaging {
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
        }
    }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2024.09.03")
    implementation(composeBom)

    implementation("androidx.core:core-ktx:1.13.1")
    implementation("androidx.lifecycle:lifecycle-runtime-ktx:2.8.6")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.8.6")
    implementation("androidx.activity:activity-compose:1.9.2")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.ui:ui-graphics")
    implementation("androidx.compose.material3:material3")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.8.1")

    testImplementation("junit:junit:4.13.2")
}
