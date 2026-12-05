using Client.Application.Chat;
using Client.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Client.Images;

public static class DependencyInjection
{
    /// <summary>
    /// Lets a host send images as the desktop client does: registers <see cref="SkiaImagePreparer"/>, which
    /// compresses an image and takes its metadata out, <see cref="SkiaImagePreviewer"/> and the
    /// <see cref="IChatMediaUploader"/> that puts an image and its reduced copy on the server. Ones of the host's
    /// own, registered before, are kept. Avatars: <see cref="SkiaAvatars"/>.
    /// </summary>
    public static IServiceCollection AddFlowRateImages(this IServiceCollection services)
    {
        services.TryAddSingleton<IImagePreparer, SkiaImagePreparer>();
        services.TryAddSingleton<IImagePreviewer, SkiaImagePreviewer>();
        services.TryAddSingleton<IChatMediaUploader, ChatMediaUploader>();
        return services;
    }
}
