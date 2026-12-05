using Client.Application.Chat;
using Client.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Client.Images;

public static class DependencyInjection
{
    /// <summary>
    /// Lets a host send images: registers <see cref="SkiaImagePreviewer"/> and the <see cref="IChatMediaUploader"/>
    /// that puts an image and its reduced copy on the server. A previewer or an uploader of the host's own,
    /// registered before, is kept.
    /// </summary>
    public static IServiceCollection AddFlowRateImages(this IServiceCollection services)
    {
        services.TryAddSingleton<IImagePreviewer, SkiaImagePreviewer>();
        services.TryAddSingleton<IChatMediaUploader, ChatMediaUploader>();
        return services;
    }
}
