using System.Runtime.InteropServices;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;

namespace Arvi.AI.Voice;

public sealed class VoiceModelDiagnostics(IApplicationPaths paths, ITextToSpeechService synthesis)
{
    public async Task<IReadOnlyList<string>> CheckAsync(CancellationToken token)
    {
        var results = await Task.Run(() => Inspect(token), token).ConfigureAwait(false);
        if (results.TtsIndex >= 0 && !await synthesis.CheckAsync(token).ConfigureAwait(false))
            results.Lines[results.TtsIndex] += " Pronunciation data is missing or invalid. Restore the complete espeak-ng-data tree.";
        return results.Lines;
    }

    private (List<string> Lines, int TtsIndex) Inspect(CancellationToken token)
    {
        var lines = new List<string>();
        if (!Path.IsPathFullyQualified(paths.DataDirectory))
            return (["Windows Local Application Data is unavailable."], -1);

        var root = Path.Combine(paths.DataDirectory, "Models");
        lines.Add($"Install verified model files under {root}.");
        var supported = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
        var runtime = false;
        if (supported && NativeLibrary.TryLoad("sherpa-onnx-c-api", typeof(SherpaOnnx.OfflineRecognizer).Assembly,
                null, out var handle))
        {
            runtime = true;
            NativeLibrary.Free(handle);
        }
        lines.Add(runtime ? "Sherpa-ONNX native library loadable. Models initialize on demand." :
            "Sherpa-ONNX runtime unavailable. Build and launch the Windows x64 desktop app with its runtime files.");
        var ttsIndex = -1;
        foreach (var (name, folder, assets) in new[]
        {
            ("Hey Arvi Zipformer", "Voice", SherpaVoiceDetectionModels.WakeAssets),
            ("Silero VAD", "Voice", SherpaVoiceDetectionModels.VadAssets),
            ("Whisper tiny.en INT8", "SpeechRecognition", SherpaSpeechToTextService.Assets),
            ("Kokoro English INT8", "SpeechSynthesis", SherpaTextToSpeechService.Assets),
            ("CAM++ speaker verification", "SpeakerVerification", SherpaSpeakerEmbeddingExtractor.Assets)
        })
        {
            token.ThrowIfCancellationRequested();
            var issues = new List<string>();
            foreach (var asset in assets)
            {
                try { using var verified = SherpaVoiceDetectionModels.Verify(paths, folder, [asset], token); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                { issues.Add($"missing {asset.Name}"); }
                catch (InvalidDataException) { issues.Add($"integrity or path check failed for {asset.Name}"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                { issues.Add($"cannot validate {asset.Name}"); }
            }
            if (issues.Count == 0 && folder == "SpeechSynthesis") ttsIndex = lines.Count;
            lines.Add($"{name} ({folder}) — " + (issues.Count == 0
                ? "Pinned model files verified." : string.Join(", ", issues) + ". Restore the official model files."));
        }
        return (lines, ttsIndex);
    }
}
