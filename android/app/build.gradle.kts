plugins {
    id("com.android.application")
}

tasks.withType<JavaCompile>().configureEach {
    options.compilerArgs.add("-Xlint:deprecation")
}

android {
    namespace = "com.screenbridge.client"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.screenbridge.client"
        minSdk = 30
        targetSdk = 35
        versionCode = 12
        versionName = "0.5.1"
    }

    buildTypes {
        release {
            isMinifyEnabled = true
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
}
