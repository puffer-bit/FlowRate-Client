using System;
using System.Collections.Generic;
using System.Text.Json;
using Client.Application.Ports;
using Client.Avalonia.Localization;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The cameras the browser lists, kept as capture.js last reported them: the browser lists them only asynchronously,
/// and names them only once the page may use a camera. Until then it offers one, the camera the browser chooses.
/// </summary>
internal sealed class BrowserCameraDeviceProvider : ICameraDeviceProvider
{
    public IReadOnlyList<CameraDevice> GetDevices()
    {
        var result = new List<CameraDevice>();

        try
        {
            using var document = JsonDocument.Parse(BrowserCapture.Cameras);

            foreach (var device in document.RootElement.EnumerateArray())
            {
                var id = device.GetProperty("id").GetString() ?? "";
                var name = device.GetProperty("name").GetString();

                result.Add(new CameraDevice(id, string.IsNullOrEmpty(name)
                    ? id.Length == 0 ? Strings.Get("camera.default") : Strings.Format("camera.numbered", ("number", result.Count + 1))
                    : name));
            }
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Read again with the next change
        }

        return result;
    }
}
