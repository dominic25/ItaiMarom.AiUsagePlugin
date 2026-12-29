using ItaiMarom.AiUsagePlugin.Events;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Variables;
using MacroDeck.Plugin.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace ItaiMarom.AiUsagePlugin;

/// <summary>Wires the integration and its singleton services into the plugin host.</summary>
internal static class Composition
{
	public static PluginHostBuilder Register(PluginHostBuilder builder)
	{
		builder.Services.AddHttpClient(HttpClientNames.Provider, client =>
		{
			// Timeouts are per request inside ProviderHttp, so a slow model list does not inherit a
			// client-wide timeout. Redirects are never followed: credentials must not travel to another host.
			client.Timeout = Timeout.InfiniteTimeSpan;
		}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
		{
			AllowAutoRedirect = false,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5)
		});

		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton<SnapshotStore>();
		builder.Services.AddSingleton<ModelCatalogueStore>();
		builder.Services.AddSingleton<ProviderStatusStore>();
		builder.Services.AddSingleton<HistoryStore>();
		builder.Services.AddSingleton(services => ProviderRegistry.CreateDefault(
			services.GetRequiredService<IHttpClientFactory>(),
			services.GetRequiredService<TimeProvider>()));
		builder.Services.AddSingleton(services => new UsageService(
			services.GetRequiredService<ProviderRegistry>(),
			services.GetRequiredService<SnapshotStore>(),
			services.GetRequiredService<ModelCatalogueStore>(),
			services.GetRequiredService<HistoryStore>(),
			services.GetRequiredService<ILogger>(),
			services.GetRequiredService<TimeProvider>()));
		builder.Services.AddSingleton(services => new ProviderStatusService(
			services.GetRequiredService<ProviderStatusStore>(),
			services.GetRequiredService<IHttpClientFactory>(),
			services.GetRequiredService<TimeProvider>(),
			services.GetRequiredService<ILogger>(),
			services.GetRequiredService<ProviderRegistry>()));
		builder.Services.AddSingleton(services => new UsageVariableProvider(
			services.GetRequiredService<UsageService>(),
			services.GetRequiredService<SnapshotStore>(),
			services.GetRequiredService<ProviderRegistry>(),
			services.GetRequiredService<TimeProvider>()));
		builder.Services.AddSingleton(services => new UsageEventEvaluator(
			services.GetRequiredService<SnapshotStore>(),
			services.GetRequiredService<ProviderStatusStore>(),
			services.GetRequiredService<ILogger>(),
			services.GetRequiredService<TimeProvider>(),
			connectionId =>
			{
				var usage = services.GetRequiredService<UsageService>();
				var connection = usage.Connections.FirstOrDefault(item => item.Id == connectionId);
				return connection is null ? null : usage.IntervalOf(connection);
			}));

		return builder.RegisterIntegration(services => new PluginIntegration(
			services.GetRequiredService<ProviderRegistry>(),
			services.GetRequiredService<SnapshotStore>(),
			services.GetRequiredService<ModelCatalogueStore>(),
			services.GetRequiredService<ProviderStatusStore>(),
			services.GetRequiredService<UsageService>(),
			services.GetRequiredService<ProviderStatusService>(),
			services.GetRequiredService<HistoryStore>(),
			services.GetRequiredService<UsageVariableProvider>(),
			services.GetRequiredService<UsageEventEvaluator>(),
			services.GetRequiredService<IHttpClientFactory>(),
			services.GetRequiredService<TimeProvider>(),
			services.GetRequiredService<ILogger>()));
	}
}
