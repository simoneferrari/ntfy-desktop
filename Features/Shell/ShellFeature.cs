using Microsoft.Extensions.DependencyInjection;

namespace NtfyDesktop.Features.Shell;

public static class ShellFeature
{
    extension(IServiceCollection services)
    {
        public void AddShell()
        {
            // MainWindow is transient: closing/minimizing destroys it so the whole GUI
            // tree is released while the app sits in the tray, and the next show builds a
            // fresh one. Its top-level VMs stay singletons so feed state, search/filter
            // values, and the current topic survive the rebuild.

            // Pages are transient — each navigation gets a fresh instance, but the
            // VM injected into them is a singleton so state persists across navigations.

            services.AddTransient<MainWindow>();
            services.AddSingleton<MainWindowViewModel>();
        }
        
    }
}