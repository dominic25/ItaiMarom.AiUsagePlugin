using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Providers;

namespace ItaiMarom.AiUsagePlugin.Pages;

/// <summary>Services the hub page and its sessions read from.</summary>
internal sealed record HubServices(
	UsageService Usage,
	SnapshotStore Snapshots,
	ModelCatalogueStore Models,
	ProviderStatusStore Statuses,
	ProviderRegistry Providers,
	HistoryStore History,
	TimeProvider Time);
