using System.IO;
using PesaControl.Core.Services;
using PesaControl.Data.Data;

namespace PesaControl.UI.Services;

public enum PhotoStage { Entry, Exit }

/// <summary>Resultado de fotografiar una etapa: las rutas relativas guardadas y un texto por cada fuente que falló.</summary>
public sealed record PhotoCaptureResult(IReadOnlyList<string> SavedPaths, IReadOnlyList<string> Errors, int SourceCount);

/// <summary>
/// Toma las fotos de una etapa del pesaje con todas las fuentes disponibles a la vez: la cámara individual
/// (si está transmitiendo) y los canales elegidos del DVR (si está conectado). Cada fuente tiene su propio
/// tiempo límite, de modo que una cámara colgada no impide guardar las demás.
/// </summary>
public sealed class PhotoCaptureService
{
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(5);

    private readonly ICameraService? _camera;
    private readonly IDvrService? _dvr;

    public PhotoCaptureService(ICameraService? camera, IDvrService? dvr)
    {
        _camera = camera;
        _dvr = dvr;
    }

    public async Task<PhotoCaptureResult> CaptureAsync(string ticketNumber, DateTime when, PhotoStage stage)
    {
        var stageLabel = stage == PhotoStage.Exit ? "exit" : "entry";
        var sources = new List<(string Label, string Name, Func<Task<byte[]>> Capture)>();

        if (_camera is { IsPreviewRunning: true } camera)
            sources.Add(("cam", $"Cámara {camera.Name}".Trim(), () => Task.Run(() => camera.CaptureStillAsync())));

        if (_dvr is { IsConnected: true } dvr)
        {
            var maxChannels = dvr.CurrentConfig?.MaxChannels ?? 4;
            foreach (var channel in PhotoStorage.DvrChannels.Where(c => c <= maxChannels))
                sources.Add(($"ch{channel}", $"DVR canal {channel}", () => dvr.CaptureSnapshotAsync(channel)));
        }

        var outcomes = await Task.WhenAll(sources.Select(source => CaptureOneAsync(source.Label, source.Name, source.Capture)));

        return new PhotoCaptureResult(
            outcomes.Where(o => o.Path is not null).Select(o => o.Path!).ToList(),
            outcomes.Where(o => o.Error is not null).Select(o => o.Error!).ToList(),
            sources.Count);

        async Task<(string? Path, string? Error)> CaptureOneAsync(string label, string name, Func<Task<byte[]>> capture)
        {
            try
            {
                var jpeg = await capture().WaitAsync(SourceTimeout);
                if (jpeg is not { Length: > 0 })
                    return (null, $"{name}: la imagen llegó vacía");

                var relative = PhotoStorage.BuildRelativePath(when, ticketNumber, $"{stageLabel}-{label}");
                await PhotoStorage.SaveAsync(relative, jpeg);
                return (relative, null);
            }
            catch (TimeoutException)
            {
                return (null, $"{name}: no respondió en {SourceTimeout.TotalSeconds:0} s");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (null, $"{name}: no se pudo guardar en {PhotoStorage.Root} ({ex.Message})");
            }
            catch (Exception ex)
            {
                return (null, $"{name}: {ex.Message}");
            }
        }
    }
}
