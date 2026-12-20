using System.Text;
using HsmProjector.Core.Voice;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace HsmProjector.App.Audio;

/// <summary>
/// Whisper on the graphics card (Vulkan). Without a graphics card it is far too slow for live use (about 30 s per phrase
/// on a fast laptop processor), so loading fails with a clear message and the app stays on Vosk.
/// </summary>
public sealed class WhisperTranscriber : IPhraseTranscriber
{
    // Loading the model takes seconds and over 600 MB: keep it for the process lifetime. Never disposed while the app runs
    // (freeing a model something is still using is a native crash).
    private static WhisperFactory? _factory;
    private static string? _factoryKey;
    private static readonly SemaphoreSlim LoadLock = new(1, 1);

    private readonly WhisperProcessor _processor;

    private WhisperTranscriber(WhisperProcessor processor) => _processor = processor;

    public static async Task<IPhraseTranscriber> LoadAsync(string modelPath, int device, CancellationToken ct)
    {
        await LoadLock.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                var key = $"{modelPath}|{device}";
                if (_factory is null || _factoryKey != key)
                {
                    _factory = CreateFactory(modelPath, device);
                    _factoryKey = key;
                }
                var processor = _factory.CreateBuilder().WithLanguage("en").Build();
                var transcriber = new WhisperTranscriber(processor);
                await transcriber.TranscribeAsync(new byte[32000], ct);          // first run prepares the graphics card
                if (RuntimeOptions.LoadedLibrary == RuntimeLibrary.Cpu)
                {
                    await transcriber.DisposeAsync();
                    throw new InvalidOperationException("no usable graphics card was found");
                }
                return (IPhraseTranscriber)transcriber;
            }, ct);
        }
        finally { LoadLock.Release(); }
    }

    private static WhisperFactory CreateFactory(string modelPath, int device)
    {
        RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };
        if (device >= 0) return WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = true, GpuDevice = device });

        // Automatic: load once, read the device list Whisper prints, and move to the dedicated card if that isn't device 0
        // (on many laptops device 0 is the weaker graphics chip built into the processor).
        var log = new List<string>();
        WhisperFactory factory;
        using (LogProvider.AddLogger((_, m) => { if (m is not null) lock (log) log.Add(m); }))
        {
            factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = true, GpuDevice = 0 });
            using var probe = factory.CreateBuilder().WithLanguage("en").Build();   // initialises the graphics backend
        }
        int preferred;
        lock (log) preferred = VulkanDevices.PreferredIndex(log);
        if (preferred == 0) return factory;
        factory.Dispose();                                                            // nothing else is using it yet
        return WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = true, GpuDevice = preferred });
    }

    public async Task<string> TranscribeAsync(byte[] pcm16kMono, CancellationToken ct)
    {
        var samples = new float[Math.Max(pcm16kMono.Length / 2, 16000)];            // Whisper needs at least a second
        for (var i = 0; i < pcm16kMono.Length / 2; i++) samples[i] = BitConverter.ToInt16(pcm16kMono, i * 2) / 32768f;
        var text = new StringBuilder();
        await foreach (var segment in _processor.ProcessAsync(samples, ct)) text.Append(segment.Text);
        return text.ToString().Trim();
    }

    public ValueTask DisposeAsync() => _processor.DisposeAsync();
}
