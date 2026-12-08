using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Frelis.SPO.Tests.Infrastructure;

internal static class TestServerRequestScopes
{
    // TestServer lets the client finish reading before disposing the automatic request scope in OnCompleted.
    // These fixtures delete their SQLite database at teardown, so the request pipeline owns and closes its scope.
    internal static IWebHostBuilder UseTestRequestScopes(this IWebHostBuilder host) =>
        host.ConfigureServices(static services => services.AddSingleton<IStartupFilter, RequestScopeFilter>());

    private sealed class RequestScopeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> configure) => app =>
        {
            var scopeFactory = app.ApplicationServices.GetRequiredService<IServiceScopeFactory>();
            app.Use(async (http, next) =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                http.RequestServices = scope.ServiceProvider;
                await next(http);
            });
            configure(app);
        };
    }
}
