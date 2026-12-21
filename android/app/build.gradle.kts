plugins {
  alias(libs.plugins.android.application)
  alias(libs.plugins.compose.compiler)
}

android {
  namespace = "com.ashare.app"
  compileSdk = 36
  defaultConfig {
    applicationId = "com.ashare.app"
    minSdk = 30
    targetSdk = 36
    versionCode = 1
    versionName = "1.0"
  }

  signingConfigs {
    val keystorePath = System.getenv("ASHARE_KEYSTORE_PATH")
    val keystorePassword = System.getenv("ASHARE_KEYSTORE_PASSWORD")
    val keyAlias = System.getenv("ASHARE_KEY_ALIAS")
    val keyPassword = System.getenv("ASHARE_KEY_PASSWORD")
    if (!keystorePath.isNullOrBlank() &&
      !keystorePassword.isNullOrBlank() &&
      !keyAlias.isNullOrBlank() &&
      !keyPassword.isNullOrBlank()
    ) {
      create("release") {
        storeFile = file(keystorePath)
        storePassword = keystorePassword
        this.keyAlias = keyAlias
        this.keyPassword = keyPassword
      }
    }
  }

  buildTypes {
    release {
      signingConfigs.findByName("release")?.let { signingConfig = it }
      isMinifyEnabled = false
      proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
    }
  }
  compileOptions {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
  }
  buildFeatures {
    compose = true
    aidl = false
    buildConfig = false
    shaders = false
  }

  packaging {
    resources {
      excludes += "/META-INF/{AL2.0,LGPL2.1}"
    }
  }
}

kotlin {
  jvmToolchain(25)
}

dependencies {
  val composeBom = platform(libs.androidx.compose.bom)
  implementation(composeBom)
  implementation(libs.androidx.activity.compose)
  implementation(libs.androidx.compose.ui)
  implementation(libs.androidx.compose.material3)
  implementation(libs.zxing.android.embedded)
}
