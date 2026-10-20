import java.util.Properties

plugins {
    id("com.android.application")
}

tasks.withType<JavaCompile>().configureEach {
    options.compilerArgs.add("-Xlint:deprecation")
}

val signingPropertiesFile = rootProject.file("signing.properties")
val signingProperties = Properties()
if (signingPropertiesFile.isFile) {
    signingPropertiesFile.inputStream().use(signingProperties::load)
    listOf(
        "storeFile",
        "storePassword",
        "keyAlias",
        "keyPassword"
    ).forEach { property ->
        require(!signingProperties.getProperty(property).isNullOrBlank()) {
            "Android signing property is missing: $property"
        }
    }
}
val releaseTaskRequested = gradle.startParameter.taskNames.any {
    it.contains("release", ignoreCase = true)
}
if (releaseTaskRequested && !signingPropertiesFile.isFile) {
    throw GradleException(
        "Release signing configuration is missing: ${signingPropertiesFile.path}"
    )
}

android {
    namespace = "com.screenbridge.client"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.screenbridge.client"
        minSdk = 30
        targetSdk = 35
        versionCode = 51
        versionName = "0.8.1"
        testInstrumentationRunner = "com.screenbridge.client.TrackListRenderInstrumentation"
    }

    val releaseSigningConfig = if (signingPropertiesFile.isFile) {
        signingConfigs.create("release") {
            storeFile = rootProject.file(
                signingProperties.getProperty("storeFile")
            )
            storePassword = signingProperties.getProperty("storePassword")
            keyAlias = signingProperties.getProperty("keyAlias")
            keyPassword = signingProperties.getProperty("keyPassword")
        }
    } else {
        null
    }

    buildTypes {
        release {
            signingConfig = releaseSigningConfig
            isMinifyEnabled = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
    }

    // The deck icons live once, at the repository root, so the phone
    // and the desktop draw the same shapes.
    sourceSets["main"].assets.srcDir("../../assets")

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    // The device carries a release-signed build, and an instrumentation can
    // only attach to an app its own signature matches. Building the test
    // against release lets the deck be rendered on the phone that is actually
    // paired, without replacing it with a debug build and losing that pairing.
    testBuildType = "release"

    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}

dependencies {
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}
