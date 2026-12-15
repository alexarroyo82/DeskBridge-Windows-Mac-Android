plugins { id("com.android.application"); id("org.jetbrains.kotlin.plugin.compose") }
val releaseKeyFile = providers.gradleProperty("deskbridgeSigningFile")
val releaseStorePassword = providers.environmentVariable("DESKBRIDGE_STORE_PASSWORD")
val releaseKeyPassword = providers.environmentVariable("DESKBRIDGE_KEY_PASSWORD")
val releaseAlias = providers.environmentVariable("DESKBRIDGE_KEY_ALIAS")
val signingInputs = listOf(releaseKeyFile, releaseStorePassword, releaseKeyPassword, releaseAlias)
val releaseSigningConfigured = signingInputs.all { !it.orNull.isNullOrBlank() }
require(signingInputs.none { it.isPresent } || releaseSigningConfigured) {
    "An opted-in release signature requires all four documented signing inputs."
}
android {
    namespace = "local.deskbridge.mobile"
    compileSdk { version = release(37) { minorApiLevel = 0 } }
    buildToolsVersion = "36.0.0"
    defaultConfig { applicationId = "local.deskbridge.mobile"; minSdk = 31; targetSdk = 37; versionCode = 24003; versionName = "2.4.0-mobilefiles.2" }
    signingConfigs {
        if (releaseSigningConfigured) create("ownerRelease") {
            storeFile = rootProject.file(releaseKeyFile.get())
            storePassword = releaseStorePassword.get()
            keyAlias = releaseAlias.get()
            keyPassword = releaseKeyPassword.get()
        }
    }
    buildTypes {
        debug { applicationIdSuffix = ".portfolio" }
        release {
            isMinifyEnabled = false
            if (releaseSigningConfigured) signingConfig = signingConfigs.getByName("ownerRelease")
        }
    }
    buildFeatures { compose = true }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
    testOptions { unitTests.isIncludeAndroidResources = true }
}
dependencies {
    implementation("com.google.zxing:core:3.5.4")
    implementation(platform("androidx.compose:compose-bom:2026.09.00"))
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.lifecycle:lifecycle-viewmodel-ktx:2.9.4")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.10.2")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20250517")
    testImplementation("org.robolectric:robolectric:4.16.1")
    testImplementation("androidx.compose.ui:ui-test-junit4")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
}
tasks.withType<Test>().configureEach {
    outputs.upToDateWhen { System.getenv("DB_POOL_FIXTURE")==null && System.getenv("DESKBRIDGE_INTEROP_ENDPOINT")==null }
    systemProperty("maven.repo.local",rootProject.file(System.getenv("DESKBRIDGE_TEST_MAVEN") ?: ".test-cache/maven").absolutePath)
    systemProperty("robolectric.dependency.repo.url","https://repo.maven.apache.org/maven2")
    systemProperty("deskbridge.screenshots",rootProject.file("../artifacts/theme-images").absolutePath)
    System.getenv("DESKBRIDGE_INTEROP_ENDPOINT")?.let { systemProperty("deskbridge.interop",it) }
}
