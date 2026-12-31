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

Use a clean, isolated copy of the reviewed source. For the public single-file build, add `-p:DebugType=None`, `-p:DebugSymbols=false`, and `"-p:PathMap=$((Get-Location).Path)=/_/windows"` to the publish command above while in `windows/`. These options omit app debugging symbols and map compiler-emitted source paths to a neutral root; they do not change app code or dependency versions. Keep normal developer builds unchanged. Before packaging, inspect the executable and its embedded assemblies for private paths, confirm that no PDBs ship, and qualify the exact new executable. A rebuild has its own SHA-256 even when the displayed build version is unchanged.

## macOS

The [downloadable DMG](MAC.md) contains build 238. The same source revision is included here. Keep the sibling `package/` directory for the artwork. No compiler is needed to install the app.

On Apple Silicon, use Xcode command-line tools with Swift and the macOS SDK. The source targets macOS 14 or later. Run `cd macos && bash build.sh`. It compiles into a fresh local build directory, ad-hoc signs, verifies the signature, and runs the native self-test before writing an app ZIP. Use the resulting bundle for an approved trial with a separate macOS account. Existing client settings and Keychain entries belong to the account where they were created.

## Android

For the preserved signed APK follow the [Android guide](ANDROID.md). The following build steps are for source evaluation. Use JDK 21, Android SDK platform 37 and build tools 36.0.0. From `android/`, run `gradlew.bat --no-daemon testDebugUnitTest assembleDebug` on Windows or `./gradlew --no-daemon testDebugUnitTest assembleDebug` on macOS/Linux. Set a task-local Gradle user home if a clean build is needed. Gradle uses Google Maven and Maven Central. Device and Host interoperability require a separate fixture or device trial.

The debug APK uses Android's debug signing and application ID `local.deskbridge.mobile.portfolio`. Its app data is separate from the daily-use controller. Release assembly is unsigned by default. An explicitly authorized owner-signed release requires `deskbridgeSigningFile` as an external Gradle property and `DESKBRIDGE_STORE_PASSWORD`, `DESKBRIDGE_KEY_PASSWORD`, and `DESKBRIDGE_KEY_ALIAS` from a private build environment. Use an external path and keep passwords out of command arguments and build logs. In-place release compatibility requires the same app ID, compatible signer and suitable version code.

## Install and roll back an approved build

Use separate binary folders and retain the tested prior package and its checksum. For a planned Windows switch on an existing profile, confirm **Shared Files → Exit cleanup… → No**, close the original application normally, verify that the DeskBridge process tree exits, and keep a consistent private copy of the profile and file pool. Launch the replacement under the same Windows account. To roll back, verify full exit and relaunch the preserved executable with the compatible profile. Keep the same Mac account and original app bundle. A matching Android signer alone cannot guarantee a downgrade. Preserve the existing phone installation and use the separate debug identity for source testing.

## Local release check

In a clean Git checkout run `python tools/verify_review.py` with Python 3.11+ and Git. This checks the five pinned source and packaging trees, the wrapper and local links. For a Windows verification of the exact Windows `2.5.1-endpoint.1` binary only, place the extracted executable in `.phase1/publish/` in a separate disposable checkout and append `--windows`. The smoke driver needs temporary loopback sockets. No live profile is required. Keep receipts private. A new local build should use the smoke driver directly because its revision metadata may differ. These checks can run on an existing private runner. No hosted job is enabled and no account billing or secret is needed.
