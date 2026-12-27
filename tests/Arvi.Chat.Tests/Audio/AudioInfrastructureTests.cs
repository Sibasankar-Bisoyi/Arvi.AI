using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Buffers.Binary;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services;
using Arvi.Domain.Audio;
using Arvi.Windows.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Audio;

[TestClass]
public sealed class AudioInfrastructureTests
{
    [DataTestMethod]
    [DataRow(44100)]
    [DataRow(48000)]
    public void ResamplesStereoFloatAcrossArbitraryPacketBoundaries(int rate)
    {
        var input = new byte[rate * 8];
        for (var offset = 0; offset < input.Length; offset += 8)
        {
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset), 0.75f);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset + 4), -0.25f);
        }
        var converter = new AudioFormatConverter(new(rate, 2, 32, AudioEncoding.Float));
        var frames = new List<byte[]>();
        for (var offset = 0; offset < input.Length; offset += 701)
            converter.Convert(input.AsSpan(offset, Math.Min(701, input.Length - offset)), frames.Add);

        Assert.IsTrue(frames.Count is >= 48 and <= 50);
        Assert.IsTrue(frames.All(frame => frame.Length == 640));
        Assert.AreEqual(8192, BinaryPrimitives.ReadInt16LittleEndian(frames[^1]), 5);
        Assert.AreNotSame(frames[0], frames[1]);
    }

    [TestMethod]
    public void DownsamplingAttenuatesAudioAboveTheOutputNyquistLimit()
    {
        static double Level(int frequency)
        {
            var converter = new AudioFormatConverter(new(48000, 1, 32, AudioEncoding.Float));
            var input = new byte[48000 * sizeof(float)];
            for (var index = 0; index < 48000; index++)
                BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(index * sizeof(float)),
                    (float)(0.5 * Math.Sin(2 * Math.PI * frequency * index / 48000)));
            var frames = new List<byte[]>();
            converter.Convert(input, frames.Add);
            return frames.Skip(3).SelectMany(frame => Enumerable.Range(0, 320)
                .Select(index => Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(index * 2))))).Average();
        }
        Assert.IsTrue(Level(1000) > 9000);
        Assert.IsTrue(Level(12000) < 100);
    }

    [TestMethod]
    public void IncompleteNativeSamplesAndFramesSurviveUntilReset()
    {
        var converter = new AudioFormatConverter(AudioFormat.Speech);
        var frames = new List<byte[]>();
        converter.Convert(new byte[639], frames.Add);
        Assert.IsEmpty(frames);
        converter.Convert(new byte[1], frames.Add);
        Assert.AreEqual(1, frames.Count);
        converter.Convert(new byte[639], frames.Add);
        converter.Reset();
        converter.Convert(new byte[1], frames.Add);
        Assert.AreEqual(1, frames.Count);
        Assert.ThrowsException<NotSupportedException>(() => new AudioFormatConverter(new(0, 2, 32, AudioEncoding.Float)));
        Assert.ThrowsException<NotSupportedException>(() => new AudioFormatConverter(new(48000, 2, 24, AudioEncoding.Float)));
    }

    [TestMethod]
    public async Task BufferDropsOldestReportsGapAndClearsOnCompletion()
    {
        var buffer = new BoundedAudioBuffer(2);
        buffer.Write([1], false);
        buffer.Write([2], false);
        buffer.Write([3], false);
        Assert.AreEqual(2, buffer.Count);
        Assert.AreEqual(1L, buffer.Dropped);
        await using var frames = buffer.ReadAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await frames.MoveNextAsync());
        Assert.AreEqual(1L, frames.Current.Sequence);
        Assert.IsTrue(frames.Current.Discontinuity);
        buffer.Clear();
        Assert.IsFalse(await frames.MoveNextAsync());
        Assert.AreEqual(0, buffer.Count);
    }

    [TestMethod]
    public async Task RepeatedConcurrentCaptureHonorsAccessAndDoesNotRestartOnUnmute()
    {
        var devices = new Devices();
        var inputs = new List<Input>();
        await using var service = new MicrophoneCaptureService(devices, id =>
        {
            Assert.IsNull(id);
            var input = new Input();
            inputs.Add(input);
            return input;
        });
        await service.StartAsync();
        Assert.AreEqual(AudioCaptureState.Disabled, service.Status.State);
        Assert.IsEmpty(inputs);
        await service.ConfigureAsync(new(Enabled: true));
        for (var index = 0; index < 100; index++)
        {
            await Task.WhenAll(service.StartAsync(), service.StartAsync());
            Assert.AreEqual(index + 1, inputs.Count);
            Assert.AreEqual(AudioCaptureState.Capturing, service.Status.State);
            await Task.WhenAll(service.StopAsync(), service.StopAsync());
            Assert.IsTrue(inputs[^1].Disposed);
            Assert.AreEqual(AudioCaptureState.Stopped, service.Status.State);
        }
        await service.StartAsync();
        await service.ConfigureAsync(new(Enabled: true, Muted: true));
        Assert.IsTrue(inputs[^1].Disposed);
        Assert.AreEqual(AudioCaptureState.Muted, service.Status.State);
        await service.StartAsync();
        Assert.AreEqual(101, inputs.Count);
        await service.ConfigureAsync(new(Enabled: true));
        Assert.AreEqual(AudioCaptureState.Stopped, service.Status.State);
        Assert.AreEqual(101, inputs.Count);
    }

    [TestMethod]
    public void FragmentedMonoFloatSineRetainsItsPeakAndRms()
    {
        var input = new byte[16000 * sizeof(float)];
        for (var sample = 0; sample < 16000; sample++)
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(sample * sizeof(float)),
                (float)(0.25 * Math.Sin(2 * Math.PI * 1000 * sample / 16000)));
        var converter = new AudioFormatConverter(new(16000, 1, 32, AudioEncoding.Float));
        var frames = new List<byte[]>();
        for (var offset = 0; offset < input.Length; offset += 137)
            converter.Convert(input.AsSpan(offset, Math.Min(137, input.Length - offset)), frames.Add);
        var samples = frames.SelectMany(frame => Enumerable.Range(0, 320).Select(index =>
            BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(index * 2)) / 32768d)).ToArray();
        Assert.HasCount(50, frames);
        Assert.AreEqual(0.25, samples.Max(), 0.00001);
        Assert.AreEqual(0.25 / Math.Sqrt(2), Math.Sqrt(samples.Select(sample => sample * sample).Average()), 0.00002);
    }

    [TestMethod]
    public async Task DiagnosticRecordingOwnsCaptureAndClearsBothStreams()
    {
        var input = new Input();
        await using var capture = new MicrophoneCaptureService(new Devices(), _ => input);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var finish = new CancellationTokenSource();
        await capture.ConfigureAsync(new(true));
        var work = capture.RecordAsync(finish.Token, deadline.Token);
        while (capture.Status.State != AudioCaptureState.Capturing) await Task.Delay(10, deadline.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => capture.RecordAsync(default, deadline.Token));
        await using var competing = capture.ReadFramesAsync(deadline.Token).GetAsyncEnumerator();
        Assert.IsFalse(await competing.MoveNextAsync());
        var bytes = Enumerable.Repeat((byte)42, 640).ToArray();
        input.Emit(bytes[..137]);
        input.Emit(bytes[137..]);
        while (capture.Status.Metrics?.ConsumedFrames != 1) await Task.Delay(10, deadline.Token);
        finish.Cancel();
        using var recording = await work;
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
        var original = recording.Original;
        var normalized = recording.Normalized;
        CollectionAssert.AreEqual(bytes, original.ToArray());
        CollectionAssert.AreEqual(bytes, normalized.ToArray());
        recording.Dispose();
        Assert.IsTrue(original.Span.IndexOfAnyExcept((byte)0) < 0);
        Assert.IsTrue(normalized.Span.IndexOfAnyExcept((byte)0) < 0);
    }

    [TestMethod]
    public async Task DiagnosticCaptureRespectsMuteAndDiscardsOnCancellation()
    {
        var input = new Input();
        await using var capture = new MicrophoneCaptureService(new Devices(), _ => input);
        await capture.ConfigureAsync(new(true, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => capture.RecordAsync(default, default));
        Assert.AreEqual(0, input.Starts);
        await capture.ConfigureAsync(new(true));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancel = new CancellationTokenSource();
        var work = capture.RecordAsync(default, cancel.Token);
        while (capture.Status.State != AudioCaptureState.Capturing) await Task.Delay(10, deadline.Token);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => work);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
        Assert.IsTrue(input.Disposed);
    }

    [TestMethod]
    public async Task SessionCopiesNativeBufferAndEndsOldReaderOnStop()
    {
        var devices = new Devices();
        var inputs = new List<Input>();
        await using var service = new MicrophoneCaptureService(devices, id =>
        {
            Assert.AreEqual("saved", id);
            var input = new Input();
            inputs.Add(input);
            return input;
        });
        await service.ConfigureAsync(new(true, EndpointId: "saved"));
        await service.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var reader = service.ReadFramesAsync(timeout.Token).GetAsyncEnumerator();
        var native = Enumerable.Repeat((byte)0x40, 640).ToArray();
        inputs[^1].Emit(native);
        Array.Clear(native);
        Assert.IsTrue(await reader.MoveNextAsync());
        Assert.AreEqual(0x40, reader.Current.Pcm.Span[0]);
        var metrics = service.Status.Metrics!;
        Assert.AreEqual(AudioFormat.Speech, metrics.NativeFormat);
        Assert.AreEqual(1L, metrics.DataCallbacks);
        Assert.AreEqual(640L, metrics.InputBytes);
        Assert.AreEqual(1L, metrics.ProducedFrames);
        Assert.AreEqual(1L, metrics.ConsumedFrames);
        Assert.AreEqual(0L, metrics.SilentFrames);
        Assert.AreEqual(0.501953125, metrics.SessionRms, 1e-9);
        await service.StopAsync();
        Assert.AreEqual(metrics.SessionPeak, service.Status.Metrics!.SessionPeak);
        Assert.AreEqual(0d, service.Status.Peak);
        await service.StartAsync();
        Assert.IsFalse(await reader.MoveNextAsync());
        Assert.AreEqual(0, service.Status.BufferedFrames);
        Assert.AreEqual(0L, service.Status.Metrics!.InputBytes);
    }

    [TestMethod]
    public async Task BlockedReadersCancelAndRearmAcrossOneHundredCaptureSessions()
    {
        var inputs = new List<Input>();
        var logger = new CaptureLogger();
        await using var capture = new MicrophoneCaptureService(new Devices(), _ =>
        {
            var input = new Input();
            inputs.Add(input);
            return input;
        }, logger);
        await capture.ConfigureAsync(new(true));
        var deadline = TimeSpan.FromSeconds(5);
        for (var index = 0; index < 100; index++)
        {
            using var parent = new CancellationTokenSource();
            using var readerLifetime = new CancellationTokenSource();
            await capture.StartAsync(parent.Token).WaitAsync(deadline);
            Assert.AreEqual(AudioCaptureState.Capturing, capture.Status.State);
            await using var reader = capture.ReadFramesAsync(readerLifetime.Token).GetAsyncEnumerator();
            var waiting = reader.MoveNextAsync().AsTask();
            Assert.IsFalse(waiting.IsCompleted);
            switch (index % 3)
            {
                case 0:
                    readerLifetime.Cancel();
                    Assert.IsFalse(await waiting.WaitAsync(deadline));
                    Assert.IsTrue(readerLifetime.IsCancellationRequested);
                    Assert.AreEqual(AudioCaptureState.Capturing, capture.Status.State);
                    await using (var replacement = capture.ReadFramesAsync().GetAsyncEnumerator())
                    {
                        var reading = replacement.MoveNextAsync().AsTask();
                        inputs[^1].Emit(new byte[640]);
                        Assert.IsTrue(await reading.WaitAsync(deadline));
                    }
                    break;
                case 1:
                    await capture.StopAsync().WaitAsync(deadline);
                    Assert.IsFalse(await waiting.WaitAsync(deadline));
                    break;
                case 2:
                    parent.Cancel();
                    Assert.IsFalse(await waiting.WaitAsync(deadline));
                    break;
            }
            await capture.StopAsync().WaitAsync(deadline);
            Assert.IsTrue(inputs[^1].Disposed);
        }
        Assert.AreEqual(100, inputs.Count);
        Assert.IsTrue(inputs.All(input => input.Starts == 1 && input.Disposed));
        Assert.AreEqual(100, logger.Events.Count(id => id == 191));
        Assert.AreEqual(100, logger.Events.Count(id => id == 193));
        Assert.IsTrue(logger.Events.Contains(194));
        Assert.IsTrue(logger.Events.Contains(195));
    }

    [TestMethod]
    public async Task NativeCaptureFailureIsVisibleWhenTheReaderCompletes()
    {
        var input = new Input();
        await using var capture = new MicrophoneCaptureService(new Devices(), _ => input);
        await capture.ConfigureAsync(new(true));
        await capture.StartAsync();
        await using var reader = capture.ReadFramesAsync().GetAsyncEnumerator();
        var waiting = reader.MoveNextAsync().AsTask();
        input.End(new OperationCanceledException("Unexpected native cancellation"));
        Assert.IsFalse(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(AudioCaptureState.Faulted, capture.Status.State);
        Assert.IsTrue(input.Disposed);
    }

    [TestMethod]
    public async Task StaleEndpointCheckCannotCancelReplacementAndShutdownEndsItsReader()
    {
        var devices = new Devices();
        var inputs = new List<Input>();
        await using var capture = new MicrophoneCaptureService(devices, _ =>
        {
            var input = new Input();
            inputs.Add(input);
            return input;
        });
        await capture.ConfigureAsync(new(true, EndpointId: "saved"));
        await capture.StartAsync();
        var staleCheck = new TaskCompletionSource<IReadOnlyList<AudioDevice>>(TaskCreationOptions.RunContinuationsAsynchronously);
        devices.Inventory = staleCheck.Task;
        devices.Update();
        await capture.StopAsync();
        await capture.StartAsync();
        devices.Inventory = null;
        staleCheck.SetResult([]);
        devices.Update(new AudioDevice("saved", "Microphone", true, false), new AudioDevice("other", "Other", true, true));
        await using var reader = capture.ReadFramesAsync().GetAsyncEnumerator();
        var reading = reader.MoveNextAsync().AsTask();
        inputs[^1].Emit(new byte[640]);
        Assert.IsTrue(await reading.WaitAsync(TimeSpan.FromSeconds(5)));
        var waiting = reader.MoveNextAsync().AsTask();
        await capture.DisposeAsync();
        Assert.IsFalse(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(inputs.All(input => input.Disposed));
    }

    [TestMethod]
    public async Task DeviceLossDefaultChangesCancellationAndPermissionDenialAreSafe()
    {
        var devices = new Devices();
        var source = new Input();
        await using var capture = new MicrophoneCaptureService(devices, _ => source);
        await capture.ConfigureAsync(new(true));
        using var cancellation = new CancellationTokenSource();
        await capture.StartAsync(cancellation.Token);
        cancellation.Cancel();
        await WaitForAsync(() => capture.Status.State == AudioCaptureState.Stopped);
        Assert.IsTrue(source.Disposed);

        source = new Input();
        await capture.StartAsync();
        devices.Update(new AudioDevice("new", "New default", true, true));
        await WaitForAsync(() => capture.Status.State == AudioCaptureState.DeviceUnavailable);
        Assert.IsTrue(source.Disposed);
        Assert.AreEqual(1, source.Starts);
        Assert.AreEqual("new", (await devices.ListAsync()).Single().Id);

        await using var denied = new MicrophoneCaptureService(devices, _ => throw new UnauthorizedAccessException("private identifier"));
        await denied.ConfigureAsync(new(true));
        await denied.StartAsync();
        Assert.AreEqual(AudioCaptureState.Faulted, denied.Status.State);
        StringAssert.Contains(denied.Status.Error, "privacy settings");
        Assert.IsFalse(denied.Status.Error!.Contains("private identifier"));
    }

    [TestMethod]
    public async Task MutingDuringDeviceOpenPreventsTheNativeSessionFromStarting()
    {
        var source = new Input();
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        await using var capture = new MicrophoneCaptureService(new Devices(), _ =>
        {
            opening.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return source;
        });
        await capture.ConfigureAsync(new(true));
        var starting = capture.StartAsync();
        await opening.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var muting = capture.ConfigureAsync(new(true, true));
        try { await WaitForAsync(() => capture.Status.State == AudioCaptureState.Stopping); }
        finally { release.Set(); }
        await Task.WhenAll(starting, muting).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(AudioCaptureState.Muted, capture.Status.State);
        Assert.AreEqual(0, source.Starts);
        Assert.IsTrue(source.Disposed);
    }

    [TestMethod]
    public async Task MicrophonePreferencesPersistAndMalformedValuesFailClosed()
    {
        var repository = new Settings();
        var store = new MicrophonePreferenceStore(repository);
        Assert.AreEqual(new MicrophonePreferences(), await store.LoadAsync());
        var preferences = new MicrophonePreferences(true, true, "endpoint-id");
        await store.SaveAsync(preferences);
        Assert.AreEqual(preferences, await new MicrophonePreferenceStore(repository).LoadAsync());
        repository.Value = """{"Enabled":true,"EndpointId":" bad\nendpoint "}""";
        Assert.AreEqual(new MicrophonePreferences(), await store.LoadAsync());
        repository.Value = "{broken";
        Assert.AreEqual(new MicrophonePreferences(), await store.LoadAsync());
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => store.SaveAsync(new(true, EndpointId: new string('x', 513))));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }

    private sealed class Devices : IAudioDeviceService
    {
        private AudioDevice[] _devices = [new("saved", "Microphone", true, true)];
        public Task<IReadOnlyList<AudioDevice>>? Inventory { get; set; }
        public event EventHandler? DevicesChanged;
        public Task<IReadOnlyList<AudioDevice>> ListAsync(CancellationToken token = default) =>
            Inventory ?? Task.FromResult<IReadOnlyList<AudioDevice>>(_devices);
        public void Update(params AudioDevice[] devices)
        {
            _devices = devices;
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class Input : IAudioInput
    {
        public string EndpointId => "saved";
        public AudioFormat Format => AudioFormat.Speech;
        public bool Disposed { get; private set; }
        public int Starts { get; private set; }
        public event Action<byte[], int>? Data;
        public event Action<Exception?>? Ended;
        public void End(Exception error) => Ended?.Invoke(error);
        public void Emit(byte[] buffer) => Data?.Invoke(buffer, buffer.Length);
        public void Start() => Starts++;
        public void Dispose() => Disposed = true;
    }

    private sealed class CaptureLogger : ILogger<MicrophoneCaptureService>
    {
        public ConcurrentBag<int> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Events.Add(id.Id);
    }

    private sealed class Settings : IUserSettingsRepository
    {
        public string? Value { get; set; }
        public Task<string?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Value);
        public Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken token = default) => throw new NotSupportedException();
        public Task UpsertAsync(IReadOnlyDictionary<string, string> values, CancellationToken token = default)
        {
            Value = values.Single().Value;
            return Task.CompletedTask;
        }
        public Task<bool> RemoveAsync(string key, CancellationToken token = default) => throw new NotSupportedException();
    }
}
