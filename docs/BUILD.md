# Build and test

## Windows

Use Windows x64, the .NET SDK pinned in `windows/global.json`, and Python 3.11 or later for the smoke driver. Resolve pinned dependencies from NuGet or an authorized local mirror. Run these commands from the repository root in a task-local PowerShell.

```powershell
$root = (Get-Location).Path
$scratch = Join-Path $root '.phase1'
$env:DOTNET_CLI_HOME = Join-Path $scratch 'dotnet-home'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:NUGET_PACKAGES = Join-Path $scratch 'nuget'
Push-Location windows
try {
    dotnet publish src/DeskBridge/DeskBridge.csproj -c Release -r win-x64 --self-contained true --artifacts-path "$scratch/artifacts" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$scratch/publish"
    if ($LASTEXITCODE) { throw "Publish failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
python tests/windows_smoke.py
```

The driver runs two explicit fixture entry points with synthetic data and disposable paths. Receipts stay under `.phase1/`. Running the built EXE normally starts the application and uses the normal Windows profile and listeners. Use a disposable Windows account or isolated test machine for an interactive trial.

### Prepare a public Windows binary

Use a clean, isolated copy of the [tagged source](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/tree/v2.5.1). For a public single-file build, include these additional arguments in the publish command while in `windows/`.

```powershell
-p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$((Get-Location).Path)=/_/windows"
```

These options omit application debug symbols and map compiler paths to a neutral root. Inspect the executable and its embedded assemblies for private paths, confirm that no PDBs ship, and qualify the exact file intended for distribution. The [release record](RELEASE.md#verification-and-rollout) explains why the Windows trial and public rebuild share a version label but have different checksums.

## macOS

The [downloadable DMG](MAC.md) contains build 238. The same source revision is included here. Keep the sibling `package/` directory for the artwork. No compiler is needed to install the app.

On Apple Silicon, use Xcode command-line tools with Swift and the macOS SDK. The source targets macOS 14 or later. Run `cd macos && bash build.sh`. It compiles into a fresh local build directory, ad-hoc signs, verifies the signature, and runs the native self-test before writing an app ZIP. Use the resulting bundle for an approved trial with a separate macOS account. Existing client settings and Keychain entries belong to the account where they were created.

## Android

For the preserved signed APK follow the [Android guide](ANDROID.md). The following build steps are for source evaluation. Use JDK 21, Android SDK platform 37 and build tools 36.0.0. From `android/`, run `gradlew.bat --no-daemon testDebugUnitTest assembleDebug` on Windows or `./gradlew --no-daemon testDebugUnitTest assembleDebug` on macOS/Linux. Set a task-local Gradle user home if a clean build is needed. Gradle uses Google Maven and Maven Central. Device and Host interoperability require a separate fixture or device trial.

The debug APK uses Android's debug signing and application ID `local.deskbridge.mobile.portfolio`. Its app data is separate from the daily-use controller. Release assembly is unsigned by default. An explicitly authorized owner-signed release requires `deskbridgeSigningFile` as an external Gradle property and `DESKBRIDGE_STORE_PASSWORD`, `DESKBRIDGE_KEY_PASSWORD`, and `DESKBRIDGE_KEY_ALIAS` from a private build environment. Use an external path and keep passwords out of command arguments and build logs. In-place release compatibility requires the same app ID, compatible signer and suitable version code.

## Install and roll back an approved build

Use separate binary folders and retain the tested prior package and its checksum. For a planned Windows switch on an existing profile, confirm **Shared Files → Exit cleanup… → No**, close the original application normally, verify that the DeskBridge process tree exits, and keep a consistent private copy of the profile and file pool. Launch the replacement under the same Windows account. To roll back, verify full exit and relaunch the preserved executable with the compatible profile. Keep the same Mac account and original app bundle. A matching Android signer alone cannot guarantee a downgrade. Preserve the existing phone installation and use the separate debug identity for source testing.

## Local release check

From the root of a clean checkout, run `python tools/verify_review.py` with Python 3.11+ and Git. It checks five pinned Git trees, the Gradle wrapper and local documentation links.

To verify the published Windows executable, place a copy of **DeskBridge.exe** from the [2.5.1 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Windows-x64.zip) in `.phase1/publish/` in a disposable checkout and run `python tools/verify_review.py --windows`. The verifier checks the [public executable hash](RELEASE.md#download-verification) before running the two smoke fixtures. They use temporary loopback sockets and disposable data. Keep receipts private.

For a local rebuild, run `python tests/windows_smoke.py` directly. Its executable hash may differ from the published one. These checks run locally, with no hosted job or account credentials required.
