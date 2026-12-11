using System.Diagnostics;
using System.Globalization;
using System.Text;
using NAudio.Wave;
using pondex.Audio;
using pondex.Input;
using pondex.Project;
using pondex.Utility;

namespace pondex.Diagnostics;

internal static class AudioSelfTest
{
    internal const float TestVolume = 0.10f;

    public static async Task<AudioSelfTestResult> RunAsync(
        AudioEngine engine,
        Func<CancellationToken, Task> verifyOutput,
        IAppLogger logger,
        CancellationToken cancellationToken)
    {
        var results = new List<AudioSelfTestItem>();
        var stopwatch = Stopwatch.StartNew();
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "pondex.SelfTest",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var wavPath = Path.Combine(tempDirectory, "self-test.wav");
            WriteSineWave(wavPath);
            var mp3Path = WriteFixture(tempDirectory, "self-test.mp3", AudioSelfTestFixtures.Mp3Base64);
            var oggPath = WriteFixture(tempDirectory, "self-test.ogg", AudioSelfTestFixtures.OggBase64);
            var opusPath = WriteFixture(tempDirectory, "self-test-opus.ogg", AudioSelfTestFixtures.OpusBase64);

            foreach (var (name, path) in new[]
            {
                ("WAV actual output", wavPath),
                ("MP3 managed decode + actual output", mp3Path),
                ("Ogg Vorbis managed decode + actual output", oggPath),
                ("Ogg Opus managed decode + actual output", opusPath)
            })
            {
                await verifyOutput(cancellationToken);
                results.Add(await TestPlaybackAsync(name, path, engine, verifyOutput, cancellationToken));
            }

            await verifyOutput(cancellationToken);
            results.Add(await TestPitchAndLoopAsync(wavPath, engine, verifyOutput, cancellationToken));
            await verifyOutput(cancellationToken);
            results.Add(await TestFadeAsync(wavPath, engine, verifyOutput, cancellationToken));
            await verifyOutput(cancellationToken);
            results.Add(await TestSilentLoopAsync(engine, cancellationToken));
            await verifyOutput(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            results.Add(TestKeyboardHook());
            results.Add(new AudioSelfTestItem(
                "Per-Monitor V2 DPI mode",
                Application.HighDpiMode == HighDpiMode.PerMonitorV2,
                $"HighDpiMode={Application.HighDpiMode}"));
        }
        finally
        {
            TryDeleteDirectory(tempDirectory, logger);
        }

        stopwatch.Stop();
        return new AudioSelfTestResult(
            DateTimeOffset.Now,
            Environment.OSVersion.VersionString,
            Environment.Is64BitProcess,
            stopwatch.Elapsed,
            results);
    }

    private static async Task<AudioSelfTestItem> TestPitchAndLoopAsync(
        string path,
        AudioEngine engine,
        Func<CancellationToken, Task> verifyOutput,
        CancellationToken cancellationToken)
    {
        const string name = "Pitch + loop start sample actual output";
        var sound = new SoundDefinition
        {
            Id = Guid.NewGuid(),
            Name = name,
            Volume = TestVolume,
            File = path,
            Pitch = 1.5f,
            Loop = new LoopSettings { Enabled = true, StartSample = 1_000 }
        };
        var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFailure(object? sender, SoundErrorEventArgs eventArgs) =>
            failure.TrySetResult(eventArgs.Exception.Message);
        engine.PlaybackFailed += OnFailure;

        try
        {
            await engine.StartPlaybackAsync(sound, path, verifyOutput, cancellationToken);
            var delay = Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken);
            var completed = await Task.WhenAny(delay, failure.Task);
            cancellationToken.ThrowIfCancellationRequested();
            if (completed == failure.Task)
            {
                return new AudioSelfTestItem(name, false, await failure.Task);
            }

            var soundSamples = engine.GetSoundSamplesRead(sound.Id);
            var success = engine.GetState(sound.Id) == pondex.Audio.PlaybackState.Playing
                && soundSamples > 29_400;
            return new AudioSelfTestItem(
                name,
                success,
                $"state={engine.GetState(sound.Id)}, soundSamplesRead={soundSamples}");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new AudioSelfTestItem(name, false, exception.Message);
        }
        finally
        {
            engine.PlaybackFailed -= OnFailure;
            engine.StopImmediately(sound.Id);
        }
    }

    private static async Task<AudioSelfTestItem> TestSilentLoopAsync(
        AudioEngine engine,
        CancellationToken cancellationToken)
    {
        const string name = "Silent loop continuous output";
        var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFailure(object? sender, SoundErrorEventArgs eventArgs) =>
            failure.TrySetResult(eventArgs.Exception.Message);
        engine.PlaybackFailed += OnFailure;

        var previousSilentLoop = engine.SilentLoopEnabled;
        try
        {
            engine.SilentLoopEnabled = true;
            var before = engine.OutputSamplesRead;
            var delay = Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            var completed = await Task.WhenAny(delay, failure.Task);
            cancellationToken.ThrowIfCancellationRequested();
            if (completed == failure.Task)
            {
                return new AudioSelfTestItem(name, false, await failure.Task);
            }

            var samples = engine.OutputSamplesRead - before;
            return new AudioSelfTestItem(
                name,
                samples > 0 && engine.GetActiveSoundIds().Count == 0,
                $"silentSamplesRead={samples}");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new AudioSelfTestItem(name, false, exception.Message);
        }
        finally
        {
            engine.PlaybackFailed -= OnFailure;
            // Emergency stop already released the output. Restoring a running
            // silent loop here could reopen a disconnected or reassigned device.
            if (!previousSilentLoop) { engine.SilentLoopEnabled = false; }
        }
    }

    private static async Task<AudioSelfTestItem> TestFadeAsync(
        string path,
        AudioEngine engine,
        Func<CancellationToken, Task> verifyOutput,
        CancellationToken cancellationToken)
    {
        const string name = "Fade In + Fade Out actual output";
        var sound = new SoundDefinition
        {
            Id = Guid.NewGuid(),
            Name = name,
            Volume = TestVolume,
            File = path,
            Loop = new LoopSettings { Enabled = true },
            FadeIn = new FadeSettings { Enabled = true, Value = 0.25f },
            FadeOut = new FadeSettings { Enabled = true, Value = 0.25f }
        };
        var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFailure(object? sender, SoundErrorEventArgs eventArgs) =>
            failure.TrySetResult(eventArgs.Exception.Message);
        engine.PlaybackFailed += OnFailure;

        var stopped = new TaskCompletionSource<PlaybackEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, SoundPlaybackEventArgs eventArgs)
        {
            if (eventArgs.SoundId == sound.Id) { stopped.TrySetResult(eventArgs.EndReason); }
        }
        engine.PlaybackEnded += OnEnded;
        var previousFade = engine.FadeOutOnStopEnabled;
        try
        {
            engine.FadeOutOnStopEnabled = true;
            await engine.StartPlaybackAsync(sound, path, verifyOutput, cancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken);
            engine.Stop(sound.Id);
            var fadingState = engine.GetState(sound.Id);
            var finished = await Task.WhenAny(stopped.Task, failure.Task).WaitAsync(TimeSpan.FromSeconds(6), cancellationToken);
            if (finished == failure.Task || failure.Task.IsCompleted)
            {
                return new AudioSelfTestItem(name, false, await failure.Task);
            }

            var finalState = engine.GetState(sound.Id);
            return new AudioSelfTestItem(
                name,
                fadingState == pondex.Audio.PlaybackState.Fading
                    && finalState == pondex.Audio.PlaybackState.Stopped && await stopped.Task == PlaybackEndReason.Stopped,
                $"afterStop={fadingState}, afterFade={finalState}");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new AudioSelfTestItem(name, false, exception.Message);
        }
        finally
        {
            engine.PlaybackEnded -= OnEnded;
            engine.FadeOutOnStopEnabled = previousFade;
            engine.PlaybackFailed -= OnFailure;
            engine.StopImmediately(sound.Id);
        }
    }

    private static async Task<AudioSelfTestItem> TestPlaybackAsync(
        string name,
        string path,
        AudioEngine engine,
        Func<CancellationToken, Task> verifyOutput,
        CancellationToken cancellationToken)
    {
        var sound = new SoundDefinition
        {
            Id = Guid.NewGuid(),
            Name = name,
            Volume = TestVolume,
            File = path
        };
        var completion = new TaskCompletionSource<AudioSelfTestItem>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, SoundPlaybackEventArgs eventArgs)
        {
            if (eventArgs.SoundId == sound.Id && eventArgs.EndReason == PlaybackEndReason.Natural)
            {
                completion.TrySetResult(new AudioSelfTestItem(name, true, "natural completion"));
            }
        }
        void OnFailure(object? sender, SoundErrorEventArgs eventArgs)
        {
            if (eventArgs.SoundId == sound.Id || eventArgs.SoundId == Guid.Empty)
            {
                completion.TrySetResult(new AudioSelfTestItem(
                    name,
                    false,
                    $"{eventArgs.Message} {eventArgs.Exception.Message}"));
            }
        }
        engine.PlaybackEnded += OnEnded;
        engine.PlaybackFailed += OnFailure;

        try
        {
            await engine.StartPlaybackAsync(sound, path, verifyOutput, cancellationToken);
            var completed = await Task.WhenAny(
                completion.Task,
                Task.Delay(TimeSpan.FromSeconds(4), cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            if (completed != completion.Task)
            {
                return new AudioSelfTestItem(
                    name,
                    false,
                    $"4秒以内に再生完了しませんでした。outputSamplesRead={engine.OutputSamplesRead}, soundSamplesRead={engine.GetSoundSamplesRead(sound.Id)}, state={engine.GetState(sound.Id)}");
            }

            return await completion.Task;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new AudioSelfTestItem(name, false, exception.Message);
        }
        finally
        {
            engine.PlaybackEnded -= OnEnded;
            engine.PlaybackFailed -= OnFailure;
            engine.StopImmediately(sound.Id);
        }
    }

    public static string SaveReport(AudioSelfTestResult result, string logDirectory) =>
        DiagnosticReport.Write(logDirectory, "audio-self-test", result.ToReport());

    private static AudioSelfTestItem TestKeyboardHook()
    {
        try
        {
            using var hook = new GlobalKeyboardHook();
            hook.Enable();
            var enabled = hook.IsEnabled;
            hook.Disable();
            return new AudioSelfTestItem(
                "Background Input keyboard hook",
                enabled && !hook.IsEnabled,
                enabled ? "enable/disable succeeded" : "hook did not become active");
        }
        catch (Exception exception)
        {
            return new AudioSelfTestItem("Background Input keyboard hook", false, exception.Message);
        }
    }

    internal static void VerifyPackagedDecoders(string directory)
    {
        Directory.CreateDirectory(directory);
        var wavPath = Path.Combine(directory, "startup.wav");
        WriteSineWave(wavPath);
        var paths = new[]
        {
            wavPath,
            WriteFixture(directory, "startup.mp3", AudioSelfTestFixtures.Mp3Base64),
            WriteFixture(directory, "startup.ogg", AudioSelfTestFixtures.OggBase64),
            WriteFixture(directory, "startup.opus", AudioSelfTestFixtures.OpusBase64)
        };
        foreach (var path in paths)
        {
            using var decoder = AudioDecoderFactory.Open(path);
            var buffer = new byte[decoder.WaveFormat.BlockAlign * 256];
            if (decoder.Read(buffer, 0, buffer.Length) == 0)
            {
                throw new InvalidDataException($"音声デコーダーがデータを返しませんでした: {Path.GetFileName(path)}");
            }
        }
    }

    private static void WriteSineWave(string path)
    {
        const int sampleRate = 44_100;
        const int sampleCount = sampleRate / 3;
        using var writer = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, 1));
        for (var index = 0; index < sampleCount; index++)
        {
            var sample = (short)(Math.Sin(2 * Math.PI * 440 * index / sampleRate) * short.MaxValue * 0.15);
            var bytes = BitConverter.GetBytes(sample);
            writer.Write(bytes, 0, bytes.Length);
        }
    }

    private static string WriteFixture(string directory, string name, string base64)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, Convert.FromBase64String(base64));
        return path;
    }

    private static void TryDeleteDirectory(string path, IAppLogger logger)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception)
        {
            logger.Warning($"動作診断の一時ファイルを削除できませんでした: {exception.Message}");
        }
    }
}

internal sealed record AudioSelfTestItem(string Name, bool Success, string Detail);

internal sealed record AudioSelfTestResult(
    DateTimeOffset Timestamp,
    string OperatingSystem,
    bool Is64BitProcess,
    TimeSpan Duration,
    IReadOnlyList<AudioSelfTestItem> Items)
{
    public bool Success => Items.All(item => item.Success);

    public string ToReport()
    {
        var builder = new StringBuilder();
        builder.AppendLine("pondex audio self-test");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Timestamp: {Timestamp:O}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"OS: {OperatingSystem}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"64-bit process: {Is64BitProcess}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Duration: {Duration}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Result: {(Success ? "PASS" : "FAIL")}");
        foreach (var item in Items)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"[{(item.Success ? "PASS" : "FAIL")}] {item.Name}: {item.Detail}");
        }

        return builder.ToString();
    }
}
