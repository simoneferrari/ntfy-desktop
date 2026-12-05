using Microsoft.Extensions.DependencyInjection;

namespace NtfyDesktop.Features.Compose;

public static class ComposeFeature
{
    extension(IServiceCollection services)
    {
        public void AddCompose()
        {
            services.AddSingleton<PublishClient>();
            services.AddTransient<ComposeWindow>();
        }
    }
}
