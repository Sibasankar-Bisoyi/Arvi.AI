# Arvi.AI — Complete Installation, Configuration and Setup Guide

This guide takes a Windows user from a clean clone to local text chat and optional voice features. Run PowerShell commands from the repository root unless the step says otherwise. Install only the features you plan to use.

## Contents

- [Quick start](#quick-start)
- [Project status and system requirements](#project-status-and-system-requirements)
- [Install the tools](#install-the-tools)
- [Clone, restore, build and run](#clone-restore-build-and-run)
- [Configure Ollama and local chat](#configure-ollama-and-local-chat)
- [Install the voice models](#install-the-voice-models)
- [Configure Arvi and find its data](#configure-arvi-and-find-its-data)
- [Initialize, back up, restore or reset the database](#initialize-back-up-restore-or-reset-the-database)
- [First-run walkthrough](#first-run-walkthrough)
- [Troubleshooting](#troubleshooting)
- [Test and verify](#test-and-verify)
- [Security and privacy](#security-and-privacy)
- [Installation checklist](#installation-checklist)

## Quick start

With Git and a current .NET 10 x64 SDK installed, run the commands below. Install and start [Ollama for Windows](https://ollama.com/download/windows) before the pull. Use an installed local model in **Chat → Local model → Load**. The first launch creates the SQLite database. For voice, follow the separate model installation and consent steps below.

~~~powershell
git clone --branch main https://github.com/Sibasankar-Bisoyi/Arvi.AI.git
Set-Location Arvi.AI
dotnet --version
dotnet restore Arvi.AI.slnx
dotnet build Arvi.AI.slnx -c Release --no-restore
ollama pull qwen2.5:1.5b-instruct-q4_K_M
dotnet run --project Arvi.Desktop/Arvi.Desktop.csproj -c Release --no-build
~~~

## Project status and system requirements

Arvi.AI 0.1.0 is a development-stage WPF desktop assistant. Dashboard, Chat, Settings, local SQLite history and backups, runtime and model controls, prompts, and the inference scheduler are implemented. Stage 5 includes explicit microphone capture, “Hey Arvi”, Silero speech segmentation, English Whisper recognition, Kokoro replies, optional CAM++ speaker filtering, and in-memory audio diagnostics and replay. **Agents**, **Memory**, and **Documents** are placeholders. The repository provides a buildable desktop executable and has no packaged production installer.

Text chat, persistence, native voice models and the voice pipeline have automated coverage. Physical audio delivery was measured on Intel and Rockerz inputs. Human wake reliability, accent coverage, transcription accuracy, audible replies and complete physical voice acceptance remain open. A synthetic sweep found timing-dependent wake misses. See [physical voice verification](docs/stage-05/physical-voice-diagnostics.md), [audio diagnostics](docs/stage-05/audio-diagnostics.md), and [Stage 5 verification](docs/stage-05/final-verification.md).

| Resource | Starting point | Recommendation or measured evidence |
| --- | --- | --- |
| Windows | Use a supported Windows 11 x64 release for the full stack. The voice adapters require a Windows x64 process. | Windows x64 is the verified path. Ollama documents Windows 10 22H2 as its own lower bound. Arvi has no Windows 10 or ARM64 acceptance result. See [Ollama for Windows](https://docs.ollama.com/windows) and [supported .NET Windows versions](https://learn.microsoft.com/en-us/dotnet/core/install/windows-prerequisites). |
| CPU | Modern 64-bit Intel or AMD CPU, preferably AVX2-capable. The repository specifies no measured minimum core count. | Four or more cores is a planning estimate. A Core i5-12500H was measured. Voice inference uses the CPU. |
| RAM | Budget 8 GB for development experiments with the small model and a short context. This is an estimate. | 16 GB or more is recommended for concurrent Visual Studio, Ollama and voice use. The measured host had about 16 GiB installed. |
| GPU / VRAM | CPU mode is usable. A discrete GPU is optional. | A 4 GiB RTX 2050 was measured with smaller quantized models. Available VRAM, model size and context affect offload. See [hardware assessment](docs/Stage3-RuntimeSetup/hardware-assessment.md). |
| Disk | Allow at least 10 GB free for a development setup with the small model. This is a planning allowance. | Allow 20 GB or more for SDKs, caches, optional tags, staged archives and backups. The Windows Ollama installation itself can take at least 4 GB. |
| Audio | Windows recording endpoint for voice input. Working output endpoint for playback. | A headset can reduce acoustic feedback. Confirm Bluetooth exposes an input device as well as playback. |
| Internet | Required initially for the clone, SDK/runtime installers, NuGet packages, Ollama and model downloads. | Cached model inference, SQLite, microphone capture and speech processing can run with external networking disconnected and local loopback available. |

## Install the tools

The repository has no `global.json` or `Directory.Build.props`. Projects target `net10.0` or `net10.0-windows`. Install a currently serviced SDK. The .NET 10 SDK includes the desktop runtime on Windows. Use an up-to-date Visual Studio if the active SDK requires a newer VS feature band.

| Tool | Required for | Install and verify |
| --- | --- | --- |
| .NET 10 SDK x64 | Mandatory for a source build and tests. | Install the Windows x64 SDK from [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Open a new terminal and run `dotnet --version` and `dotnet --list-sdks`. |
| .NET 10 Desktop Runtime x64 | Mandatory to run a framework-dependent build or publish. Already covered on a development PC with the matching Windows SDK. | Install **.NET Desktop Runtime**, not only the general or ASP.NET runtime. `dotnet --list-runtimes` should list `Microsoft.WindowsDesktop.App 10.0.x`. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |
| Git for Windows | Required for the clone workflow. | Run the current stable x64 installer and enable command-line access. No repository minimum is pinned. Verify `git --version`. [Git download](https://git-scm.com/install/windows) |
| PowerShell | Shell for commands and repository scripts. Windows PowerShell 5.1 is sufficient for the basic workflow. | Verify `$PSVersionTable.PSVersion`. PowerShell 7 is optional. Install the Windows x64 MSI if needed and verify `pwsh --version`. [PowerShell installation](https://learn.microsoft.com/en-us/powershell/scripting/install/installing-powershell-on-windows) |
| Visual Studio 2026 | Optional IDE. Version 18.0 or later supports .NET 10 targeting. | Select **.NET desktop development** in Visual Studio Installer. Use **Help → About Microsoft Visual Studio** and verify the SDK in its terminal. [Visual Studio downloads](https://visualstudio.microsoft.com/downloads/) · [.NET and Visual Studio compatibility](https://learn.microsoft.com/en-us/dotnet/core/install/windows) |
| Ollama for Windows | Required for local replies and the complete Chat voice workflow. The shell, database and independent speech tests can run without it. | Run the Windows installer and open a fresh terminal. Verify `ollama --version` and the loopback `/api/version` response. The project has no pinned Ollama minimum. Ollama **0.40.26** is a documented tested version. [Ollama download](https://ollama.com/download/windows) |
| EF Core CLI 10.0.16 | Optional for migration inspection and development. | From the root run `dotnet tool restore` and `dotnet ef --version`. [EF CLI documentation](https://learn.microsoft.com/en-us/ef/core/cli/dotnet) |
| `tar.exe` with bzip2 support | Used for the manual model workflow. | Run `tar.exe --version`. Windows ships bsdtar on the supported setup path. A trusted archive tool with `.tar.bz2` support can also extract the downloads. |
| Microsoft Visual C++ Redistributable x64 | Conditional troubleshooting step if a loader error specifically identifies a missing VC runtime. | The inspected x64 Sherpa, ONNX Runtime and SQLite binaries in this build declare no direct VC runtime DLL imports. The repo does not require a separate redistributable installation. If needed, install the current x64 release and verify it in **Settings → Apps → Installed apps**. [Microsoft redistributable downloads](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |

SQLite, the Windows audio stack and the voice wrappers are included through .NET, Windows, and restored packages. A separate database server, CUDA SDK, Python, Whisper CLI, eSpeak program installation, and a separate Sherpa installation are unnecessary for this workflow.

If Windows blocks a repository PowerShell script, review it and run `Get-ExecutionPolicy -List`. On a machine you administer, `Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned` enables reviewed local scripts for that terminal. Follow your organization's policy on managed machines. The manual model extraction steps can be entered directly in a terminal.

## Clone, restore, build and run

Use the default branch `main`. If access to the GitHub repository is restricted, sign in through Git Credential Manager or use a repository URL granted to you. In Visual Studio, open `Arvi.AI.slnx`, set **Arvi.Desktop** as the startup project, and use **F5** or **Ctrl+F5**. Use the same Windows user when installing models and launching the app.

~~~powershell
git clone --branch main https://github.com/Sibasankar-Bisoyi/Arvi.AI.git
Set-Location Arvi.AI
git branch --show-current
dotnet --info
dotnet restore Arvi.AI.slnx
dotnet build Arvi.AI.slnx -c Debug --no-restore
dotnet build Arvi.AI.slnx -c Release --no-restore
dotnet run --project Arvi.Desktop/Arvi.Desktop.csproj -c Debug --no-build
~~~

The Debug and Release executables are under `Arvi.Desktop/bin/<configuration>/net10.0-windows/`. To start the Release executable from the root:

~~~powershell
& '.\Arvi.Desktop\bin\Release\net10.0-windows\Arvi.Desktop.exe'
~~~

For an end user, publish a framework-dependent Windows x64 folder and deliver the entire folder. The other PC needs the x64 Desktop Runtime. Build outputs do not include the user's models or profile.

~~~powershell
dotnet publish Arvi.Desktop/Arvi.Desktop.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
& '.\artifacts\publish\win-x64\Arvi.Desktop.exe'
~~~

### NuGet and native libraries

[Directory.Packages.props](Directory.Packages.props) centrally pins package versions. `dotnet restore` restores managed dependencies and runtime-specific assets. Align the process, runtime, and native DLL architecture. In a regular build, check `runtimes/win-x64/native` below the output directory. A RID-specific publish can place selected native assets beside the executable.

| Package | Purpose |
| --- | --- |
| `org.k2fsa.sherpa.onnx` 1.13.8 | Managed voice bindings and transitive runtime packs. Windows x64 uses `sherpa-onnx-c-api.dll` and `onnxruntime.dll`. |
| `NAudio.Core`, `NAudio.Wasapi` 2.3.0 | Windows capture, conversion and playback. |
| `Microsoft.EntityFrameworkCore.Sqlite` / `.Design` 10.0.16 | SQLite through EF Core and design-time migration tools. SQLite's transitive bundle supplies `e_sqlite3.dll`. |
| `CommunityToolkit.Mvvm` 8.4.2, `Microsoft.Extensions.*` 11.0.1 | View models, Generic Host, dependency injection, HTTP and logging integration. |
| `Serilog.Extensions.Hosting` 9.0.0, `Serilog.Sinks.File` 7.0.0 | Local structured logs. |
| `System.Security.Cryptography.ProtectedData` 9.0.0 | Windows user-scoped DPAPI for the enrolled speaker template. |
| `Microsoft.NET.Test.Sdk` 17.14.1, MSTest adapter/framework 3.8.3 | Test execution. |

Forward the build or publish folder as a unit. On `DllNotFoundException` or `BadImageFormatException`, check x64 process architecture, selected asset presence, and the application's **Check local voice models** output. Rebuild or republish in a fresh output directory before considering manual DLL repair. Microsoft Visual C++ runtime troubleshooting applies if the missing module is specifically a VC runtime DLL.

## Configure Ollama and local chat

The Windows installer starts a tray application and serves the API on port 11434. For local-only use, set the environment before starting the server. Quit the existing Ollama tray application first, so it does not hold the port or keep its old environment. In a dedicated PowerShell window:

~~~powershell
$env:OLLAMA_HOST = '127.0.0.1:11434'
$env:OLLAMA_NO_CLOUD = '1'
ollama serve
~~~

Use **Ctrl+C** in that window to stop the foreground server. For normal tray operation, use the tray's Quit action. To make the no-cloud setting persistent for tray launches, set `OLLAMA_NO_CLOUD=1` in the Windows **user** environment and relaunch Ollama. Ollama also documents `disable_ollama_cloud` in `~/.ollama/server.json`. [Ollama Windows startup and environment](https://docs.ollama.com/windows) · [Ollama local-only configuration](https://docs.ollama.com/faq)

In another terminal:

~~~powershell
ollama --version
Invoke-RestMethod 'http://127.0.0.1:11434/api/version'
ollama pull qwen2.5:1.5b-instruct-q4_K_M
ollama list
ollama run qwen2.5:1.5b-instruct-q4_K_M 'Reply with one short sentence about Windows.'
ollama ps
~~~

The exact default is [Qwen2.5 1.5B Instruct Q4_K_M](https://ollama.com/library/qwen2.5:1.5b-instruct-q4_K_M), about 986 MB. Optional locally evaluated tags are [qwen3:4b](https://ollama.com/library/qwen3:4b) at about 2.50 GB and [gemma3:4b](https://ollama.com/library/gemma3:4b) at about 3.35 GB. Local tags are discovered dynamically. Arvi filters out remote/cloud entries and checks for completion support where metadata is available. The evaluated Gemma model's vision capability does not add image input to Arvi. Review each tag's publisher license before distribution. See [model evaluation](docs/Stage3-RuntimeSetup/model-evaluation.md).

Use **Chat → Refresh local runtime**, select **Local model**, and press **Load**. Use **Unload** or `ollama stop qwen2.5:1.5b-instruct-q4_K_M` to free residency. On memory pressure, start with the small default, stop other loaded models, close memory-heavy applications, and use a shorter context in **Settings → AI Models → AI Models**. The default context is 2,048 tokens. Check `ollama ps` for CPU/GPU residency. GPU drivers and compatibility are managed by Ollama. For a dedicated alternate port, set `OLLAMA_HOST` in both the server and the Ollama CLI terminal and `Ollama__BaseAddress` in the Arvi launch terminal as described below.

## Install the voice models

Install these assets under the **current Windows user's** `%LOCALAPPDATA%\Arvi.AI\Models`. The desktop resolves this path via [ApplicationPathProvider](Arvi.Infrastructure/Configuration/ApplicationPathProvider.cs), independently of the executable folder, shell working directory, and test fixture variables. Chat voice requires wake, VAD and STT. Kokoro is required for spoken replies or the synthesis test. CAM++ is required only when using speaker verification. **Test speech recognition directly** requires VAD and Whisper. Text chat requires none of these bundles.

### Official bundles and sizes

Sizes below are in bytes. Full extracted sizes include publisher extras such as demo files or non-INT8 variants. The installed sizes describe the files used by Arvi. Download size identifies the pinned assets measured from local release archives.

| Model and use | Official download | Download bytes | Full extracted / required bytes | License notes |
| --- | --- | ---: | ---: | --- |
| Sherpa Zipformer Chinese/English 3M, 2025-12-20, chunk-16. Wake phrase. | [KWS archive](https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-zh-en-3M-2025-12-20.tar.bz2) · [publisher documentation](https://k2-fsa.github.io/sherpa/onnx/kws/pretrained_models/index.html) | 32,885,699 | 40,742,732 / 5,448,042 | Apache-2.0 per the [project's model license review](docs/stage-05/voice-detection-adr.md). |
| Silero VAD, Sherpa 16 kHz export. Speech boundaries. Use the pinned Sherpa release file, identified by its hash. | [silero_vad.onnx](https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx) | 643,854 | 643,854 / 643,854 | [Upstream Silero VAD](https://github.com/snakers4/silero-vad) uses MIT. Preserve the notices applicable to the Sherpa export. |
| Whisper tiny.en INT8, Sherpa English export. Offline transcription. | [tiny.en archive](https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-whisper-tiny.en.tar.bz2) | 118,071,777 | 256,603,197 / 103,627,191 | [Whisper](https://github.com/openai/whisper#license) weights and code use MIT. Sherpa uses Apache-2.0. |
| Kokoro English v0.19 INT8. Spoken replies and synthesis test. | [Kokoro archive](https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-int8-en-v0_19.tar.bz2) | 103,248,205 | 157,947,103 / 157,935,610 including pronunciation data | [Kokoro v0.19](https://huggingface.co/hexgrad/kLegacy/blob/main/v0.19/demo/HEARME.txt) and Sherpa use Apache-2.0. [eSpeak NG](https://github.com/espeak-ng/espeak-ng/blob/master/COPYING) pronunciation data has separate GPL terms. |
| 3D-Speaker CAM++ Chinese/English advanced 16 kHz ONNX. Optional speaker embedding. | [CAM++ ONNX export](https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx) · [upstream model card](https://modelscope.cn/models/iic/speech_campplus_sv_zh_en_16k-common_advanced) | 28,281,165 | 28,281,165 / 28,281,165 | [3D-Speaker](https://github.com/modelscope/3D-Speaker) is Apache-2.0. Review the specific weight release terms before redistributing. |

Keep applicable publisher notices and review the terms of the exact components you distribute. Leave the downloaded weights and extracted assets outside Git. The repository does not currently include a root license file. Confirm redistribution rights for the repository itself before repackaging it for others.

### Download, verify, extract and copy

The following PowerShell block installs all five models for a fresh user. Set `$includeTts` or `$includeSpeaker` to `$false` to skip those optional downloads. Put the app in a stopped state while installing or replacing assets. The block stages downloads in a unique temporary directory, verifies them before extraction, and refuses to overwrite existing model folders. If a folder already exists, check it in the app first. Move a damaged bundle aside after exiting Arvi, then install its replacement. Do not redirect the model paths through symlinks or junctions.

~~~powershell
$ErrorActionPreference = 'Stop'
$includeTts = $true
$includeSpeaker = $true
$local = [Environment]::GetFolderPath('LocalApplicationData')
$models = Join-Path $local 'Arvi.AI\Models'
$stage = Join-Path ([IO.Path]::GetTempPath()) ('Arvi-Models-' + [Guid]::NewGuid().ToString('N'))
$release = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$zipformer = 'sherpa-onnx-kws-zipformer-zh-en-3M-2025-12-20'
$whisper = 'sherpa-onnx-whisper-tiny.en'
$kokoro = 'kokoro-int8-en-v0_19'

$folders = @('Voice', 'SpeechRecognition')
if ($includeTts) { $folders += 'SpeechSynthesis' }
if ($includeSpeaker) { $folders += 'SpeakerVerification' }
foreach ($folder in $folders) {
    if (Test-Path -LiteralPath (Join-Path $models $folder)) {
        throw "The $folder model folder already exists. Review it before replacing it."
    }
}
New-Item -ItemType Directory -Path $stage | Out-Null

function Get-ArviAsset($tag, $name, $expected) {
    $file = Join-Path $stage $name
    Invoke-WebRequest -UseBasicParsing -Uri "$release/$tag/$name" -OutFile $file
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash -ne $expected) {
        throw "SHA-256 mismatch for $name. Use the pinned official asset."
    }
    $file
}

$wakeArchive = Get-ArviAsset 'kws-models' "$zipformer.tar.bz2" '68447F4FBC67E70EEE3A93961F36E81E98F47AEF73CE7E7CA00885C6CD3616A6'
$vadFile = Get-ArviAsset 'asr-models' 'silero_vad.onnx' '9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6'
$sttArchive = Get-ArviAsset 'asr-models' "$whisper.tar.bz2" '2BD6CF965C8BB3E068EF9FA2191387EE63A9DFA2A4E37582A8109641C20005DD'
$archives = @($wakeArchive, $sttArchive)
if ($includeTts) {
    $archives += Get-ArviAsset 'tts-models' "$kokoro.tar.bz2" 'C9F0DD393615805B0BAB050C340834D5E684E732AEC91C0E860CD30E982C08BD'
}
if ($includeSpeaker) {
    $speakerFile = Get-ArviAsset 'speaker-recongition-models' '3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx' '53CAB20BA8F2EB2F6E2D89ECC18E88EF3222169B61B4419CBC13666744A4574B'
}
foreach ($archive in $archives) {
    tar.exe -xf $archive -C $stage
    if ($LASTEXITCODE -ne 0) { throw "Could not extract $archive" }
}
foreach ($folder in $folders) {
    New-Item -ItemType Directory -Path (Join-Path $models $folder) | Out-Null
}

$wakeFiles = @(
    'encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx'
    'decoder-epoch-13-avg-2-chunk-16-left-64.onnx'
    'joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx'
    'tokens.txt'
)
foreach ($name in $wakeFiles) {
    Copy-Item -LiteralPath (Join-Path $stage "$zipformer\$name") -Destination (Join-Path $models 'Voice')
}
Copy-Item -LiteralPath $vadFile -Destination (Join-Path $models 'Voice')
foreach ($name in 'tiny.en-encoder.int8.onnx','tiny.en-decoder.int8.onnx','tiny.en-tokens.txt') {
    Copy-Item -LiteralPath (Join-Path $stage "$whisper\$name") -Destination (Join-Path $models 'SpeechRecognition')
}
if ($includeTts) {
    foreach ($name in 'model.int8.onnx','voices.bin','tokens.txt','espeak-ng-data') {
        Copy-Item -LiteralPath (Join-Path $stage "$kokoro\$name") -Destination (Join-Path $models 'SpeechSynthesis') -Recurse
    }
}
if ($includeSpeaker) {
    Copy-Item -LiteralPath $speakerFile -Destination (Join-Path $models 'SpeakerVerification\campplus.onnx')
}
Get-ChildItem -LiteralPath $models -File -Recurse |
    Where-Object FullName -NotLike '*\espeak-ng-data\*' |
    Get-FileHash -Algorithm SHA256
~~~

Alternatively, download the links in the bundle table in a browser, check the downloaded hashes against the values in the block, extract the archives, and copy the listed files into the runtime tree below. Copy the three model files and the entire `espeak-ng-data` tree from the same Kokoro bundle. The app hashes the sorted relative paths and SHA-256 hashes of the pronunciation files and pins the resulting manifest as `281C7B8A4E851A798F3B05C06B640FBE57ADFD67BE6070865E31876491086C2F`. This is a tree digest, not a hash of any individual pronunciation file. The app's two phoneme sequences for “Hey Arvi” are supplied in memory. The Zipformer release includes `en.phone` for authoring pronunciations. The desktop requires the pinned `Voice\tokens.txt` vocabulary and has no external keyword file or BPE model requirement.

[Install-LocalVoiceModels.ps1](scripts/Install-LocalVoiceModels.ps1) is a **copy-only** alternative. It expects `stage5-voice/Models/Voice`, `stage5-stt/Models/SpeechRecognition`, `stage5-tts/Models/SpeechSynthesis` and `stage5-speaker/Models/SpeakerVerification` below its `-ArtifactRoot` (default repository `artifacts`). Stage all four directories using the same file layout first. A clean clone has none of them. The script preserves existing destination folders and does not download or verify assets. In either workflow, finish in **Settings → Microphone → Check local voice models**. Model integrity is enforced before native loading, even when files were installed with the copy script. Missing optional bundles may appear in the report.

### Pinned runtime files

The following are the byte counts and SHA-256 values enforced by the adapters. Folder names are relative to `%LOCALAPPDATA%\Arvi.AI\Models`.

| Path | Bytes | SHA-256 |
| --- | ---: | --- |
| Voice/encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx | 4,599,656 | 408BBD740838C42D5BF6D1C5B80B3C88B616C7860B92D980328B5B068C76AE48 |
| Voice/decoder-epoch-13-avg-2-chunk-16-left-64.onnx | 759,829 | 63A22DD60F40FFF082AC3E09AFA507F6787DA36DF76DED2FBE145FA233E22C21 |
| Voice/joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx | 86,629 | 190D4067B4CC20B72A42A1916E69D92052000FB7051A427EBB1BC72A69207DC1 |
| Voice/tokens.txt | 1,928 | 2D3F32311F9B692B964DA3C90E830258D3E78E013CB0C992DBFB15CD5A1A71B0 |
| Voice/silero_vad.onnx | 643,854 | 9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6 |
| SpeechRecognition/tiny.en-encoder.int8.onnx | 12,937,772 | 0CE578B827C94A961AACB8FA14B02F096504B337E5C94BE37C36238CBE3E8BC6 |
| SpeechRecognition/tiny.en-decoder.int8.onnx | 89,853,865 | 06C0E6FF6348D427E51839219D1C886C18CFDF411E629E33F5E1679BFF9C1527 |
| SpeechRecognition/tiny.en-tokens.txt | 835,554 | 306CD27F03C1A714ECA7108E03D66B7DC042ABE8C258B44C199A7ED9838DD930 |
| SpeechSynthesis/model.int8.onnx | 134,186,977 | E0530C5031C03C5DC957EDFC6D72582C2246E9B4566643FF67EEB03610C11641 |
| SpeechSynthesis/voices.bin | 5,755,904 | A372C67B056EF0B695C375D39B99630D23FB07AD4C8D87AA32A19A62FCA523AD |
| SpeechSynthesis/tokens.txt | 1,078 | 4F31C71282D14AF4E926CD12462078FE9D20D00C589E63FE2750A8F56D6D7F7B |
| SpeakerVerification/campplus.onnx | 28,281,165 | 53CAB20BA8F2EB2F6E2D89ECC18E88EF3222169B61B4419CBC13666744A4574B |

## Configure Arvi and find its data

No initial `appsettings.json`, secret, connection string or environment variable is required. The desktop uses the [.NET Generic Host wiring](Arvi.Desktop/App.xaml.cs). It reads normal host configuration from the content root, ordinarily the launch working directory. Start from a predictable directory when supplying an optional `appsettings.json`. Environment variables with double underscores avoid the working-directory dependency. The repository does not ignore `appsettings.json` by default. Keep local configuration outside source control or use the environment variable example.

For example, if the Ollama server is intentionally on 11435, launch from this PowerShell session:

~~~powershell
$env:Ollama__BaseAddress = 'http://127.0.0.1:11435'
$env:Ollama__DefaultModel = 'qwen2.5:1.5b-instruct-q4_K_M'
dotnet run --project Arvi.Desktop/Arvi.Desktop.csproj -c Release --no-build
~~~

An equivalent configuration example, including optional performance overrides:

~~~json
{
  "Ollama": {
    "BaseAddress": "http://127.0.0.1:11435",
    "DefaultModel": "qwen2.5:1.5b-instruct-q4_K_M",
    "ContextLength": 2048,
    "MaxOutputTokens": 256,
    "Temperature": 0,
    "KeepAliveSeconds": 120,
    "InferenceSeconds": 300
  },
  "InferenceScheduler": {
    "Capacity": 10,
    "QueueSeconds": 120,
    "BackpressureSeconds": 10
  }
}
~~~

| Setting | How it is configured |
| --- | --- |
| Ollama endpoint and fallback model | [OllamaOptions](Arvi.AI/Ollama/OllamaOptions.cs) defaults to `http://127.0.0.1:11434` and the small Qwen model. Arvi accepts HTTP on literal `127.0.0.1` or `[::1]` with an optional port. Hostnames, paths and remote endpoints are rejected. Settings re-read through the host on restart. |
| Generation and scheduling | **Settings → AI Models** exposes per-model parameters, prompts and scheduler controls. Saved preferences can influence the effective settings after startup. A shorter context and one resident small model are useful starting points. |
| Appearance, Chat and app startup | **Settings → Appearance**, **Chat**, and **General**. Use the Settings **Save Changes** action. Theme defaults to Dark. Launch at startup and both tray settings default off. |
| Logging | **Settings → Diagnostics**. Default local file logging is Information for 30 days, with 10 MiB per file and a 60-file cap. File logging and retention changes take effect after restart. |
| Microphone | **Settings → Microphone**. App consent is off by default. Device choice and mute are persisted. A named input is kept as selected. With Windows default selected, a resolved default change can require explicitly restarting voice capture. |
| Wake and voice | **Enable wake-word testing** and **Wake-word sensitivity** are under Microphone. The defaults are Medium, five seconds for initial speech, and 800 ms end-of-command silence. **Chat → Voice assistant** has separate **Enable voice mode**, **Speak replies** and **Save voice preferences** controls. |
| Speech output and speaker verification | **Settings → Microphone**. Speech output is disabled by default, with speed 1.0× and volume 0.8 when enabled. Use **Save speech preferences**. Speaker filtering is opt-in through **Save speaker preference** and requires a matching enrolled profile. |
| Database and model roots | The application path provider fixes them below the current user's Local Application Data. EF's explicit `--database` design-time argument is for an isolated migration check, not a desktop database override. |
| Test-only configuration | The `ARVI_*` variables in [Test and verify](#test-and-verify) apply to opted-in tests. They do not configure production model paths or the desktop's Ollama endpoint. |

### Windows-user data tree

~~~text
%LOCALAPPDATA%\Arvi.AI\
├── Data\                                  (created on database initialization)
│   ├── arvi.db                             (SQLite history and preferences)
│   ├── arvi.db-wal / arvi.db-shm              (while SQLite uses WAL)
│   ├── arvi.db.maintenance                 (coordination file)
│   └── arvi.db.backup-policy.json            (when policy is saved)
├── Backups\                               (created as needed)
│   ├── arvi-<kind>-<timestamp>-<id>.db
│   └── arvi-<kind>-<timestamp>-<id>.db.json
├── Logs\                                  (created for local file logging)
│   └── arvi-s1-YYYYMMDD.log
├── Configuration\                         (legacy JSON import location, when present)
│   ├── settings.json
│   └── settings.json.bak
├── Biometrics\                            (created by enrollment)
│   └── primary.dpapi
└── Models\                                (install manually)
    ├── Voice\
    │   ├── encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx
    │   ├── decoder-epoch-13-avg-2-chunk-16-left-64.onnx
    │   ├── joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx
    │   ├── tokens.txt
    │   └── silero_vad.onnx
    ├── SpeechRecognition\
    │   ├── tiny.en-encoder.int8.onnx
    │   ├── tiny.en-decoder.int8.onnx
    │   └── tiny.en-tokens.txt
    ├── SpeechSynthesis\
    │   ├── model.int8.onnx
    │   ├── voices.bin
    │   ├── tokens.txt
    │   └── espeak-ng-data\
    └── SpeakerVerification\
        └── campplus.onnx
~~~

Recovery and restore can produce additional database journals or artifacts. Audio Diagnostics recordings live in memory. Startup and model diagnostics use the regular local logging path when logging is enabled.

## Initialize, back up, restore or reset the database

The first launch initializes `Data\arvi.db`, enables SQLite WAL, and applies built-in EF Core migrations automatically. No credentials or separate database are needed. Existing valid legacy JSON settings can be imported into SQLite. Routine setup does not need any EF commands. See the [database foundation](docs/Database.md) and [database management](docs/DatabaseManagement.md).

Open **Settings → Data & Storage** and choose **Check database integrity**. Use **Create backup** for a verified snapshot. Automatic backup defaults to every 24 hours, retaining seven successful automatic snapshots. To restore, choose **Restore selected backup** or **Select external backup**, confirm replacement, exit fully and reopen the app. Restore validates the snapshot and applies it on startup. Exit through the tray if **Close to system tray** is enabled. Close external SQLite viewers or tools holding the source files.

> [!WARNING]
> A fresh database starts without conversations, application preferences or database-managed model choices. Create a verified backup first if possible. A database backup does not include installed AI weights, app logs, or the DPAPI speaker template. Preserve the whole Data directory, including any SQLite sidecars or recovery journals.

For a deliberate blank-database test, exit every Arvi.AI process. Use a reversible rename of the Data directory, then relaunch. The old data stays beside the new directory. Restore through Data & Storage to re-import a managed backup. If reversing the rename manually, exit the app first and move the new Data directory aside too. A retained legacy `Configuration\settings.json` can seed preferences again; move that legacy directory aside separately only if default preferences are required.

~~~powershell
$arviRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Arvi.AI'
$data = Join-Path $arviRoot 'Data'
if (Test-Path -LiteralPath $data) {
    Rename-Item -LiteralPath $data -NewName ('Data.saved-' + [Guid]::NewGuid().ToString('N'))
}
~~~

Use a fresh temporary database for EF CLI checks. These commands do not target the active profile:

~~~powershell
dotnet tool restore
dotnet ef --version
$dbFolder = Join-Path ([IO.Path]::GetTempPath()) ('Arvi-Migrations-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dbFolder | Out-Null
$database = Join-Path $dbFolder 'arvi.db'
dotnet ef migrations list --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
dotnet ef database update --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
dotnet ef migrations has-pending-model-changes --project Arvi.Infrastructure --startup-project Arvi.Infrastructure --context ArviDbContext -- --database $database
~~~

## First-run walkthrough

1. **Start Arvi.AI.** Wait for database readiness. In **Settings → Data & Storage**, run **Check database integrity**. In **Settings → Appearance**, choose **Dark**, **Light**, or **System**, then select **Save Changes**.
2. **Check local chat.** Start Ollama, pull the small default model, and open **Chat**. Use **Refresh** beside the local model selector, select **Local model**, and press **Load**. Send a short prompt. Confirm the reply streams and the conversation is still visible after restarting. Use **Settings → AI Models** for saved model defaults.
3. **Verify the voice files.** Open **Settings → Microphone → Check local voice models**. Inspect the resolved folder, file readiness, and native runtime line. Install only the required bundles for your chosen features.
4. **Authorize and select input.** In Windows **Settings → Privacy & security → Microphone**, turn on **Microphone access** and **Let desktop apps access your microphone**. In Arvi, set **Allow Arvi.AI to capture audio**, turn off **Mute microphone**, and select **Input device**. Choose a named input if comparing microphones. Select **Test microphone**, speak, check **Input level** and **Voice diagnostics**, and then **Stop microphone test**.
5. **Isolate wake and transcription.** Set **Enable wake-word testing**, choose **Medium**, and select **Test wake word**. Say “Hey Arvi”, then speak a short command after the wake acknowledgement. Use **Stop wake test**. Next, select **Test speech recognition directly**, wait for the prompt to speak, say a sentence, and pause. The direct test uses VAD and Whisper without a wake phrase. Use **Stop speech recognition** to cancel.
6. **Verify playback.** Set **Enable speech output**, enter a short phrase in **Test speech**, and select **Test voice** at a comfortable volume. Use **Save speech preferences** to keep speed, volume, and enablement.
7. **Optionally enroll a speaker.** Select **Enable speaker verification testing** and **Enroll or replace profile**. Confirm consent and follow the per-sample prompts. Use **Test speaker**, then **Save speaker preference** to apply the policy. If verification is enabled but the profile or model is unavailable, resolve that first or explicitly disable the optional policy and save. Enrollment is specific to the Windows user.
8. **Start Chat voice.** In **Chat → Voice assistant**, set **Enable voice mode** and optionally **Speak replies**. Use **Save voice preferences**, then **Start listening** explicitly. Say “Hey Arvi”; wait for the acknowledgement, then ask a short question. Observe the voice state, recognized chat turn, reply, and optional playback. Try a second turn after rearm. **Cancel interaction** cancels the current turn. **Stop listening** ends the session. Restarting Arvi requires another explicit start.

### Capture a reproducible voice failure

In **Settings → Microphone → Audio Diagnostics**, select **Start recording**, then say “Hey Arvi” and a short command. Select **Stop recording** or let the 30-second cap stop capture. Compare **Play original audio** and **Play normalized audio**. Run **Test wake-word detection**, **Test VAD**, and **Test speech recognition** on the same recording. Check RMS/peak, gaps, detections, speech periods and recognized text. Replay times refer to the recorded frame sequence. The app uses the saved speaker policy when transcription requires verification. Click **Delete recording** when finished. See [the diagnostic manual test plan](docs/stage-05/audio-diagnostics.md).

## Troubleshooting

| Symptom | Verify | Action |
| --- | --- | --- |
| `NETSDK1045`, no compatible SDK, or framework missing | Run `dotnet --info`, `dotnet --list-sdks` and `dotnet --list-runtimes`. Check VS version and x64 architecture. | Install a supported .NET 10 SDK, or the x64 Desktop Runtime for an already published app. Restart the terminal or IDE. |
| Restore fails, feed blocked, or output DLL locked | Check `dotnet nuget list source` and the restore error. Check whether Arvi or a test host is running from the output folder. | Restore with access to approved package sources. Close the running app or choose a different publish/output directory. Keep all restored native assets together. |
| Ollama unavailable or address rejected | Run `Invoke-RestMethod http://127.0.0.1:11434/api/version` using your configured port. Check `Get-NetTCPConnection -LocalPort 11434 -State Listen`. | Start one loopback Ollama listener. Use the literal loopback IP in Arvi and restart after configuration changes. Quit a duplicate tray or terminal server if the port is occupied. |
| Model missing, inference stalls, or insufficient RAM/VRAM | Compare `ollama list`, `ollama ps`, and the model load error. | Pull the exact local completion tag, refresh, and reload. Use the 1.5B default, unload other models and reduce context if memory is tight. Use Ollama's supported GPU drivers if GPU acceleration is desired. |
| “The selected microphone is unavailable” | Check the device under Windows **System → Sound → Input** and Arvi **Microphone → Refresh**. | Reconnect or enable the selected device, or deliberately choose a different input. Bluetooth may show a playback endpoint without an available headset capture endpoint. Select the actual headset input and restart capture. |
| Microphone access denied or no audio arrives | Check Windows desktop microphone access, Arvi consent and mute, endpoint selection, callback bytes and produced/consumed frame counts. | Enable both permissions, unmute, choose the intended endpoint and try **Test microphone**. Close any app holding the endpoint exclusively. |
| Low input level, excessive silence, or clipping | Compare Windows input level, Arvi meter, original and normalized playback, and RMS/peak/clipping. | Check the hardware mute, input gain and microphone position. Try a known working named endpoint. Compare both recordings before attributing an amplitude change to the converter. |
| “Hey Arvi” is missed or works intermittently | Check **Wake detector**, **Inferences** and **Detections** in **Voice diagnostics**. Run the independent wake test on the recording at Medium and High. | Verify the pinned keyword models. Retest with natural speech and varied lead-in silence. Known synthetic misses clustered at 1.30–1.45 s and 2.90–3.05 s of added silence. Accent and pronunciation coverage remain unverified. See [Audio Diagnostics findings](docs/stage-05/audio-diagnostics.md). |
| “No speech detected before the timeout” or “No complete speech was captured” | Compare **Wake detections**, VAD starts and STT requests. Then run **Test VAD** and **Test speech recognition directly**. | For the baseline wait for the wake acknowledgement, speak promptly, and pause. The app uses a five-second initial command window by default. A command that overlaps wake detection can miss the VAD onset. Compare the same recording in all three replays. |
| Incorrect transcription | Play the normalized clip and compare independent VAD with Whisper replay. | Check signal level, noise, clipping and whether speech was segmented early. The installed model is English tiny.en. Evaluate pronunciation, language and accent limits with the user's own consented examples. |
| Model missing, size/hash mismatch, or native model load failure | Run **Check local voice models**. Inspect file names, sizes, hashes, x64 DLLs, and the complete Kokoro pronunciation tree. | Install the exact release into your current user's model location. Avoid nested archive directories, alternate exports, missing pronunciation files and reparse points. Keep the entire publish folder together when moving the app. |
| Synthesis slow or playback fails | Test with **Test voice** and a short sentence. Check Windows **Sound → Output**, volume, and the application status. | Select an active default multimedia output device, check **Enable speech output**, save, and avoid conflicting playback operations. Kokoro runs on CPU and can take longer than real time on the measured host. |
| Speaker verification blocks transcription | Run **Check speaker model and profile** under the current Windows user. | Restore the pinned CAM++ model, load the enrolled profile under its original account, or explicitly enroll a replacement. The policy fails closed when required assets are missing. |
| Voice session stops unexpectedly | Check **Last pipeline error**, endpoint changes, mute/access, window minimize/hide, cancellation and log timestamps. | Resolve the condition and select **Start listening** again. If microphone bytes stall, compare the meter and recorder with the selected Windows endpoint. |
| Database will not initialize or restore is pending | Open **Settings → Data & Storage**, inspect status, folder permissions, space and other processes holding SQLite files. | Close those processes, restart and check integrity. For corruption or a failed migration, keep the data and recovery artifacts together and use a verified backup. See [database management](docs/DatabaseManagement.md). |

## Test and verify

### Regular tests and package checks

The solution contains MSTest projects `tests/Arvi.AI.Tests` and `tests/Arvi.Chat.Tests`. Regular tests include deterministic voice and capture fixtures, local SQLite integration, and WPF resource and configuration checks. Run on Windows. Tests that share a local host channel may require loopback access in a restricted sandbox.

~~~powershell
dotnet restore Arvi.AI.slnx
dotnet build Arvi.AI.slnx -c Debug --no-restore
dotnet build Arvi.AI.slnx -c Release --no-restore
dotnet test Arvi.AI.slnx -c Debug --no-build --filter 'TestCategory!~Live'
dotnet test Arvi.AI.slnx -c Release --no-build --filter 'TestCategory!~Live'
dotnet test tests/Arvi.Chat.Tests/Arvi.Chat.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~DatabaseFoundationTests|FullyQualifiedName~DatabaseManagementTests'
dotnet restore Arvi.AI.slnx --force -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet list Arvi.AI.slnx package --vulnerable --include-transitive
~~~

Audit results depend on the current advisory feeds. For a live database check, use the UI's **Check database integrity**. Automated database tests use isolated profiles.

### Opt-in model tests

Model binaries, canonical WAV fixtures and prior harness artifacts are ignored or external. The normal restore does not fetch them. All the model roots below are actual fixture roots with the indicated `Models` subfolder. A test can use the actual installed Windows user profile for **LiveInstalledVoiceModels**. Supplying arbitrary WAVs can fail tests that assert exact words or positive/negative recognition. Use the originating authorized fixtures or construct equivalents that meet the assertions in [VoiceModelIntegrationTests](tests/Arvi.Chat.Tests/Voice/VoiceModelIntegrationTests.cs) and [SpeakerVerificationTests](tests/Arvi.Chat.Tests/Voice/SpeakerVerificationTests.cs). A normalized fixture is a 16 kHz mono PCM16 WAV.

| Test category | Prerequisites |
| --- | --- |
| `LiveInstalledVoiceModels` | Install all five models under the Windows-user path. Set `ARVI_INSTALLED_VOICE_LIVE=1`. |
| `LiveVoiceModels` | `ARVI_VOICE_FIXTURES` with `Models/Voice` and `phrase.wav`. The silence-offset replay also needs `ARVI_STT_FIXTURES`. Additional files tested if present are `phrase-immediate.wav`, `phrase-fast.wav`, `negative-similar.wav` and `negative-unrelated.wav`. |
| `LiveSpeechRecognition` | `ARVI_STT_FIXTURES` with `Models/SpeechRecognition` and `phrase.wav` containing the expected phrase “weather update”. With the wake fixture root set, the test also checks wake-to-segment transcription. |
| `LiveTts` | `ARVI_TTS_FIXTURES` with `Models/SpeechSynthesis`. |
| `LivePlayback` | `ARVI_PLAYBACK_LIVE=1` and an active Windows render endpoint. The tests use zero output or zero-valued samples. |
| `LiveSpeaker` | `ARVI_SPEAKER_FIXTURES` with `Models/SpeakerVerification` and `speech-0.wav` through `speech-6.wav`. Use the same consenting speaker for 0–5 and a different speaker for 6, with samples matching the timing and content requirements in the test. |
| `LiveTtsBenchmark` | `ARVI_TTS_FIXTURES` plus `ARVI_PIPER_BENCHMARK` pointing to the extracted Amy Low benchmark bundle. This is a comparison asset with independent license terms. It is not a production dependency. See [Stage 5 verification](docs/stage-05/final-verification.md). |
| `LiveOllama` | `ARVI_OLLAMA_LIVE=1`, local Qwen2.5 default cached and a dedicated loopback Ollama instance. `ARVI_OLLAMA_URL` defaults to `http://127.0.0.1:11435`. |
| `LiveVoicePipeline` | `ARVI_PIPELINE_LIVE=1`, `ARVI_VOICE_FIXTURES`, `ARVI_STT_FIXTURES`, `ARVI_TTS_FIXTURES`, dedicated Ollama on `ARVI_OLLAMA_URL`, and default WASAPI render endpoint. Input is synthetic and playback is muted. |

Examples for the implemented test categories. Set the fixture paths to your actual staged directories before running these blocks. For a dedicated Ollama server, start `ollama serve` in a separate PowerShell terminal with `$env:OLLAMA_HOST = '127.0.0.1:11435'` and `$env:OLLAMA_NO_CLOUD = '1'`. If the exact tag needs downloading, point the CLI at that same listener while online. Start the Ollama integration tests with the model **unloaded**. The CLI smoke command, Chat's **Load**, and the runtime smoke script can leave it resident. Run the tests before these checks, or stop the model and verify that it is absent from `ollama ps` on the dedicated port. Stop the dedicated server with Ctrl+C after tests.

~~~powershell
$env:ARVI_INSTALLED_VOICE_LIVE = '1'
$env:ARVI_PLAYBACK_LIVE = '1'
dotnet test tests/Arvi.Chat.Tests/Arvi.Chat.Tests.csproj -c Release --filter 'TestCategory=LiveInstalledVoiceModels|TestCategory=LivePlayback'

# Example paths for correctly staged fixture bundles
$env:ARVI_VOICE_FIXTURES = (Resolve-Path 'artifacts/stage5-voice').Path
$env:ARVI_STT_FIXTURES = (Resolve-Path 'artifacts/stage5-stt').Path
$env:ARVI_TTS_FIXTURES = (Resolve-Path 'artifacts/stage5-tts').Path
dotnet test tests/Arvi.Chat.Tests/Arvi.Chat.Tests.csproj -c Release --filter 'TestCategory=LiveVoiceModels|TestCategory=LiveSpeechRecognition|TestCategory=LiveTts'

$env:ARVI_OLLAMA_URL = 'http://127.0.0.1:11435'
$env:ARVI_OLLAMA_LIVE = '1'
$env:ARVI_PIPELINE_LIVE = '1'
$env:OLLAMA_HOST = '127.0.0.1:11435'
# If the model is loaded on this dedicated instance, unload it first.
ollama ps
# ollama stop qwen2.5:1.5b-instruct-q4_K_M
dotnet test tests/Arvi.AI.Tests/Arvi.AI.Tests.csproj -c Release --filter 'TestCategory=LiveOllama'
dotnet test tests/Arvi.Chat.Tests/Arvi.Chat.Tests.csproj -c Release --filter 'TestCategory=LiveVoicePipeline'
~~~

### Manual smoke test and offline check

Use the published x64 folder and a separate Windows user if you need a fresh profile. Start the app and follow [First-run walkthrough](#first-run-walkthrough). Verify creation and integrity of the database, Dark and Light theme changes, text replies after restart, the input meter, direct STT, speaker policy controls, playback and explicit voice stop/restart. Use the [audio diagnostics test plan](docs/stage-05/audio-diagnostics.md) for timed wake attempts, conversations and false accepts. Record physical speech, intelligibility and audibility outcomes separately from digital fixtures.

After caching packages, models and the Ollama tag, save your work and disconnect external networking locally, leaving loopback available. Do not interrupt a remote administration session to do this. Verify the local endpoint and run:

~~~powershell
.\scripts\Test-OllamaRuntime.ps1 -Port 11434 -Model qwen2.5:1.5b-instruct-q4_K_M
.\scripts\Test-OfflineInference.ps1 -Port 11434 -Model qwen2.5:1.5b-instruct-q4_K_M -ExternalNetworkDisconnected
~~~

The offline script checks that there is no default IPv4 or IPv6 route, then performs a local Ollama check. Run a normal text exchange and the independent voice tests while disconnected to cover the desktop separately. Reconnect networking afterward.

### Setup validation

On the existing Windows x64 development host, NuGet restore, Debug and Release builds, 191 regular tests in each configuration, and a framework-dependent win-x64 publish succeeded. A separate Release build used .NET SDK 10.0.405. EF Core 10.0.16 applied all three included migrations to a new temporary database and reported no pending model changes. The NuGet vulnerability audit reported no advisories from the configured sources at the time of verification.

The five download names, URLs and byte lengths were checked against official release metadata. GitHub supplied published SHA-256 values for four assets. The pinned Whisper archive hash was checked against the existing official archive. The installation block was exercised against cached official downloads in a scratch directory, verifying all twelve pinned files and all 355 pronunciation files against the tree manifest.

The local Ollama smoke script succeeded on Ollama 0.40.26. Both Ollama integration tests passed with a dedicated cloud-disabled loopback instance and the required model initially unloaded. The installed-voice-model readiness test passed on the existing Windows profile.

A clean Windows install still needs verification of the first-time installers, fresh model downloads, published-app launch under a new Windows account, and acoustic and disconnected operation. The build host and synthetic tests do not establish human wake accuracy or audible playback acceptance.

## Security and privacy

- Application inference uses loopback HTTP for Ollama. Arvi filters remote Ollama models. Run Ollama with cloud features disabled and avoid binding its server to external interfaces. Loopback HTTP is not a trust boundary against other processes running locally.
- Download models and packages from verified sources. The runtime checks voice filenames, sizes, SHA-256, and paths before native loading. Keep the user data on a local disk. Treat external backups as untrusted and restore only from known sources.
- Capture requires Windows and app consent plus an explicit action. Mute, device changes and explicit Stop control capture. Audio Diagnostics keeps up to 30 seconds in memory and clears buffers on deletion, replacement, exit from the view, minimize, or microphone preference changes. It offers no export action. Diagnostic replay does not submit a conversation. Production voice commands accepted by Chat are persisted like typed messages.
- SQLite history and backups are ordinary local files without app-level encryption. Use the Windows account's controls and disk encryption where needed. Standard deletion does not ensure forensic erasure.
- The optional speaker template is protected with current-user Windows DPAPI in `Biometrics\primary.dpapi`. It is outside SQLite backups. This does not protect against code executing as that user or prove speaker liveness. Enable only with consent.
- Review local logs before sharing them, including paths and device metadata. Diagnostics should not record raw audio, private transcripts or speaker templates. Avoid sharing database copies, OS dumps, private recordings, or long unredacted log excerpts.

## Installation checklist

- [ ] **Mandatory system dependencies** — Supported Windows x64 and .NET 10 Desktop Runtime for a framework-dependent build.
- [ ] **Development dependencies** — Git, a current .NET 10 x64 SDK, restored NuGet packages; Visual Studio and repo-local EF tools only if needed.
- [ ] **Local LLM models** — Ollama runs on loopback with cloud features disabled; the exact small Qwen tag is installed.
- [ ] **Voice AI models** — Zipformer, Silero and Whisper installed for voice input; Kokoro and CAM++ installed only for the selected optional features. All used files pass readiness.
- [ ] **Application configuration** — Confirm the endpoint, selected local model, audio input, Windows and app consent, mute, playback device, and optional speaker policy.
- [ ] **Database verification** — Initial migration succeeded, the UI integrity check completed, and the backup workflow is understood.
- [ ] **Build verification** — Debug and Release build, regression tests, and a complete folder publish if deploying to another PC.
- [ ] **Text chat verification** — Load, send, stream, stop or unload, and confirm conversation persistence.
- [ ] **Voice assistant verification** — Input meter, direct transcription, wake, VAD, audible playback, stop/rearm and the manual physical trials.
- [ ] **Offline operation verification** — With installs complete and external networking disconnected, verify local Ollama and repeat the necessary desktop checks.

A clean clone includes code and setup documentation but no tracked weights, expected speech WAV fixtures, bundled Ollama server, local database or protected template. Local artifacts and prior test harnesses are ignored. A future setup improvement would be a manifest-verified downloader that stages each optional bundle independently and an opt-in, distributable synthetic fixture pack. Keep clean-machine validation separate from in-place builds and user-profile checks.
