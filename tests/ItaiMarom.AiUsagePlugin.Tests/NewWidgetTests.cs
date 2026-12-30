using System.Globalization;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Plugin.Testing;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class UsageMetricBarStyleTests
{
	private static readonly Guid _connectionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface(string? style)
	{
		object data = style is null ? new { } : new { style };
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data)
			}
		};
	}

	private static object BarData(string metric = "rolling") => new { connection = _connectionId.ToString("D"), metric, style = "bar" };

	[Test]
	public void The_style_defaults_to_ring_and_bar_selects_the_meter()
	{
		var ringSurface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling" });
		var ringSnapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30));
		using var ringView = new UiView(ringSurface, UsageTileWidget.BuildView(ringSurface, _ => ringSnapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(ringView.Tree.Root, "gauge"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(ringView.Tree.Root, "bar"), Is.Null);
		});

		var barSurface = WidgetSurface(BarData());
		using var barView = new UiView(barSurface, UsageTileWidget.BuildView(barSurface, _ => ringSnapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(barView.Tree.Root, "bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(barView.Tree.Root, "gauge"), Is.Null);
		});

		var invalidSurface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "unknown" });
		using var invalidView = new UiView(invalidSurface, UsageTileWidget.BuildView(invalidSurface, _ => ringSnapshot).Root);
		Assert.That(UiNodeFind.ById(invalidView.Tree.Root, "gauge"), Is.Not.Null, "an unknown style falls back to the ring");
	}

	[Test]
	public void The_bar_sample_preview_reads_nothing_live()
	{
		var surface = SampleSurface("bar");
		var controller = UsageTileWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("42%"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Resets 17:00"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null);
		});
	}

	[Test]
	public void A_percent_metric_shows_the_value_qualifier_bar_reset_and_no_ring()
	{
		var surface = WidgetSurface(BarData());
		var resets = DateTimeOffset.UtcNow.AddHours(2).AddMinutes(15);
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30, resetsAt: resets));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var bar = UiNodeFind.ById(view.Tree.Root, "bar")!;
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("used"));
			Assert.That(texts, Has.Some.Contains("Resets in"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null, "the bar style never draws a ring");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout")?.Type, Is.EqualTo("ui.responsive"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "wide"), Is.Not.Null);
			Assert.That(bar.Properties["end"].GetDouble(), Is.EqualTo(0.3));
		});
	}

	[Test]
	public void An_amount_without_a_limit_has_no_bar_and_an_error_shows_no_old_number()
	{
		var surface = WidgetSurface(BarData("balance"));
		ConnectionSnapshot current = Fixtures.Snapshot(
			_connectionId,
			ConnectionStatus.Ok,
			Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining));
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("12.5 USD"));

		current = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = DateTimeOffset.UtcNow
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Sign-in failed"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("12.5 USD"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Error"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		});
	}

	[Test]
	public void Stale_and_limit_states_use_data_colours()
	{
		var surface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "bar", accentColor = "#112233" });
		ConnectionSnapshot current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Stale, Fixtures.PercentMetric(percent: 30)) with
		{
			Failure = FailureCategory.Network,
			FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
		};
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#f59e0b"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Stale"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Last updated"));

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 100, reached: true));
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "value")!.Properties["color"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Limit reached"));
		});
	}

	[Test]
	public void The_metric_configuration_offers_connection_metric_style_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_connectionId, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { connection = _connectionId.ToString("D"), metric = "rolling", style = "bar" })
			}
		};

		using var view = new UiView(surface, UsageTileWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "connection"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "metric"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "style"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}

[TestFixture]
public sealed class UsageOverviewRingsLayoutTests
{
	private static readonly Guid _a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
	private static readonly Guid _b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface(string? layout)
	{
		object data = layout is null ? new { } : new { layout };
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data)
			}
		};
	}

	[Test]
	public void Rows_is_the_default_and_rings_selects_the_gauges_grid()
	{
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30));
		var rowsSurface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var rowsView = new UiView(rowsSurface, UsageBoardWidget.BuildView(rowsSurface, _ => snapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(rowsView.Tree.Root, "row-0-bar"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(rowsView.Tree.Root, "gauge-0"), Is.Null);
		});

		var ringsSurface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var ringsView = new UiView(ringsSurface, UsageBoardWidget.BuildView(ringsSurface, _ => snapshot).Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(ringsView.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(ringsView.Tree.Root, "row-0-bar"), Is.Null);
		});

		var invalidSurface = WidgetSurface(new
		{
			layout = "unknown",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		using var invalidView = new UiView(invalidSurface, UsageBoardWidget.BuildView(invalidSurface, _ => snapshot).Root);
		Assert.That(UiNodeFind.ById(invalidView.Tree.Root, "row-0-bar"), Is.Not.Null, "an unknown layout falls back to rows");
	}

	[Test]
	public void The_rings_sample_preview_reads_nothing_live_and_shows_four_rings()
	{
		var surface = SampleSurface("rings");
		var controller = UsageBoardWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("42%"));
			Assert.That(texts, Has.Some.EqualTo("Sample: rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("Sample: credits"));
			Assert.That(texts, Has.None.EqualTo("Selected total (computed)"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-3"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-1"), Is.Not.Null);
		});
	}

	[Test]
	public void An_empty_rings_overview_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { layout = "rings" });
		var controller = UsageBoardWidget.BuildView(surface, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No gauges yet. Add items in the widget settings."));
	}

	[Test]
	public void Configured_rings_map_their_metrics_and_only_draw_rings_when_a_percentage_exists()
	{
		var surface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "balance"
		});
		var resetsAt = DateTimeOffset.UtcNow.AddHours(1).AddMinutes(30);
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 30, resetsAt: resetsAt)) with { ConnectionName = "Account A" },
			[_b] = Fixtures.Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining)) with { ConnectionName = "Account B" }
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("Rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("12.5 USD"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "no ring for an amount without a percentage");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["level"].GetDouble(), Is.EqualTo(0.3));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "cell-1"), Is.Not.Null);
		});
	}

	[Test]
	public void Rings_accept_up_to_eight_items_in_a_four_column_grid()
	{
		var metrics = Enumerable.Range(1, 8)
			.Select(index => Fixtures.PercentMetric($"m{index}", $"Metric {index}", percent: index * 10))
			.ToArray();
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metrics);
		var data = new Dictionary<string, object?>
		{
			["layout"] = "rings"
		};
		for (var row = 1; row <= 8; row++)
		{
			data[UsageBoardWidget.ConnectionKey(row)] = _a.ToString("D");
			data[UsageBoardWidget.MetricKey(row)] = $"m{row}";
		}

		var surface = WidgetSurface(data);
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			for (var index = 0; index < 8; index++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"gauge-{index}"), Is.Not.Null, $"gauge-{index}");
				Assert.That(UiNodeFind.ById(view.Tree.Root, $"cell-{index}"), Is.Not.Null, $"cell-{index}");
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, "cell-8"), Is.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-1"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-2"), Is.Null, "eight rings fit two rows of four");
		});
	}

	[Test]
	public void Rings_error_states_show_the_failure_and_stale_gauges_keep_the_marker()
	{
		var surface = WidgetSurface(new
		{
			layout = "rings",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "rolling"
		});
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Stale, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 88)) with
			{
				ConnectionName = "Account A",
				Failure = FailureCategory.Network,
				FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
			},
			[_b] = new ConnectionSnapshot
			{
				ConnectionId = _b,
				ProviderId = "opencode-go",
				ConnectionName = "Account B",
				Status = ConnectionStatus.Error,
				Failure = FailureCategory.Entitlement,
				FailureMessage = "HTTP 403",
				AttemptedAt = DateTimeOffset.UtcNow
			}
		};
		var controller = UsageBoardWidget.BuildView(
			surface,
			id => snapshots.GetValueOrDefault(id),
			metricLabels: (_, metricId) => metricId == "rolling" ? "Rolling limit" : null);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("88%"));
			Assert.That(texts, Has.Some.Contains("Stale"));
			Assert.That(texts, Has.Some.EqualTo("Not entitled"));
			Assert.That(texts, Has.Some.Contains("Rolling limit"), "the failed ring keeps its metric identity");
			Assert.That(texts, Has.Some.EqualTo("Account B · HTTP 403"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["levelColor"].GetString(), Is.EqualTo("#f59e0b"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "an error gauge never shows an old number or ring");
		});
	}

	[Test]
	public void The_overview_configuration_has_layout_eight_item_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_a, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { layout = "rings", row1Connection = _a.ToString("D"), row1Metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageBoardWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout"), Is.Not.Null);
			for (var row = 1; row <= UsageBoardWidget.MaxRows; row++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.ConnectionKey(row)), Is.Not.Null);
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.MetricKey(row)), Is.Not.Null);
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, "showTotal"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}

[TestFixture]
public sealed class UsageOverviewGraphLayoutTests
{
	private static readonly Guid _a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
	private static readonly Guid _b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
	private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
	private static readonly double[] _rollingPoints = [0.1, 0.15, 0.2, 0.625];
	private static readonly double[] _remainingPoints = [0.95, 0.9, 0.85];

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface()
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { layout = "graph" })
			}
		};
	}

	private static MetricSnapshot RollingMetric(decimal percent, DateTimeOffset resetsAt, bool reached = false)
	{
		return new MetricSnapshot
		{
			Id = "rolling",
			Label = "Rolling limit",
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = "5-hour window",
			Period = MetricPeriod.RollingFiveHours,
			ResetsAt = resetsAt,
			LimitReached = reached
		};
	}

	private static ConnectionHistory RollingHistory(Guid connectionId, string metricId, params (DateTimeOffset At, decimal Percent)[] samples)
	{
		return new ConnectionHistory(
			connectionId,
			[
				new MetricHistory(
					metricId,
					"Rolling limit",
					"%",
					[.. samples.Select(sample => new HistorySample(sample.At, null, null, sample.Percent, false))])
			]);
	}

	private static string PathOf(UiNode root, string id)
	{
		return UiNodeFind.ById(root, id)?.Properties["path"].GetString() ?? string.Empty;
	}

	private static string TextOf(UiNode root, string id)
	{
		var text = UiNodeFind.ById(root, id)?.Properties["text"];
		return text is { ValueKind: JsonValueKind.String } ? text.Value.GetString() ?? string.Empty : string.Empty;
	}

	private static string[] ExpectedAxisLabels(DateTimeOffset start, DateTimeOffset end)
	{
		var span = end - start;
		var labels = new string[5];
		for (var index = 0; index < labels.Length; index++)
		{
			var fraction = index / (double)(labels.Length - 1);
			var at = start + TimeSpan.FromTicks((long)Math.Round(span.Ticks * fraction));
			labels[index] = UsageText.FormatGraphAxis(at, span);
		}

		return labels;
	}

	[Test]
	public void The_graph_sample_preview_draws_one_combined_chart_for_four_series_with_dashed_projections()
	{
		var surface = SampleSurface();
		var controller = UsageBoardWidget.BuildView(
			surface,
			_ => throw new InvalidOperationException("sample must not read snapshots"),
			_ => throw new InvalidOperationException("sample must not read history"));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var shapes = new List<string>();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-layer"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-0"), Is.Null, "the graph is one combined chart, not small multiples");
			for (var index = 0; index < 4; index++)
			{
				var line = PathOf(view.Tree.Root, $"series-line-{index}");
				var projection = PathOf(view.Tree.Root, $"series-projection-{index}");
				Assert.That(line, Does.StartWith("M "), $"line {index}");
				Assert.That(projection, Does.Contain("M "), $"projection {index}");
				Assert.That(System.Text.RegularExpressions.Regex.Count(projection, "M "), Is.GreaterThan(1), $"dashed projection {index}");
				shapes.Add(UiNodeFind.ById(view.Tree.Root, $"series-line-{index}")!.Properties["strokeColor"].GetString() ?? string.Empty);
			}

			Assert.That(shapes.Distinct().Count(), Is.EqualTo(4), "each series has its own colour");
			Assert.That(texts, Has.Some.StartsWith("Sample: rolling limit: 42% used"));
			Assert.That(texts, Has.Some.Contains("Projected 60% at reset"));
			Assert.That(texts, Has.Some.Contains("Projected 72% at reset"));
			Assert.That(texts.Count(text => text.Contains("Sample:", StringComparison.Ordinal)), Is.GreaterThanOrEqualTo(4));
		});
	}

	[Test]
	public void The_graph_draws_a_percentage_scale_and_real_time_axis_with_grid_lines()
	{
		var surface = SampleSurface();
		var controller = UsageBoardWidget.BuildView(
			surface,
			_ => throw new InvalidOperationException("sample must not read snapshots"),
			_ => throw new InvalidOperationException("sample must not read history"));
		using var view = new UiView(surface, controller.Root);
		var texts = UiText.All(view.Tree.Root);
		var axisLabels = Enumerable.Range(0, 5).Select(index => TextOf(view.Tree.Root, $"axis-x-{index}")).ToArray();

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "plot-area"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-layer"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "y-axis"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "x-axis"), Is.Not.Null);
			Assert.That(texts, Has.Some.EqualTo("100%"));
			Assert.That(texts, Has.Some.EqualTo("75%"));
			Assert.That(texts, Has.Some.EqualTo("50%"));
			Assert.That(texts, Has.Some.EqualTo("25%"));
			Assert.That(texts, Has.Some.EqualTo("0%"));
			Assert.That(axisLabels, Has.All.Not.Empty, "the x-axis labels real dates");
			Assert.That(axisLabels, Has.None.Contains("%"), "the x-axis is time, not a second percentage scale");
			Assert.That(axisLabels.Distinct().Count(), Is.EqualTo(5));
			Assert.That(TextOf(view.Tree.Root, "x-axis-caption"), Is.EqualTo("Local time (window start to reset)"));
			Assert.That(PathOf(view.Tree.Root, "grid-y-100"), Is.EqualTo("M 0 0 L 1 0"));
			Assert.That(PathOf(view.Tree.Root, "grid-y-75"), Is.EqualTo("M 0 0.25 L 1 0.25"));
			Assert.That(PathOf(view.Tree.Root, "grid-y-50"), Is.EqualTo("M 0 0.5 L 1 0.5"));
			Assert.That(PathOf(view.Tree.Root, "grid-y-25"), Is.EqualTo("M 0 0.75 L 1 0.75"));
			Assert.That(PathOf(view.Tree.Root, "grid-baseline"), Is.EqualTo("M 0 1 L 1 1"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-y-75")!.Properties["strokeWidth"].GetProperty("basis").GetDouble(), Is.GreaterThan(0d));
		});
	}

	[Test]
	public void An_empty_graph_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { layout = "graph" });
		var controller = UsageBoardWidget.BuildView(surface, _ => null, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No metrics yet. Add items in the widget settings."));
	}

	[Test]
	public void A_used_metric_draws_recorded_history_on_the_time_axis_and_a_dashed_projection()
	{
		// Resets in 3 hours on a 5-hour window. At 12:00 the supplied 25% projects to 62.5% at reset.
		var metric = RollingMetric(25m, _now.AddHours(3));
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var history = RollingHistory(_a, "rolling", (_now.AddMinutes(-90), 10m), (_now.AddMinutes(-60), 15m), (_now.AddMinutes(-30), 20m));
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var line = PathOf(view.Tree.Root, "series-line-0");
		var projectionShape = UiNodeFind.ById(view.Tree.Root, "series-projection-0")!;
		var projection = projectionShape.Properties["path"].GetString() ?? string.Empty;
		var dot = UiNodeFind.ById(view.Tree.Root, "legend-dot-0")!;
		var axisLabels = Enumerable.Range(0, 5).Select(index => TextOf(view.Tree.Root, $"axis-x-{index}")).ToArray();
		var expectedAxis = ExpectedAxisLabels(_now.AddHours(-2), _now.AddHours(3));
		Assert.Multiple(() =>
		{
			// The domain runs across the current 5-hour window, 10:00 to 15:00:
			// samples at 10:30, 11:00, 11:30 and live at 12:00 are x = 0.1, 0.2, 0.3, 0.4.
			Assert.That(line, Is.EqualTo("M 0.1 0.9 L 0.2 0.85 L 0.3 0.8 L 0.4 0.75"));
			Assert.That(projection, Does.StartWith("M 0.4 0.75 L "));
			Assert.That(projection, Does.EndWith(" L 1 0.375"), "the projection reaches reset at 62.5%");
			Assert.That(System.Text.RegularExpressions.Regex.Count(projection, "M "), Is.GreaterThan(4), "projection is a dashed path");
			Assert.That(projection, Is.Not.EqualTo(line));
			Assert.That(dot.Properties["color"].GetString(), Is.EqualTo("#38bdf8"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "series-line-0")!.Properties["strokeColor"].GetString(), Is.EqualTo("#38bdf8"));
			Assert.That(projectionShape.Properties["strokeColor"].GetString(), Is.EqualTo("#38bdf8"));
			Assert.That(axisLabels, Is.EqualTo(expectedAxis), "the x-axis ticks are the real timestamps from current window start to reset");
			Assert.That(TextOf(view.Tree.Root, "x-axis-caption"), Is.EqualTo("Local time (window start to reset)"));
			Assert.That(texts, Has.Some.Contains("Rolling limit: 25% used"));
			Assert.That(texts, Has.Some.Contains("Resets in 3h"));
			Assert.That(texts, Has.Some.Contains("Projected 62.5% at reset"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "chart-placeholder"), Is.Null);
		});
	}

	[Test]
	public void Multiple_metrics_from_different_connections_share_one_chart_with_distinct_colours()
	{
		var rolling = RollingMetric(25m, _now.AddHours(3));
		var weekly = new MetricSnapshot
		{
			Id = "weekly",
			Label = "Weekly limit",
			Unit = "%",
			PercentUsed = 50m,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = "Weekly",
			Period = MetricPeriod.Weekly,
			ResetsAt = _now.AddDays(3.5)
		};
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Ok, rolling) with { FetchedAt = _now, ConnectionName = "Account A" },
			[_b] = Fixtures.Snapshot(_b, ConnectionStatus.Ok, weekly) with { FetchedAt = _now, ConnectionName = "Account B" }
		};
		var histories = new Dictionary<Guid, ConnectionHistory>
		{
			[_a] = RollingHistory(_a, "rolling", (_now.AddHours(-1), 12m)),
			[_b] = RollingHistory(_b, "weekly", (_now.AddDays(-2), 30m), (_now.AddDays(-1), 40m))
		};
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "weekly"
		});
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id), id => histories.GetValueOrDefault(id), new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var line0 = UiNodeFind.ById(view.Tree.Root, "series-line-0")!;
		var line1 = UiNodeFind.ById(view.Tree.Root, "series-line-1")!;
		var projection0 = UiNodeFind.ById(view.Tree.Root, "series-projection-0")!.Properties["path"].GetString() ?? string.Empty;
		var projection1 = UiNodeFind.ById(view.Tree.Root, "series-projection-1")!.Properties["path"].GetString() ?? string.Empty;
		var dot0 = UiNodeFind.ById(view.Tree.Root, "legend-dot-0")!;
		var dot1 = UiNodeFind.ById(view.Tree.Root, "legend-dot-1")!;
		var texts = UiText.All(view.Tree.Root);
		var axisLabels = Enumerable.Range(0, 5).Select(index => TextOf(view.Tree.Root, $"axis-x-{index}")).ToArray();
		var expectedAxis = ExpectedAxisLabels(_now.AddDays(-3.5), _now.AddDays(3.5));
		Assert.Multiple(() =>
		{
			// Shared domain: earliest current window start (weekly, Dec 26 00:00) to latest reset
			// (weekly, Jan 2 00:00), 168 hours. The rolling series uses its own current window for
			// filtering, and its projection still ends at its own reset at 15:00 (x = 0.5179).
			Assert.That(line0.Properties["path"].GetString(), Is.EqualTo("M 0.494 0.88 L 0.5 0.75"));
			Assert.That(line1.Properties["path"].GetString(), Is.EqualTo("M 0.2143 0.7 L 0.3571 0.6 L 0.5 0.5"));
			Assert.That(projection0, Does.StartWith("M 0.5 0.75 L "));
			Assert.That(projection0, Does.EndWith(" L 0.5179 0.375"), "the rolling projection ends at its own reset, not the chart edge");
			Assert.That(projection1, Does.StartWith("M 0.5 0.5 L "));
			Assert.That(projection1, Does.EndWith(" L 1 0"), "the weekly projection ends at the latest reset");
			Assert.That(axisLabels, Is.EqualTo(expectedAxis));
			Assert.That(line0.Properties["strokeColor"].GetString(), Is.EqualTo("#38bdf8"));
			Assert.That(line1.Properties["strokeColor"].GetString(), Is.EqualTo("#34d399"));
			Assert.That(dot0.Properties["color"].GetString(), Is.Not.EqualTo(dot1.Properties["color"].GetString()));
			Assert.That(texts, Has.Some.Contains("Rolling limit: 25% used"));
			Assert.That(texts, Has.Some.Contains("Weekly limit: 50% used"));
			Assert.That(texts, Has.Some.Contains("Projected 100% at reset"));
		});
	}

	[Test]
	public void Recorded_history_outside_the_current_window_is_not_plotted()
	{
		var metric = RollingMetric(25m, _now.AddHours(3));
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var history = RollingHistory(_a, "rolling", (_now.AddHours(-8), 5m), (_now.AddHours(-1), 10m));
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			// The 5-hour current window started 2 hours ago; the 8-hour-old sample belongs to an
			// earlier window and is not plotted. Domain 10:00 to 15:00: -1h sample at x = 0.2, live at 0.4.
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.EqualTo("M 0.2 0.9 L 0.4 0.75"));
			Assert.That(PathOf(view.Tree.Root, "series-projection-0"), Does.EndWith(" L 1 0.375"));
		});
	}

	[Test]
	public void A_remaining_metric_is_never_turned_into_a_percentage_or_charted()
	{
		var metric = new MetricSnapshot
		{
			Id = "balance",
			Label = "Balance",
			Value = 80m,
			Limit = 100m,
			Unit = "USD",
			Currency = "USD",
			Direction = MetricDirection.Remaining,
			WindowLabel = "Monthly",
			Period = MetricPeriod.Monthly,
			ResetsAt = _now.AddDays(10)
		};
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var history = new ConnectionHistory(
			_a,
			[
				new MetricHistory(
					"balance",
					"Balance",
					"USD",
					[
						new HistorySample(_now.AddHours(-2), 95m, 100m, null, false),
						new HistorySample(_now.AddHours(-1), 90m, 100m, null, false),
						new HistorySample(_now, 85m, 100m, null, false)
					])
			]);
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "balance"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.Empty, "a remaining value/limit pair never becomes a graph percentage");
			Assert.That(PathOf(view.Tree.Root, "series-projection-0"), Is.Empty);
			Assert.That(texts, Has.Some.Contains("80 of 100 USD remaining"));
			Assert.That(texts, Has.Some.EqualTo("No usage percentage to chart"));
			Assert.That(texts, Has.None.Contains("Projected"));
		});
	}

	[Test]
	public void A_remaining_percentage_is_not_charted_on_the_usage_axis()
	{
		var metric = new MetricSnapshot
		{
			Id = "quota",
			Label = "Weekly quota",
			Value = 70m,
			Unit = "%",
			Direction = MetricDirection.Remaining,
			WindowLabel = "Weekly",
			Period = MetricPeriod.Weekly,
			ResetsAt = _now.AddDays(2)
		};
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "quota"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => null, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.Empty);
			Assert.That(texts, Has.Some.Contains("70"));
			Assert.That(texts, Has.Some.Contains("remaining"));
			Assert.That(texts, Has.Some.EqualTo("No usage percentage to chart"));
			Assert.That(texts, Has.None.Contains("Projected"));
		});
	}

	[Test]
	public void Stale_hides_the_dashed_projection_and_error_replaces_the_series_with_the_failure()
	{
		var metric = RollingMetric(25m, _now.AddHours(3));
		ConnectionSnapshot current = Fixtures.Snapshot(_a, ConnectionStatus.Stale, metric) with
		{
			FetchedAt = _now.AddMinutes(-5),
			Failure = FailureCategory.Network
		};
		var history = RollingHistory(_a, "rolling", (_now.AddMinutes(-90), 10m), (_now.AddMinutes(-60), 15m), (_now.AddMinutes(-30), 20m));
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => current, _ => history, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);
		Assert.Multiple(() =>
		{
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.EqualTo("M 0.1 0.9 L 0.2 0.85 L 0.3 0.8 L 0.3833 0.75"),
				"a stale snapshot is plotted at its fetch time, not at now");
			Assert.That(PathOf(view.Tree.Root, "series-projection-0"), Is.Empty, "stale data never projects");
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Stale"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("Projected"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "legend-text-0")!.Properties["color"].GetString(), Is.EqualTo("#f59e0b"));
		});

		current = new ConnectionSnapshot
		{
			ConnectionId = _a,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = _now
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Sign-in failed"));
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.Empty);
			Assert.That(PathOf(view.Tree.Root, "series-projection-0"), Is.Empty);
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("25% used"));
		});
	}

	[Test]
	public void A_metric_without_a_percentage_shows_a_placeholder_instead_of_a_path()
	{
		var metric = Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining);
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "balance"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => null, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.Empty);
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No usage percentage to chart"));
		});
	}

	[Test]
	public void Waiting_and_failed_graphs_show_the_state_placeholder_and_keep_metric_labels()
	{
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var current = new ConnectionSnapshot
		{
			ConnectionId = _a,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.NeverFetched
		};
		var controller = UsageBoardWidget.BuildView(
			surface,
			_ => current,
			_ => null,
			new ManualTimeProvider(_now),
			(_, metricId) => metricId == "rolling" ? "Rolling limit" : null);
		using var view = new UiView(surface, controller.Root);
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Waiting for the first update"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Rolling limit"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("No usage percentage"));
		});

		current = new ConnectionSnapshot
		{
			ConnectionId = _a,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = _now
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("The last fetch failed"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Rolling limit"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("HTTP 401"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("No usage percentage"));
		});
	}

	[Test]
	public void A_metric_without_a_documented_window_shows_a_placeholder_instead_of_a_path()
	{
		var metric = new MetricSnapshot
		{
			Id = "rolling",
			Label = "Rolling limit",
			Unit = "%",
			PercentUsed = 25m,
			Direction = MetricDirection.Used,
			ResetsAt = _now.AddHours(3),
			Period = MetricPeriod.None
		};
		var snapshot = Fixtures.Snapshot(_a, ConnectionStatus.Ok, metric) with { FetchedAt = _now };
		var surface = WidgetSurface(new
		{
			layout = "graph",
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var controller = UsageBoardWidget.BuildView(surface, _ => snapshot, _ => null, new ManualTimeProvider(_now));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(PathOf(view.Tree.Root, "series-line-0"), Is.Empty);
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No reset window to graph"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("Projected"));
		});
	}

	[Test]
	public void Graph_axis_labels_use_local_clock_times_for_short_spans_and_dates_for_longer_spans()
	{
		var at = new DateTimeOffset(2026, 12, 29, 15, 30, 0, TimeSpan.Zero);
		var local = at.ToLocalTime();
		var culture = CultureInfo.CurrentCulture;
		Assert.Multiple(() =>
		{
			Assert.That(UsageText.FormatGraphAxis(at, TimeSpan.FromHours(5)), Is.EqualTo(local.ToString("t", culture)));
			Assert.That(UsageText.FormatGraphAxis(at, TimeSpan.FromDays(3)), Is.EqualTo(local.ToString("MMM d", culture)));
			Assert.That(UsageText.FormatGraphAxis(at, TimeSpan.FromDays(400)), Is.EqualTo(local.ToString("d", culture)));
		});
	}
}

[TestFixture]
public sealed class UsageForecastTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

	private static MetricSnapshot Metric(
		MetricPeriod period,
		decimal percent,
		DateTimeOffset? resetsAt,
		MetricDirection direction = MetricDirection.Used)
	{
		return new MetricSnapshot
		{
			Id = "m",
			Label = "Metric",
			Unit = "%",
			PercentUsed = percent,
			Direction = direction,
			Period = period,
			ResetsAt = resetsAt
		};
	}

	[Test]
	public void Window_starts_follow_the_documented_period_lengths()
	{
		var reset = new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
		Assert.Multiple(() =>
		{
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Hourly), Is.EqualTo(reset.AddHours(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.RollingFiveHours), Is.EqualTo(reset.AddHours(-5)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Daily), Is.EqualTo(reset.AddDays(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Weekly), Is.EqualTo(reset.AddDays(-7)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.Monthly), Is.EqualTo(reset.AddMonths(-1)));
			Assert.That(UsageForecast.PeriodStart(reset, MetricPeriod.None), Is.Null);
		});
	}

	[Test]
	public void Projection_is_percent_times_total_over_elapsed_for_used_metrics_only()
	{
		// 5-hour window resetting at 15:00 starts at 10:00; at 12:00 two of five hours elapsed.
		var rolling = Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(3));
		var projection = UsageForecast.Project(rolling, _now);
		Assert.That(projection, Is.Not.Null);
		Assert.Multiple(() =>
		{
			Assert.That(projection!.ProjectedPercent, Is.EqualTo(100d).Within(0.0001));
			Assert.That(projection.ElapsedFraction, Is.EqualTo(0.4).Within(0.0001));
			Assert.That(projection.ReachesLimit, Is.True);
		});

		// Weekly: reset in 3.5 days started 3.5 days ago, so 50% projects to 100%.
		var weekly = Metric(MetricPeriod.Weekly, 50m, _now.AddDays(3.5));
		Assert.That(UsageForecast.Project(weekly, _now)!.ProjectedPercent, Is.EqualTo(100d).Within(0.0001));

		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(3), MetricDirection.Remaining), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.None, 40m, _now.AddHours(3)), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, _now.AddHours(-1)), _now), Is.Null);
		Assert.That(UsageForecast.Project(Metric(MetricPeriod.RollingFiveHours, 40m, null), _now), Is.Null);
	}

	[Test]
	public void OpenCodeGo_metrics_carry_their_documented_periods()
	{
		using var document = JsonDocument.Parse(Fixtures.GoUsageBody);
		var result = OpenCodeGoProvider.ParseUsage(document.RootElement);
		Assert.That(result.Succeeded, Is.True);
		var periods = result.Metrics.ToDictionary(metric => metric.Id, metric => metric.Period);
		Assert.Multiple(() =>
		{
			Assert.That(periods["rolling"], Is.EqualTo(MetricPeriod.RollingFiveHours));
			Assert.That(periods["weekly"], Is.EqualTo(MetricPeriod.Weekly));
			Assert.That(periods["monthly"], Is.EqualTo(MetricPeriod.Monthly));
		});
	}
}
