using System.Buffers.Binary;
using System.Diagnostics;
using Arvi.Application.Abstractions.Audio;
using Arvi.Domain.Audio;

namespace Arvi.Application.Services.Voice;

public sealed class SpeakerVerificationService(ISpeakerEmbeddingExtractor model, IVoiceProfileStore profiles) : ISpeakerVerificationService
{
    public const string EnabledSettingKey = "audio.speaker-verification.enabled";
    public const int EnrollmentSamples = 5;
    public const double TestThreshold = 0.65;

    public static async Task<(bool Verify, string? Error)> LoadPolicyAsync(
        Arvi.Application.Interfaces.IUserSettingsRepository settings, ISpeakerVerificationService speaker,
        CancellationToken token)
    {
        var enabled = await settings.GetAsync(EnabledSettingKey, token).ConfigureAwait(false);
        if (enabled is not (null or "true" or "false"))
            return (false, "Speaker verification preferences are invalid. Save them again in Settings.");
        if (enabled != "true") return (false, null);
        if (!await speaker.CheckModelAsync(token).ConfigureAwait(false) ||
            !await speaker.HasProfileAsync(token).ConfigureAwait(false))
            return (true, "Speaker verification requires a compatible local model and voice profile.");
        return (true, null);
    }
    private int _busy;

    public Task<bool> CheckModelAsync(CancellationToken token) => model.CheckAsync(token);

    public async Task<bool> HasProfileAsync(CancellationToken token)
    {
        var vector = await profiles.LoadAsync(model.ModelIdentity, model.Dimension, token).ConfigureAwait(false);
        if (vector is null) return false;
        try { Normalize(vector, model.Dimension); return true; }
        finally { Array.Clear(vector); }
    }

    public async Task EnrollAsync(Func<int, CancellationToken, Task<SpeechSegment>> capture, bool replace, CancellationToken token)
    {
        Enter();
        var samples = new List<float[]>(EnrollmentSamples);
        var mean = new float[model.Dimension];
        try
        {
            if (!await model.CheckAsync(token).ConfigureAwait(false))
                throw new InvalidOperationException("The local speaker model is unavailable.");
            for (var index = 1; index <= EnrollmentSamples; index++)
            {
                token.ThrowIfCancellationRequested();
                var audio = await capture(index, token).ConfigureAwait(false);
                if (!IsUsable(audio, minimumBytes: 96000, maximumBytes: 160000))
                    throw new ArgumentException("Speak for 3–5 seconds without clipping, then retry enrollment.");
                var current = await model.ExtractAsync(audio, token).ConfigureAwait(false);
                samples.Add(current);
                Normalize(current, model.Dimension);
                for (var j = 0; j < samples.Count - 1; j++)
                    if (Cosine(samples[j], current) < TestThreshold)
                        throw new InvalidOperationException("Enrollment samples were inconsistent. Retry in a quiet room.");
                for (var j = 0; j < mean.Length; j++) mean[j] += current[j];
            }
            Normalize(mean, model.Dimension);
            token.ThrowIfCancellationRequested();
            await profiles.SaveAsync(model.ModelIdentity, mean, replace, token).ConfigureAwait(false);
        }
        finally
        {
            foreach (var sample in samples) Array.Clear(sample);
            Array.Clear(mean);
            Volatile.Write(ref _busy, 0);
        }
    }

    public async Task<SpeakerResult> VerifyAsync(SpeechSegment segment, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        SpeakerResult Result(SpeakerDecision decision, double? score = null) =>
            new(decision, score, TestThreshold, timer.Elapsed);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return Result(SpeakerDecision.Faulted);
        float[]? profile = null;
        float[]? current = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsUsable(segment, 64000, 320000)) return Result(SpeakerDecision.InsufficientSpeech);
            profile = await profiles.LoadAsync(model.ModelIdentity, model.Dimension, token).ConfigureAwait(false);
            if (profile is null) return Result(SpeakerDecision.ProfileUnavailable);
            Normalize(profile, model.Dimension);
            if (!await model.CheckAsync(token).ConfigureAwait(false)) return Result(SpeakerDecision.ModelUnavailable);
            current = await model.ExtractAsync(segment, token).ConfigureAwait(false);
            Normalize(current, model.Dimension);
            var score = Cosine(profile, current);
            token.ThrowIfCancellationRequested();
            return Result(score >= TestThreshold ? SpeakerDecision.Matched : SpeakerDecision.NotMatched, score);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return Result(SpeakerDecision.Cancelled); }
        catch (Exception) { return Result(SpeakerDecision.Faulted); }
        finally
        {
            if (profile is not null) Array.Clear(profile);
            if (current is not null) Array.Clear(current);
            Volatile.Write(ref _busy, 0);
        }
    }

    public async Task DeleteAsync(CancellationToken token)
    {
        Enter();
        try { await profiles.DeleteAsync(token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private void Enter()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("A speaker operation is already active.");
    }

    public static bool IsUsable(SpeechSegment segment, int minimumBytes, int maximumBytes)
    {
        var pcm = segment.Pcm.Span;
        if (pcm.Length < minimumBytes || pcm.Length > maximumBytes || pcm.Length % 2 != 0) return false;
        long energy = 0;
        var clipped = 0;
        for (var i = 0; i < pcm.Length; i += 2)
        {
            var sample = (int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]);
            energy += sample * sample;
            if (Math.Abs(sample) >= 32760) clipped++;
        }
        return clipped < pcm.Length / 200 && energy / (pcm.Length / 2) >= 10000;
    }

    public static void Normalize(float[] vector, int dimension)
    {
        if (vector.Length != dimension || vector.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("Invalid speaker vector.");
        var length = Math.Sqrt(vector.Sum(value => (double)value * value));
        if (length <= 1e-12) throw new InvalidDataException("Empty speaker vector.");
        for (var i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / length);
    }

    private static double Cosine(float[] left, float[] right)
    {
        double dot = 0;
        for (var i = 0; i < left.Length; i++) dot += (double)left[i] * right[i];
        return Math.Clamp(dot, -1, 1);
    }
}
