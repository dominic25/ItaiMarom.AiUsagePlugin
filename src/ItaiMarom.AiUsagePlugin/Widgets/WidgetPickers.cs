using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Config.Options;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Runtime;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>Connection and metric pickers shared by the widget configuration views.</summary>
internal static class WidgetPickers
{
	public const string NoneLabelKey = "None";

	public static UiDynamicChoiceInput Connection(
		string key,
		LocalizedText label,
		LocalizedText description,
		UiState<string> connection,
		IReadOnlyList<ProviderConnection> connections,
		Action onChanged,
		LocalizedText? emptyDescription = null)
	{
		var options = new UiOptionsState(UiOptionSource.From((query, _) =>
			Task.FromResult<IReadOnlyList<UiOption>>(Filter(ConnectionOptions(connections), query.Filter))));
		options.Reload();

		var picker = new UiDynamicChoiceInput
		{
			Key = key,
			Label = label,
			Description = description,
			Searchable = UiValue.Of(true),
			OptionsState = options,
			Binding = Bind.Custom(
				() => connection.Value,
				value =>
				{
					connection.Value = value ?? string.Empty;
					options.Reload();
					onChanged();
				})
		};

		return connections.Count == 0 && emptyDescription is { } empty
			? picker with { Description = empty }
			: picker;
	}

	public static UiDynamicChoiceInput Metric(
		string key,
		LocalizedText label,
		LocalizedText description,
		UiState<string> connection,
		UiState<string> metric,
		IReadOnlyList<ProviderConnection> connections,
		Func<Guid, ConnectionSnapshot?>? snapshots = null)
	{
		var initialConnection = connection.Peek();
		var savedMetric = metric.Peek();
		var options = new UiOptionsState(UiOptionSource.From((query, _) =>
			Task.FromResult(LoadMetricOptions(connections, connection.Peek(), savedMetric, initialConnection, snapshots, query.Filter))));
		options.Reload();

		return new UiDynamicChoiceInput
		{
			Key = key,
			Label = label,
			Description = description,
			Searchable = UiValue.Of(true),
			OptionsState = options,
			Binding = Bind.Custom(
				() => metric.Value,
				value =>
				{
					metric.Value = value ?? string.Empty;
					options.Reload();
				})
		};
	}

	private static List<UiOption> ConnectionOptions(IReadOnlyList<ProviderConnection> connections)
	{
		var options = new List<UiOption>
		{
			new() { Value = string.Empty, Label = Strings.Widgets.Common.None() }
		};

		options.AddRange(connections.Select(connection => new UiOption
		{
			Value = connection.Id.ToString("D"),
			Label = LocalizedText.FromLiteral(connection.Name)
		}));

		return options;
	}

	internal static IReadOnlyList<UiOption> LoadMetricOptions(
		IReadOnlyList<ProviderConnection> connections,
		string connectionId,
		string savedMetric,
		string initialConnection,
		Func<Guid, ConnectionSnapshot?>? snapshots,
		string? filter)
	{
		var selected = Guid.TryParse(connectionId, out var id)
			? connections.FirstOrDefault(connection => connection.Id == id)
			: null;
		var options = new List<UiOption>
		{
			new() { Value = string.Empty, Label = Strings.Widgets.Common.None() }
		};

		if (selected is not null)
		{
			// Merge the latest snapshot's metrics (including live-only metrics the adapter documents only
			// in its response) with the static catalogue, and keep a saved metric visible if it currently
			// has no supplier so editing a widget never clears it.
			var metrics = new List<KnownMetric>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var metric in MetricCatalogue.Known(selected, snapshots?.Invoke(selected.Id)))
			{
				if (seen.Add(metric.Id))
				{
					metrics.Add(metric);
				}
			}

			foreach (var metric in MetricCatalogue.Static(selected))
			{
				if (seen.Add(metric.Id))
				{
					metrics.Add(metric);
				}
			}

			if (!string.IsNullOrEmpty(savedMetric) &&
				string.Equals(connectionId, initialConnection, StringComparison.OrdinalIgnoreCase) &&
				seen.Add(savedMetric))
			{
				metrics.Add(new KnownMetric(
					savedMetric,
					LocalizedTexts.Resolve(Strings.Widgets.Picker.LastKnown(LocalizedText.FromLiteral(savedMetric))),
					string.Empty,
					false));
			}

			foreach (var metric in metrics)
			{
				options.Add(new UiOption
				{
					Value = metric.Id,
					Label = LocalizedText.FromLiteral(metric.Label)
				});
			}
		}

		return Filter(options, filter);
	}

	private static IReadOnlyList<UiOption> Filter(IReadOnlyList<UiOption> options, string? filter)
	{
		if (string.IsNullOrWhiteSpace(filter))
		{
			return options;
		}

		var search = filter.Trim();
		return
		[
			.. options.Where(option =>
				option.Value.Length == 0 ||
				(option.Label.IsEmpty ? option.Value : LocalizedTexts.Resolve(option.Label)).Contains(search, StringComparison.OrdinalIgnoreCase) ||
				option.Value.Contains(search, StringComparison.OrdinalIgnoreCase))
		];
	}
}
